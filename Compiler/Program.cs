using System.Text;
using Nopen.Compiler.Binding;
using Nopen.Compiler.Declarations;
using Nopen.Compiler.Emission;
using Nopen.Compiler.Syntax;

namespace Nopen.Compiler;

internal static class Program
{
    private const string Version = "0.0.0-foundation";

    private static int Main(string[] args)
    {
        if (args is ["--version"])
        {
            Console.WriteLine($"Nopen Compiler {Version}");
            return 0;
        }

        if (args is ["compile", _, "-o", _] or ["compile", _, "-o", _, "--module", _])
            return Compile(args[1], args[3], args.Length == 6 ? args[5] : "main");

        Console.Error.WriteLine("Usage: nopen --version | nopen compile <source.ns> -o <output.app> [--module <name>]");
        return 2;
    }

    private static int Compile(string input, string output, string requestedModule)
    {
        string? temporary = null;
        var sourceName = Path.GetFileName(input);
        try
        {
            input = Path.GetFullPath(input);
            output = Path.GetFullPath(output);
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (!string.Equals(Path.GetExtension(output), ".app", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(input, output, comparison))
            {
                Console.Error.WriteLine("E_USAGE: Output must be an .app path distinct from the source path.");
                return 2;
            }

            var moduleName = ModuleName(requestedModule);
            if (moduleName is null)
            {
                Console.Error.WriteLine("E_USAGE: Module name must be a single v6 identifier.");
                return 2;
            }

            var source = SourceText.FromUtf8(File.ReadAllBytes(input), sourceName);
            var project = new V6DeclarationInput(moduleName, NtMode: false, [], []);
            var result = V6Binder.Bind(source, new(project, [], []) { DenyUnlistedCapabilities = true });
            if (result.Diagnostics.Count != 0)
            {
                foreach (var diagnostic in result.Diagnostics)
                    Report(diagnostic.Location.SourceId ?? sourceName, diagnostic.Location.Span,
                        diagnostic.Stage, diagnostic.Code, diagnostic.Message);
                return 1;
            }

            // The lexer stream is used only for original Tut token and EOF source mapping.
            var program = AppLowering.Lower(result, Lexer.Lex(source, SourceDialect.V60));
            var path = Path.Combine(Path.GetDirectoryName(output)!, $".nopen-{Guid.NewGuid():N}.tmp");
            using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                temporary = path;
                AppEmitter.Write(stream, program, source, moduleName);
            }
            File.Move(temporary, output, overwrite: true);
            temporary = null;
            return 0;
        }
        catch (SourceException error)
        {
            var diagnostic = error.Diagnostic;
            Report(diagnostic.SourceName, diagnostic.Span, "source", diagnostic.Code, diagnostic.Message);
            return 1;
        }
        catch (EmissionException error)
        {
            Report(sourceName, error.Span, "emit", error.Code, error.Message);
            return 1;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Console.Error.WriteLine($"E_IO: {error.Message}");
            return 1;
        }
        finally
        {
            if (temporary is not null)
            {
                try { File.Delete(temporary); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    Console.Error.WriteLine($"E_IO: {error.Message}");
                }
            }
        }
    }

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
        catch (Exception error) when (error is SourceException or EncoderFallbackException)
        {
            return null;
        }
    }

    private static void Report(string sourceName, SourceSpan? span, string stage, string code, string message)
    {
        var location = span is { } extent ? $"{sourceName}:{extent.Start.Line}:{extent.Start.Column}" : sourceName;
        Console.Error.WriteLine($"{location}: {stage} {code}: {message}");
    }
}
