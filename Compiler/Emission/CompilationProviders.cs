using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.Emission;

internal sealed record ImportSelection(uint Kind, string Local, string Provider, string Symbol, bool FromKat = false);
internal sealed record GlobalSelection(string Name, IrType Type, IrConstant? Initial);
internal sealed record HostRefSelection(string Local, string HostRoot, string Path, AbiRights Mask, IrType NominalType);
internal sealed record NominalTypeSelection(string Local, IrType NominalType);
internal sealed record ProviderStep(uint Kind, string Name, int Dependencies);
internal sealed record ProviderExpectation(uint Kind, string Name, string LogicalPath);
internal sealed record LocalProviderBinding(string LocalName, string EntityId, string? DefinitionSource = null,
    SourceSpan? DefinitionSpan = null, bool FromKat = false);

internal sealed record CompilationProviders(
    IReadOnlyList<LocalProviderBinding> LocalBindings,
    IReadOnlyDictionary<string, IrImport> Imports,
    IReadOnlyList<ProviderStep> Plan)
{
    internal IReadOnlyDictionary<string, IrGlobal> Globals { get; init; } = new Dictionary<string, IrGlobal>(StringComparer.Ordinal);
    internal IReadOnlyDictionary<string, IrPolicyRequest> Policies { get; init; } = new Dictionary<string, IrPolicyRequest>(StringComparer.Ordinal);
    internal IReadOnlyDictionary<string, IrType> NominalTypes { get; init; } = new Dictionary<string, IrType>(StringComparer.Ordinal);
    internal LibraryInputs? SourceLibraries { get; init; }

    // Explicit inputs are the complete build-time provider inventory. Reading
    // a package's IMPORT section never causes filesystem discovery.
    internal static CompilationProviders Resolve(string module, IReadOnlyList<string> libraries,
        IReadOnlyList<string> natives, IReadOnlyList<ImportSelection> selections,
        IReadOnlyDictionary<string, ProviderExpectation>? expectedProviders = null,
        IReadOnlyList<GlobalSelection>? globalSelections = null,
        IReadOnlyList<HostRefSelection>? hostRefSelections = null,
        IReadOnlyList<NominalTypeSelection>? nominalTypeSelections = null,
        LibraryInputs? sourceLibraries = null)
    {
        var catalog = new Dictionary<(uint Kind, string Name), ProviderCatalog>();
        foreach (var library in sourceLibraries?.Catalogs ?? libraries.Select(PackageCatalog.ReadLibrary).ToArray())
            Register(library);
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
        var order = Comparer<(uint Kind, string Name)>.Create((a, b) =>
            a.Kind != b.Kind ? a.Kind.CompareTo(b.Kind) : StringComparer.Ordinal.Compare(a.Name, b.Name));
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

        var bindings = new List<LocalProviderBinding>();
        var imports = new Dictionary<string, IrImport>(StringComparer.Ordinal);
        var globals = new Dictionary<string, IrGlobal>(StringComparer.Ordinal);
        var policies = new Dictionary<string, IrPolicyRequest>(StringComparer.Ordinal);
        var nominalTypes = new Dictionary<string, IrType>(StringComparer.Ordinal);
        var localNames = new HashSet<string>(StringComparer.Ordinal);
        var targets = new HashSet<(uint Kind, string Provider, string Symbol)>();
        var importDefinitions = new Dictionary<string, ProviderDefinition>(StringComparer.Ordinal);

        var rawSelections = selections.ToList();
        if (sourceLibraries is not null)
            foreach (var library in sourceLibraries.Catalogs.Where(library => sourceLibraries.Opened.Contains(library.Module)))
                foreach (var symbol in library.Exports.Keys)
                    rawSelections.Add(new(1, symbol, library.Module, symbol, FromKat: true));
        var localEntities = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var selection in rawSelections)
        {
            var local = selection.Local.Contains('.')
                ? CanonicalNativeAlias(selection.Local, module)
                : Canonical(selection.Local, module);
            var provider = selection.Kind == 2
                ? CanonicalQualified(selection.Provider, module)
                : Canonical(selection.Provider, module);
            var symbol = Canonical(selection.Symbol, module);
            var key = (Kind: selection.Kind, Name: provider);
            var signature = Lookup(key, symbol, module);
            if (local.Contains('.') && signature.Convention != AbiCallConvention.Ordinary)
                throw Link(catalog[key].Path, "A qualified module verb must have an ordinary signature.");
            if (signature.Convention == AbiCallConvention.Inner)
                throw Link(catalog[key].Path, "Inner native callables need an explicit owner/child manifest, not a bare import.");
            var rawKey = V07.V07Parser.NameKey(selection.Local);
            var identity = FormattableString.Invariant($"import:{selection.Kind}:{provider}:{symbol}");
            if (selection.FromKat && localEntities.GetValueOrDefault(rawKey) == identity)
                continue;
            var definition = catalog[key].Definitions?.GetValueOrDefault(symbol) ??
                new ProviderDefinition(catalog[key].Path, new SourceSpan(new(0, 1, 1), new(0, 1, 1)));
            if (!importDefinitions.TryAdd(rawKey, definition))
            {
                var first = importDefinitions[rawKey];
                throw new SourceException(new("E_ÇAKIŞMA",
                    $"'{rawKey}' adı çakışıyor. İlk tanım {first.SourceName}:{first.Span.Start.Line}:{first.Span.Start.Column}.",
                    definition.SourceName, definition.Span));
            }
            localEntities.Add(rawKey, identity);
            localNames.Add(local);
            if (!targets.Add((key.Kind, provider, symbol)) && !selection.FromKat)
                throw Link(module, "Duplicate provider/symbol mapping.");
            bindings.Add(new(rawKey, identity, definition.SourceName, definition.Span, selection.FromKat));
            imports.TryAdd(identity, new(selection.Kind, provider, symbol, signature));
        }

        if (globalSelections is not null)
        {
            var seenGlobals = new HashSet<string>(StringComparer.Ordinal);
            foreach (var g in globalSelections)
            {
                var name = Canonical(g.Name, module);
                if (!localNames.Add(name) || !seenGlobals.Add(name))
                    throw Link(module, "Duplicate global or local binding name: " + name);
                if (g.Initial is { } init && g.Type.Kind != 9 && IrVerifier.ConstantTag(init.Kind) != g.Type.Kind)
                    throw Link(module, "Global initial constant disagrees with global type: " + name);
                var identity = FormattableString.Invariant($"global:{name}");
                bindings.Add(new(V07.V07Parser.NameKey(g.Name), identity));
                globals.Add(identity, new(name, g.Type, g.Initial));
            }
        }

        if (hostRefSelections is not null)
        {
            var seenPolicies = new HashSet<(string Root, string Path)>();
            foreach (var h in hostRefSelections)
            {
                var local = Canonical(h.Local, module);
                var root = Canonical(h.HostRoot, module);
                var path = h.Path.Length == 0 ? "" : CanonicalPath(h.Path, module);
                if (h.NominalType.Kind != 9 || h.NominalType.Name is null || h.NominalType.Module is null ||
                    ((uint)h.Mask & ~1023u) != 0)
                    throw Link(module, "Invalid host-ref policy request: " + local);
                if (!localNames.Add(local) || !seenPolicies.Add((root, path)))
                    throw Link(module, "Duplicate host-ref local name or policy key: " + local);
                var identity = FormattableString.Invariant($"policy:{root}:{path}");
                bindings.Add(new(V07.V07Parser.NameKey(h.Local), identity));
                policies.Add(identity, new(root, path, h.Mask, h.NominalType));
            }
        }

        if (nominalTypeSelections is not null)
        {
            foreach (var nt in nominalTypeSelections)
            {
                var local = Canonical(nt.Local, module);
                if (nt.NominalType.Kind != 9 || nt.NominalType.Name is null || nt.NominalType.Module is null)
                    throw Link(module, "Invalid nominal type declaration: " + local);
                if (!localNames.Add(local))
                    throw Link(module, "Duplicate local nominal type name: " + local);
                nominalTypes.Add(local, nt.NominalType);
            }
        }

        foreach (var local in localNames)
        {
            for (int dot = local.IndexOf('.'); dot >= 0; dot = local.IndexOf('.', dot + 1))
                if (localNames.Contains(local[..dot]))
                    throw Link(module, "A native module and a value cannot share the same name: " + local[..dot]);
        }

        return new(bindings, imports, plan)
        {
            Globals = globals,
            Policies = policies,
            NominalTypes = nominalTypes,
            SourceLibraries = sourceLibraries
        };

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
            string key = CanonicalNames.CanonicalSpelling(raw);
            if (PackageCatalog.IsCanonicalName(key)) return key;
        }
        catch (ArgumentException) { }
        throw Link(context, "Invalid canonical project identifier.");
    }

    internal static string CanonicalPath(string raw, string context) => CanonicalQualified(raw, context);

    private static string CanonicalNativeAlias(string raw, string context)
    {
        int dot = raw.LastIndexOf('.');
        var owner = CanonicalQualified(raw[..dot], context);
        var verb = raw[(dot + 1)..];
        // Built-in keywords remain reserved as free names. Qualified SDK verbs may
        // use the two verbs already meaningful in object and collection operations.
        try
        {
            var key = CanonicalNames.CanonicalSpelling(verb);
            var words = key.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length > 0 && words.All(w => w is "oluştur" or "sil" || PackageCatalog.IsCanonicalName(w)))
                return owner + "." + key;
        }
        catch (ArgumentException) { }
        throw Link(context, "Invalid qualified native verb.");
    }

    private static string CanonicalQualified(string raw, string context)
    {
        try
        {
            string key = CanonicalNames.CanonicalSpelling(raw);
            if (PackageCatalog.IsCanonicalName(key, qualified: true)) return key;
        }
        catch (ArgumentException) { }
        throw Link(context, "Invalid qualified identifier.");
    }

    private static PackageException Link(string path, string message) => new("E_LINK", path, message);
}
