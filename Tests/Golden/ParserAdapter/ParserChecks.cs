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
            Require(Calls(source).Any(call => call is { Parts.Length: 5, Commas.Length: 1 } &&
                call.Parts[0] is NameSyntax owner &&
                owner.Candidates.Any(c => c.Role == SuffixRole.Enter) &&
                owner.Candidates.Any(c => c.Role == SuffixRole.Inner && c.Apostrophe is not null) &&
                call.Destination?.Candidates.Any(c => c.Role == SuffixRole.Transfer) == true &&
                call.Parts[2] is NameSyntax operand && operand.Candidates.Any(c => c.Role == SuffixRole.Read) &&
                call.Parts[3] is RoleSyntax { Role: SuffixRole.Configure }));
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
        Check("balanced selector alternatives", () =>
        {
            foreach (var input in new[] { "A_B_-1__.", "A_B_(-1)__.", "A_B_1__.", "A_B_i+1__." })
            {
                var tree = Parse(input);
                Require(Value(tree) is SelectorSyntax { Coordinates: [SelectorSyntax inner] } &&
                    tree.Source.GetText(inner.Base.Span) == "B" && inner.Span.Start.ByteOffset == 2);
            }
            Require(Value(Parse("A_B_-1__.")) is SelectorSyntax
                { Coordinates: [SelectorSyntax { Coordinates: [UnarySyntax { Operator.Kind: TokenKind.Minus }] }] });
            Require(Value(Parse("A_B_i+1__.")) is SelectorSyntax
                { Coordinates: [SelectorSyntax { Coordinates: [BinarySyntax { Operator.Kind: TokenKind.Plus }] }] });
            Require(Value(Parse("A_B_-1.")) is BinarySyntax { Left: SelectorSyntax, Operator.Kind: TokenKind.Minus });
            Require(Value(Parse("A_2__3_.")) is SelectorSyntax { Base: SelectorSyntax });
            Require(Parse("X_-1_ tut.").Statements[0] is EmitSyntax
                { Value: SelectorSyntax { Coordinates: [UnarySyntax] } });
            var indexed = Parse("A_B_-1__yı sil.");
            Require(Value(indexed) is InvocationSyntax
                { Parts: [RoleSyntax { Value: SelectorSyntax { Coordinates: [SelectorSyntax] } } role, NameSyntax] }
                && indexed.Source.GetText(role.Suffix.Span) == "yı" && role.Suffix.Span.Start.ByteOffset == 8);
            var ambiguous = Parse("A_B_-1_-2_.");
            Require(ambiguous.Statements[0] is SyntaxAlternatives { Options.Length: 2 } options &&
                options.Options.All(option => option.Span == options.Span));
        });
        Check("receiver and independent indexed argument boundaries", () =>
        {
            foreach (var (input, prefix, operand) in new[]
            {
                ("Konsol'a X_1_ ekle.", "Konsol'a", "X_1_"),
                ("Konsol'a X₁ ekle.", "Konsol'a", "X₁"),
                ("Konsol'a Uzun Ad_1_yı ekle.", "Konsol'a", "Uzun Ad_1_")
            })
            {
                var tree = Parse(input);
                Require(Value(tree) is InvocationSyntax { Parts: [NameSyntax receiver, var argument, NameSyntax] } &&
                    tree.Source.GetText(receiver.Span) == prefix &&
                    (argument is RoleSyntax withRole ? withRole.Value : argument) is SelectorSyntax selector &&
                    tree.Source.GetText(selector.Span) == operand &&
                    selector.Base.Span.Start.ByteOffset == Encoding.UTF8.GetByteCount(prefix) + 1);
            }
            Require(Value(Parse("Konsol'a X_1_yı Sys.ekle.")) is InvocationSyntax
                { Parts: [NameSyntax, RoleSyntax { Value: SelectorSyntax }, QualifiedNameSyntax] });
            Require(Value(Parse("Konsola X_1_ ekle.")) is InvocationSyntax
                { Parts: [NameSyntax, SelectorSyntax, NameSyntax] });
        });
        Check("balanced nested block dots and exact selector boundaries", () =>
        {
            var tree = Parse("A_B_({1 tut.})__.");
            Require(Value(tree) is SelectorSyntax
                { Coordinates: [SelectorSyntax { Coordinates: [GroupSyntax { Value: BlockSyntax block } group] } inner] } &&
                tree.Source.GetText(inner.Span) == "B_({1 tut.})_" &&
                group.Span.Start.ByteOffset == 4 && group.Span.End.ByteOffset == 14 &&
                block.Statements is [EmitSyntax] && tree.Source.GetText(block.Span) == "{1 tut.}");
            Error("A_B_({1 tut.})_.", "E_PARSE", 0, 4);
            var other = Parse("A_B_({1 tut. {2 tut.}})__.");
            Require(Value(other) is SelectorSyntax { Coordinates: [SelectorSyntax] });
        });
        Check("inner owner and destination do not consume explicit argument slots", () =>
        {
            foreach (var (owner, destination, operand, extra) in new[]
            {
                ("Ekran'dan", "Konsola", "X_1_", ""),
                ("Ekran'dan", "Konsola", "X₁", ""),
                ("Ekrandan", "Konsol'a", "X_1_yı", ""),
                ("Ekrandan", "Konsol'a", "X₁", ", 20"),
                ("Ekran'dan", "Konsol'a", "X₁yi", ", 20"),
                ("Ekran'dan", "Konsol'a", "X_1_", ""),
                ("Ekran'dan", "Konsola", "X₁", ", 20"),
            })
            {
                var tree = Parse($"{owner} {destination} {operand}{extra} yazdır.");
                var call = Calls(tree).Single(candidate =>
                    candidate.Destination is { } target && tree.Source.GetText(target.Span) == destination &&
                    tree.Source.GetText(candidate.Parts[0].Span) == owner && candidate.Parts[2] is SelectorSyntax or RoleSyntax);
                var argument = call.Parts[2] is RoleSyntax decorated ? decorated.Value : call.Parts[2];
                Require(argument is SelectorSyntax selected && tree.Source.GetText(selected.Base.Span) == "X" &&
                    selected.Base.Span.Start.ByteOffset == Encoding.UTF8.GetByteCount($"{owner} {destination} ") &&
                    tree.Source.GetText(call.Parts[2].Span) == operand &&
                    call.Parts[0].Span.Start.ByteOffset == 0 &&
                    call.Parts[0].Span.End.ByteOffset == Encoding.UTF8.GetByteCount(owner) &&
                    call.Destination!.Span.Start.ByteOffset == Encoding.UTF8.GetByteCount(owner) + 1 &&
                    call.Destination.Span.End.ByteOffset == Encoding.UTF8.GetByteCount($"{owner} {destination}") &&
                    tree.Source.GetText(call.Parts[^1].Span) == "yazdır" &&
                    call.Parts[^1].Span.Start.ByteOffset == Encoding.UTF8.GetByteCount($"{owner} {destination} {operand}{extra} ") &&
                    call.Parts.Length == (extra.Length == 0 ? 4 : 5) &&
                    call.Commas.Length == (extra.Length == 0 ? 0 : 1));
                if (owner == "Ekrandan")
                    Require(Calls(tree).Any(candidate => candidate.Destination is null));
            }
            Require(Calls(Parse("Ekran'dan Konsol'a yazdır.")).Any(c => c.Destination is not null && c.Parts.Length == 3));
        });
        Check("terminal callable needs a real word boundary", () =>
        {
            foreach (var operand in new[] { "X'a", "X'ı", "X'ın", "X'dan", "X'daki", "X'mek" })
                Error($"Konsol'a 1, {operand}.", "E_PARSE", 12, Encoding.UTF8.GetByteCount(operand));
            Error("Konsol'a 1 X'a.", "E_PARSE", 11, 3);
            Error("Konsol'a X'ın.", "E_PARSE", 0, 14);
            foreach (var operand in new[] { "X", "X'a", "X'ı", "X'ın", "X'mek" })
            {
                var tree = Parse($"Konsol'a 1, {operand} Sys.ekle.");
                var call = Calls(tree).Single();
                var split = call.TerminalSplits.Single();
                Require(tree.Source.GetText(split.Operand) == operand && split.Operand.Start.ByteOffset == 12 &&
                    tree.Source.GetText(split.Callable) == "Sys.ekle");
            }
            var multiword = Parse("Konsol'a 1, Uzun Ad Veri Oku.");
            Require(Calls(multiword).Single().TerminalSplits.Any(split =>
                multiword.Source.GetText(split.Operand) == "Uzun Ad" &&
                multiword.Source.GetText(split.Callable) == "Veri Oku"));
        });
        Check("terminal splits follow explicit operand context", () =>
        {
            foreach (var name in new[] { "yazdır", "Veri Yazdır", "Sys.yazdır" })
            {
                var tree = Parse($"Ekran'dan Konsol'a X'ın {name}.");
                var call = Calls(tree).Single(candidate => candidate.Destination is not null);
                var split = call.TerminalSplits.Single();
                Require(call.Commas.IsEmpty && call.Parts.Length == 3 &&
                    call.Parts[0].Span.Start.ByteOffset == 0 && call.Parts[0].Span.End.ByteOffset == 9 &&
                    call.Destination!.Span.Start.ByteOffset == 10 && call.Destination.Span.End.ByteOffset == 18 &&
                    split.Operand.Start.ByteOffset == 19 && split.Operand.End.ByteOffset == 24 &&
                    split.Callable.Start.ByteOffset == 25 &&
                    split.Callable.End.ByteOffset == 25 + Encoding.UTF8.GetByteCount(name) &&
                    tree.Source.GetText(split.Operand) == "X'ın" && tree.Source.GetText(split.Callable) == name);
            }

            var later = Parse("Ekran'dan Konsol'a 1, X'ın yazdır.");
            Require(Calls(later).Any(call => call is { Destination: not null, Commas.Length: 1 } &&
                call.TerminalSplits is [var split] && later.Source.GetText(split.Operand) == "X'ın"));

            // A plain multiword tail can be a callable or a first operand plus callable.
            var ambiguous = Parse("Ekran'dan Konsol'a Uzun Ad Veri Yazdır.");
            Require(Calls(ambiguous).Any(call =>
                call.Destination is not null && call.Parts[^1] is NameSyntax tail &&
                tail.Tokens.All(token => token.Kind == TokenKind.Identifier) &&
                ambiguous.Source.GetText(tail.Span) == "Uzun Ad Veri Yazdır" &&
                call.TerminalSplits.Any(split => ambiguous.Source.GetText(split.Operand) == "Uzun Ad" &&
                    ambiguous.Source.GetText(split.Callable) == "Veri Yazdır")));
            var bare = Parse("Ekran'dan Konsol'a yazdır.");
            Require(Calls(bare).Any(call => call.Destination is not null && call.TerminalSplits.IsEmpty &&
                bare.Source.GetText(call.Parts[^1].Span) == "yazdır"));

            Error("Ekran'dan Konsol'a X'ın.", "E_PARSE", 19, 5);
            Error("Konsol'a 1, X'a.", "E_PARSE", 12, 3);
            Error("Ekran'dan Konsol'a 1 X'ın yazdır.", "E_PARSE", 21, 13);
            Error("(1+2)yi X'ın F.", "E_PARSE", 8, 7);
        });
        Check("role placement and complete call structure", () =>
        {
            Error("1, F.", "E_PARSE", 0, 1);
            Error("1yi ise {}", "E_PARSE", 0, 3);
            Error("1+2yi F.", "E_PARSE", 0, 5);
            Error("1yi >> F.", "E_PARSE", 0, 3);
            Error("1. Parametreye.", "E_PARSE", 0, 14);
            Error("Konsol'a 1+2 F.", "E_PARSE", 10, 1);
            Require(Value(Parse("(1+2)yi F.")) is InvocationSyntax
                { Parts: [RoleSyntax { Value: GroupSyntax { Value: BinarySyntax } }, NameSyntax] });
            Require(Value(Parse("Konsol'a (1+2) F.")) is InvocationSyntax
                { Parts: [NameSyntax, GroupSyntax { Value: BinarySyntax }, NameSyntax] });
            Require(Value(Parse("1. Parametreye 2. Parametreyi ekle.")) is InvocationSyntax
                { Parts: [ParameterSyntax, ParameterSyntax, NameSyntax] });
        });
        Check("projection and candidate work budgets", () =>
        {
            foreach (var source in new[]
            {
                string.Join("+", Enumerable.Repeat("1", 2_000)) + ".",
                "A" + string.Concat(Enumerable.Repeat("_1_", 2_000)) + "."
            })
            {
                var tree = Parse(source);
                Require(tree.Statements.Length == 1);
                try { Projection.Program(tree); }
                catch (ProjectionLimitException) { continue; }
                throw new InvalidOperationException("Deep semantic projection must report unavailable.");
            }
            var deeplyNested = "A" + string.Concat(Enumerable.Repeat("_B", 150)) +
                "_-1" + new string('_', 151) + ".";
            Require(Value(Parse(deeplyNested)) is SelectorSyntax);
            var adversarial = string.Join("+", Enumerable.Repeat("(A_B_-1_-2_)", 10)) + ".";
            try { Parse(adversarial); }
            catch (SourceException error) when (error.Diagnostic.Code == "E_RESOURCE") { return; }
            throw new InvalidOperationException("Expected bounded candidate work on adversarial input.");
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

    private static IEnumerable<InvocationSyntax> Calls(ProgramSyntax program)
    {
        var statements = program.Statements[0] is SyntaxAlternatives alternatives
            ? alternatives.Options : [program.Statements[0]];
        return statements.OfType<ExpressionStatementSyntax>()
            .Select(statement => statement.Value).OfType<InvocationSyntax>();
    }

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
