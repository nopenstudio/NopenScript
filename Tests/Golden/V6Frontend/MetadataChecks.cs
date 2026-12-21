using System.Diagnostics;
using Nopen.Compiler.Declarations;
using Nopen.Compiler.Syntax;

internal static class MetadataChecks
{
    internal static void Measure()
    {
        VerifyPublicSourceMap();
        var large = new string('x', 1_000_000);
        var origin = V6DeclarationLocation.Package("provider/export");
        var warmup = Input([Import("Arab", "same", origin), Import("Araba", "same", origin)]);
        Probe("warmup short identity", "", warmup, "E_OPERATOR_CONFLICT");
        var bad = V6DeclarationLocation.Source("probe.ns", new(new(-9, 0, 0), new(-4, 0, 0)));
        var malformed = Input([Import("Arab", "same", bad), Import("Araba", "same", origin)]);
        Probe("malformed conflicting locator", "", malformed, "invalid-input");
        var longIdentity = Input([Import("Arab", large, origin), Import("Araba", large, origin)]);
        var first = Probe("1M-code-unit identity", "", longIdentity, "E_RESOURCE")!;
        var second = Probe("1M-code-unit identity repeated", "", longIdentity, "E_RESOURCE")!;
        if (first.WorkUnits != second.WorkUnits || first.WorkLimit != 12288 ||
            second.WorkLimit != first.WorkLimit || first.Scopes.Count != 0 || second.Scopes.Count != 0 ||
            first.Diagnostics.Single().Primary != second.Diagnostics.Single().Primary ||
            first.Diagnostics.Single().Message != second.Diagnostics.Single().Message)
            throw new InvalidOperationException("Resource repetition changed the diagnostic, work ceiling or scope publication.");

        Probe("1M-code-unit module", "", Input([], large), "E_RESOURCE");
        Probe("1M-code-unit package locator", "", Input([Import("Arab", "short", V6DeclarationLocation.Package(large))]),
            "E_RESOURCE");
        var external = V6DeclarationLocation.TrustedExternalSource(large,
            new(new(0, 1, 1), new(1, 1, 2)), "provider/known-map");
        Probe("1M-code-unit source locator", "", Input([Import("Arab", "short", external)]), "E_RESOURCE");
        Probe("1M-code-unit owner segment", "", Input([
            new("Arab", V6DeclarationKind.Object, "short", [large], origin)]), "E_RESOURCE");
        var largeOutputIdentity = new string('x', 100_000);
        var beforeOutput = Input([Import("Arab", largeOutputIdentity, origin), Import("Araba", largeOutputIdentity, origin)]);
        var refusedOutput = Probe("100,000-code-unit identities at publication", "", beforeOutput, "E_RESOURCE")!;
        if (refusedOutput.WorkUnits <= 9000 || refusedOutput.Scopes.Count != 0)
            throw new InvalidOperationException("Length was not charged again at scope publication.");

        var deferred = V6DeclarationLocation.TrustedExternalSource("external.ns",
            new(new(0, 1, 1), new(1, 1, 2)), large);
        Probe("1M-code-unit provider provenance", "", Input([Import("Arab", "short", deferred)]), "E_RESOURCE");
        var sourceIdResult = Probe("1M-code-unit current source identifier", "", Input([]), "E_RESOURCE", large)!;
        if (sourceIdResult.WorkUnits != 0 ||
            sourceIdResult.Diagnostics.Single().Primary != V6DeclarationLocation.Package("nopen:v6.0/declaration-budget"))
            throw new InvalidOperationException("The budget rejection accessed an unverified source locator.");
        var local = V6DeclarationLocation.Source("probe.ns", new(new(0, 1, 1), new(1, 1, 2)));
        Probe("400,000-byte local line index", new string(' ', 400_000),
            Input([Import("Arab", "short", local)]), "E_RESOURCE");
        var interior = V6DeclarationLocation.Source("probe.ns",
            new(new(131070, 1, 131071), new(131071, 1, 131072)));
        Probe("131,072-byte local interior prefix", new string(' ', 131072),
            Input([Import("Arab", "short", interior), Import("Araba", "short", interior)]), "E_RESOURCE");
    }

    private static void VerifyPublicSourceMap()
    {
        // Public legacy mapping retains both byte positions inside CRLF.
        // The metadata-only lookup applies the stricter whole-newline boundary.
        var source = SourceText.FromUtf8(System.Text.Encoding.UTF8.GetBytes("\uFEFF𐐀.\r\nÜ.\rZ."));
        var positions = new SourcePosition[]
        {
            new(0, 1, 1), new(3, 1, 1), new(7, 1, 2), new(8, 1, 3),
            new(9, 1, 3), new(10, 2, 1), new(12, 2, 2), new(13, 2, 3),
            new(14, 3, 1), new(16, 3, 3),
        };
        foreach (var expected in positions)
            if (source.GetPosition(expected.ByteOffset) != expected)
                throw new InvalidOperationException("The legacy public source position changed.");
        foreach (var token in Lexer.Lex(source, SourceDialect.V051).Tokens)
            if (source.GetPosition(token.Span.Start.ByteOffset) != token.Span.Start ||
                source.GetPosition(token.Span.End.ByteOffset) != token.Span.End)
                throw new InvalidOperationException("The legacy token/source map diverged.");
        foreach (var invalid in new[] { -1, 1, 2, 4, 5, 6, 11, 17 })
        {
            try { source.GetPosition(invalid); }
            catch (ArgumentException) { continue; }
            throw new InvalidOperationException("The public source map accepted an invalid byte boundary.");
        }
        try { SourceText.FromUtf8([0x41, 0x0d, 0x0a, 0xe2, 0x82]); }
        catch (SourceException error) when (error.Diagnostic.Code == "E_UTF8" &&
            error.Diagnostic.Span == new SourceSpan(new(3, 2, 1), new(5, 2, 1)))
        {
            Console.WriteLine("legacy public GetPosition: PASS BOM/CRLF/scalar/EOF/invalid UTF-8 positions");
            return;
        }
        throw new InvalidOperationException("The public malformed UTF-8 source position changed.");
    }

    private static V6ImportSurface Import(string name, string entity, V6DeclarationLocation origin) =>
        new(name, V6DeclarationKind.Object, entity, [], origin);

    private static V6DeclarationInput Input(V6ImportSurface[] imports, string module = "probe.ns") =>
        new(module, false, imports, []);

    private static V6DeclarationResult? Probe(string label, string source, V6DeclarationInput project, string expected,
        string sourceId = "probe.ns")
    {
        var input = Lexer.Lex(SourceText.FromUtf8(System.Text.Encoding.UTF8.GetBytes(source), sourceId), SourceDialect.V60);
        var t = Stopwatch.StartNew();
        var alloc = GC.GetAllocatedBytesForCurrentThread();
        V6DeclarationResult? result = null;
        string? rejection = null;
        try { result = V6DeclarationGate.Analyze(input, project); }
        catch (ArgumentException error) { rejection = error.ParamName; }
        var measured = GC.GetAllocatedBytesForCurrentThread() - alloc;
        t.Stop();
        var diagnostic = result?.Diagnostics.SingleOrDefault();
        var status = result is null ? "invalid-input" : diagnostic?.Code ?? "OK";
        if (status != expected)
            throw new InvalidOperationException($"{label}: got {status}, expected {expected}");
        Console.WriteLine($"{label}: {status}; {result?.WorkUnits}/{result?.WorkLimit} units; " +
            $"{t.Elapsed.TotalMilliseconds:F3} ms; {measured} allocated bytes; " +
            $"{diagnostic?.Primary}; related={diagnostic?.Related.FirstOrDefault()?.Location}; field={rejection}");
        return result;
    }
}
