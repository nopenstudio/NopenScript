using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Nopen.Compiler.Binding;
using Nopen.Compiler.Emission;
using Nopen.Compiler.Syntax;
using Nopen.Compiler.V07;

namespace Nopen.Compiler;

internal sealed class ProjectManifest
{
    public string Name { get; set; } = "app";
    public string Lang { get; set; } = "v0.7";
    public string Entry { get; set; } = "src/main.ns";
    public string LibsDir { get; set; } = "libs";
    public string AssetsDir { get; set; } = "assets";
    public string OutDir { get; set; } = "build";
    public List<string> Policies { get; set; } = [];
}

internal sealed record BuiltProject(
    string ProjectDir,
    ProjectManifest Manifest,
    string AppPath,
    IReadOnlyList<string> LibOutputs,
    bool UsesStdNative);

/// <summary>
/// One-command NopenScript project CLI (`new`, `build`, `run`) using Nopen Editor-compatible
/// `nopen.project.json`. Preserves legacy `plan/build <project.xml>` 100%.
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
        if (string.IsNullOrWhiteSpace(projectName))
        {
            Console.Error.WriteLine("E_USAGE: Invalid project name.");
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
            Lang = "v0.7",
            Entry = "src/main.ns",
            LibsDir = "libs",
            AssetsDir = "assets",
            OutDir = "build",
            Policies = []
        };
        File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest, PrettyJson) + "\n", new UTF8Encoding(false));

        const string starterSource = """
            // NopenScript v0.7 başlangıç projesi
            oluştur |Topla|: Tam Sayı a, Tam Sayı b {
                (a + b) tut.
            }

            oluştur |Sayac|: 10.
            Toplam Puan: Topla(Sayac'ın değeri, 32).
            Toplam Puan tut.
            "Merhaba NopenScript v0.7" tut.
            """;
        var entryPath = Path.Combine(targetDir, "src", "main.ns");
        File.WriteAllText(entryPath, starterSource.Replace("\r\n", "\n") + "\n", new UTF8Encoding(false));

        Console.WriteLine(JsonSerializer.Serialize(new
        {
            project = projectName,
            directory = targetDir,
            manifest = manifestPath,
            entry = entryPath
        }, CompactJson));
        return 0;
    }

    internal static int BuildCommand(string[] args, bool printSummary = true)
    {
        if (args.Length > 2)
        {
            Console.Error.WriteLine("E_USAGE: Usage: nopen build [project_dir | nopen.project.json]");
            return 2;
        }
        var target = args.Length == 2 ? args[1] : ".";
        var (ok, built, errorCode) = BuildInternal(target, quiet: !printSummary);
        if (!ok || built is null)
            return errorCode;
        if (printSummary)
        {
            var appBytes = File.ReadAllBytes(built.AppPath);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                project = built.Manifest.Name,
                lang = built.Manifest.Lang,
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
        if (args.Length > 2)
        {
            Console.Error.WriteLine("E_USAGE: Usage: nopen run [project_dir | nopen.project.json]");
            return 2;
        }
        var target = args.Length == 2 ? args[1] : ".";
        var (ok, built, errorCode) = BuildInternal(target, quiet: true);
        if (!ok || built is null)
            return errorCode;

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

        foreach (var pol in built.Manifest.Policies)
        {
            if (string.IsNullOrWhiteSpace(pol)) continue;
            psi.ArgumentList.Add("--allow-policy");
            psi.ArgumentList.Add(pol.Trim());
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

    private static (bool Ok, BuiltProject? Built, int ExitCode) BuildInternal(string target, bool quiet)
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

        var projectDir = Path.GetDirectoryName(manifestPath)!;
        var lang = NormalizeLang(manifest.Lang);
        if (lang is null)
        {
            Console.Error.WriteLine($"E_USAGE: Unsupported manifest lang '{manifest.Lang}'. Expected v0.7 or v6.0.");
            return (false, null, 2);
        }

        var entryPath = Path.GetFullPath(Path.Combine(projectDir, manifest.Entry));
        var libsDir = Path.GetFullPath(Path.Combine(projectDir, manifest.LibsDir));
        var outDir = Path.GetFullPath(Path.Combine(projectDir, manifest.OutDir));
        Directory.CreateDirectory(outDir);

        if (!File.Exists(entryPath))
        {
            Console.Error.WriteLine($"E_IO: Entry source file not found: '{entryPath}'.");
            return (false, null, 1);
        }

        var libOutputs = new List<string>();
        var entryImports = new List<ImportSelection>();

        // 1. Compile all .ns/.ns7 library files in libsDir -> outDir/<stem>.nbl
        if (Directory.Exists(libsDir))
        {
            var libFiles = Directory.EnumerateFiles(libsDir, "*.ns", SearchOption.TopDirectoryOnly)
                .Concat(Directory.EnumerateFiles(libsDir, "*.ns7", SearchOption.TopDirectoryOnly))
                .OrderBy(p => Path.GetFileName(p), StringComparer.Ordinal)
                .ToArray();

            foreach (var libFile in libFiles)
            {
                var stem = Path.GetFileNameWithoutExtension(libFile);
                var modName = SanitizeModuleName(stem);
                var libBytes = File.ReadAllBytes(libFile);
                var libSrc = SourceText.FromUtf8(libBytes, Path.GetFileName(libFile));
                var libAst = V07Parser.Parse(libSrc);
                var exportNames = libAst.Statements
                    .OfType<V07CallableDeclStmt>()
                    .Where(fn => !fn.IsInnerVerb)
                    .Select(fn => (fn.RawName, fn.CanonicalName))
                    .ToArray();
                if (exportNames.Length == 0)
                    continue;

                var exportSet = exportNames.Select(e => e.CanonicalName).ToHashSet(StringComparer.Ordinal);
                var libProviders = CompilationProviders.Resolve(modName, libOutputs, [], entryImports);
                var compiledLib = V07Compiler.Compile(libSrc, modName, libProviders, exportSet, optimize: true);
                PrintWarnings(compiledLib.Warnings);
                if (compiledLib.Errors.Count != 0)
                {
                    PrintErrors(compiledLib.Errors);
                    return (false, null, 1);
                }

                var nblPath = Path.Combine(outDir, modName + ".nbl");
                WriteAtomic(nblPath, stream => AppEmitter.Write(stream, compiledLib.Program!, libSrc, modName));
                libOutputs.Add(nblPath);

                foreach (var (rawName, canonName) in exportNames)
                    entryImports.Add(new ImportSelection(1, rawName, modName, canonName));
            }
        }

        // 2. Inspect entry source for optional std_native (demo) imports & host policy refs
        var entryBytes = File.ReadAllBytes(entryPath);
        var entrySrc = SourceText.FromUtf8(entryBytes, Path.GetFileName(entryPath));
        var nativeManifests = new List<string>();
        var hostRefs = new List<HostRefSelection>();
        bool usesStdNative = false;

        if (lang == "v0.7")
        {
            var usedNatives = DetectStdNativeImports(entrySrc, entryImports);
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

            foreach (var pol in manifest.Policies)
            {
                if (TryParseConsolePolicy(pol, out var hostRef))
                    hostRefs.Add(hostRef);
            }
        }

        // 3. Compile entry source -> outDir/<projectModule>.app
        var appModule = SanitizeModuleName(manifest.Name);
        var appPath = Path.Combine(outDir, appModule + ".app");
        var providers = CompilationProviders.Resolve(appModule, libOutputs, nativeManifests, entryImports,
            hostRefSelections: hostRefs);

        if (lang == "v0.7")
        {
            var compiled = V07Compiler.Compile(entrySrc, appModule, providers, exports: null, optimize: true);
            PrintWarnings(compiled.Warnings);
            if (compiled.Errors.Count != 0)
            {
                PrintErrors(compiled.Errors);
                return (false, null, 1);
            }
            WriteAtomic(appPath, stream => AppEmitter.Write(stream, compiled.Program!, entrySrc, appModule));
        }
        else
        {
            LexedSource? retained = null;
            var bound = V6Binder.BindCompilation(entrySrc, providers.Project, providers.Hosts, t => retained = t);
            if (bound.Diagnostics.Count != 0)
            {
                foreach (var d in bound.Diagnostics)
                    Console.Error.WriteLine($"{entrySrc.Name}: {d.Stage} {d.Code}: {d.Message}");
                return (false, null, 1);
            }
            var ir = AppLowering.Lower(bound, retained!, providers.Imports, exports: null, optimize: true,
                providers.Globals, providers.Policies);
            WriteAtomic(appPath, stream => AppEmitter.Write(stream, ir, entrySrc, appModule));
        }

        _ = quiet;
        return (true, new BuiltProject(projectDir, manifest, appPath, libOutputs, usesStdNative), 0);
    }

    private static List<ImportSelection> DetectStdNativeImports(SourceText source, List<ImportSelection> existing)
    {
        var result = new List<ImportSelection>();
        var existingLocals = existing.Select(i => i.Local.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        var tokens = V07Lexer.Lex(source);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 0; i < tokens.Length; i++)
        {
            if (tokens[i].Kind != V07TokenKind.Identifier || tokens[i].Canonical is not { } w) continue;
            if (w == "yazdır" && !existingLocals.Contains("yazdır") && seen.Add("yazdır"))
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
            hostRef = new HostRefSelection("Konsol", "sys", "konsol", (V6Rights)mask, new IrType(9, "konsol", "sys"));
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

    private static string? NormalizeLang(string? raw) => (raw ?? "v0.7").Trim().ToLowerInvariant() switch
    {
        "v0.7" or "0.7" => "v0.7",
        "v6.0" or "6.0" => "v6.0",
        _ => null
    };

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
