using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Nopen.Compiler.Binding;
using Nopen.Compiler.Declarations;
using Nopen.Compiler.Emission;
using Nopen.Compiler.Syntax;
using Nopen.Compiler.V07;

namespace Nopen.Compiler;

internal static class Program
{
    private const string Version = "0.0.0-foundation";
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
          nopen validate|diagnostics|symbols|signatures|grant-requests|format <source.ns> [options]
          nopen inspect-library <file.nbl>
          nopen plan|build <project.xml> [--target <name>] [--alias <name> <terminal>]
          nopen build <project.xml> [--measure] [--optimize]
        Options (explicit, no automatic provider discovery):
          --lang <v6.0|v0.7>                 source language frontend (default v6.0; auto v0.7 for .ns7)
          --module <name>                    default main
          --part <declarations.ns>            repeat; declarations before entry (format prints entry only)
          --reference <file.nbl>              repeat for all linked library dependencies
          --native-manifest <file.npm2>       read NPM2 descriptors only
          --import <local> <provider> <symbol>
          --native-import <local> <provider> <symbol>
          --export <name>                     repeat, .nbl output only
          --global <name>[:<type>[=<const>]]  explicit module global (SEC 12 GLOBAL)
          --host-ref <local> <root> <path> <mask> <mod:type>
                                              explicit host policy ref (SEC 13 POLICY_REQUEST)
          --nominal-type <local> <mod:type>   explicit imported nominal type for signatures
          --trusted-library                   .nbl only; allow APPEND/SET_PAYLOAD primitives
          --primitive <export>=<kind>:<types> .nbl only; emit ABI 1.1 primitive export
          --nt-mode                          explicit source alias mode
          --alias <one-word-name> <core-terminal>
          --optimize                         proven fresh-local guard elision and capture-free CALL_STATIC
          --measure                          compile-only JSON timing/allocation/peak RSS and dependency order
          --canonical-roles                  format: include parameter and simple selector roles
        Project XML v1 and standalone .nt v1: see docs/PROJECT-V1.md.
        Use plan/build explicitly; legacy Foundation manifests are not inferred.
        """;

    private sealed class Options
    {
        internal string Command { get; }
        internal string Source { get; }
        internal string? Output { get; set; }
        internal string Module { get; set; } = "main";
        internal string? Language { get; set; }
        internal bool Optimize { get; set; }
        internal bool Measure { get; set; }
        internal bool NtMode { get; set; }
        internal bool CanonicalRoles { get; set; }
        internal bool TrustedLibrary { get; set; }
        internal List<string> Parts { get; } = [];
        internal List<string> Libraries { get; } = [];
        internal List<string> Natives { get; } = [];
        internal List<ImportSelection> Imports { get; } = [];
        internal List<GlobalSelection> Globals { get; } = [];
        internal List<HostRefSelection> HostRefs { get; } = [];
        internal List<NominalTypeSelection> NominalTypes { get; } = [];
        internal List<IrPrimitiveExport> Primitives { get; } = [];
        internal List<string> Exports { get; } = [];
        internal List<(string Name,string Terminal)> Aliases { get; } = [];
        internal List<V6ProjectAlias> ProjectAliases { get; } = [];
        internal Dictionary<string, ProviderExpectation>? ExpectedProviders { get; set; }
        internal Options(string command,string source){Command=command;Source=source;}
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
                Print(new { catalog.Module, catalog.Kind, catalog.Exports, catalog.Imports });
                return 0;
            }
            if (args.Length != 0 && args[0] == "new")
                return ProjectCli.New(args);
            if (args.Length != 0 && args[0] == "run")
                return ProjectCli.RunCommand(args);
            if (args.Length != 0 && args[0] == "build" &&
                (args.Length == 1 || !string.Equals(Path.GetExtension(args[1]), ".xml", StringComparison.OrdinalIgnoreCase)))
                return ProjectCli.BuildCommand(args);
            if (args.Length != 0 && (args[0] is "plan" or "build"))
                return ProjectCommand(args);
            var options = Parse(args);
            return Execute(options);
        }
        catch (Exception e) when (e is UsageException or ModulePartUsageException)
        {
            Console.Error.WriteLine("E_USAGE: " + e.Message);
            Console.Error.WriteLine(Usage);
            return 2;
        }
        catch (ProjectInputException e)
        {
            Console.Error.WriteLine($"{e.Document}: declaration {e.Code}: {e.Message}");
            return 1;
        }
        catch (PackageException e)
        {
            if (args.FirstOrDefault() == "diagnostics")
                Print(new[]{new {languageVersion="6.0",stage=e.Stage,code=e.Code,severity="error",message=e.Message,
                    primarySpan=(object?)null,related=Array.Empty<object>(),locator=new {kind="package",packageRef=e.PackagePath,byteOffset=e.Offset}}});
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


    private static int ProjectCommand(string[] args)
    {
        if (args.Length < 2 || !string.Equals(Path.GetExtension(args[1]), ".xml", StringComparison.OrdinalIgnoreCase))
            throw new UsageException("plan/build requires an explicit project XML path.");
        bool build = args[0] == "build", measure = false, optimize = false;
        var selected = new List<string>();
        var extraAliases = new List<(string Name, string Terminal)>();
        for (int i = 2; i < args.Length; i++)
        {
            string Next()
            {
                if (++i >= args.Length) throw new UsageException("Missing project option value.");
                return args[i];
            }
            switch (args[i])
            {
                case "--target": selected.Add(Next()); break;
                case "--alias": extraAliases.Add((Next(), Next())); break;
                case "--measure" when build && !measure: measure = true; break;
                case "--optimize" when build && !optimize: optimize = true; break;
                default: throw new UsageException("Unknown or duplicate project option: " + args[i]);
            }
        }

        var document = ProjectDocument.Read(args[1]);
        var aliases = document.Aliases.ToList();
        var names = aliases.Select(a => a.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var record in extraAliases)
        {
            var alias = ProjectDocument.Alias(record.Name, record.Terminal, "command-line:alias");
            if (!names.Add(alias.Name))
                throw new ProjectInputException("E_ALIAS", document.PathName, "Duplicate alias: " + alias.Name);
            aliases.Add(alias);
        }
        var order = document.Select(selected);
        if (!build)
        {
            Print(new
            {
                project = document.Name, version = 1, language = "6.0",
                aliasFile = document.AliasPath, aliases = aliases.Select(a => new { a.Name, a.Terminal }),
                targets = order.Select(target => new
                {
                    target.Name, target.Module, target.Entry, target.Output, target.Parts, target.Exports,
                    providers = document.Inventory(target).Select(p => new
                    {
                        p.Kind, p.Name, path = p.Path ?? document.Targets[p.Product!].Output, p.Product
                    }),
                    target.Imports
                })
            });
            return 0;
        }

        // A normal compiler failure must not replace an existing product,
        // including libraries that already succeeded earlier in this plan.
        var staged = new Dictionary<string, string>(StringComparer.Ordinal);
        var reports = new List<object>();
        try
        {
            foreach (var target in order)
            {
                var parent = Path.GetDirectoryName(target.Output)!;
                Directory.CreateDirectory(parent);
                var path = Path.Combine(parent, $".nopen-project-{Guid.NewGuid():N}{Path.GetExtension(target.Output)}");
                staged.Add(target.Name, path);
                var expectedProviders = new Dictionary<string, ProviderExpectation>(ProjectDocument.PathComparer);
                var options = new Options("compile", target.Entry)
                {
                    Output = path, Module = target.Module, Measure = measure, Optimize = optimize,
                    NtMode = document.AliasPath is not null || aliases.Count != 0,
                    ExpectedProviders = expectedProviders
                };
                options.Parts.AddRange(target.Parts);
                options.Exports.AddRange(target.Exports);
                options.Imports.AddRange(target.Imports);
                options.ProjectAliases.AddRange(aliases);
                foreach (var provider in document.Inventory(target))
                {
                    string input = provider.Product is { } product ? staged[product] : provider.Path!;
                    string logical = provider.Path ?? document.Targets[provider.Product!].Output;
                    expectedProviders.Add(input, new(provider.Kind, provider.Name, logical));
                    (provider.Kind == 1 ? options.Libraries : options.Natives).Add(input);
                }
                object? metrics = null;
                int result;
                try { result = Execute(options, report => metrics = report); }
                catch (PackageException e)
                {
                    Console.Error.WriteLine($"Project product {target.Name} failed.");
                    // A temporary build path is not a stable provider locator.
                    if (expectedProviders.TryGetValue(e.PackagePath, out var expected))
                        throw new PackageException(e.Code, expected.LogicalPath, e.Message, e.Offset);
                    throw;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
                {
                    Console.Error.WriteLine($"Project product {target.Name} failed.");
                    throw;
                }
                if (result != 0)
                {
                    Console.Error.WriteLine($"Project product {target.Name} failed.");
                    return result;
                }
                using var stream = File.OpenRead(path);
                reports.Add(new
                {
                    target.Name, target.Module, target.Output, bytes = stream.Length,
                    sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)).ToLowerInvariant(),
                    measurement = metrics
                });
            }
            // Individual same-directory atomic replacements. No claim of
            // cross-filesystem transactionality on an OS publication failure.
            foreach (var target in order)
            {
                File.Move(staged[target.Name], target.Output, overwrite: true);
                staged.Remove(target.Name);
            }
            Print(new { project = document.Name, version = 1, language = "6.0", products = reports });
            return 0;
        }
        finally
        {
            foreach (var path in staged.Values)
                try { File.Delete(path); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                { Console.Error.WriteLine("E_IO: " + e.Message); }
        }
    }

    private static Options Parse(string[] args)
    {
        if (args.Length < 2 || args[0] is not
            ("compile" or "validate" or "diagnostics" or "symbols" or "signatures" or "grant-requests" or "format"))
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
                case "--lang":
                    if (result.Language is not null) throw new UsageException("Duplicate --lang option.");
                    result.Language = NormalizeLanguage(Next()); break;
                case "--module":
                    if (moduleSet) throw new UsageException("Duplicate module.");
                    moduleSet = true;
                    result.Module = ModuleName(Next()) ?? throw new UsageException("Module name must be a single v6 identifier.");
                    break;
                case "--part": result.Parts.Add(Path.GetFullPath(Next())); break;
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
                case "--canonical-roles":
                    if (result.CanonicalRoles || result.Command != "format")
                        throw new UsageException("--canonical-roles is a format-only option.");
                    result.CanonicalRoles = true; break;
                case "--nt-mode":
                    if (result.NtMode) throw new UsageException("Duplicate project mode.");
                    result.NtMode = true; break;
                case "--alias": result.Aliases.Add((Next(), Next())); break;
                case "--measure":
                    if (result.Measure) throw new UsageException("Duplicate measurement option.");
                    result.Measure = true; break;
                case "--optimize":
                    if (result.Optimize) throw new UsageException("Duplicate optimization option.");
                    result.Optimize = true; break;
                default: throw new UsageException("Unknown option: " + args[i]);
            }
        }
        if (string.Equals(Path.GetExtension(result.Source), ".xml", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Path.GetExtension(result.Source), ".nt", StringComparison.OrdinalIgnoreCase))
            throw new UsageException("Use plan/build for project XML v1; .nt is alias metadata, not source.");
        if (result.Parts.Any(p => !string.Equals(Path.GetExtension(p), ".ns", StringComparison.OrdinalIgnoreCase)))
            throw new UsageException("--part requires .ns sources.");
        var pathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        if (result.Parts.Append(result.Source).Distinct(pathComparer).Count() != result.Parts.Count + 1)
            throw new UsageException("Duplicate module source.");
        if (result.Command == "compile")
        {
            if (result.Output is null) throw new UsageException("Output is required.");
            bool library = string.Equals(Path.GetExtension(result.Output), ".nbl", StringComparison.OrdinalIgnoreCase);
            if (!library && !string.Equals(Path.GetExtension(result.Output), ".app", StringComparison.OrdinalIgnoreCase))
                throw new UsageException("Output must be .app or .nbl.");
            if (library != (result.Exports.Count != 0))
                throw new UsageException(".nbl requires explicit exports; .app cannot export.");
            if (!library && (result.TrustedLibrary || result.Primitives.Count != 0))
                throw new UsageException("--trusted-library and --primitive are only valid for .nbl library outputs.");
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (result.Libraries.Concat(result.Natives).Concat(result.Parts).Append(result.Source).Any(p => string.Equals(p,result.Output,comparison)))
                throw new UsageException("Output must be distinct from every input.");
        }
        else if (result.Output is not null || result.Exports.Count != 0 || result.Optimize || result.Measure ||
                 result.TrustedLibrary || result.Primitives.Count != 0)
            throw new UsageException("Output, exports, trusted primitives, optimization and measurements are compile options.");
        return result;
    }

    private static int Execute(Options options, Action<object>? measurement = null)
    {
        string? temporary = null;
        string sourceName = Path.GetFileName(options.Source);
        ModuleAssembly? assembly = null;
        var measure = options.Measure ? new CompileMeasurements() : null;
        try
        {
            var sourceBytes = File.ReadAllBytes(options.Source);
            var source = SourceText.FromUtf8(sourceBytes, sourceName);
            var provider = CompilationProviders.Resolve(options.Module, options.Libraries, options.Natives, options.Imports,
                options.ExpectedProviders, options.Globals, options.HostRefs, options.NominalTypes);
            string effectiveLang = options.Language ??
                (string.Equals(Path.GetExtension(options.Source), ".ns7", StringComparison.OrdinalIgnoreCase) ? "v0.7" : "v6.0");
            if (effectiveLang == "v0.7")
                return ExecuteV07(options, source, sourceName, provider);
            var aliases = new List<V6ProjectAlias>(options.ProjectAliases);
            foreach (var alias in options.Aliases)
            {
                string key;
                try { key = V6SyntaxContext.CanonicalSpelling(alias.Name); }
                catch (ArgumentException)
                {
                    Console.Error.WriteLine("declaration E_ALIAS: Invalid alias spelling.");
                    return 1;
                }
                if (key.Contains(' ') || key.Contains('.'))
                {
                    Console.Error.WriteLine("declaration E_ALIAS: Explicit root aliases must be a single word.");
                    return 1;
                }
                aliases.Add(new(key, alias.Terminal, [], V6DeclarationLocation.Package("command-line:alias")));
            }
            var project = provider.Project with { NtMode = options.NtMode || aliases.Count != 0, Aliases = aliases };
            measure?.Mark("input-and-link");
            if (options.Parts.Count != 0)
            {
                assembly = ModuleAssembly.Create(options.Parts, options.Source, source, project);
                source = assembly.Source;
                sourceName = source.Name;
            }
            measure?.Mark("source-assembly");
            LexedSource? retained = null;
            var result = V6Binder.BindCompilation(source, project, provider.Hosts,
                options.Command == "compile" ? tokens => retained = tokens : null,
                measure is null ? null : measure.MarkBinding);
            measure?.Mark("integrated-binder");
            var diagnostics = assembly is null ? result.Diagnostics : result.Diagnostics.Select(assembly.Diagnostic)
                .OrderBy(d => d.Location.SourceId is null)
                .ThenBy(d => d.Location.SourceId ?? d.Location.PackageRef, StringComparer.Ordinal)
                .ThenBy(d => d.Location.Span?.Start.ByteOffset ?? 0).ToArray();
            if (options.Command == "diagnostics")
            {
                Print(diagnostics.Select(d => Diagnostic(d, assembly)));
                return result.Diagnostics.Count == 0 ? 0 : 1;
            }
            if (result.Diagnostics.Count != 0)
            {
                foreach (var d in diagnostics)
                    Report(d.Location.SourceId ?? d.Location.PackageRef ?? sourceName, d.Location.Span, d.Stage,d.Code,d.Message);
                return 1;
            }

            switch (options.Command)
            {
                case "validate": return 0;
                case "symbols":
                    if (assembly is null) Print(result.Declarations!.Scopes);
                    else Print(ModuleTooling.Symbols(result.Declarations!, assembly));
                    return 0;
                case "signatures":
                    if (assembly is null)
                        Print(result.Callables.Select(c => new { c.SymbolId, c.Signatures, c.Effects })
                            .Concat(provider.Hosts.Select(h => new { SymbolId=h.EntityId, h.Signatures, Effects=V6CallableEffects.External })));
                    else Print(ModuleTooling.Signatures(result, provider.Hosts, assembly));
                    return 0;
                case "grant-requests":
                    if (assembly is null)
                        Print(result.Obligations.Select(o => new { o.OperationId,o.TemplateOperationId,o.CaptureInvocationOperationId,
                            o.Request.Route,o.Request.Requested,o.Request.Required,o.Request.Tuple,o.Request.Span,
                            o.RequiresRuntimeValidation,o.RuntimeChecks }));
                    else Print(result.Obligations.Select(o => ModuleTooling.GrantRequest(o, assembly)));
                    return 0;
                case "format":
                    var formatted = SourceFormatter.Format(sourceBytes, source, result, project, provider, assembly, options.CanonicalRoles);
                    Console.OpenStandardOutput().Write(formatted);
                    return 0;
            }

            var exports = options.Exports.Count == 0 ? null : options.Exports
                .Select(n => CompilationProviders.Canonical(n, sourceName)).ToHashSet(StringComparer.Ordinal);
            if (exports is not null && exports.Count != options.Exports.Count)
                throw new UsageException("Duplicate canonical export name.");
            var lexed = retained ?? throw new InvalidOperationException("Missing compilation tokens.");
            var program = AppLowering.Lower(result, lexed, provider.Imports, exports, options.Optimize,
                provider.Globals, provider.Policies, options.Primitives, options.TrustedLibrary);
            if (assembly is not null) program = assembly.Relocate(program);
            measure?.Mark("lower-and-relocate");
            var output = options.Output!;
            var path = Path.Combine(Path.GetDirectoryName(output)!, $".nopen-{Guid.NewGuid():N}.tmp");
            long outputLength;
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                temporary = path;
                if (assembly is null) AppEmitter.Write(stream, program, source, options.Module);
                else AppEmitter.Write(stream, program, assembly.Originals, options.Module);
                outputLength = stream.Length;
            }
            measure?.Mark("emit");
            File.Move(temporary, output, overwrite: true);
            temporary = null;
            measure?.Mark("publish");
            if (measure is not null)
            {
                var report = measure.Report(result, program, lexed.Tokens.Length - 1, outputLength, options.Optimize, provider.Plan);
                if (measurement is null) Print(report); else measurement(report);
            }
            return 0;
        }
        catch (ModulePartDiagnosticException e)
        {
            var d = e.Diagnostic;
            if (options.Command == "diagnostics") Print(new[] { Diagnostic(d) });
            else Report(d.Location.SourceId ?? sourceName, d.Location.Span, d.Stage, d.Code, d.Message);
            return 1;
        }
        catch (SourceException e)
        {
            var d = e.Diagnostic;
            if(options.Command=="diagnostics")
                Print(new[]{Diagnostic(new("source",d.Code,d.Message,V6DeclarationLocation.Source(d.SourceName,d.Span),[]))});
            else Report(d.SourceName,d.Span,"source",d.Code,d.Message);
            return 1;
        }
        catch (EmissionException e)
        {
            var location = V6DeclarationLocation.Source(sourceName, e.Span);
            if (assembly is not null) location = assembly.Location(location);
            Report(location.SourceId ?? location.PackageRef ?? sourceName, location.Span,e.Code=="E_LINK"?"link":"emit",e.Code,e.Message);
            return 1;
        }
        finally
        {
            if (temporary is not null)
                try { File.Delete(temporary); }
                catch (Exception e) when(e is IOException or UnauthorizedAccessException)
                { Console.Error.WriteLine($"E_IO: {e.Message}"); }
        }
    }

    private static string NormalizeLanguage(string raw) => raw.Trim().ToLowerInvariant() switch
    {
        "v6.0" or "6.0" => "v6.0",
        "v0.7" or "0.7" => "v0.7",
        _ => throw new UsageException($"Unsupported --lang value '{raw}'. Expected v6.0 or v0.7.")
    };

    private static int ExecuteV07(Options options, SourceText source, string sourceName,
        CompilationProviders provider)
    {
        if (options.Parts.Count != 0)
            throw new UsageException("--part is currently only supported in v6.0 mode.");
        if (options.Command is not ("compile" or "validate" or "diagnostics"))
            throw new UsageException($"Command '{options.Command}' is not supported for --lang v0.7.");

        var exports = options.Exports.Count == 0 ? null : options.Exports
            .Select(n => CompilationProviders.Canonical(n, sourceName)).ToHashSet(StringComparer.Ordinal);
        if (exports is not null && exports.Count != options.Exports.Count)
            throw new UsageException("Duplicate canonical export name.");

        var compiled = V07Compiler.Compile(source, options.Module, provider, exports, options.Optimize,
            options.Primitives, options.TrustedLibrary);

        if (options.Command == "diagnostics")
        {
            var all = compiled.Warnings.Concat(compiled.Errors).Select(d => new
            {
                languageVersion = "0.7",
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
            });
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

    private static object Diagnostic(V6BindingDiagnostic d, ModuleAssembly? assembly = null)
    {
        object? Span(V6DeclarationLocation location) => location.Span is { } s
            ? new {sourceId=location.SourceId,start=new[]{s.Start.ByteOffset,s.Start.Line,s.Start.Column},
                end=new[]{s.End.ByteOffset,s.End.Line,s.End.Column}} : null;
        object Locator(V6DeclarationLocation location) => location.SourceId is { } sourceId
            ? new {kind="source",sourceId} : new {kind="package",packageRef=location.PackageRef};
        return new {languageVersion="6.0",stage=d.Stage,code=d.Code,severity="error",message=d.Message,
            primarySpan=Span(d.Location),locator=Locator(d.Location),
            related=d.Related.Select(r=>new{label=r.Label,span=Span(r.Location),locator=Locator(r.Location)}),
            permission=assembly is null ? d.Permission : ModuleTooling.Permission(d.Permission, assembly),alternatives=d.Alternatives};
    }
    private static void Print<T>(T value) => Console.WriteLine(JsonSerializer.Serialize(value,Json));
    private static string? ModuleName(string raw)
    {
        try
        {
            var utf8 = new UTF8Encoding(false, true).GetBytes(raw);
            var source = SourceText.FromUtf8(utf8, "<module>");
            var tokens = Lexer.Lex(source, SourceDialect.V60).Tokens;
            return tokens is [{ Kind: TokenKind.Identifier } name, { Kind: TokenKind.EndOfFile }] &&
                name.Span.Start.ByteOffset == 0 && name.Span.End.ByteOffset == source.ByteLength
                ? name.CanonicalName : null;
        }
        catch (Exception e) when (e is SourceException or EncoderFallbackException) { return null; }
    }
    private static void Report(string sourceName,SourceSpan? span,string stage,string code,string message)
    {
        var location=span is { } s?$"{sourceName}:{s.Start.Line}:{s.Start.Column}":sourceName;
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
        return new(local, root, path, (V6Rights)mask, nominal);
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
