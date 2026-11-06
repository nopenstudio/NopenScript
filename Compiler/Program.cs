namespace Nopen.Compiler;

internal static class Program
{
    private const string Version = "0.0.0-foundation";

    private static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--version")
        {
            Console.WriteLine($"Nopen Compiler {Version}");
            return 0;
        }

        Console.Error.WriteLine(
            "Nopen Compiler foundation: only --version is supported.");
        return 2;
    }
}
