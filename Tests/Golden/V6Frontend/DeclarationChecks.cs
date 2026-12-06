using System.Diagnostics;
using System.Text;
using Nopen.Compiler.Declarations;
using Nopen.Compiler.Syntax;

internal static class DeclarationChecks
{
    internal static void Run()
    {
        Probe("warmup", "oluştur |Sabit|.", []);
        Probe("250 declarations", Declarations(250), []);
        Probe("500 declarations", Declarations(500), []);
        Probe("32 nested scopes", new string('{', 32) + Declarations(100) + new string('}', 32), []);
        Probe("200 role-like names", string.Concat(Enumerable.Range(0, 200).Select(i => $"oluştur |Ad{i}nın|. ")), []);
        var import = new V6ImportSurface(new string('a', 8192), V6DeclarationKind.Object, "large", [],
            V6DeclarationLocation.Package("probe/provider"));
        var result = Probe("oversized import projection", "", [import], "E_RESOURCE");
        var repeated = Probe("repeated oversized import projection", "", [import], "E_RESOURCE");
        var first = result.Diagnostics.Single();
        var second = repeated.Diagnostics.Single();
        if (result.WorkUnits != repeated.WorkUnits || first.Primary != second.Primary || first.Code != second.Code ||
            result.Scopes.Count != 0 || repeated.Scopes.Count != 0)
            throw new InvalidOperationException("Resource diagnostic or atomic result changed on repeat.");
    }

    private static string Declarations(int count) =>
        string.Concat(Enumerable.Range(0, count).Select(i => $"oluştur |Ad{i}|. "));

    private static V6DeclarationResult Probe(string label, string text, V6ImportSurface[] imports, string? expected = null)
    {
        var input = Lexer.Lex(SourceText.FromUtf8(Encoding.UTF8.GetBytes(text), "probe.ns"), SourceDialect.V60);
        var project = new V6DeclarationInput("probe.ns", false, imports, []);
        var start = GC.GetAllocatedBytesForCurrentThread();
        var timer = Stopwatch.StartNew();
        var result = V6DeclarationGate.Analyze(input, project);
        timer.Stop();
        var allocation = GC.GetAllocatedBytesForCurrentThread() - start;
        if (result.Diagnostics.Select(d => d.Code).SingleOrDefault() != expected)
            throw new InvalidOperationException($"Unexpected probe output for {label}.");
        Console.WriteLine($"{label}: {expected ?? "OK"}, {result.WorkUnits}/{result.WorkLimit} work units, " +
            $"{timer.Elapsed.TotalMilliseconds:F2} ms, {allocation} thread allocation bytes");
        return result;
    }
}
