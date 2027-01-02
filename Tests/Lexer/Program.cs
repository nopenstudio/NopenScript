using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Nopen.Compiler.Syntax;
using Nopen.Compiler.V07;

static void Eq<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new InvalidOperationException($"Expected <{expected}>; got <{actual}>.");
}

static (SourceText Source, ImmutableArray<V07Token> Tokens) Lex(string source, NstTable? table = null)
{
    var src = SourceText.FromUtf8(Encoding.UTF8.GetBytes(source));
    return (src, V07Lexer.Lex(src, table));
}

static void Kinds((SourceText Source, ImmutableArray<V07Token> Tokens) r, params V07TokenKind[] expected) =>
    Eq(string.Join(',', expected.Append(V07TokenKind.EndOfFile)), string.Join(',', r.Tokens.Select(t => t.Kind)));

static string Raw((SourceText Source, ImmutableArray<V07Token> Tokens) r, int i) =>
    r.Source.GetText(r.Tokens[i].Span);

static void Diagnostic(string error, Action read, string? messageContains = null, int? offset = null, int? width = null)
{
    try { read(); }
    catch (SourceException e)
    {
        Eq(error, e.Diagnostic.Code);
        if (offset.HasValue)
            Eq(offset.Value, e.Diagnostic.Span.Start.ByteOffset);
        if (width.HasValue)
            Eq(width.Value, e.Diagnostic.Span.ByteLength);
        if (messageContains is not null && !e.Diagnostic.Message.Contains(messageContains, StringComparison.Ordinal))
            throw new InvalidOperationException($"Expected message containing <{messageContains}>; got <{e.Diagnostic.Message}>.");
        return;
    }
    throw new InvalidOperationException($"Missing {error}.");
}

static NstTable ParseTable(string text, string name = "test.nst") =>
    NstTable.Parse(SourceText.FromUtf8(Encoding.UTF8.GetBytes(text), name));

if (args.Length > 0 && args[0] == "--scale")
    return ScaleBenchmark.Run(args);

var tests = new (string Name, Action Run)[]
{
    ("explicit mastar suffixes stay distinct from subtraction", () =>
    {
        var (source, tokens) = Lex("yaz'mak. çiz’mek. yaz-mak. Sayı - Değer. yemek.");
        var statements = V07Parser.Parse(source, tokens).Statements.Cast<V07ExprStmt>().ToArray();
        Eq("mak", ((V07FiilRefExpr)statements[0].Expression).Suffix[^3..]);
        Eq("mek", ((V07FiilRefExpr)statements[1].Expression).Suffix[^3..]);
        Eq("mak", ((V07FiilRefExpr)statements[2].Expression).Suffix.TrimStart('-'));
        Eq("MINUS", ((V07BinaryExpr)statements[3].Expression).Operator);
        Eq(true, statements[4].Expression is V07NameExpr);
    }),
    ("literal types and distinct payloads", () =>
    {
        var r = Lex("10 11 0x0a 1.5 'x' \"x\".");
        Kinds(r, V07TokenKind.IntegerLiteral, V07TokenKind.IntegerLiteral, V07TokenKind.ByteLiteral,
            V07TokenKind.DecimalLiteral, V07TokenKind.CharacterLiteral, V07TokenKind.TextLiteral, V07TokenKind.Dot);
        Eq("10", Raw(r, 0));
        Eq("11", Raw(r, 1));
        Eq(LiteralKind.Byte, r.Tokens[2].Literal!.Value.Kind);
        Eq(LiteralKind.Decimal, r.Tokens[3].Literal!.Value.Kind);
        Eq(new LiteralLexeme(LiteralKind.Character, "x"), r.Tokens[4].Literal!.Value);
        Eq(new LiteralLexeme(LiteralKind.Text, "x"), r.Tokens[5].Literal!.Value);
        Eq("0x0a", Raw(r, 2));
    }),
    ("raw UTF-8, NFC, Turkish case and Unicode 15 repertoire", () =>
    {
        var r = Lex("Gu\u0308ç GÜÇ I İ i ı I\u0307 𐐀");
        Eq("15.0.0", V07Lexer.UnicodeVersion);
        Eq("güç,güç,ı,i,i,ı,i,𐐨", string.Join(',', r.Tokens.Take(8).Select(t => t.Canonical)));
        Eq("Gu\u0308ç", Raw(r, 0));
        Diagnostic("E_TAG", () => Lex("\U0002EBF0"), offset: 0, width: 4);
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
    ("core keywords including single-word sil and kat and oluştur", () =>
    {
        var r = Lex("oluştur kat sil ise tekrarla tut değil Doğru Yanlış ile bu özel");
        Kinds(r,
            V07TokenKind.KwOlustur, V07TokenKind.KwKat, V07TokenKind.KwSil,
            V07TokenKind.KwIse, V07TokenKind.KwTekrarla, V07TokenKind.KwTut,
            V07TokenKind.KwDegil, V07TokenKind.KwDogru, V07TokenKind.KwYanlis,
            V07TokenKind.KwIle, V07TokenKind.KwBu, V07TokenKind.KwOzel);
        Eq(true, V07Lexer.IsCoreKeyword("sil"));
        Eq(true, V07Lexer.IsCoreKeyword("oluştur"));
        Eq(false, V07Lexer.IsCoreKeyword("fiil"));
        Eq(true, V07Lexer.IsCoreKeyword("kat"));
        Eq(false, V07Lexer.IsCoreKeyword("yok"));
        Eq(false, V07Lexer.IsCoreKeyword("et"));
    }),
    ("Macro Name lexeme and malformed boundaries", () =>
    {
        var r = Lex("oluştur |Konsol\t  Paneli|.");
        Kinds(r, V07TokenKind.KwOlustur, V07TokenKind.MacroName, V07TokenKind.Dot);
        Eq("konsol paneli", r.Tokens[1].Canonical);
        Eq("|Konsol\t  Paneli|", Raw(r, 1));
        foreach (var invalid in new[] { "||", "| İç |", "|İç\nAd|", "|A₁|", "|A" })
            Diagnostic("E_TAG", () => Lex(invalid));
        Diagnostic("E_TAG", () => Lex("|Ali'nin Evi|"));
        Diagnostic("E_TAG", () => Lex("|Ali’nin Evi|"));
    }),
    ("apostrophe role suffix vs character literal boundaries", () =>
    {
        var r = Lex("Panel'i sil. Ekran’daki Kutu'nun değeri 'a' 'ç'");
        Kinds(r,
            V07TokenKind.Identifier, V07TokenKind.Apostrophe, V07TokenKind.Identifier, V07TokenKind.KwSil, V07TokenKind.Dot,
            V07TokenKind.Identifier, V07TokenKind.Apostrophe, V07TokenKind.Identifier,
            V07TokenKind.Identifier, V07TokenKind.Apostrophe, V07TokenKind.Identifier, V07TokenKind.Identifier,
            V07TokenKind.CharacterLiteral, V07TokenKind.CharacterLiteral);
        Eq("’", Raw(r, 6));
        Diagnostic("E_TAG", () => Lex("Panel''in."), offset: 5);
        Diagnostic("E_TAG", () => Lex("Panel'"), offset: 5);
    }),
    ("Unicode versus ASCII subscripts and delimiters", () =>
    {
        var r = Lex("-9223372036854775808_1_. A₁₉ A_i+1_ A_2,3,4_.");
        Kinds(r, V07TokenKind.Minus, V07TokenKind.IntegerLiteral, V07TokenKind.Underscore,
            V07TokenKind.IntegerLiteral, V07TokenKind.Underscore, V07TokenKind.Dot,
            V07TokenKind.Identifier, V07TokenKind.SubscriptDigits,
            V07TokenKind.Identifier, V07TokenKind.Underscore, V07TokenKind.Identifier, V07TokenKind.Plus,
            V07TokenKind.IntegerLiteral, V07TokenKind.Underscore,
            V07TokenKind.Identifier, V07TokenKind.Underscore, V07TokenKind.IntegerLiteral, V07TokenKind.Comma,
            V07TokenKind.IntegerLiteral, V07TokenKind.Comma, V07TokenKind.IntegerLiteral, V07TokenKind.Underscore, V07TokenKind.Dot);
        Eq("9223372036854775808", Raw(r, 1));
        Eq("₁₉", Raw(r, 7));
        Eq(6, r.Tokens[7].Span.ByteLength);
        Diagnostic("E_TAG", () => Lex("1;"), offset: 1, width: 1);
    }),
    ("strict UTF-8 and original byte failure", () =>
    {
        Diagnostic("E_UTF8", () => SourceText.FromUtf8([0xc0, 0x80]), offset: 0, width: 1);
        Diagnostic("E_UTF8", () => SourceText.FromUtf8([0x41, 0xe2, 0x82]), offset: 1, width: 2);
        Diagnostic("E_UTF8", () => SourceText.FromUtf8([0xed, 0xa0, 0x80]), offset: 0);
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
        var tokens = V07Lexer.Lex(source);
        Eq(new SourcePosition(10, 2, 1), tokens[0].Span.Start);
        Eq(new SourcePosition(14, 2, 2), tokens[0].Span.End);
        Eq(new SourcePosition(16, 2, 4), tokens[2].Span.Start);
        Eq(new SourcePosition(22, 2, 7), tokens[2].Span.End);
        Eq(new SourcePosition(24, 3, 1), tokens[4].Span.Start);
        Eq(new SourcePosition(27, 4, 1), tokens[^1].Span.Start);
        foreach (var token in tokens)
        {
            Eq(token.Span.Start, source.GetPosition(token.Span.Start.ByteOffset));
            Eq(token.Span.End, source.GetPosition(token.Span.End.ByteOffset));
        }
        Eq("𐐀", source.GetText(tokens[0].Span));
    }),
    ("NUL is length-aware in literals and diagnosed outside", () =>
    {
        var r = Lex("\"a\0b\" '\0' '🌱' \"a\\n\\\"b\".");
        Eq("a\0b", r.Tokens[0].Literal!.Value.DecodedText);
        Eq("\0", r.Tokens[1].Literal!.Value.DecodedText);
        Eq("🌱", r.Tokens[2].Literal!.Value.DecodedText);
        Eq("a\n\"b", r.Tokens[3].Literal!.Value.DecodedText);
        Diagnostic("E_TAG", () => Lex("a\0."), offset: 1, width: 1);
        Diagnostic("E_TAG", () => Lex("//a\0"), offset: 3, width: 1);
    }),
    ("EOF and malformed quotes, escapes and Byte syntax", () =>
    {
        Kinds(Lex(""));
        Kinds(Lex("//comment"));
        Kinds(Lex("\uFEFF"));
        Kinds(Lex("9"), V07TokenKind.IntegerLiteral);
        foreach (var malformed in new[] { "'ab'", "''", "'x", "\"a", "\"a\n\"", "0x", "0x0", "0xAA3" })
            Diagnostic("E_LITERAL", () => Lex(malformed), offset: 0);
        Diagnostic("E_LITERAL", () => Lex("\"a\\q\""), offset: 2, width: 2);
    }),
    (".nst empty and comments-only tables work cleanly", () =>
    {
        var t1 = ParseTable("");
        Eq(0, t1.Count);
        var t2 = ParseTable("\n  # yorum satırı\n\t# ikinci yorum\r\n   \n");
        Eq(0, t2.Count);
        var r = Lex("oluştur |X|: 1. X'i sil.", t2);
        Kinds(r, V07TokenKind.KwOlustur, V07TokenKind.MacroName, V07TokenKind.Colon,
            V07TokenKind.IntegerLiteral, V07TokenKind.Dot,
            V07TokenKind.Identifier, V07TokenKind.Apostrophe, V07TokenKind.Identifier, V07TokenKind.KwSil, V07TokenKind.Dot);
    }),
    (".nst N-way mapping (including 250 aliases) and kat and oluştur", () =>
    {
        var sb = new StringBuilder();
        sb.AppendLine("# N-yönlü eşleme tablosu");
        sb.AppendLine("oluştur create");
        sb.AppendLine("oluştur yap");
        sb.AppendLine("kat include");
        sb.AppendLine("sil destroy");
        sb.AppendLine("sil kaldir");
        sb.AppendLine("ise if");
        sb.AppendLine("tekrarla repeat");
        sb.AppendLine("tut return");
        sb.AppendLine("değil not");
        sb.AppendLine("doğru true");
        sb.AppendLine("yanlış false");
        for (int i = 0; i < 250; i++)
            sb.AppendLine($"oluştur alias{i}");

        var table = ParseTable(sb.ToString());
        Eq(261, table.Count);

        var r = Lex("oluştur create yap alias0 alias249 kat include sil destroy kaldir ise if tekrarla repeat tut return değil not Doğru true Yanlış false", table);
        Kinds(r,
            V07TokenKind.KwOlustur, V07TokenKind.KwOlustur, V07TokenKind.KwOlustur, V07TokenKind.KwOlustur, V07TokenKind.KwOlustur,
            V07TokenKind.KwKat, V07TokenKind.KwKat,
            V07TokenKind.KwSil, V07TokenKind.KwSil, V07TokenKind.KwSil,
            V07TokenKind.KwIse, V07TokenKind.KwIse,
            V07TokenKind.KwTekrarla, V07TokenKind.KwTekrarla,
            V07TokenKind.KwTut, V07TokenKind.KwTut,
            V07TokenKind.KwDegil, V07TokenKind.KwDegil,
            V07TokenKind.KwDogru, V07TokenKind.KwDogru,
            V07TokenKind.KwYanlis, V07TokenKind.KwYanlis);

        // .nst binders are reserved keywords and cannot be used inside macro names
    }),
    (".nst strict negative checks: exact collision message, column count, apostrophe, unknown canonical operator", () =>
    {
        // Duplicate binder for same operator
        Diagnostic("E_ÇAKIŞMA", () => ParseTable("oluştur create\noluştur create\n"), NstTable.DuplicateOperatorMessage);
        // Duplicate binder across different operators
        Diagnostic("E_ÇAKIŞMA", () => ParseTable("oluştur yap\nsil yap\n"), NstTable.DuplicateOperatorMessage);
        // Case-folded duplicate binder
        Diagnostic("E_ÇAKIŞMA", () => ParseTable("oluştur Create\noluştur create\n"), NstTable.DuplicateOperatorMessage);
        // Binder colliding with any canonical operator
        Diagnostic("E_ÇAKIŞMA", () => ParseTable("oluştur oluştur\n"), NstTable.DuplicateOperatorMessage);
        Diagnostic("E_ÇAKIŞMA", () => ParseTable("oluştur tut\n"), NstTable.DuplicateOperatorMessage);
        Diagnostic("E_ÇAKIŞMA", () => ParseTable("sil Doğru\n"), NstTable.DuplicateOperatorMessage);
        // Wrong column counts (1 column or 3 columns)
        Diagnostic("E_TABLE", () => ParseTable("oluştur\n"));
        Diagnostic("E_TABLE", () => ParseTable("oluştur create extra\n"));
        // Forbidden apostrophes (straight and curly)
        Diagnostic("E_TABLE", () => ParseTable("oluştur don't\n"));
        Diagnostic("E_TABLE", () => ParseTable("oluştur don’t\n"));
        // Unknown canonical operator
        Diagnostic("E_TABLE", () => ParseTable("bilinmeyen alias\n"));
        Diagnostic("E_TABLE", () => ParseTable("yoket destroy\n"));
    }),
    ("deterministic seeded malformed and lexical corpus", () =>
    {
        var rng = new Random(602411);
        string[] words = ["I", "Gu\u0308ç", "'x'", "\"", "10.5", "𐐀", "0xFF", "'", "[]", "A₁", "\0", "{}", ";", "sil"];
        static string Snapshot(byte[] bytes)
        {
            try
            {
                var src = SourceText.FromUtf8(bytes);
                var tokens = V07Lexer.Lex(src);
                foreach (var t in tokens)
                {
                    Eq(t.Span.Start, src.GetPosition(t.Span.Start.ByteOffset));
                    Eq(t.Span.End, src.GetPosition(t.Span.End.ByteOffset));
                }
                return string.Join('|', tokens);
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
    const string sample = "oluştur |Güç Paneli|. Panel_2,3_. Ekran’dan \"🌱\" yazdır. Panel'i sil. // proof\r\n";
    byte[] input = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(sample, 10000)));
    var source = SourceText.FromUtf8(input);
    for (var i = 0; i < 3; i++) _ = V07Lexer.Lex(source);
    var runs = new (double Ms, long Alloc, int Tokens)[9];
    for (var i = 0; i < runs.Length; i++)
    {
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var timestamp = Stopwatch.GetTimestamp();
        var count = V07Lexer.Lex(source).Length - 1;
        runs[i] = (Stopwatch.GetElapsedTime(timestamp).TotalMilliseconds,
            GC.GetAllocatedBytesForCurrentThread() - allocated, count);
    }
    var median = runs.OrderBy(r => r.Ms).ElementAt(runs.Length / 2);
    Console.WriteLine(FormattableString.Invariant(
        $"Lexer scan-only median of 9: {input.Length} bytes, {median.Tokens} tokens, {median.Ms:F2} ms, {input.Length / median.Ms / 1000:F2} MB/s, {1000 * median.Tokens / median.Ms:F0} tokens/s, {(double)median.Alloc / median.Tokens:F2} B/token"));
}
return failed == 0 ? 0 : 1;
