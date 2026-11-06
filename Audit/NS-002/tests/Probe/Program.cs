// Evidence-focused, standalone .NET probe. Compiles selected ORIGINAL legacy files
// unchanged; checks successful cases and intentionally REPRODUCES known failures.
using System;
using System.Collections.Generic;
using NopenCompiler;
using NopenCompiler.Config;
using NopenCompiler.Lexer;
using NopenCompiler.Parser;

internal static class Program
{
    private static int failures;

    private static void Check(string label, bool condition, string status = "PASS")
    {
        Console.WriteLine($"{label}: {(condition ? status : "FAIL")}");
        if (!condition) failures++;
    }

    private static bool Throws<T>(Action action) where T : Exception
    {
        try { action(); return false; }
        catch (T) { return true; }
        catch (Exception e)
        {
            Console.WriteLine($"UNEXPECTED_EXCEPTION: {e.GetType().FullName}: {e.Message}");
            return false;
        }
    }

    private static void Main()
    {
        Check("P01_LEGACY_VERSION", ConfigInfo.versiyon == "0.6.0");
        Check("P02_UNQUOTE_POSITIVE", DataInterface.Denetle("\"abc\"") == "abc");
        Check("N01_EMPTY_INPUT_EXCEPTION", Throws<IndexOutOfRangeException>(
            () => DataInterface.Denetle("")), "DEFECT_REPRODUCED");
        Check("N02_UNTERMINATED_QUOTE_TRUNCATED", DataInterface.Denetle("\"abc") == "ab",
            "DEFECT_REPRODUCED");

        var factor = new Etken("X", 9);
        Check("P03_FACTOR_CONSTRUCTION", factor.İsim == "X" && factor.ID == 9 &&
            factor.KomutDeposu.Count == 0);
        var integer = new NopenNode(1, "42", NopenNode.SAYI);
        Check("P04_INTEGER_NODE", integer.SayıDeposu == 42);
        Check("N03_TRUE_LITERAL_READS_FALSE", !new NopenNode(2, "doğru", NopenNode.ÖNERME).ÖnermeDeposu,
            "DEFECT_REPRODUCED");

        var numbers = new NopenLexer("12 ", new Dictionary<string, Etken>());
        Check("P05_INTEGER_WITH_TRAILING_SPACE",
            numbers.KOMUTLAR.Count == 1 &&
            numbers.KOMUTLAR[0].Item1 == NopenNode.SAYI &&
            numbers.KOMUTLAR[0].Item2 == "12");
        Check("N04_EOF_INTEGER_REJECTED", Throws<ArgumentException>(
            () => new NopenLexer("12", new Dictionary<string, Etken>())),
            "DEFECT_REPRODUCED");

        var literal = new NopenLexer("|Cam|", new Dictionary<string, Etken>());
        Check("C01_PIPE_LITERAL_LEGACY_STRING_NOT_MACRO_KIND",
            literal.KOMUTLAR.Count == 1 &&
            literal.KOMUTLAR[0].Item1 == NopenNode.YAZI &&
            literal.KOMUTLAR[0].Item2 == "|Cam|", "COMPATIBILITY_GAP_CONFIRMED");

        var parser = new NopenParser(new NopenCompilerConfig());
        Check("N05_PARSER_INTEGER_TUPLE_FORMAT", Throws<FormatException>(() =>
            parser.Parser(new List<Tuple<int, string>>
            {
                Tuple.Create((int)NopenNode.SAYI, "12"),
                Tuple.Create((int)NopenNode.SAYI, "3")
            })), "DEFECT_REPRODUCED");

        var symbols = new List<NopenNode>
        {
            new NopenNode(0, "", NopenNode.ETKEN, new Etken("{", 1)),
            new NopenNode(1, "hello", NopenNode.YAZI),
            new NopenNode(2, "", NopenNode.ETKEN, new Etken(";", 2)),
            new NopenNode(3, "", NopenNode.ETKEN, new Etken("}", 3)),
        };
        var builder = new NopenParser(new NopenCompilerConfig());
        builder.Builder(symbols);
        Check("N06_BUILDER_CLEARS_LIST_REFERENCE",
            builder.AST?.Count == 1 &&
            builder.AST[0].Tür == NopenNode.LİSTE &&
            builder.AST[0].ListeDeposu?.Count == 0,
            "DEFECT_REPRODUCED");

        Console.WriteLine($"PROBE_ASSERTIONS=12 FAILURES={failures}");
        if (failures != 0) Environment.Exit(1);
    }
}
