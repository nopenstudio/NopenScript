using System.Diagnostics;
using System.Globalization;
using System.Text;
using Nopen.Compiler.Syntax;

static void Eq<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new InvalidOperationException($"Expected <{expected}>; got <{actual}>.");
}

static LexedSource Lex(string source) => Lexer.Lex(SourceText.FromUtf8(Encoding.UTF8.GetBytes(source)));
static void Kinds(LexedSource source, params TokenKind[] expected) =>
    Eq(string.Join(',', expected.Append(TokenKind.EndOfFile)), string.Join(',', source.Tokens.Select(t => t.Kind)));
static string Raw(LexedSource source, int i) => source.Source.GetText(source.Tokens[i].Span);
static void Diagnostic(string error, int offset, Action read, int? width = null)
{
    try { read(); }
    catch (SourceException e)
    {
        Eq(error, e.Diagnostic.Code);
        Eq(offset, e.Diagnostic.Span.Start.ByteOffset);
        if (width.HasValue)
            Eq(width.Value, e.Diagnostic.Span.ByteLength);
        return;
    }
    throw new InvalidOperationException($"Missing {error}.");
}

if (args.Length > 0 && args[0] == "--scale")
    return ScaleBenchmark.Run(args);

var tests = new (string Name, Action Run)[]
{
    ("literal types and distinct payloads", () =>
    {
        var r = Lex("10 11 0x0a 1.5 'x' \"x\".");
        Kinds(r, TokenKind.IntegerLiteral, TokenKind.IntegerLiteral, TokenKind.ByteLiteral,
            TokenKind.DecimalLiteral, TokenKind.CharacterLiteral, TokenKind.TextLiteral, TokenKind.Dot);
        Eq("10", new LiteralSyntax(r.Source, r.Tokens[0]).RawText);
        Eq("11", new LiteralSyntax(r.Source, r.Tokens[1]).RawText);
        var a = Lex("10"); var b = Lex("11");
        Eq(false, new LiteralSyntax(a.Source, a.Tokens[0]) == new LiteralSyntax(b.Source, b.Tokens[0]));
        Eq(LiteralKind.Byte, r.Tokens[2].Literal!.Value.Kind);
        Eq(LiteralKind.Decimal, r.Tokens[3].Literal!.Value.Kind);
        Eq(new LiteralLexeme(LiteralKind.Character, "x"), r.Tokens[4].Literal!.Value);
        Eq(new LiteralLexeme(LiteralKind.Text, "x"), r.Tokens[5].Literal!.Value);
        Eq("0x0a", Raw(r, 2));
    }),
    ("raw UTF-8, NFC, Turkish case and Unicode 15 repertoire", () =>
    {
        var r = Lex("Gu\u0308ç GÜÇ I İ i ı I\u0307 𐐀");
        Eq("15.0.0", Lexer.UnicodeVersion);
        Eq("güç,güç,ı,i,i,ı,i,𐐨", string.Join(',', r.Tokens.Take(8).Select(t => t.CanonicalName)));
        Eq("Gu\u0308ç", Raw(r, 0));
        Diagnostic("E_TAG", 0, () => Lex("\U0002EBF0"), 4);
    }),
    ("canonicalization is culture-independent", () =>
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            var expected = Lex("I, İ. GÜÇ, 1.25.");
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            var actual = Lex("I, İ. GÜÇ, 1.25.");
            Eq(true, expected.Tokens.SequenceEqual(actual.Tokens));
        }
        finally { CultureInfo.CurrentCulture = original; }
    }),
    ("Macro Name lexeme and malformed boundaries", () =>
    {
        var r = Lex("Oluştur |Konsol\t  Paneli|.");
        Kinds(r, TokenKind.Keyword, TokenKind.MacroName, TokenKind.Dot);
        Eq("konsol paneli", r.Tokens[1].CanonicalName);
        Eq("|Konsol\t  Paneli|", Raw(r, 1));
        foreach (var invalid in new[] { "||", "| İç |", "|İç\nAd|", "|i_1|", "|A₁|", "|A" })
            Diagnostic("E_TAG", 0, () => Lex(invalid));
    }),
    ("dot, decimal, ordinal and qualified-name boundaries", () =>
    {
        var r = Lex("1.5. 1. Parametreyi. Konsol.Kayıt. Yenile. Kapat.");
        Kinds(r, TokenKind.DecimalLiteral, TokenKind.Dot,
            TokenKind.IntegerLiteral, TokenKind.Dot, TokenKind.Identifier, TokenKind.Dot,
            TokenKind.Identifier, TokenKind.Dot, TokenKind.Identifier, TokenKind.Dot,
            TokenKind.Identifier, TokenKind.Dot, TokenKind.Identifier, TokenKind.Dot);
        Eq("parametreyi", r.Tokens[4].CanonicalName);
        Eq(r.Tokens[6].Span.End, r.Tokens[7].Span.Start);
        Eq(r.Tokens[7].Span.End, r.Tokens[8].Span.Start);
    }),
    ("apostrophe and explicit-call spellings remain lexical", () =>
    {
        var r = Lex("F'mek F’mak Fmek Ekran'dan 'A' Panel'e");
        Kinds(r, TokenKind.Identifier, TokenKind.Apostrophe, TokenKind.Identifier,
            TokenKind.Identifier, TokenKind.Apostrophe, TokenKind.Identifier, TokenKind.Identifier,
            TokenKind.Identifier, TokenKind.Apostrophe, TokenKind.Identifier, TokenKind.CharacterLiteral,
            TokenKind.Identifier, TokenKind.Apostrophe, TokenKind.Identifier);
        Eq("fmek", r.Tokens[6].CanonicalName);
        Eq("’", Raw(r, 4));
        Diagnostic("E_TAG", 5, () => Lex("Panel''in."));
        Diagnostic("E_TAG", 5, () => Lex("Panel'"));
    }),
    ("Unicode versus ASCII subscripts and unsigned magnitude", () =>
    {
        var r = Lex("-9223372036854775808_1_. A₁₉ A_i+1_ A_2,3,4_.");
        Kinds(r, TokenKind.Minus, TokenKind.IntegerLiteral, TokenKind.Underscore,
            TokenKind.IntegerLiteral, TokenKind.Underscore, TokenKind.Dot,
            TokenKind.Identifier, TokenKind.SubscriptDigits,
            TokenKind.Identifier, TokenKind.Underscore, TokenKind.Identifier, TokenKind.Plus,
            TokenKind.IntegerLiteral, TokenKind.Underscore,
            TokenKind.Identifier, TokenKind.Underscore, TokenKind.IntegerLiteral, TokenKind.Comma,
            TokenKind.IntegerLiteral, TokenKind.Comma, TokenKind.IntegerLiteral, TokenKind.Underscore, TokenKind.Dot);
        Eq("9223372036854775808", Raw(r, 1));
        Eq("₁₉", Raw(r, 7));
        Eq(6, r.Tokens[7].Span.ByteLength);
    }),
    ("list, block and grouping delimiters; legacy semicolon rejected", () =>
    {
        Kinds(Lex("[] {} () A(1) A[1] >> << +-* / = : ,"),
            TokenKind.LeftBracket, TokenKind.RightBracket, TokenKind.LeftBrace, TokenKind.RightBrace,
            TokenKind.LeftParen, TokenKind.RightParen, TokenKind.Identifier, TokenKind.LeftParen,
            TokenKind.IntegerLiteral, TokenKind.RightParen, TokenKind.Identifier, TokenKind.LeftBracket,
            TokenKind.IntegerLiteral, TokenKind.RightBracket, TokenKind.ShiftRight, TokenKind.ShiftLeft,
            TokenKind.Plus, TokenKind.Minus, TokenKind.Star, TokenKind.Slash, TokenKind.Equals,
            TokenKind.Colon, TokenKind.Comma);
        Diagnostic("E_TAG", 1, () => Lex("1;"), 1);
    }),
    ("strict UTF-8 and original byte failure", () =>
    {
        Diagnostic("E_UTF8", 0, () => SourceText.FromUtf8([0xc0, 0x80]), 1);
        Diagnostic("E_UTF8", 1, () => SourceText.FromUtf8([0x41, 0xe2, 0x82]), 2);
        Diagnostic("E_UTF8", 0, () => SourceText.FromUtf8([0xed, 0xa0, 0x80]));
        try { SourceText.FromUtf8([0xef, 0xbb, 0xbf, 13, 10, 65, 255], "bad.ns"); }
        catch (SourceException e)
        {
            Eq("bad.ns", e.Diagnostic.SourceName);
            Eq(new SourcePosition(6, 2, 2), e.Diagnostic.Span.Start);
            return;
        }
        throw new InvalidOperationException("Invalid UTF-8 accepted.");
    }),
    ("BOM, CRLF, supplementary scalars and lazy source map", () =>
    {
        var input = Encoding.UTF8.GetBytes("\uFEFF// ç\r\n𐐀. \"🌱\".\rZ.\n");
        var source = SourceText.FromUtf8(input);
        Array.Clear(input);
        var r = Lexer.Lex(source);
        Eq(new SourcePosition(10, 2, 1), r.Tokens[0].Span.Start);
        Eq(new SourcePosition(14, 2, 2), r.Tokens[0].Span.End);
        Eq(new SourcePosition(16, 2, 4), r.Tokens[2].Span.Start);
        Eq(new SourcePosition(22, 2, 7), r.Tokens[2].Span.End);
        Eq(new SourcePosition(24, 3, 1), r.Tokens[4].Span.Start);
        Eq(new SourcePosition(27, 4, 1), r.Tokens[^1].Span.Start);
        foreach (var token in r.Tokens)
        {
            Eq(token.Span.Start, source.GetPosition(token.Span.Start.ByteOffset));
            Eq(token.Span.End, source.GetPosition(token.Span.End.ByteOffset));
        }
        Eq("𐐀", Raw(r, 0));
    }),
    ("distinct operator spans and EOF replay", () =>
    {
        var source = SourceText.FromUtf8("1 / 1. 1 / 0."u8);
        var lexer = new Lexer(source);
        SyntaxToken current;
        var slashes = new List<SourcePosition>();
        do
        {
            current = lexer.ReadNext();
            if (current.Kind == TokenKind.Slash)
                slashes.Add(current.Span.Start);
        }
        while (current.Kind != TokenKind.EndOfFile);
        Eq(new SourcePosition(2, 1, 3), slashes[0]);
        Eq(new SourcePosition(9, 1, 10), slashes[1]);
        Eq(current, lexer.ReadNext());
    }),
    ("NUL is length-aware in literals and diagnosed outside", () =>
    {
        var r = Lex("\"a\0b\" '\0' '🌱' \"a\\n\\\"b\".");
        Eq("a\0b", r.Tokens[0].Literal!.Value.DecodedText);
        Eq("\0", r.Tokens[1].Literal!.Value.DecodedText);
        Eq("🌱", r.Tokens[2].Literal!.Value.DecodedText);
        Eq("a\n\"b", r.Tokens[3].Literal!.Value.DecodedText);
        Diagnostic("E_TAG", 1, () => Lex("a\0."), 1);
        Diagnostic("E_TAG", 3, () => Lex("//a\0"), 1);
    }),
    ("EOF and malformed quotes, escapes and Byte syntax", () =>
    {
        Kinds(Lex(""));
        Kinds(Lex("//comment"));
        Kinds(Lex("\uFEFF"));
        Kinds(Lex("9"), TokenKind.IntegerLiteral);
        foreach (var malformed in new[] { "'ab'", "''", "'x", "\"a", "\"a\n\"", "0x", "0x0", "0xAA3" })
            Diagnostic("E_LITERAL", 0, () => Lex(malformed));
        Diagnostic("E_LITERAL", 2, () => Lex("\"a\\q\""), 2);
    }),
    ("deterministic seeded malformed and lexical corpus", () =>
    {
        var rng = new Random(602411);
        string[] words = ["I", "Gu\u0308ç", "'x'", "\"", "10.5", "𐐀", "0xFF", "'", "[]", "A₁", "\0", "{}", ";"];
        static string Snapshot(byte[] bytes)
        {
            try
            {
                var r = Lexer.Lex(SourceText.FromUtf8(bytes));
                foreach (var t in r.Tokens)
                {
                    Eq(t.Span.Start, r.Source.GetPosition(t.Span.Start.ByteOffset));
                    Eq(t.Span.End, r.Source.GetPosition(t.Span.End.ByteOffset));
                }
                return string.Join('|', r.Tokens);
            }
            catch (SourceException e) { return e.Diagnostic.ToString(); }
        }
        for (var i = 0; i < 800; i++)
        {
            var random = new byte[rng.Next(1, 38)];
            rng.NextBytes(random);
            Eq(Snapshot(random), Snapshot(random));
            var valid = Encoding.UTF8.GetBytes(string.Join(' ', Enumerable.Range(0, 5).Select(_ => words[rng.Next(words.Length)])));
            Eq(Snapshot(valid), Snapshot(valid));
        }
    }),
    ("long names, literals and ambiguous surface are scanned without enumeration", () =>
    {
        var name = new string('A', 131072);
        var quote = new string('x', 262144);
        var r = Lex(name + " \"" + quote + "\" " + new string('9', 131072));
        Eq(name.Length, r.Tokens[0].Span.ByteLength);
        Eq(quote.Length, r.Tokens[1].Literal!.Value.DecodedText!.Length);
        Eq(131072, r.Tokens[2].Span.ByteLength);
        var repeated = Lex(string.Concat(Enumerable.Repeat("Ekrandaki Panelin Fmek. ", 20000)));
        Eq(80001, repeated.Tokens.Length);
    }),
    ("R1 Byte and adjacent standalone suffix boundaries", () =>
    {
        foreach (var suffix in new[] { "a", "A", "e", "E" })
        foreach (var number in new[] { "0x14", "0xFF", "0xAa" })
        {
            var r = Lex(number + suffix);
            Kinds(r, TokenKind.ByteLiteral, TokenKind.Identifier);
            Eq(number, Raw(r, 0));
            Eq(suffix, Raw(r, 1));
            Eq(suffix.ToLowerInvariant(), r.Tokens[1].CanonicalName);
            Eq(new SourcePosition(4, 1, 5), r.Tokens[1].Span.Start);
            Eq(new SourcePosition(5, 1, 6), r.Tokens[1].Span.End);
        }
        Kinds(Lex("0x14a. 0x14e, 0x14 a 0xAAg 0x14a tut."),
            TokenKind.ByteLiteral, TokenKind.Identifier, TokenKind.Dot,
            TokenKind.ByteLiteral, TokenKind.Identifier, TokenKind.Comma,
            TokenKind.ByteLiteral, TokenKind.Identifier,
            TokenKind.ByteLiteral, TokenKind.Identifier,
            TokenKind.ByteLiteral, TokenKind.Identifier, TokenKind.Keyword, TokenKind.Dot);
        var separated = Lex("0x14\t a");
        Eq(new SourcePosition(6, 1, 7), separated.Tokens[1].Span.Start);
        foreach (var invalid in new[] { "0xAA3", "0x14abc", "0x14ex", "0x14á", "0x14A9", "0x14e𐐀", "0x0", "0x" })
            Diagnostic("E_LITERAL", 0, () => Lex(invalid));
    }),
    ("R1 BOM restrictions and literal preservation", () =>
    {
        Diagnostic("E_TAG", 2, () => Lex("//\uFEFF\n"), 3);
        Diagnostic("E_TAG", 1, () => Lex("A\uFEFF."), 3);
        Diagnostic("E_TAG", 3, () => Lex("\uFEFF\uFEFF"), 3);
        var quoted = Lex("\"\uFEFF\" '\uFEFF'");
        Eq("\uFEFF", quoted.Tokens[0].Literal!.Value.DecodedText);
        Eq("\uFEFF", quoted.Tokens[1].Literal!.Value.DecodedText);
        Eq(new SourceSpan(new(0, 1, 1), new(5, 1, 4)), quoted.Tokens[0].Span);
    }),
    ("R2 Macro Name BOM selects the exact offending scalar", () =>
    {
        (string Source, SourceSpan Span)[] cases =
        [
            ("|A\uFEFFB|", new(new(2, 1, 3), new(5, 1, 4))),
            ("|\uFEFFA|", new(new(1, 1, 2), new(4, 1, 3))),
            ("|A \uFEFFB|", new(new(3, 1, 4), new(6, 1, 5))),
            ("|𐐀\uFEFFB|", new(new(5, 1, 3), new(8, 1, 4))),
            ("\uFEFF// ok\r\n|𐐀 \uFEFFB|", new(new(16, 2, 4), new(19, 2, 5))),
        ];
        foreach (var (source, expected) in cases)
        {
            var text = SourceText.FromUtf8(Encoding.UTF8.GetBytes(source));
            try { Lexer.Lex(text); }
            catch (SourceException error)
            {
                Eq("E_TAG", error.Diagnostic.Code);
                Eq(expected, error.Diagnostic.Span);
                Eq("\uFEFF", text.GetText(error.Diagnostic.Span));
                continue;
            }
            throw new InvalidOperationException("Expected Macro Name BOM rejection.");
        }
    }),
    ("R1 Unicode 15 NFC conformance and Macro Name separators", () =>
    {
        var r = Lex("x́\U00010EFD x\U00010EFD́ |x́\U00010EFD\t B|");
        Kinds(r, TokenKind.Identifier, TokenKind.Identifier, TokenKind.MacroName);
        Eq("x\U00010EFD́", r.Tokens[0].CanonicalName);
        Eq(r.Tokens[0].CanonicalName, r.Tokens[1].CanonicalName);
        Eq("x\U00010EFD́ b", r.Tokens[2].CanonicalName);
        Eq("x́\U00010EFD", Raw(r, 0));
        Eq(new SourceSpan(new(0, 1, 1), new(7, 1, 4)), r.Tokens[0].Span);
        var macro = Lex("|A\t B|");
        Eq("a b", macro.Tokens[0].CanonicalName);
        foreach (var invalid in new[] { "|A  |", "|A₁|", "|A\u00A0B|" })
            Diagnostic("E_TAG", 0, () => Lex(invalid));
    }),
    ("R1 strict UTF-8 malformed sequence widths and positions", () =>
    {
        static void Invalid(byte[] raw, SourcePosition start, int width)
        {
            try { SourceText.FromUtf8(raw); }
            catch (SourceException e)
            {
                Eq("E_UTF8", e.Diagnostic.Code);
                Eq(start, e.Diagnostic.Span.Start);
                Eq(width, e.Diagnostic.Span.ByteLength);
                return;
            }
            throw new InvalidOperationException("Expected invalid UTF-8.");
        }
        Invalid([0xef, 0xbb, 0xbf, 0xf0, 0x90, 0x90, 0x80, 0x0d, 0x0a, 0xe2, 0x82], new(9, 2, 1), 2);
        Invalid([0x41, 0x0d, 0x0a, 0xf4, 0x90, 0x80, 0x80], new(3, 2, 1), 1);
        Invalid([0xf0, 0x90, 0x41, 0x80], new(0, 1, 1), 2);
        Invalid([0x80], new(0, 1, 1), 1);
        Invalid([0xed, 0xa0, 0x80], new(0, 1, 1), 1);
    }),
    ("R1 exact BOM and supplementary source map boundaries", () =>
    {
        var r = Lex("\uFEFF𐐀\r\n'🌱' A₁₉.");
        Kinds(r, TokenKind.Identifier, TokenKind.CharacterLiteral, TokenKind.Identifier,
            TokenKind.SubscriptDigits, TokenKind.Dot);
        SourceSpan[] expected =
        [
            new(new(3, 1, 1), new(7, 1, 2)),
            new(new(9, 2, 1), new(15, 2, 4)),
            new(new(16, 2, 5), new(17, 2, 6)),
            new(new(17, 2, 6), new(23, 2, 8)),
            new(new(23, 2, 8), new(24, 2, 9)),
            new(new(24, 2, 9), new(24, 2, 9)),
        ];
        Eq(true, r.Tokens.Select(t => t.Span).SequenceEqual(expected));
        Eq(new SourcePosition(0, 1, 1), r.Source.GetPosition(0));
        Eq(new SourcePosition(3, 1, 1), r.Source.GetPosition(3));
        Eq(new SourcePosition(8, 1, 2), r.Source.GetPosition(8));
        Eq(new SourcePosition(9, 2, 1), r.Source.GetPosition(9));
        foreach (var invalid in new[] { 1, 2, 4, 5, 6 })
        {
            try { r.Source.GetPosition(invalid); }
            catch (ArgumentException) { continue; }
            throw new InvalidOperationException($"Interior byte {invalid} accepted.");
        }
    }),
    ("R1 quoted escapers and nested subscript/explicit-call surfaces", () =>
    {
        var quoted = Lex("'\\n' '\\'' '🌱' \"\0\" '\0'");
        Eq("\n", quoted.Tokens[0].Literal!.Value.DecodedText);
        Eq("'", quoted.Tokens[1].Literal!.Value.DecodedText);
        Eq("🌱", quoted.Tokens[2].Literal!.Value.DecodedText);
        Eq("\0", quoted.Tokens[3].Literal!.Value.DecodedText);
        Eq("\0", quoted.Tokens[4].Literal!.Value.DecodedText);
        Diagnostic("E_LITERAL", 0, () => Lex("'é'"), 5);
        Diagnostic("E_LITERAL", 2, () => Lex("\"a\\"), 1);
        var indices = Lex("A_i+1_ A_B_1__ A_2__3_ A₂₀");
        Eq("A _ i + 1 _ A _ B _ 1 _ _ A _ 2 _ _ 3 _ A ₂₀",
            string.Join(' ', indices.Tokens.Take(indices.Tokens.Length - 1).Select(t => indices.Source.GetText(t.Span))));
        var explicitCalls = Lex("F'mek F’mak Fmek 'A'");
        Kinds(explicitCalls, TokenKind.Identifier, TokenKind.Apostrophe, TokenKind.Identifier,
            TokenKind.Identifier, TokenKind.Apostrophe, TokenKind.Identifier, TokenKind.Identifier,
            TokenKind.CharacterLiteral);
    }),
};

var failed = 0;
foreach (var (name, run) in tests)
{
    try { run(); Console.WriteLine($"PASS {name}"); }
    catch (Exception error) { Console.WriteLine($"FAIL {name}: {error}"); failed++; }
}
Console.WriteLine($"Lexer: {tests.Length - failed} PASS, {failed} FAIL");
if (failed == 0 && args.Contains("--benchmark"))
{
    const string sample = "Oluştur |Güç Paneli|. Panel_2,3_. Ekran’dan \"🌱\"yı Yazdır. // proof\r\n";
    byte[] input = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(sample, 10000)));
    var source = SourceText.FromUtf8(input);
    static int Scan(SourceText source)
    {
        var lexer = new Lexer(source);
        int count = 0;
        while (lexer.ReadNext().Kind != TokenKind.EndOfFile)
            count++;
        return count;
    }
    for (var i = 0; i < 3; i++) Scan(source);
    var runs = new (double Ms, long Alloc, int Tokens)[9];
    for (var i = 0; i < runs.Length; i++)
    {
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var timestamp = Stopwatch.GetTimestamp();
        var count = Scan(source);
        runs[i] = (Stopwatch.GetElapsedTime(timestamp).TotalMilliseconds,
            GC.GetAllocatedBytesForCurrentThread() - allocated, count);
    }
    var median = runs.OrderBy(r => r.Ms).ElementAt(runs.Length / 2);
    Console.WriteLine(FormattableString.Invariant(
        $"Lexer scan-only median of 9: {input.Length} bytes, {median.Tokens} tokens, {median.Ms:F2} ms, {input.Length / median.Ms / 1000:F2} MB/s, {1000 * median.Tokens / median.Ms:F0} tokens/s, {(double)median.Alloc / median.Tokens:F2} B/token"));
}
return failed == 0 ? 0 : 1;
