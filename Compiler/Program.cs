using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Nopen.Compiler.Emission;
using Nopen.Compiler.Syntax;
using Nopen.Compiler.V07;

namespace Nopen.Compiler;

internal static class Program
{
    private const string Version = "2.0.0";
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };
    private const string Usage = """
        Usage:
          nopen --version | --help
          nopen new <project_name>
          nopen build [project_dir | nopen.project.json]
          nopen run [project_dir | nopen.project.json] [--allow-manifest-policies] [--allow-policy <spec>]...
          nopen compile <source.ns> -o <output.app|output.nbl> [options]
          nopen validate|diagnostics <source.ns> [options]
          nopen inspect-library <file.nbl>
        Options (explicit, no automatic provider discovery):
          --katı                            treat every warning as a compilation error
          --table <file.nst>                 optional N-way operator replacement table (.nst)
          --module <name>                    default main
          --reference <file.nbl>             repeat for all linked library dependencies
          --native-manifest <file.npm2>      read NPM2 descriptors only
          --import <local|Module.Verb> <provider> <symbol>
          --native-import <local|Module.Verb> <provider> <symbol>
                                             qualified imports are module verbs
          --export <name>                    repeat, .nbl output only
          --global <name>[:<type>[=<const>]] explicit module global (SEC 12 GLOBAL)
          --host-ref <local> <root> <path> <mask> <mod:type>
                                             explicit host policy ref (SEC 13 POLICY_REQUEST)
          --nominal-type <local> <mod:type>  explicit imported nominal type for signatures
          --trusted-library                  .nbl only; allow APPEND/SET_PAYLOAD primitives
          --primitive <export>=<kind>:<types> .nbl only; emit ABI 1.1 primitive export
          --optimize                         enable capture-free CALL_STATIC optimization
        """;

    private sealed class Options
    {
        internal string Command { get; }
        internal string Source { get; }
        internal string? Output { get; set; }
        internal string? TablePath { get; set; }
        internal string Module { get; set; } = "main";
        internal bool Optimize { get; set; }
        internal bool Strict { get; set; }
        internal bool TrustedLibrary { get; set; }
        internal List<string> Libraries { get; } = [];
        internal List<string> Natives { get; } = [];
        internal List<ImportSelection> Imports { get; } = [];
        internal List<GlobalSelection> Globals { get; } = [];
        internal List<HostRefSelection> HostRefs { get; } = [];
        internal List<NominalTypeSelection> NominalTypes { get; } = [];
        internal List<IrPrimitiveExport> Primitives { get; } = [];
        internal List<string> Exports { get; } = [];
        internal Options(string command, string source) { Command = command; Source = source; }
    }

    private sealed class UsageException(string message) : Exception(message);

    private static int Main(string[] args)
    {
        if (args is ["--version"])
        {
            Console.WriteLine($"Nopen Compiler {Version}");
            return 0;
        }
        if (args is ["--help"] or ["-h"])
        {
            Console.WriteLine(Usage);
            return 0;
        }
        try
        {
            if (args is ["inspect-library", _])
            {
                var catalog = PackageCatalog.ReadLibrary(Path.GetFullPath(args[1]));
                var declarations = catalog.TemplateSource?.Parse(0).Statements ?? [];
                Print(new
                {
                    catalog.Module, catalog.Kind, catalog.Exports, catalog.Imports,
                    Templates = declarations.OfType<V07ObjectDeclStmt>().Select(item => item.RawName),
                    Constants = declarations.Where(LibraryTemplateSource.IsConstant).OfType<V07BindStmt>()
                        .Select(item => item.Target.TargetName)
                });
                return 0;
            }
            if (args.Length != 0 && args[0] == "new")
                return ProjectCli.New(args);
            if (args.Length != 0 && args[0] == "run")
                return ProjectCli.RunCommand(args);
            if (args.Length != 0 && args[0] == "build")
                return ProjectCli.BuildCommand(args);
            var options = Parse(args);
            return Execute(options);
        }
        catch (SourceException e)
        {
            var d = e.Diagnostic;
            Report(d.SourceName, d.Span, "source", d.Code, d.Message);
            return 1;
        }
        catch (UsageException e)
        {
            Console.Error.WriteLine("E_USAGE: " + e.Message);
            Console.Error.WriteLine(Usage);
            return 2;
        }
        catch (PackageException e)
        {
            if (args.FirstOrDefault() == "diagnostics")
                Print(new[]
                {
                    new
                    {
                        languageVersion = "2.0",
                        stage = e.Stage,
                        code = e.Code,
                        severity = "error",
                        message = e.Message,
                        primarySpan = (object?)null,
                        related = Array.Empty<object>(),
                        locator = new { kind = "package", packageRef = e.PackagePath, byteOffset = e.Offset }
                    }
                });
            else
                Console.Error.WriteLine($"{e.PackagePath}{(e.Offset is long at ? $":{at}" : "")}: {e.Stage} {e.Code}: {e.Message}");
            return 1;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Console.Error.WriteLine($"E_IO: {e.Message}");
            return 1;
        }
        catch (InvalidOperationException e)
        {
            // Never publish partial output on an internal lowering failure.
            Console.Error.WriteLine($"emit E_VERIFY: Internal compiler invariant: {e.Message}");
            return 1;
        }
    }

    private static Options Parse(string[] args)
    {
        if (args.Length < 2 || args[0] is not ("compile" or "validate" or "diagnostics"))
            throw new UsageException("Unknown or missing command.");
        var result = new Options(args[0], Path.GetFullPath(args[1]));
        bool moduleSet = false;
        for (int i = 2; i < args.Length; i++)
        {
            string Next()
            {
                if (++i >= args.Length) throw new UsageException("Missing option value.");
                return args[i];
            }
            switch (args[i])
            {
                case "-o":
                    if (result.Output is not null) throw new UsageException("Duplicate output.");
                    result.Output = Path.GetFullPath(Next()); break;
                case "--katı": result.Strict = true; break;
                case "--table":
                    if (result.TablePath is not null) throw new UsageException("Duplicate --table option.");
                    result.TablePath = Path.GetFullPath(Next()); break;
                case "--module":
                    if (moduleSet) throw new UsageException("Duplicate module.");
                    moduleSet = true;
                    result.Module = ModuleName(Next()) ?? throw new UsageException("Module name must be a single canonical identifier.");
                    break;
                case "--reference": result.Libraries.Add(Path.GetFullPath(Next())); break;
                case "--native-manifest": result.Natives.Add(Path.GetFullPath(Next())); break;
                case "--import": result.Imports.Add(new(1, Next(), Next(), Next())); break;
                case "--native-import": result.Imports.Add(new(2, Next(), Next(), Next())); break;
                case "--export": result.Exports.Add(Next()); break;
                case "--global": result.Globals.Add(ParseGlobal(Next())); break;
                case "--host-ref": result.HostRefs.Add(ParseHostRef(Next(), Next(), Next(), Next(), Next())); break;
                case "--nominal-type": result.NominalTypes.Add(ParseNominalType(Next(), Next())); break;
                case "--trusted-library":
                    if (result.TrustedLibrary) throw new UsageException("Duplicate --trusted-library option.");
                    result.TrustedLibrary = true; break;
                case "--primitive": result.Primitives.Add(ParsePrimitive(Next())); break;
                case "--optimize":
                    if (result.Optimize) throw new UsageException("Duplicate optimization option.");
                    result.Optimize = true; break;
                default: throw new UsageException("Unknown option: " + args[i]);
            }
        }
        if (result.Command == "compile")
        {
            if (result.Output is null) throw new UsageException("Output is required.");
            bool library = string.Equals(Path.GetExtension(result.Output), ".nbl", StringComparison.OrdinalIgnoreCase);
            if (!library && !string.Equals(Path.GetExtension(result.Output), ".app", StringComparison.OrdinalIgnoreCase))
                throw new UsageException("Output must be .app or .nbl.");
            if (!library && result.Exports.Count != 0)
                throw new UsageException(".app cannot export.");
            if (!library && (result.TrustedLibrary || result.Primitives.Count != 0))
                throw new UsageException("--trusted-library and --primitive are only valid for .nbl library outputs.");
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (result.Libraries.Concat(result.Natives).Append(result.Source)
                .Any(p => string.Equals(p, result.Output, comparison)))
                throw new UsageException("Output must be distinct from every input.");
            if (result.TablePath is not null && string.Equals(result.TablePath, result.Output, comparison))
                throw new UsageException("Output must be distinct from every input.");
        }
        else if (result.Output is not null || result.Exports.Count != 0 || result.Optimize ||
                 result.TrustedLibrary || result.Primitives.Count != 0)
        {
            throw new UsageException("Output, exports, trusted primitives, and optimization are compile options.");
        }
        return result;
    }

    private static int Execute(Options options)
    {
        string sourceName = Path.GetFileName(options.Source);
        try
        {
            NstTable operatorTable = NstTable.Empty;
            if (options.TablePath is not null)
                operatorTable = NstTable.LoadFile(options.TablePath);

            var sourceBytes = File.ReadAllBytes(options.Source);
            var source = SourceText.FromUtf8(sourceBytes, sourceName);
            var libraries = LibraryInputs.Read(source, operatorTable, options.Libraries,
                Path.Combine(Path.GetDirectoryName(options.Source)!, "libs"), outputPath: options.Output);
            var provider = CompilationProviders.Resolve(options.Module, options.Libraries, options.Natives, options.Imports,
                null, options.Globals, options.HostRefs, options.NominalTypes, libraries);

            bool isLibrary = string.Equals(Path.GetExtension(options.Output), ".nbl", StringComparison.OrdinalIgnoreCase);
            var exports = !isLibrary ? null : options.Exports
                .Select(n => CompilationProviders.Canonical(n, sourceName)).ToHashSet(StringComparer.Ordinal);
            if (exports is not null && exports.Count != options.Exports.Count)
                throw new UsageException("Duplicate canonical export name.");

            var compiled = V07Compiler.Compile(source, options.Module, provider, exports, options.Optimize,
                options.Primitives, options.TrustedLibrary, operatorTable, options.Strict);

            if (options.Command == "diagnostics")
            {
                var all = compiled.Warnings.Concat(compiled.Errors).Select(FormatDiagnostic);
                Print(all);
                return compiled.Errors.Count == 0 ? 0 : 1;
            }

            foreach (var w in compiled.Warnings)
            {
                var loc = w.Span is { } ws ? $"{w.SourceName}:{ws.Start.Line}:{ws.Start.Column}" : w.SourceName;
                Console.Error.WriteLine($"{loc}: warning {w.Code}: {w.Message}");
            }

            if (compiled.Errors.Count != 0)
            {
                foreach (var e in compiled.Errors)
                    Report(e.SourceName, e.Span, e.Stage, e.Code, e.Message);
                return 1;
            }

            if (options.Command == "validate")
                return 0;

            string? temporary = null;
            try
            {
                var output = options.Output!;
                var path = Path.Combine(Path.GetDirectoryName(output)!, $".nopen-{Guid.NewGuid():N}.tmp");
                using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    temporary = path;
                    AppEmitter.Write(stream, compiled.Program!, source, options.Module);
                }
                File.Move(temporary, output, overwrite: true);
                temporary = null;
                return 0;
            }
            finally
            {
                if (temporary is not null)
                    try { File.Delete(temporary); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    { Console.Error.WriteLine($"E_IO: {e.Message}"); }
            }
        }
        catch (SourceException e)
        {
            var d = e.Diagnostic;
            string stage = d.Code == "E_TABLE" ? "table" : "source";
            if (options.Command == "diagnostics")
                Print(new[] { FormatDiagnostic(new(stage, d.Code, d.Message, d.Span, d.SourceName)) });
            else
                Report(d.SourceName, d.Span, stage, d.Code, d.Message);
            return 1;
        }
    }

    private static object FormatDiagnostic(V07Diagnostic d) => new
    {
        languageVersion = "2.0",
        stage = d.Stage,
        code = d.Code,
        severity = d.Severity == V07DiagnosticSeverity.Warning ? "warning" : "error",
        message = d.Message,
        primarySpan = d.Span is { } s
            ? new
            {
                sourceId = d.SourceName,
                start = new[] { s.Start.ByteOffset, s.Start.Line, s.Start.Column },
                end = new[] { s.End.ByteOffset, s.End.Line, s.End.Column }
            }
            : null,
        locator = new { kind = "source", sourceId = d.SourceName },
        related = Array.Empty<object>()
    };

    private static void Print<T>(T value) => Console.WriteLine(JsonSerializer.Serialize(value, Json));

    private static string? ModuleName(string raw)
    {
        try
        {
            string key = CanonicalNames.CanonicalSpelling(raw);
            if (key.Contains(' ') || key.Contains('.')) return null;
            return PackageCatalog.IsCanonicalName(key) ? key : null;
        }
        catch (ArgumentException) { return null; }
    }

    private static void Report(string sourceName, SourceSpan? span, string stage, string code, string message)
    {
        var location = span is { } s ? $"{sourceName}:{s.Start.Line}:{s.Start.Column}" : sourceName;
        Console.Error.WriteLine($"{location}: {stage} {code}: {message}");
    }

    private static GlobalSelection ParseGlobal(string spec)
    {
        int eq = spec.IndexOf('=');
        string left = eq >= 0 ? spec[..eq] : spec;
        string? valueText = eq >= 0 ? spec[(eq + 1)..] : null;
        int colon = left.IndexOf(':');
        string name = colon >= 0 ? left[..colon] : left;
        string typeSpec = colon >= 0 ? left[(colon + 1)..] : "list";
        if (string.IsNullOrWhiteSpace(name))
            throw new UsageException("Global name is required.");
        var type = ParseIrType(typeSpec);
        IrConstant? initial = valueText is null ? null : ParseGlobalConstant(type, valueText);
        return new(name, type, initial);
    }

    private static HostRefSelection ParseHostRef(string local, string root, string path, string maskText, string nominalSpec)
    {
        if (!TryParseMask(maskText, out uint mask) || mask > 1023)
            throw new UsageException("Host-ref mask must be an integer in 0..1023.");
        var nominal = ParseIrType(nominalSpec);
        if (nominal.Kind != 9)
            throw new UsageException("Host-ref type must be a nominal module:name.");
        return new(local, root, path, (AbiRights)mask, nominal);
    }

    private static NominalTypeSelection ParseNominalType(string local, string nominalSpec)
    {
        var nominal = ParseIrType(nominalSpec);
        if (nominal.Kind != 9)
            throw new UsageException("Nominal type must be a module:name.");
        return new(local, nominal);
    }

    private static IrPrimitiveExport ParsePrimitive(string spec)
    {
        int eq = spec.IndexOf('=');
        if (eq <= 0 || eq == spec.Length - 1)
            throw new UsageException("Primitive must use format <export>=<kind>:<type[,type]>.");
        string exportName = CompilationProviders.Canonical(spec[..eq], "<primitive>");
        string rhs = spec[(eq + 1)..];
        int colon = rhs.IndexOf(':');
        if (colon <= 0 || colon == rhs.Length - 1)
            throw new UsageException("Primitive must specify <kind>:<type[,type]>.");
        string kind = rhs[..colon].Trim().ToLowerInvariant();
        var types = rhs[(colon + 1)..].Split(',').Select(ParseIrType).ToArray();
        return new(exportName, kind, types);
    }

    private static IrType ParseIrType(string raw)
    {
        string text = raw.Trim();
        switch (text.ToLowerInvariant())
        {
            case "int": return new(1);
            case "dec": return new(2);
            case "byte": return new(3);
            case "char": return new(4);
            case "text": return new(5);
            case "komut": case "command": return IrType.Command;
            case "list": return IrType.List;
            case "result": return IrType.Result;
        }
        int colon = text.IndexOf(':');
        if (colon <= 0 || colon == text.Length - 1)
            throw new UsageException("Unknown ABI type: " + raw);
        string mod = CompilationProviders.Canonical(text[..colon], "<type>");
        string name = CompilationProviders.Canonical(text[(colon + 1)..], "<type>");
        return new(9, name, mod);
    }

    private static IrConstant ParseGlobalConstant(IrType type, string raw)
    {
        switch (type.Kind)
        {
            case 1:
                if (!long.TryParse(raw, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out long iv))
                    throw new UsageException("Invalid INT global constant: " + raw);
                return new(ConstantKind.Integer, iv);
            case 2:
                if (!double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double dv) || !double.IsFinite(dv))
                    throw new UsageException("Invalid DEC global constant: " + raw);
                return new(ConstantKind.Decimal, BitConverter.DoubleToInt64Bits(dv));
            case 3:
                byte bv;
                if (raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                {
                    if (!byte.TryParse(raw.AsSpan(2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out bv))
                        throw new UsageException("Invalid BYTE global constant: " + raw);
                }
                else if (!byte.TryParse(raw, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out bv))
                    throw new UsageException("Invalid BYTE global constant: " + raw);
                return new(ConstantKind.Byte, bv);
            case 4:
                if (!Rune.TryGetRuneAt(raw, 0, out var rune) || rune.Utf16SequenceLength != raw.Length)
                    throw new UsageException("Invalid CHAR global constant: " + raw);
                return new(ConstantKind.Character, rune.Value);
            case 5:
                return new(ConstantKind.Text, Text: raw);
            case 7:
                if (raw == "[]") return new(ConstantKind.List, Items: []);
                throw new UsageException("Only [] list constant is supported via --global.");
            case 9:
                if (raw == "[]") return new(ConstantKind.List, Items: []);
                if (long.TryParse(raw, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out long niv))
                    return new(ConstantKind.Integer, niv);
                return new(ConstantKind.Text, Text: raw);
            default:
                throw new UsageException("Global type cannot carry an initial constant.");
        }
    }

    private static bool TryParseMask(string raw, out uint mask)
    {
        if (raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return uint.TryParse(raw.AsSpan(2), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out mask);
        return uint.TryParse(raw, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out mask);
    }
}
