using System.Text;
using System.Xml;
using System.Xml.Linq;
using Nopen.Compiler.Binding;
using Nopen.Compiler.Declarations;
using Nopen.Compiler.Emission;
using Nopen.Compiler.Syntax;

namespace Nopen.Compiler;

internal sealed class ProjectInputException : Exception
{
    internal string Code { get; }
    internal string Document { get; }
    internal ProjectInputException(string code, string document, string message) : base(message)
    { Code = code; Document = document; }
}

internal sealed record ProjectProvider(uint Kind, string Name, string? Path, string? Product);
internal sealed record ProjectTarget(string Name, string Module, string Entry, string Output,
    IReadOnlyList<string> Parts, IReadOnlyList<string> Exports, IReadOnlyList<ProjectProvider> Providers,
    IReadOnlyList<ImportSelection> Imports)
{
    internal bool Library => Exports.Count != 0;
}

// Serialization and planning only. The project document cannot establish a
// permission, callable signature, native executable or new source grammar.
internal sealed class ProjectDocument
{
    private const int MaxDocumentBytes = 4 * 1024 * 1024;
    private const int MaxTargets = 4096;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    internal static StringComparer PathComparer { get; } = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    internal string PathName { get; }
    internal string Name { get; }
    internal string? AliasPath { get; }
    internal IReadOnlyList<V6ProjectAlias> Aliases { get; }
    internal IReadOnlyDictionary<string, ProjectTarget> Targets { get; }
    private readonly ProjectTarget[] order;

    private ProjectDocument(string path, string name, string? aliasPath,
        IReadOnlyList<V6ProjectAlias> aliases, Dictionary<string, ProjectTarget> targets,
        ProjectTarget[] ordered)
    {
        PathName = path; Name = name; AliasPath = aliasPath; Aliases = aliases;
        Targets = targets; order = ordered;
    }

    internal static ProjectDocument Read(string path)
    {
        path = Path.GetFullPath(path);
        var root = ReadRoot(path, "nopen-project", "E_PROJECT");
        Fields(root, path, "E_PROJECT", ["version", "language", "name"], ["aliases"]);
        if (Attr(root, "version") != "1" || Attr(root, "language") != "6.0")
            throw Bad(path, "Expected project version 1 and language 6.0.");
        string name = Identifier(Attr(root, "name"), path, singleWord: true);
        string? aliasPath = root.Attribute("aliases") is { } alias
            ? Relative(path, alias.Value, ".nt") : null;
        var aliases = aliasPath is null ? Array.Empty<V6ProjectAlias>() : ReadAliases(aliasPath);
        var targets = new Dictionary<string, ProjectTarget>(StringComparer.Ordinal);
        var outputs = new HashSet<string>(PathComparer);
        var inputs = new HashSet<string>(PathComparer) { path };
        if (aliasPath is not null) inputs.Add(aliasPath);
        var libraryModules = new HashSet<string>(StringComparer.Ordinal);
        foreach (var element in root.Elements())
        {
            if (targets.Count >= MaxTargets)
                throw new ProjectInputException("E_RESOURCE", path, "Project target limit exceeded.");
            if (element.Name != "target") throw Bad(path, "Unknown project element: " + element.Name);
            Fields(element, path, "E_PROJECT", ["name", "module", "entry", "output"], []);
            string targetName = Identifier(Attr(element, "name"), path, singleWord: true);
            string module = Identifier(Attr(element, "module"), path, singleWord: true);
            string entry = Relative(path, Attr(element, "entry"), ".ns");
            string output = Relative(path, Attr(element, "output"), ".app", ".nbl");
            bool library = string.Equals(System.IO.Path.GetExtension(output), ".nbl", StringComparison.OrdinalIgnoreCase);
            if (!outputs.Add(output)) throw Bad(path, "Duplicate product output: " + output);
            if (library && !libraryModules.Add(module)) throw Bad(path, "Duplicate library module: " + module);
            inputs.Add(entry);
            var sourcePaths = new HashSet<string>(PathComparer) { entry };
            var sourceNames = new HashSet<string>(StringComparer.Ordinal) { System.IO.Path.GetFileName(entry) };
            var parts = new List<string>();
            var exports = new List<string>();
            var providers = new List<ProjectProvider>();
            var imports = new List<ImportSelection>();
            var exportNames = new HashSet<string>(StringComparer.Ordinal);
            var providerNames = new HashSet<(uint, string)>();
            var localNames = new HashSet<string>(StringComparer.Ordinal);
            var importKeys = new HashSet<(uint, string, string)>();
            foreach (var child in element.Elements())
            {
                if (child.HasElements) throw Bad(path, "Unexpected nested project element: " + child.Name);
                switch (child.Name.ToString())
                {
                    case "part":
                        Fields(child, path, "E_PROJECT", ["path"], []);
                        string part = Relative(path, Attr(child, "path"), ".ns");
                        if (!sourcePaths.Add(part) || !sourceNames.Add(System.IO.Path.GetFileName(part)))
                            throw Bad(path, "Duplicate module source or source basename: " + part);
                        parts.Add(part); inputs.Add(part);
                        break;
                    case "export":
                        Fields(child, path, "E_PROJECT", ["name"], []);
                        string export = Identifier(Attr(child, "name"), path);
                        if (!exportNames.Add(export)) throw Bad(path, "Duplicate export: " + export);
                        exports.Add(export);
                        break;
                    case "library":
                    case "native":
                        bool native = child.Name == "native";
                        Fields(child, path, "E_PROJECT", native ? ["name", "path"] : ["name"],
                            native ? [] : ["path", "product"]);
                        string provider = Identifier(Attr(child, "name"), path, singleWord: true);
                        uint kind = native ? 2u : 1u;
                        string? file = child.Attribute("path") is { } providerFile
                            ? Relative(path, providerFile.Value, native ? ".npm2" : ".nbl") : null;
                        string? product = child.Attribute("product") is { } providerProduct
                            ? Identifier(providerProduct.Value, path, singleWord: true) : null;
                        if ((file is null) == (product is null))
                            throw Bad(path, "Library requires exactly one path or product.");
                        if (!providerNames.Add((kind, provider)))
                            throw Bad(path, "Duplicate named provider: " + provider);
                        if (file is not null) inputs.Add(file);
                        providers.Add(new(kind, provider, file, product));
                        break;
                    case "import":
                    case "native-import":
                        Fields(child, path, "E_PROJECT", ["local", "provider", "symbol"], []);
                        uint importKind = child.Name == "import" ? 1u : 2u;
                        string local = Identifier(Attr(child, "local"), path);
                        string from = Identifier(Attr(child, "provider"), path, singleWord: true);
                        string symbol = Identifier(Attr(child, "symbol"), path);
                        if (!localNames.Add(local) || !importKeys.Add((importKind, from, symbol)))
                            throw Bad(path, "Duplicate local import or provider/symbol mapping: " + local);
                        imports.Add(new(importKind, local, from, symbol));
                        break;
                    default: throw Bad(path, "Unknown target element: " + child.Name);
                }
            }
            if (library != (exports.Count != 0)) throw Bad(path, ".nbl requires exports; .app prohibits exports.");
            if (!targets.TryAdd(targetName, new(targetName, module, entry, output, parts, exports, providers, imports)))
                throw Bad(path, "Duplicate product: " + targetName);
        }
        if (targets.Count == 0) throw Bad(path, "At least one target is required.");
        if (outputs.Overlaps(inputs)) throw Bad(path, "Product output overlaps a project input.");
        // A product is a file, never the parent directory of another input
        // or output. Check the whole graph before any build creates folders.
        foreach (string file in outputs.Concat(inputs))
            for (string? parent = Path.GetDirectoryName(file); parent is not null; parent = Path.GetDirectoryName(parent))
                if (outputs.Contains(parent)) throw Bad(path, "Product output is a parent of another project path: " + parent);

        var dependencies = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var consumers = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var target in targets.Values)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            dependencies.Add(target.Name, set);
            foreach (var reference in target.Providers)
            {
                if (reference.Product is not { } product) continue;
                if (!targets.TryGetValue(product, out var producer) || !producer.Library ||
                    producer.Module != reference.Name)
                    throw Bad(path, "Unknown or mismatched library product: " + product);
                if (!set.Add(product)) continue;
                if (!consumers.TryGetValue(product, out var list)) consumers.Add(product, list = []);
                list.Add(target.Name);
            }
        }
        var ready = new SortedSet<string>(dependencies.Where(p => p.Value.Count == 0).Select(p => p.Key),
            StringComparer.Ordinal);
        var ordered = new List<ProjectTarget>(targets.Count);
        while (ready.Count != 0)
        {
            string next = ready.Min!;
            ready.Remove(next); ordered.Add(targets[next]);
            if (consumers.TryGetValue(next, out var list))
                foreach (string consumer in list)
                    if (dependencies[consumer].Remove(next) && dependencies[consumer].Count == 0)
                        ready.Add(consumer);
        }
        if (ordered.Count != targets.Count) throw Bad(path, "Product dependency cycle.");
        var document = new ProjectDocument(path, name, aliasPath, aliases, targets, ordered.ToArray());
        // Validate all declared inventories and imports, not only selected targets.
        foreach (var target in ordered)
        {
            var inventory = document.Inventory(target);
            foreach (var import in target.Imports)
                if (!inventory.Any(p => p.Kind == import.Kind && p.Name == import.Provider))
                    throw Bad(path, "Import provider is not explicitly configured: " + import.Provider);
        }
        return document;
    }

    internal IReadOnlyList<ProjectTarget> Select(IReadOnlyList<string> names)
    {
        if (names.Count == 0) return order;
        var chosen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        foreach (string raw in names)
        {
            string key = Identifier(raw, PathName, singleWord: true);
            if (!Targets.ContainsKey(key)) throw Bad(PathName, "Unknown product: " + key);
            if (!chosen.Add(key)) throw Bad(PathName, "Duplicate selected product: " + key);
            pending.Push(key);
        }
        while (pending.TryPop(out var next))
            foreach (var reference in Targets[next].Providers)
                if (reference.Product is { } product && chosen.Add(product)) pending.Push(product);
        return order.Where(t => chosen.Contains(t.Name)).ToArray();
    }

    internal IReadOnlyList<ProjectProvider> Inventory(ProjectTarget target)
    {
        var entries = new Dictionary<(uint Kind, string Name), ProjectProvider>();
        var paths = new Dictionary<string, (uint Kind, string Name)>(PathComparer);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<ProjectTarget>();
        pending.Push(target);
        while (pending.TryPop(out var item))
        {
            if (!seen.Add(item.Name)) continue;
            foreach (var provider in item.Providers)
            {
                string providerPath = provider.Path ?? Targets[provider.Product!].Output;
                var key = (provider.Kind, provider.Name);
                if (provider.Kind == 1 && provider.Name == target.Module)
                    throw Bad(PathName, "Self-module library reference: " + provider.Name);
                if (entries.TryGetValue(key, out var prior))
                {
                    string priorPath = prior.Path ?? Targets[prior.Product!].Output;
                    if (!PathComparer.Equals(priorPath, providerPath) || prior.Product != provider.Product)
                        throw Bad(PathName, "Conflicting transitive provider: " + provider.Name);
                }
                else entries.Add(key, provider);
                if (paths.TryGetValue(providerPath, out var priorKey) && priorKey != key)
                    throw Bad(PathName, "Provider path has conflicting names: " + providerPath);
                paths[providerPath] = key;
                if (provider.Product is { } product) pending.Push(Targets[product]);
            }
        }
        return entries.Values.OrderBy(p => p.Kind).ThenBy(p => p.Name, StringComparer.Ordinal).ToArray();
    }

    internal static V6ProjectAlias Alias(string raw, string terminal, string document)
    {
        string name;
        try { name = V6SyntaxContext.CanonicalSpelling(raw); }
        catch (ArgumentException) { throw new ProjectInputException("E_ALIAS", document, "Invalid alias spelling."); }
        if (name.Contains(' ') || !PackageCatalog.IsCanonicalName(name) ||
            SourceCategories.Operators.Any(group => group.Words.Contains(name, StringComparer.Ordinal)) ||
            !ProjectTerminalAliases.IsCoreTerminal(terminal) || ProjectTerminalAliases.IsCoreTerminal(name))
            throw new ProjectInputException("E_ALIAS", document, "Invalid alias key or terminal: " + raw);
        return new(name, terminal, [], V6DeclarationLocation.Package(document));
    }

    private static V6ProjectAlias[] ReadAliases(string path)
    {
        var root = ReadRoot(path, "nopen-nt", "E_ALIAS");
        Fields(root, path, "E_ALIAS", ["version"], []);
        if (Attr(root, "version") != "1")
            throw new ProjectInputException("E_ALIAS", path, "Expected .nt version 1.");
        var names = new HashSet<string>(StringComparer.Ordinal);
        var aliases = new List<V6ProjectAlias>();
        foreach (var element in root.Elements())
        {
            if (element.Name != "alias" || element.HasElements)
                throw new ProjectInputException("E_ALIAS", path, "Expected alias element.");
            Fields(element, path, "E_ALIAS", ["name", "terminal"], []);
            var alias = Alias(Attr(element, "name"), Attr(element, "terminal"), path);
            if (!names.Add(alias.Name))
                throw new ProjectInputException("E_ALIAS", path, "Duplicate alias: " + alias.Name);
            aliases.Add(alias);
        }
        return aliases.ToArray();
    }

    private static XElement ReadRoot(string path, string expected, string code)
    {
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length > MaxDocumentBytes)
                throw new ProjectInputException("E_RESOURCE", path, "Project document exceeds 4 MiB.");
            var bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1) throw new IOException("Document size changed while reading.");
            string content = Utf8.GetString(bytes);
            if (content.Length > 0 && content[0] == '\uFEFF') content = content[1..];
            using var reader = XmlReader.Create(new StringReader(content), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                MaxCharactersInDocument = MaxDocumentBytes, IgnoreComments = true
            });
            var document = XDocument.Load(reader);
            if (document.Declaration?.Encoding is { } encoding &&
                !encoding.Equals("utf-8", StringComparison.OrdinalIgnoreCase))
                throw new ProjectInputException(code, path, "Only UTF-8 project documents are accepted.");
            if (document.Root is not { } root || root.Name != expected ||
                document.Nodes().Any(n => n is not XElement && n is not XText))
                throw new ProjectInputException(code, path, "Expected " + expected + " root.");
            return root;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or XmlException or DecoderFallbackException)
        { throw new ProjectInputException(code, path, "Cannot read " + expected + ": " + e.Message); }
    }

    private static void Fields(XElement element, string path, string code, string[] required, string[] optional)
    {
        if (element.Attributes().Any(a => a.IsNamespaceDeclaration || a.Name.NamespaceName.Length != 0 ||
                !required.Contains(a.Name.LocalName, StringComparer.Ordinal) &&
                !optional.Contains(a.Name.LocalName, StringComparer.Ordinal)) ||
            required.Any(name => element.Attribute(name) is not { } a || string.IsNullOrWhiteSpace(a.Value)) ||
            element.Nodes().Any(n => n is not XElement && (n is not XText t || !string.IsNullOrWhiteSpace(t.Value))))
            throw new ProjectInputException(code, path, "Invalid fields on " + element.Name + ".");
    }
    private static string Attr(XElement element, string name) => element.Attribute(name)!.Value;
    private static string Identifier(string raw, string path, bool singleWord = false)
    {
        try
        {
            string canonical = CompilationProviders.Canonical(raw, path);
            if (singleWord && canonical.Contains(' ')) throw Bad(path, "Expected one identifier: " + raw);
            return canonical;
        }
        catch (PackageException) { throw Bad(path, "Invalid project identifier: " + raw); }
    }
    private static string Relative(string manifest, string raw, params string[] extensions)
    {
        if (string.IsNullOrWhiteSpace(raw) || Path.IsPathRooted(raw) || raw.Contains(':'))
            throw Bad(manifest, "Expected a relative filesystem path.");
        string result;
        try { result = Path.GetFullPath(raw, Path.GetDirectoryName(manifest)!); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or IOException)
        { throw Bad(manifest, "Invalid project path: " + raw); }
        if (!extensions.Contains(Path.GetExtension(result), StringComparer.OrdinalIgnoreCase))
            throw Bad(manifest, "Unexpected file extension: " + raw);
        return result;
    }
    private static ProjectInputException Bad(string path, string message) => new("E_PROJECT", path, message);
}
