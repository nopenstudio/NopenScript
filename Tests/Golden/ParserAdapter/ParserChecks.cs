using System.Text;
using Nopen.Compiler.Syntax;

internal static class ParserChecks
{
    public static void Run()
    {
        Check("precedence and grouping", () =>
        {
            var expr = Value(Parse("(9 ile (5+5)) = [9,10] değil."));
            Require(expr is UnarySyntax { Operator.CanonicalName: "değil", Operand:
                BinarySyntax { Operator.Kind: TokenKind.Equals, Left: GroupSyntax { Value: WithSyntax { Operands.Length: 2 } },
                    Right: ListSyntax { Items.Length: 2 } } });
        });
        Check("literal syntax preserves magnitude and scalar data", () =>
        {
            var tree = Parse("0x14. 10.5. '🌱'. \"a\0b\". 9223372036854775808.");
            Require(Value(tree, 0) is LiteralSyntax { Literal.Kind: LiteralKind.Byte, RawText: "0x14" });
            Require(Value(tree, 1) is LiteralSyntax { Literal.Kind: LiteralKind.Decimal });
            Require(Value(tree, 2) is LiteralSyntax { Literal.DecodedText: "🌱" });
            Require(Value(tree, 3) is LiteralSyntax { Literal.DecodedText: "a\0b" });
            Require(Value(tree, 4) is LiteralSyntax { RawText: "9223372036854775808" });
        });
        Check("inner surface retains five roles and comma", () =>
        {
            var source = Parse("Ekrandaki Oda'dan Konsol'a Panelin, 20yi yazdır.");
            Require(Value(source) is InvocationSyntax { Parts.Length: 3, Commas.Length: 1 } call &&
                call.Parts[0] is NameSyntax names &&
                names.Candidates.Any(c => c.Role == SuffixRole.Enter) &&
                names.Candidates.Any(c => c.Role == SuffixRole.Inner && c.Apostrophe is not null) &&
                names.Candidates.Any(c => c.Role == SuffixRole.Transfer) &&
                names.Candidates.Any(c => c.Role == SuffixRole.Read) &&
                call.Parts[1] is RoleSyntax { Role: SuffixRole.Configure });
        });
        Check("raw suffix coordinates and unresolved name", () =>
        {
            var tree = Parse("\uFEFF// 🌱\r\nEkrandaki. bu’daki Yenile. Fmek.");
            var direct = (NameSyntax)Value(tree);
            var enter = direct.Candidates.Single(c => c.Role == SuffixRole.Enter && tree.Source.GetText(c.Suffix) == "daki");
            Require(tree.Source.GetText(enter.Base) == "Ekran");
            Require(tree.Source.GetText(enter.Suffix) == "daki" && enter.Suffix.Start.Line == 2 && enter.Suffix.Start.Column == 6);
            var child = (NameSyntax)Value(tree, 1);
            var explicitEnter = child.Candidates.Single(c => c.Role == SuffixRole.Enter && tree.Source.GetText(c.Suffix) == "daki");
            Require(explicitEnter.Apostrophe is { } apostrophe && tree.Source.GetText(apostrophe) == "’");
            Require(Value(tree, 2) is NameSyntax explicitCall && explicitCall.Candidates.Any(c => c.Role == SuffixRole.Explicit));
        });
        Check("qualified names are contextual", () =>
        {
            var tree = Parse("oluştur |F|: Sys.Tür {} 10 >> Sys.F.");
            Require(tree.Declarations[0].Signature?.Types[0] is QualifiedNameSyntax { Segments.Length: 2, Dots.Length: 1 });
            Require(Value(tree) is PipelineSyntax { Target: QualifiedNameSyntax { Segments.Length: 2 } });
        });
        Check("block, condition, bind, repeat and indexed call", () =>
        {
            var tree = Parse("oluştur |X|. X: []. 1 ise: { ({\"a\"yı tut.})_1_ tut. tekrarla. } Panel_6_yı sil.");
            Require(tree.Statements[0] is BindSyntax { Value: ListSyntax { Items.Length: 0 } });
            Require(tree.Statements[1] is ConditionalSyntax { Body: BlockSyntax { Statements.Length: 2 } block } &&
                block.Statements[0] is EmitSyntax { Value: SelectorSyntax } && block.Statements[1] is RepeatSyntax);
            Require(Value(tree, 2) is InvocationSyntax { Parts.Length: 2 } invocation &&
                invocation.Parts[0] is RoleSyntax { Value: SelectorSyntax });
        });
        Check("exact syntax diagnostics", () =>
        {
            Error("1 / 0. ().", "E_PARSE", 8, 1);
            Error("Yenile.Kapat.", "E_PARSE", 6, 1);
            Error("Mehmet: Ali", "E_PARSE", 11, 0);
            Error("1..", "E_PARSE", 1, 1);
            Error("1 = 2 = 3.", "E_PARSE", 6, 1);
            Error("Ekrandaki Oda'dan Konsol'a Panelin 20yi yazdır.", "E_PARSE", 35, 2);
        });
        Check("nesting limit and flat input", () =>
        {
            Error(new string('(', 50) + "1" + new string(')', 50) + ".", "E_RESOURCE", 16, 1, 16);
            Require(Parse(string.Concat(Enumerable.Repeat("1. ", 20_000))).Statements.Length == 20_000);
            var lexed = Lexer.Lex(Text("A_B_1__."));
            Require(Parser.Parse(lexed).Statements.Length == 1 && Parser.Parse(lexed).Statements.Length == 1);
        });
    }

    private static SourceText Text(string value) => SourceText.FromUtf8(Encoding.UTF8.GetBytes(value), "probe.ns");
    private static ProgramSyntax Parse(string value) => Parser.Parse(Text(value));
    private static SyntaxNode Value(ProgramSyntax program, int i = 0) =>
        ((ExpressionStatementSyntax)program.Statements[i]).Value;

    private static void Error(string value, string code, int offset, int width, int depth = Parser.DefaultMaxDepth)
    {
        try { Parser.Parse(Text(value), depth); }
        catch (SourceException e)
        {
            var actual = e.Diagnostic;
            if (actual.Code != code || actual.SourceName != "probe.ns" ||
                actual.Span.Start.ByteOffset != offset || actual.Span.ByteLength != width)
                throw new InvalidOperationException($"Expected {code} [{offset},+{width}], got {actual}.", e);
            return;
        }
        throw new InvalidOperationException($"Missing {code}: {value}");
    }

    private static void Check(string name, Action run)
    {
        run();
        Console.WriteLine($"PASS {name}");
    }

    private static void Require(bool condition)
    {
        if (!condition)
            throw new InvalidOperationException("Unexpected parser syntax shape.");
    }
}
