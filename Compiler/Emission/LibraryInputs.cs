using Nopen.Compiler.Syntax;
using Nopen.Compiler.V07;

namespace Nopen.Compiler.Emission;

internal sealed record LibraryInputs(IReadOnlyList<ProviderCatalog> Catalogs, IReadOnlySet<string> Opened,
    IReadOnlySet<SourceSpan> Directives)
{
    internal static LibraryInputs Read(SourceText source, NstTable table, IReadOnlyList<string> references,
        string libraryDirectory, Func<string, string?>? resolvePath = null, string? outputPath = null)
    {
        var catalogs = references.Select(PackageCatalog.ReadLibrary).ToList();
        var opened = new HashSet<string>(StringComparer.Ordinal);
        var directives = new HashSet<SourceSpan>();
        var metadata = new Queue<ProviderCatalog>();
        var parsedMetadata = new Dictionary<string, V07Program>(StringComparer.Ordinal);
        int metadataBytes = 0;
        var tokens = V07Lexer.Lex(source, table);
        int depth = 0;
        for (int i = 0; i + 2 < tokens.Length; i++)
        {
            var token = tokens[i];
            if (token.Kind == V07TokenKind.LeftBrace) depth++;
            if (token.Kind == V07TokenKind.RightBrace) depth--;
            if (depth == 0 && token.Kind == V07TokenKind.KwKat &&
                (i == 0 || tokens[i - 1].Kind is V07TokenKind.Dot or V07TokenKind.RightBrace) &&
                tokens[i + 1].Kind == V07TokenKind.TextLiteral && tokens[i + 2].Kind == V07TokenKind.Dot)
            {
                var name = tokens[i + 1];
                Open(FindQuoted(name.Literal!.Value.DecodedText!, name.Span, source));
            }
        }
        DrainMetadata();
        var templateNames = parsedMetadata.Values.SelectMany(library => library.Statements.OfType<V07ObjectDeclStmt>())
            .Select(template => template.CanonicalName);
        var program = V07Parser.Parse(source, tokens, templateNames);
        Visit(program, primary: true);
        DrainMetadata();
        return new(catalogs, opened, directives);

        void Visit(V07Program unit, bool primary)
        {
            foreach (var statement in unit.Statements)
            {
                var catalog = statement switch
                {
                    V07LibraryImportStmt quoted => FindQuoted(quoted.Module, quoted.NameSpan, unit.Source),
                    V07UseBaseStmt { Target: V07NameExpr name } => catalogs.FirstOrDefault(item =>
                        item.Module == Unicode15.Canonicalize(name.CanonicalName) && item.TemplateSource is not null),
                    _ => null
                };
                if (catalog is null) continue;
                Open(catalog);
                if (primary) directives.Add(statement.Span);
            }
        }

        void Open(ProviderCatalog catalog)
        {
            if (opened.Add(catalog.Module) && catalog.TemplateSource is not null)
                metadata.Enqueue(catalog);
        }

        void DrainMetadata()
        {
            while (metadata.TryDequeue(out var catalog))
            {
                var templateSource = catalog.TemplateSource!;
                metadataBytes += templateSource.Source.ByteLength;
                if (parsedMetadata.Count >= 256 || metadataBytes > 16 * 1024 * 1024)
                    throw new PackageException("E_RESOURCE", catalog.Path, "Opened template library limit exceeded.");
                var unit = templateSource.Parse(0);
                parsedMetadata.Add(catalog.Module, unit);
                Visit(unit, primary: false);
            }
        }

        ProviderCatalog FindQuoted(string raw, SourceSpan span, SourceText unit)
        {
            // A quoted name is a module identity, never a filesystem path.
            if (raw.IndexOfAny(['/', '\\', ':', '\0']) >= 0)
                throw Error("'kat' bir kitaplık adı bekler.");
            string module;
            try { module = CompilationProviders.Canonical(raw, unit.Name); }
            catch (PackageException error) { throw Error(error.Message); }
            if (catalogs.FirstOrDefault(item => item.Module == module) is { } known)
                return known;
            var path = Path.Combine(libraryDirectory, module + ".nbl");
            var resolved = resolvePath is null ? path : resolvePath(path);
            if (resolved is null || !File.Exists(resolved))
                throw Error($"'{raw}' kitaplığı bulunamadı.");
            if (string.Equals(Path.GetFullPath(resolved), outputPath,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                throw Error("Çıktı içe aktarılan kitaplık yoluyla aynı olamaz.");
            var catalog = PackageCatalog.ReadLibrary(resolved);
            if (catalog.Module != module)
                throw Error($"Kitaplık bildirimi '{module}' adıyla uyuşmuyor.");
            catalogs.Add(catalog);
            return catalog;

            SourceException Error(string message) => new(new("E_LINK", message, unit.Name, span));
        }
    }
}
