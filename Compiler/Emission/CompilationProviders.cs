using Nopen.Compiler.Binding;
using Nopen.Compiler.Declarations;
using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.Emission;

internal sealed record ImportSelection(uint Kind, string Local, string Provider, string Symbol);
internal sealed record ProviderStep(uint Kind, string Name, int Dependencies);
internal sealed record ProviderExpectation(uint Kind, string Name, string LogicalPath);
internal sealed record CompilationProviders(V6DeclarationInput Project,
    IReadOnlyList<V6HostBinding> Hosts, IReadOnlyDictionary<string, IrImport> Imports, IReadOnlyList<ProviderStep> Plan)
{
    // Explicit inputs are the complete build-time provider inventory. Reading
    // a package's IMPORT section never causes filesystem discovery.
    internal static CompilationProviders Resolve(string module, IReadOnlyList<string> libraries,
        IReadOnlyList<string> natives, IReadOnlyList<ImportSelection> selections,
        IReadOnlyDictionary<string, ProviderExpectation>? expectedProviders = null)
    {
        var catalog = new Dictionary<(uint Kind, string Name), ProviderCatalog>();
        foreach (var file in libraries) Register(PackageCatalog.ReadLibrary(file));
        foreach (var file in natives) Register(NativeCatalog.Read(file));

        // Link all configured provider dependencies structurally. Walk the
        // directed graph without recursive call depth or implicit loading.
        var edges = new Dictionary<(uint Kind, string Name), HashSet<(uint Kind, string Name)>>();
        var reverse = new Dictionary<(uint Kind, string Name), List<(uint Kind, string Name)>>();
        foreach (var (key, provider) in catalog)
        {
            var set = new HashSet<(uint Kind, string Name)>();
            edges.Add(key, set);
            foreach (var import in provider.Imports)
            {
                var dependency = (import.ProviderKind, import.Provider);
                var sig = Lookup(dependency, import.Symbol, provider.Path);
                if (sig.Key != import.Signature.Key)
                    throw Link(provider.Path, $"Incompatible signature for {import.Provider}:{import.Symbol}.");
                if (set.Add(dependency))
                {
                    if (!reverse.TryGetValue(dependency, out var consumers))
                        reverse.Add(dependency, consumers = []);
                    consumers.Add(key);
                }
            }
        }
        // Every tie, including newly ready providers, uses the same ordinal ordering.
        var order = Comparer<(uint Kind, string Name)>.Create((a,b) =>
            a.Kind != b.Kind ? a.Kind.CompareTo(b.Kind) : StringComparer.Ordinal.Compare(a.Name,b.Name));
        var ready = new SortedSet<(uint Kind, string Name)>(order);
        var counts = edges.ToDictionary(pair => pair.Key, pair => pair.Value.Count);
        foreach (var pair in counts)
            if (pair.Value == 0) ready.Add(pair.Key);
        var plan = new List<ProviderStep>(catalog.Count);
        while (ready.Count != 0)
        {
            var key = ready.Min;
            ready.Remove(key);
            plan.Add(new(key.Kind, key.Name, counts[key]));
            if (reverse.TryGetValue(key, out var consumers))
                foreach (var consumer in consumers)
                    if (edges[consumer].Remove(key) && edges[consumer].Count == 0)
                        ready.Add(consumer);
        }
        if (plan.Count != catalog.Count)
            throw Link(module, "Configured provider dependency graph contains a cycle.");

        var surface = new List<V6ImportSurface>();
        var hosts = new List<V6HostBinding>();
        var imports = new Dictionary<string, IrImport>(StringComparer.Ordinal);
        var localNames = new HashSet<string>(StringComparer.Ordinal);
        var targets = new HashSet<(uint Kind, string Provider, string Symbol)>();
        foreach (var selection in selections)
        {
            var local = Canonical(selection.Local, module);
            var provider = Canonical(selection.Provider, module);
            var symbol = Canonical(selection.Symbol, module);
            var key = (Kind: selection.Kind, Name: provider);
            var signature = Lookup(key, symbol, module);
            if (signature.Convention == V6CallConvention.Inner)
                throw Link(catalog[key].Path, "Inner native callables need an explicit owner/child manifest, not a bare import.");
            if (!localNames.Add(local) || !targets.Add((key.Kind, provider, symbol)))
                throw Link(module, "Duplicate local import or provider/symbol mapping.");
            var identity = FormattableString.Invariant($"import:{selection.Kind}:{provider}:{symbol}");
            var origin = V6DeclarationLocation.Package(catalog[key].Path);
            surface.Add(new(local, V6DeclarationKind.Callable, identity, [], origin));
            hosts.Add(new([local], identity, new(V6ValueKind.Command), null,
                [ToBindingSignature(signature, identity)]));
            imports.Add(identity, new(selection.Kind, provider, symbol, signature));
        }
        return new(new(module, false, surface, []), hosts, imports, plan);

        void Register(ProviderCatalog provider)
        {
            if (expectedProviders is not null)
            {
                if (!expectedProviders.TryGetValue(provider.Path, out var expected))
                    throw Link(provider.Path, "Provider is absent from the project inventory.");
                if (provider.Kind != expected.Kind || provider.Module != expected.Name)
                    throw Link(expected.LogicalPath, $"Provider identity differs from project declaration {expected.Name}.");
                provider = provider with { Path = expected.LogicalPath };
            }
            if (provider.Kind == 1 && provider.Module == module ||
                !catalog.TryAdd((provider.Kind, provider.Module), provider))
                throw Link(provider.Path, "Duplicate provider or self-module reference.");
        }
        IrSignature Lookup((uint Kind, string Name) key, string symbol, string context)
        {
            if (!catalog.TryGetValue(key, out var provider))
                throw Link(context, $"Provider {key.Name} is not explicitly configured.");
            if (!provider.Exports.TryGetValue(symbol, out var signature))
                throw Link(context, $"Provider {key.Name} has no export {symbol}.");
            return signature;
        }
    }

    internal static string Canonical(string raw, string context)
    {
        try
        {
            string key = V6SyntaxContext.CanonicalSpelling(raw);
            if (PackageCatalog.IsCanonicalName(key)) return key;
        }
        catch (ArgumentException) { }
        throw Link(context, "Invalid canonical project identifier.");
    }

    private static V6ManifestSignature ToBindingSignature(IrSignature signature, string id)
    {
        V6ManifestParameter Slot(IrParameter p) => new(p.Mode, p.Type.Kind switch
        {
            1 => V6ValueKind.Int, 2 => V6ValueKind.Decimal, 3 => V6ValueKind.Byte,
            4 => V6ValueKind.Character, 5 => V6ValueKind.Text, 6 => V6ValueKind.Command,
            7 => V6ValueKind.List, 8 => V6ValueKind.Result, 9 => V6ValueKind.Reference,
            _ => throw new InvalidOperationException("Invalid validated TYPE.")
        }, p.Roles, p.Type.Name, p.Type.Module);
        return new(id, signature.Convention,
            signature.Receiver is { } r ? Slot(r) : null,
            signature.Destination is { } d ? Slot(d) : null,
            signature.Explicit.Select(Slot).ToArray());
    }

    private static PackageException Link(string path, string message) => new("E_LINK", path, message);
}
