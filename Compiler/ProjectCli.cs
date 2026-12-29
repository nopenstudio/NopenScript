using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Nopen.Compiler.Emission;
using Nopen.Compiler.Syntax;
using Nopen.Compiler.V07;

namespace Nopen.Compiler;

internal sealed class ProjectManifest
{
    public string Name { get; set; } = "app";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Lang { get; set; }
    public bool Strict { get; set; }
    public string Entry { get; set; } = "src/main.ns";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Table { get; set; }
    public string LibsDir { get; set; } = "libs";
    public string AssetsDir { get; set; } = "assets";
    public string OutDir { get; set; } = "build";
    public List<string> Policies { get; set; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Dependencies { get; set; }
}

internal sealed record BuiltProject(
    string ProjectDir,
    ProjectManifest Manifest,
    string AppPath,
    IReadOnlyList<string> LibOutputs,
    bool UsesStdNative);

/// <summary>
/// One-command NopenScript project CLI (`new`, `build`, `run`) using Nopen Editor-compatible
/// `nopen.project.json` and optional `.nst` operator replacement table.
/// </summary>
internal static class ProjectCli
{
    private static readonly JsonSerializerOptions PrettyJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private static readonly JsonSerializerOptions CompactJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    internal static int New(string[] args)
    {
        if (args.Length != 2 || string.IsNullOrWhiteSpace(args[1]))
        {
            Console.Error.WriteLine("E_USAGE: Usage: nopen new <proje_adı>");
            return 2;
        }
        var targetDir = Path.GetFullPath(args[1]);
        var projectName = Path.GetFileName(targetDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (!ValidateProjectName(projectName, out var nameError))
        {
            Console.Error.WriteLine($"E_USAGE: {nameError}");
            return 2;
        }
        var manifestPath = Path.Combine(targetDir, "nopen.project.json");
        if (File.Exists(manifestPath))
        {
            Console.Error.WriteLine($"E_IO: Project already exists at '{manifestPath}'.");
            return 1;
        }

        Directory.CreateDirectory(targetDir);
        Directory.CreateDirectory(Path.Combine(targetDir, "src"));
        Directory.CreateDirectory(Path.Combine(targetDir, "libs"));
        Directory.CreateDirectory(Path.Combine(targetDir, "assets"));
        Directory.CreateDirectory(Path.Combine(targetDir, "build"));

        var manifest = new ProjectManifest
        {
            Name = projectName,
            Lang = null,
            Strict = true,
            Entry = "src/main.ns",
            Table = "nopen.nst",
            LibsDir = "libs",
            AssetsDir = "assets",
            OutDir = "build",
            Policies = []
        };
        File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest, PrettyJson) + "\n", new UTF8Encoding(false));

        var tablePath = Path.Combine(targetDir, "nopen.nst");
        if (!File.Exists(tablePath))
            File.WriteAllText(tablePath, string.Empty, new UTF8Encoding(false));

        const string starterSource = """
            // NopenScript başlangıç projesi
            Fiil oluştur |topla|: Tam Sayı A, Tam Sayı B {
                (A + B) tut.
            }

            oluştur |Sayaç|: 10.
            Toplam Puan: Sayaç'ın değeri, 32 >> topla.
            Toplam Puan tut.
            "Merhaba NopenScript" tut.
            """;
        var entryPath = Path.Combine(targetDir, "src", "main.ns");
        File.WriteAllText(entryPath, starterSource.Replace("\r\n", "\n") + "\n", new UTF8Encoding(false));

        Console.WriteLine(JsonSerializer.Serialize(new
        {
            project = projectName,
            directory = targetDir,
            manifest = manifestPath,
            entry = entryPath,
            table = tablePath
        }, CompactJson));
        return 0;
    }

    internal static int BuildCommand(string[] args, bool printSummary = true)
    {
        var positionals = args.Skip(1).Where(arg => arg != "--katı").ToArray();
        if (positionals.Length > 1 || positionals.Any(arg => arg.StartsWith("--", StringComparison.Ordinal)))
        {
            Console.Error.WriteLine("E_USAGE: Usage: nopen build [project_dir | nopen.project.json] [--katı]");
            return 2;
        }
        var target = positionals.FirstOrDefault() ?? ".";
        var (ok, built, errorCode) = BuildInternal(target, quiet: !printSummary, strict: args.Contains("--katı"));
        if (!ok || built is null)
            return errorCode;
        if (printSummary)
        {
            var appBytes = File.ReadAllBytes(built.AppPath);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                project = built.Manifest.Name,
                table = built.Manifest.Table,
                app = built.AppPath,
                bytes = appBytes.Length,
                sha256 = Convert.ToHexString(SHA256.HashData(appBytes)).ToLowerInvariant(),
                libs = built.LibOutputs,
                usesStdNative = built.UsesStdNative
            }, CompactJson));
        }
        return 0;
    }

    internal static int RunCommand(string[] args)
    {
        string? targetArg = null;
        bool allowManifestPolicies = false;
        bool strict = false;
        var explicitPolicies = new List<string>();

        for (int i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--katı":
                    strict = true;
                    break;
                case "--allow-manifest-policies":
                    allowManifestPolicies = true;
                    break;
                case "--allow-policy":
                    if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]))
                    {
                        Console.Error.WriteLine("E_USAGE: --allow-policy requires a policy specification.");
                        return 2;
                    }
                    explicitPolicies.Add(args[++i].Trim());
                    break;
                default:
                    if (args[i].StartsWith('-'))
                    {
                        Console.Error.WriteLine($"E_USAGE: Unknown option '{args[i]}'. Usage: nopen run [project_dir | nopen.project.json] [--allow-manifest-policies] [--allow-policy <spec>]...");
                        return 2;
                    }
                    if (targetArg is not null)
                    {
                        Console.Error.WriteLine("E_USAGE: Usage: nopen run [project_dir | nopen.project.json] [--allow-manifest-policies] [--allow-policy <spec>]...");
                        return 2;
                    }
                    targetArg = args[i];
                    break;
            }
        }

        var target = targetArg ?? ".";
        var (ok, built, errorCode) = BuildInternal(target, quiet: true, strict: strict);
        if (!ok || built is null)
            return errorCode;

        var manifestPolicies = (built.Manifest.Policies ?? [])
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p.Trim())
            .ToList();

        var grantedPolicies = new List<string>();
        if (manifestPolicies.Count > 0)
        {
            if (allowManifestPolicies)
            {
                grantedPolicies.AddRange(manifestPolicies);
                foreach (var ep in explicitPolicies)
                {
                    if (!grantedPolicies.Contains(ep, StringComparer.Ordinal))
                        grantedPolicies.Add(ep);
                }
            }
            else if (explicitPolicies.Count > 0)
            {
                grantedPolicies.AddRange(explicitPolicies);
            }
            else
            {
                Console.Error.WriteLine(
                    $"E_PERMISSION: Project manifest declares host policies [{string.Join(", ", manifestPolicies)}], " +
                    "which are denied by default. Re-run with --allow-manifest-policies or explicit --allow-policy <spec> flags.");
                return 1;
            }
        }
        else
        {
            grantedPolicies.AddRange(explicitPolicies);
        }

        var runtimeBin = FindRuntimeBinary(built.ProjectDir);
        if (runtimeBin is null)
        {
            Console.Error.WriteLine("E_IO: Could not locate Nopen Runtime executable (set NOPEN_RUNTIME_BIN or build Runtime/).");
            return 1;
        }

        var psi = new ProcessStartInfo
        {
            FileName = runtimeBin,
            UseShellExecute = false,
            RedirectStandardOutput = false,
            RedirectStandardError = false
        };
        psi.ArgumentList.Add("run");

        foreach (var lib in built.LibOutputs)
        {
            psi.ArgumentList.Add("--lib");
            psi.ArgumentList.Add(lib);
        }

        if (built.UsesStdNative)
        {
            var nativeLib = FindStdNativeLibrary(runtimeBin, built.ProjectDir);
            if (nativeLib is null)
            {
                Console.Error.WriteLine("E_IO: Project imports std_native (demo), but libnopen_std_native could not be found.");
                return 1;
            }
            var sha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(nativeLib))).ToLowerInvariant();
            psi.ArgumentList.Add("--native");
            psi.ArgumentList.Add($"demo={nativeLib}:{sha}");
        }

        foreach (var pol in grantedPolicies)
        {
            psi.ArgumentList.Add("--allow-policy");
            psi.ArgumentList.Add(pol);
        }

        psi.ArgumentList.Add(built.AppPath);

        using var proc = Process.Start(psi);
        if (proc is null)
        {
            Console.Error.WriteLine("E_IO: Failed to start Nopen Runtime process.");
            return 1;
        }
        proc.WaitForExit();
        return proc.ExitCode;
    }

    private static (bool Ok, BuiltProject? Built, int ExitCode) BuildInternal(string target, bool quiet, bool strict)
    {
        var manifestPath = ResolveManifestPath(target);
        if (manifestPath is null || !File.Exists(manifestPath))
        {
            Console.Error.WriteLine($"E_IO: Could not find nopen.project.json from '{target}'.");
            return (false, null, 1);
        }

        ProjectManifest manifest;
        try
        {
            var json = File.ReadAllText(manifestPath, Encoding.UTF8);
            manifest = JsonSerializer.Deserialize<ProjectManifest>(json, CompactJson)
                ?? throw new InvalidOperationException("Empty project manifest.");
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"E_IO: Invalid nopen.project.json: {e.Message}");
            return (false, null, 1);
        }

        var rawProjectDir = Path.GetFullPath(Path.GetDirectoryName(manifestPath)!);
        var projectDir = ResolveRealPath(rawProjectDir);
        if (projectDir is null || !Directory.Exists(projectDir))
        {
            Console.Error.WriteLine($"E_IO: Could not resolve project root directory for '{manifestPath}'.");
            return (false, null, 1);
        }

        if (!ValidateProjectName(manifest.Name, out var nameError))
        {
            Console.Error.WriteLine($"E_SECURITY: {nameError}");
            return (false, null, 1);
        }

        if (!IsSupportedManifestLang(manifest.Lang))
        {
            Console.Error.WriteLine($"E_USAGE: Unsupported manifest lang '{manifest.Lang}'. Legacy v6.0 mode has been removed; all .ns sources use standard NopenScript.");
            return (false, null, 2);
        }

        if (!TryResolveProjectPath(projectDir, manifest.Entry, "entry", allowProjectRoot: false, out var entryPath, out var pathError) ||
            !TryResolveProjectPath(projectDir, manifest.LibsDir, "libsDir", allowProjectRoot: true, out var libsDir, out pathError) ||
            !TryResolveProjectPath(projectDir, manifest.AssetsDir, "assetsDir", allowProjectRoot: true, out _, out pathError) ||
            !TryResolveProjectPath(projectDir, manifest.OutDir, "outDir", allowProjectRoot: true, out var outDir, out pathError))
        {
            Console.Error.WriteLine($"E_SECURITY: {pathError}");
            return (false, null, 1);
        }

        // Resolve optional .nst operator table with the exact same project-root & symlink security lock.
        NstTable operatorTable = NstTable.Empty;
        if (!string.IsNullOrWhiteSpace(manifest.Table))
        {
            if (!TryResolveProjectPath(projectDir, manifest.Table, "table", allowProjectRoot: false, out var tablePath, out var tablePathError))
            {
                Console.Error.WriteLine($"E_SECURITY: {tablePathError}");
                return (false, null, 1);
            }
            if (Directory.Exists(tablePath))
            {
                Console.Error.WriteLine($"E_IO: Manifest table '{manifest.Table}' resolves to a directory, not a file.");
                return (false, null, 1);
            }
            if (File.Exists(tablePath))
            {
                try
                {
                    operatorTable = NstTable.LoadFile(tablePath);
                }
                catch (SourceException e)
                {
                    var d = e.Diagnostic;
                    var loc = $"{d.SourceName}:{d.Span.Start.Line}:{d.Span.Start.Column}";
                    Console.Error.WriteLine($"{loc}: table {d.Code}: {d.Message}");
                    return (false, null, 1);
                }
            }
        }

        if (!File.Exists(entryPath))
        {
            Console.Error.WriteLine($"E_IO: Entry source file not found: '{entryPath}'.");
            return (false, null, 1);
        }

        if (File.Exists(outDir))
        {
            Console.Error.WriteLine($"E_IO: Manifest outDir '{manifest.OutDir}' resolves to a file, not a directory.");
            return (false, null, 1);
        }

        Directory.CreateDirectory(outDir);
        var realOutDir = ResolveRealPath(outDir);
        if (realOutDir is null || !IsWithinRoot(realOutDir, projectDir, allowEqual: true))
        {
            Console.Error.WriteLine($"E_SECURITY: Manifest outDir '{manifest.OutDir}' resolves outside project directory.");
            return (false, null, 1);
        }

        var libOutputs = new List<string>();
        var entryImports = new List<ImportSelection>();
        foreach (var dependency in manifest.Dependencies ?? [])
        {
            if (!TryResolveProjectPath(projectDir, dependency, "dependencies", allowProjectRoot: false,
                out var dependencyPath, out var dependencyError) ||
                !string.Equals(Path.GetExtension(dependencyPath), ".nbl", StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(dependencyPath))
            {
                Console.Error.WriteLine($"E_IO: {dependencyError ?? $"Invalid .nbl dependency '{dependency}'."}");
                return (false, null, 1);
            }
            libOutputs.Add(dependencyPath);
        }

        string? ResolveLibraryPath(string path)
        {
            var real = ResolveRealPath(path);
            return real is not null && IsWithinRoot(real, projectDir, allowEqual: false) ? real : null;
        }

        // 1. Compile all .ns library files in libsDir -> outDir/<stem>.nbl
        if (Directory.Exists(libsDir))
        {
            var realLibsDir = ResolveRealPath(libsDir);
            if (realLibsDir is null || !IsWithinRoot(realLibsDir, projectDir, allowEqual: true))
            {
                Console.Error.WriteLine($"E_SECURITY: Manifest libsDir '{manifest.LibsDir}' resolves outside project directory.");
                return (false, null, 1);
            }

            var libFiles = Directory.EnumerateFiles(realLibsDir, "*.ns", SearchOption.TopDirectoryOnly)
                .OrderBy(p => Path.GetFileName(p), StringComparer.Ordinal)
                .ToArray();

            foreach (var libFile in libFiles)
            {
                var realLibFile = ResolveRealPath(libFile);
                if (realLibFile is null ||
                    !IsWithinRoot(realLibFile, realLibsDir, allowEqual: false) ||
                    !IsWithinRoot(realLibFile, projectDir, allowEqual: false))
                {
                    Console.Error.WriteLine($"E_SECURITY: Library file '{libFile}' resolves outside project directory.");
                    return (false, null, 1);
                }

                var stem = Path.GetFileNameWithoutExtension(libFile);
                var modName = SanitizeModuleName(stem);
                var libBytes = File.ReadAllBytes(realLibFile);
                var libSrc = SourceText.FromUtf8(libBytes, Path.GetFileName(libFile));
                V07Program libAst;
                try
                {
                    libAst = V07Parser.Parse(libSrc, operatorTable);
                }
                catch (SourceException e)
                {
                    var d = e.Diagnostic;
                    Console.Error.WriteLine($"{d.SourceName}:{d.Span.Start.Line}:{d.Span.Start.Column}: source {d.Code}: {d.Message}");
                    return (false, null, 1);
                }
                var exportNames = libAst.Statements
                    .OfType<V07CallableDeclStmt>()
                    .Select(fn => (fn.RawName, fn.CanonicalName))
                    .ToArray();
                if (exportNames.Length == 0 && !libAst.Statements.Any(s => s is V07ObjectDeclStmt || LibraryTemplateSource.IsConstant(s)))
                    continue;

                var exportSet = exportNames.Select(e => CanonicalNames.CanonicalSpelling(e.CanonicalName)).ToHashSet(StringComparer.Ordinal);
                var nblPath = Path.Combine(realOutDir, modName + ".nbl");
                var inputs = LibraryInputs.Read(libSrc, operatorTable, libOutputs, libsDir, ResolveLibraryPath, nblPath);
                var libProviders = CompilationProviders.Resolve(modName, libOutputs, [], entryImports, sourceLibraries: inputs);
                var compiledLib = V07Compiler.Compile(libSrc, modName, libProviders, exportSet, optimize: true, table: operatorTable, strict: strict || manifest.Strict);
                PrintWarnings(compiledLib.Warnings);
                if (compiledLib.Errors.Count != 0)
                {
                    PrintErrors(compiledLib.Errors);
                    return (false, null, 1);
                }

                if (!ValidateOutputFilePath(nblPath, realOutDir, projectDir, out var nblErr))
                {
                    Console.Error.WriteLine($"E_SECURITY: {nblErr}");
                    return (false, null, 1);
                }
                WriteAtomic(nblPath, stream => AppEmitter.Write(stream, compiledLib.Program!, libSrc, modName));
                foreach (var input in inputs.Catalogs)
                    if (!libOutputs.Contains(input.Path)) libOutputs.Add(input.Path);
                libOutputs.Add(nblPath);

                foreach (var (rawName, canonName) in exportNames)
                    entryImports.Add(new ImportSelection(1, rawName, modName, CanonicalNames.CanonicalSpelling(canonName)));
            }
        }

        // 2. Inspect entry source for optional std_native (demo) imports & host policy refs
        var entryBytes = File.ReadAllBytes(entryPath);
        SourceText entrySrc;
        try
        {
            entrySrc = SourceText.FromUtf8(entryBytes, Path.GetFileName(entryPath));
        }
        catch (SourceException e)
        {
            var d = e.Diagnostic;
            Console.Error.WriteLine($"{d.SourceName}:{d.Span.Start.Line}:{d.Span.Start.Column}: source {d.Code}: {d.Message}");
            return (false, null, 1);
        }
        var nativeManifests = new List<string>();
        var hostRefs = new List<HostRefSelection>();
        bool usesStdNative = false;

        List<ImportSelection> usedNatives;
        try
        {
            usedNatives = DetectStdNativeImports(entrySrc, entryImports, operatorTable);
        }
        catch (SourceException e)
        {
            var d = e.Diagnostic;
            Console.Error.WriteLine($"{d.SourceName}:{d.Span.Start.Line}:{d.Span.Start.Column}: source {d.Code}: {d.Message}");
            return (false, null, 1);
        }

        if (usedNatives.Count > 0)
        {
            var npm2 = FindStdNativeManifest(projectDir);
            if (npm2 is null)
            {
                Console.Error.WriteLine("E_IO: Project uses std_native verbs, but std_native.npm2 was not found.");
                return (false, null, 1);
            }
            nativeManifests.Add(npm2);
            entryImports.AddRange(usedNatives);
            usesStdNative = true;
        }

        foreach (var pol in manifest.Policies ?? [])
        {
            if (TryParseConsolePolicy(pol, out var hostRef))
                hostRefs.Add(hostRef);
        }

        // 3. Compile entry source -> outDir/<projectModule>.app
        var appModule = SanitizeModuleName(manifest.Name);
        var appPath = Path.Combine(realOutDir, appModule + ".app");
        if (!ValidateOutputFilePath(appPath, realOutDir, projectDir, out var appErr))
        {
            Console.Error.WriteLine($"E_SECURITY: {appErr}");
            return (false, null, 1);
        }
        var entryLibraries = LibraryInputs.Read(entrySrc, operatorTable, libOutputs, libsDir, ResolveLibraryPath, appPath);
        var providers = CompilationProviders.Resolve(appModule, libOutputs, nativeManifests, entryImports,
            hostRefSelections: hostRefs, sourceLibraries: entryLibraries);

        var compiled = V07Compiler.Compile(entrySrc, appModule, providers, exports: null, optimize: true, table: operatorTable, strict: strict || manifest.Strict);
        PrintWarnings(compiled.Warnings);
        if (compiled.Errors.Count != 0)
        {
            PrintErrors(compiled.Errors);
            return (false, null, 1);
        }
        WriteAtomic(appPath, stream => AppEmitter.Write(stream, compiled.Program!, entrySrc, appModule));

        _ = quiet;
        return (true, new BuiltProject(projectDir, manifest, appPath, entryLibraries.Catalogs.Select(c => c.Path).ToArray(), usesStdNative), 0);
    }

    private static List<ImportSelection> DetectStdNativeImports(SourceText source, List<ImportSelection> existing, NstTable operatorTable)
    {
        var result = new List<ImportSelection>();
        var existingLocals = existing.Select(i => i.Local.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        var tokens = V07Lexer.Lex(source, operatorTable);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 0; i < tokens.Length; i++)
        {
            if (tokens[i].Kind != V07TokenKind.Identifier || tokens[i].Canonical is not { } w) continue;
            if (w == "bas" && !existingLocals.Contains("bas") && seen.Add("bas"))
                result.Add(new(2, "bas", "demo", "bas"));
            else if (w == "yaz" && !existingLocals.Contains("yaz") && seen.Add("yaz"))
                result.Add(new(2, "yaz", "demo", "yazdır"));
            else if (w == "yazdır" && !existingLocals.Contains("yazdır") && seen.Add("yazdır"))
                result.Add(new(2, "yazdır", "demo", "yazdır"));
            else if (w == "sayıyazdır" && !existingLocals.Contains("sayıyazdır") && seen.Add("sayıyazdır"))
                result.Add(new(2, "sayıyazdır", "demo", "sayıyazdır"));
            else if (w == "yazıyaçevir" && !existingLocals.Contains("yazıyaçevir") && seen.Add("yazıyaçevir"))
                result.Add(new(2, "yazıyaçevir", "demo", "yazıyaçevir"));
            else if (w == "satıroku" && !existingLocals.Contains("satıroku") && seen.Add("satıroku"))
                result.Add(new(2, "satıroku", "demo", "satıroku"));
            else if (w == "hesap" && i + 1 < tokens.Length && tokens[i + 1].Kind == V07TokenKind.LeftParen &&
                     !existingLocals.Contains("hesap") && seen.Add("hesap"))
                result.Add(new(2, "hesap", "demo", "hesap"));
        }
        return result;
    }

    private static bool TryParseConsolePolicy(string raw, out HostRefSelection hostRef)
    {
        hostRef = null!;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var parts = raw.Trim().Split(':');
        if (parts.Length >= 2 && parts[0] == "sys" && parts[1] == "konsol")
        {
            uint mask = 7;
            if (parts.Length >= 3 && uint.TryParse(parts[2], out uint parsed) && parsed <= 1023)
                mask = parsed;
            hostRef = new HostRefSelection("Konsol", "sys", "konsol", (AbiRights)mask, new IrType(9, "konsol", "sys"));
            return true;
        }
        return false;
    }

    private static string? ResolveManifestPath(string target)
    {
        var full = Path.GetFullPath(target);
        if (File.Exists(full)) return full;
        if (Directory.Exists(full)) return Path.Combine(full, "nopen.project.json");
        return null;
    }

    private static bool ValidateProjectName(string? name, out string error)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            error = "Project name must not be empty.";
            return false;
        }
        if (name != name.Trim())
        {
            error = $"Invalid project name '{name}': leading or trailing whitespace is not allowed.";
            return false;
        }
        if (name == "." || name == ".." || name.Contains("..", StringComparison.Ordinal))
        {
            error = $"Invalid project name '{name}': parent directory segments ('..') are not allowed.";
            return false;
        }
        if (name.Contains('/') || name.Contains('\\') || name.Contains(':') || name.Contains('\0'))
        {
            error = $"Invalid project name '{name}': path separators and drive/null characters are not allowed.";
            return false;
        }
        var invalidChars = Path.GetInvalidFileNameChars();
        foreach (var ch in name)
        {
            if (char.IsControl(ch) || Array.IndexOf(invalidChars, ch) >= 0)
            {
                error = $"Invalid project name '{name}': contains invalid filename character.";
                return false;
            }
        }
        error = string.Empty;
        return true;
    }

    private static bool TryResolveProjectPath(
        string realProjectDir,
        string? rawPath,
        string fieldName,
        bool allowProjectRoot,
        out string resolvedPath,
        out string error)
    {
        resolvedPath = string.Empty;
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            error = $"Manifest '{fieldName}' must not be empty.";
            return false;
        }
        if (rawPath.Contains('\0'))
        {
            error = $"Manifest '{fieldName}' contains NUL byte.";
            return false;
        }
        if (Path.IsPathRooted(rawPath) ||
            rawPath.StartsWith('/') ||
            rawPath.StartsWith('\\') ||
            (rawPath.Length >= 2 && char.IsLetter(rawPath[0]) && rawPath[1] == ':'))
        {
            error = $"Manifest '{fieldName}' ('{rawPath}') must be a relative path inside the project directory.";
            return false;
        }

        var normalizedRel = rawPath
            .Replace('/', Path.DirectorySeparatorChar)
            .Replace('\\', Path.DirectorySeparatorChar);

        var lexicalFull = Path.GetFullPath(Path.Combine(realProjectDir, normalizedRel));
        if (!IsWithinRoot(lexicalFull, realProjectDir, allowEqual: allowProjectRoot))
        {
            error = $"Manifest '{fieldName}' ('{rawPath}') escapes project directory.";
            return false;
        }

        var segments = normalizedRel.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        var current = realProjectDir;
        const int maxHops = 40;
        int hops = 0;

        foreach (var seg in segments)
        {
            if (seg == ".")
                continue;
            if (seg == "..")
            {
                current = Path.GetFullPath(Path.Combine(current, ".."));
                if (!IsWithinRoot(current, realProjectDir, allowEqual: true))
                {
                    error = $"Manifest '{fieldName}' ('{rawPath}') escapes project directory via '..'.";
                    return false;
                }
                continue;
            }

            var next = Path.Combine(current, seg);
            if (TryGetLinkTarget(next, out var linkTarget))
            {
                if (++hops > maxHops)
                {
                    error = $"Manifest '{fieldName}' ('{rawPath}') contains a symlink loop.";
                    return false;
                }
                var targetCandidate = (Path.IsPathRooted(linkTarget!) || linkTarget!.StartsWith('/') || linkTarget.StartsWith('\\'))
                    ? Path.GetFullPath(linkTarget)
                    : Path.GetFullPath(Path.Combine(current, linkTarget));
                var realTarget = ResolveRealPath(targetCandidate, maxHops - hops);
                if (realTarget is null || !IsWithinRoot(realTarget, realProjectDir, allowEqual: true))
                {
                    error = $"Manifest '{fieldName}' ('{rawPath}') resolves via symlink outside project directory.";
                    return false;
                }
                current = realTarget;
            }
            else
            {
                current = next;
            }
        }

        // Belt-and-suspenders check via .NET ResolveLinkTarget if the final entry already exists.
        if (File.Exists(current))
        {
            var finalInfo = File.ResolveLinkTarget(current, returnFinalTarget: true);
            if (finalInfo is not null)
            {
                var finalReal = ResolveRealPath(finalInfo.FullName);
                if (finalReal is null || !IsWithinRoot(finalReal, realProjectDir, allowEqual: allowProjectRoot))
                {
                    error = $"Manifest '{fieldName}' ('{rawPath}') symlink target escapes project directory.";
                    return false;
                }
                current = finalReal;
            }
        }
        else if (Directory.Exists(current))
        {
            var finalInfo = Directory.ResolveLinkTarget(current, returnFinalTarget: true);
            if (finalInfo is not null)
            {
                var finalReal = ResolveRealPath(finalInfo.FullName);
                if (finalReal is null || !IsWithinRoot(finalReal, realProjectDir, allowEqual: allowProjectRoot))
                {
                    error = $"Manifest '{fieldName}' ('{rawPath}') symlink target escapes project directory.";
                    return false;
                }
                current = finalReal;
            }
        }

        var finalNormalized = Path.GetFullPath(current);
        if (!IsWithinRoot(finalNormalized, realProjectDir, allowEqual: allowProjectRoot))
        {
            error = $"Manifest '{fieldName}' ('{rawPath}') escapes project directory.";
            return false;
        }

        resolvedPath = finalNormalized;
        error = string.Empty;
        return true;
    }

    private static bool ValidateOutputFilePath(string outputPath, string realOutDir, string realProjectDir, out string error)
    {
        if (TryGetLinkTarget(outputPath, out _))
        {
            error = $"Refusing to write output through symlink '{outputPath}'.";
            return false;
        }
        var resolved = ResolveRealPath(outputPath);
        if (resolved is null ||
            !IsWithinRoot(resolved, realOutDir, allowEqual: false) ||
            !IsWithinRoot(resolved, realProjectDir, allowEqual: false))
        {
            error = $"Output path '{outputPath}' resolves outside build directory.";
            return false;
        }
        error = string.Empty;
        return true;
    }

    private static string? ResolveRealPath(string path, int maxHops = 40)
    {
        if (maxHops < 0) return null;
        var normalized = Path.GetFullPath(path);
        var root = Path.GetPathRoot(normalized);
        if (string.IsNullOrEmpty(root)) return null;

        var remainder = normalized[root.Length..];
        var queue = new Queue<string>(
            remainder.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                            StringSplitOptions.RemoveEmptyEntries));
        var current = root;
        int hops = 0;

        while (queue.Count > 0)
        {
            var seg = queue.Dequeue();
            if (seg == ".") continue;
            if (seg == "..")
            {
                current = Path.GetFullPath(Path.Combine(current, ".."));
                continue;
            }
            var next = Path.Combine(current, seg);
            if (TryGetLinkTarget(next, out var linkTarget))
            {
                if (++hops > maxHops) return null;
                var resolvedTarget = (Path.IsPathRooted(linkTarget!) || linkTarget!.StartsWith('/') || linkTarget.StartsWith('\\'))
                    ? Path.GetFullPath(linkTarget)
                    : Path.GetFullPath(Path.Combine(current, linkTarget));
                var newRoot = Path.GetPathRoot(resolvedTarget);
                if (string.IsNullOrEmpty(newRoot)) return null;
                var newRem = resolvedTarget[newRoot.Length..];
                var newQueue = new Queue<string>(
                    newRem.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                                 StringSplitOptions.RemoveEmptyEntries));
                while (queue.Count > 0) newQueue.Enqueue(queue.Dequeue());
                current = newRoot;
                queue = newQueue;
            }
            else
            {
                current = next;
            }
        }

        return Path.GetFullPath(current);
    }

    private static bool TryGetLinkTarget(string path, out string? linkTarget)
    {
        linkTarget = null;
        try
        {
            var fi = new FileInfo(path);
            if (fi.LinkTarget is { } flt)
            {
                linkTarget = flt;
                return true;
            }
            var di = new DirectoryInfo(path);
            if (di.LinkTarget is { } dlt)
            {
                linkTarget = dlt;
                return true;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        return false;
    }

    private static bool IsWithinRoot(string candidatePath, string rootDir, bool allowEqual)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var normRoot = Path.GetFullPath(rootDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var normCand = Path.GetFullPath(candidatePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(normCand, normRoot, comparison))
            return allowEqual;
        var prefix = normRoot.Length == 0
            ? Path.DirectorySeparatorChar.ToString()
            : normRoot + Path.DirectorySeparatorChar;
        return normCand.StartsWith(prefix, comparison);
    }

    private static bool IsSupportedManifestLang(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return true;
        return raw.Trim().ToLowerInvariant() switch
        {
            "v0.7" or "0.7" or "ns" or "standard" or "1.0" or "v1.0" => true,
            _ => false
        };
    }

    private static string SanitizeModuleName(string raw)
    {
        var sb = new StringBuilder();
        foreach (var ch in raw)
            if (char.IsLetterOrDigit(ch))
                sb.Append(char.ToLowerInvariant(ch));
        if (sb.Length == 0 || !char.IsLetter(sb[0]))
            sb.Insert(0, 'm');
        return sb.ToString();
    }

    private static void WriteAtomic(string outputPath, Action<Stream> write)
    {
        var tmp = Path.Combine(Path.GetDirectoryName(outputPath)!, $".nopen-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                write(stream);
            File.Move(tmp, outputPath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            throw;
        }
    }

    private static void PrintWarnings(IReadOnlyList<V07Diagnostic> warnings)
    {
        foreach (var w in warnings)
        {
            var loc = w.Span is { } s ? $"{w.SourceName}:{s.Start.Line}:{s.Start.Column}" : w.SourceName;
            Console.Error.WriteLine($"{loc}: warning {w.Code}: {w.Message}");
        }
    }

    private static void PrintErrors(IReadOnlyList<V07Diagnostic> errors)
    {
        foreach (var e in errors)
        {
            var loc = e.Span is { } s ? $"{e.SourceName}:{s.Start.Line}:{s.Start.Column}" : e.SourceName;
            Console.Error.WriteLine($"{loc}: {e.Stage} {e.Code}: {e.Message}");
        }
    }

    private static IEnumerable<string> SearchRoots(string projectDir)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var start in new[] { Environment.CurrentDirectory, projectDir, AppContext.BaseDirectory })
        {
            var dir = Path.GetFullPath(start);
            for (int depth = 0; depth < 8 && !string.IsNullOrEmpty(dir); depth++)
            {
                if (seen.Add(dir)) yield return dir;
                var parent = Path.GetDirectoryName(dir);
                if (parent == dir) break;
                dir = parent;
            }
        }
    }

    private static string? FindRuntimeBinary(string projectDir)
    {
        var env = Environment.GetEnvironmentVariable("NOPEN_RUNTIME_BIN");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env))
            return Path.GetFullPath(env);

        var exeName = OperatingSystem.IsWindows() ? "nopen-runtime.exe" : "nopen-runtime";
        foreach (var root in SearchRoots(projectDir))
        {
            foreach (var rel in new[]
            {
                Path.Combine("Runtime", "build", exeName),
                Path.Combine("build", "runtime", exeName),
                Path.Combine("build", "runtime", "Release", exeName)
            })
            {
                var candidate = Path.Combine(root, rel);
                if (File.Exists(candidate)) return candidate;
            }
        }
        return null;
    }

    private static string? FindStdNativeLibrary(string runtimeBin, string projectDir)
    {
        var env = Environment.GetEnvironmentVariable("NOPEN_STD_NATIVE_LIB");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env))
            return Path.GetFullPath(env);

        var libName = OperatingSystem.IsWindows() ? "nopen_std_native.dll" : "libnopen_std_native.so";
        var beside = Path.Combine(Path.GetDirectoryName(runtimeBin)!, libName);
        if (File.Exists(beside)) return beside;

        foreach (var root in SearchRoots(projectDir))
        {
            foreach (var rel in new[]
            {
                Path.Combine("Runtime", "build", libName),
                Path.Combine("build", "runtime", libName),
                Path.Combine("build", "runtime", "Release", libName)
            })
            {
                var candidate = Path.Combine(root, rel);
                if (File.Exists(candidate)) return candidate;
            }
        }
        return null;
    }

    private static string? FindStdNativeManifest(string projectDir)
    {
        var env = Environment.GetEnvironmentVariable("NOPEN_STD_NATIVE_MANIFEST");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env))
            return Path.GetFullPath(env);

        foreach (var root in SearchRoots(projectDir))
        {
            var candidate = Path.Combine(root, "Runtime", "fixtures", "std_native.npm2");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }
}
