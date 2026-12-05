using System.Diagnostics;
using System.Globalization;
using System.Text;
using Nopen.Compiler.Syntax;

internal static class ScaleBenchmark
{
    public static int Run(string[] args)
    {
        if (args.Length != 4 || !int.TryParse(args[3], out var size) || size is not (1 or 2 or 4 or 8))
        {
            Console.Error.WriteLine("--scale <scan|full|map> <ascii|unicode|malformed|line> <1|2|4|8 MiB>");
            return 2;
        }

        var mode = args[1];
        var shape = args[2];
        if (mode == "map")
            return shape == "line" ? RunMap(size) : 2;
        if (mode is not ("scan" or "full"))
            return 2;
        var unit = shape switch
        {
            "ascii" => "Olustur |Konsol Paneli|. Panel_2,3_. Ekran'dan 0x14a yazdir. \"escape\\n\\\"x\" // proof\r\n",
            "unicode" => "Oluştur |Gu\u0308ç Paneli|. Panel₂. Ekran’dan 0x14e yazdır. \"🌱\\n\\\"ş\" // kanıt\r\n",
            "malformed" => "Oluştur |Gu\u0308ç Paneli|. Panel₂. Ekran’dan 0x14e yazdır. \"🌱\\n\\\"ş\" // kanıt\r\n",
            _ => null,
        };
        if (unit is null)
            return 2;

        var sizeBytes = size * 1024 * 1024;
        var input = MakeInput(sizeBytes, unit, shape == "malformed");
        var warm = MakeInput(32 * 1024, unit, shape == "malformed");
        var prepared = mode == "scan" ? SourceText.FromUtf8(input) : null;
        var warmSource = mode == "scan" ? SourceText.FromUtf8(warm) : null;
        for (var i = 0; i < 3; i++)
            Measure(warm, warmSource, shape);
        var runs = new (double Milliseconds, long ManagedBytes, int Tokens)[3];
        for (var i = 0; i < runs.Length; i++)
        {
            GC.Collect();
            var before = GC.GetAllocatedBytesForCurrentThread();
            var start = Stopwatch.GetTimestamp();
            var count = Measure(input, prepared, shape);
            runs[i] = (Stopwatch.GetElapsedTime(start).TotalMilliseconds,
                GC.GetAllocatedBytesForCurrentThread() - before, count);
        }

        var elapsed = runs.Select(r => r.Milliseconds).Order().ElementAt(1);
        var managed = runs.Select(r => r.ManagedBytes).Order().ElementAt(1);
        using var process = Process.GetCurrentProcess();
        Console.WriteLine(FormattableString.Invariant(
            $"{mode,-4} {shape,-9} {sizeBytes,8} B {runs[0].Tokens,8} tokens median {elapsed,8:F2} ms {managed,11} managed B peak-RSS {process.PeakWorkingSet64} B"));
        return 0;
    }

    private static byte[] MakeInput(int length, string unit, bool malformed)
    {
        var input = new byte[length];
        var pattern = Encoding.UTF8.GetBytes(unit);
        var end = length - (malformed ? 2 : 0);
        var offset = 0;
        while (offset + pattern.Length <= end)
        {
            pattern.CopyTo(input.AsSpan(offset));
            offset += pattern.Length;
        }
        input.AsSpan(offset, end - offset).Fill((byte)' ');
        if (malformed)
        {
            input[^2] = (byte)'"';
            input[^1] = (byte)'a';
        }
        return input;
    }

    private static int Measure(byte[] input, SourceText? source, string shape)
    {
        var count = 0;
        try
        {
            if (source is null)
                count = Lexer.Lex(SourceText.FromUtf8(input)).Tokens.Length - 1;
            else
            {
                var lexer = new Lexer(source);
                while (lexer.ReadNext().Kind != TokenKind.EndOfFile)
                    count++;
            }
        }
        catch (SourceException e) when (shape == "malformed")
        {
            if (e.Diagnostic.Code != "E_LITERAL" || e.Diagnostic.Span.Start.ByteOffset != input.Length - 2 ||
                e.Diagnostic.Span.ByteLength != 2)
                throw new InvalidOperationException("Benchmark malformed EOF oracle failed.", e);
            // Batch Lex stops without returning the prefix tokens.
            return source is null ? -1 : count;
        }
        if (shape == "malformed")
            throw new InvalidOperationException("Benchmark accepted malformed EOF.");
        return count;
    }

    private static int RunMap(int size)
    {
        var length = size * 1024 * 1024;
        var input = new byte[length];
        input.AsSpan().Fill((byte)'A');
        var source = SourceText.FromUtf8(input);
        _ = source.GetPosition(0);
        var rng = new Random(602411);
        const int queries = 128;
        var offsets = new int[queries];
        for (var i = 0; i < queries; i++)
            offsets[i] = rng.Next(length);

        var start = Stopwatch.GetTimestamp();
        foreach (var offset in offsets)
            if (source.GetPosition(offset) != new SourcePosition(offset, 1, offset + 1))
                throw new InvalidOperationException("Random source-map position mismatch.");
        var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"map  line      {length,8} B {queries} seeded queries {elapsed,8:F2} ms (line table ready)"));
        return 0;
    }
}
