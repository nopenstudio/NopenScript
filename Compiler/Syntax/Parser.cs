using System.Collections.Immutable;
using System.Text;

namespace Nopen.Compiler.Syntax;

/// <summary>Parses accepted lexer tokens into syntax without resolving names or executing expressions.</summary>
public sealed class Parser
{
    private readonly LexedSource input;
    private readonly int maxDepth;
    private int position;
    private int depth;
    private int selectorDepth;

    private Parser(LexedSource input, int maxDepth)
    {
        this.input = input;
        this.maxDepth = maxDepth;
    }

    public const int DefaultMaxDepth = 256;

    public static ProgramSyntax Parse(SourceText source, int maxDepth = DefaultMaxDepth) =>
        Parse(Lexer.Lex(source), maxDepth);

    /// <summary>Hosts may lower the resource budget. Lexed input must come from the accepted lexer.</summary>
    public static ProgramSyntax Parse(LexedSource input, int maxDepth = DefaultMaxDepth)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxDepth, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxDepth, DefaultMaxDepth);
        if (input.Tokens.IsDefaultOrEmpty || input.Tokens[^1].Kind != TokenKind.EndOfFile)
            throw new ArgumentException("Lexer EOF is required.", nameof(input));
        var parser = new Parser(input, maxDepth);
        var start = parser.Current.Span.Start;
        var (declarations, statements) = parser.ParseBody(TokenKind.EndOfFile);
        var eof = parser.Expect(TokenKind.EndOfFile);
        return new(input.Source, declarations, statements, new(start, eof.Span.End));
    }

    private SyntaxToken Current => input.Tokens[position];
    private SyntaxToken Peek(int offset) => input.Tokens[Math.Min(position + offset, input.Tokens.Length - 1)];
    private SyntaxToken Take() => input.Tokens[position++];
    private bool At(TokenKind kind) => Current.Kind == kind;
    private bool At(string keyword) => Keyword(Current, keyword);
    private static bool Keyword(SyntaxToken token, string keyword) =>
        token.Kind == TokenKind.Keyword && token.CanonicalName == keyword;
    private static bool Adjacent(SyntaxToken left, SyntaxToken right) => Adjacent(left.Span, right.Span);
    private static bool Adjacent(SourceSpan left, SourceSpan right) => left.End.ByteOffset == right.Start.ByteOffset;
    private static SourceSpan Through(SourceSpan start, SourceSpan end) => new(start.Start, end.End);

    private SourceException Error(string message, SourceSpan? span = null, string code = "E_PARSE") =>
        new(new(code, message, input.Source.Name, span ?? Current.Span));

    private SyntaxToken Expect(TokenKind kind)
    {
        if (!At(kind))
            throw Error($"Expected {kind}.");
        return Take();
    }

    private T Nested<T>(Func<T> parse)
    {
        if (depth == maxDepth)
            throw Error("Parser nesting budget exceeded.", code: "E_RESOURCE");
        depth++;
        try { return parse(); }
        finally { depth--; }
    }

    private (ImmutableArray<DeclarationSyntax>, ImmutableArray<SyntaxNode>) ParseBody(TokenKind end)
    {
        var declarations = ImmutableArray.CreateBuilder<DeclarationSyntax>();
        var statements = ImmutableArray.CreateBuilder<SyntaxNode>();
        while (At("oluştur"))
            declarations.Add(ParseDeclaration());
        while (!At(end) && !At(TokenKind.EndOfFile))
        {
            if (At("oluştur"))
                throw Error("Declarations must precede statements in their scope.");
            statements.Add(ParseStatement());
        }
        return (declarations.ToImmutable(), statements.ToImmutable());
    }

    private BlockSyntax ParseBlock() => Nested(() =>
    {
        var open = Expect(TokenKind.LeftBrace);
        var (declarations, statements) = ParseBody(TokenKind.RightBrace);
        var close = Expect(TokenKind.RightBrace);
        return new BlockSyntax(declarations, statements, Through(open.Span, close.Span));
    });

    private DeclarationSyntax ParseDeclaration()
    {
        var start = Take();
        var name = Expect(TokenKind.MacroName);
        if (At(TokenKind.Dot))
            return new(name, null, null, Through(start.Span, Terminator().Span));

        Expect(TokenKind.Colon);
        var signature = At(TokenKind.LeftBrace) ? null : ParseSignature();
        var body = ParseBlock();
        return new(name, signature, body, Through(start.Span, body.Span));
    }

    private SignatureSyntax ParseSignature()
    {
        var start = Current.Span;
        if (At(TokenKind.LeftParen))
        {
            Take();
            return new([], Through(start, Expect(TokenKind.RightParen).Span));
        }

        var types = ImmutableArray.CreateBuilder<SyntaxNode>();
        do
        {
            if (At(TokenKind.MacroName))
            {
                var token = Take();
                types.Add(new NameSyntax([token], [], token.Span));
            }
            else
                types.Add(ParseQualifiedName());
            if (!At(TokenKind.Comma))
                break;
            Take();
        } while (true);
        return new(types.ToImmutable(), Through(start, types[^1].Span));
    }

    private SyntaxNode ParseStatement()
    {
        if (At(TokenKind.LeftBrace))
            return ParseBlock();
        if (At("tekrarla"))
        {
            var repeat = Take();
            return new RepeatSyntax(repeat, Through(repeat.Span, Terminator().Span));
        }

        var value = ParseRole(ParseExpression());
        if (At(TokenKind.Colon) && value is NameSyntax or SelfSyntax)
        {
            var colon = Take();
            var target = value as NameSyntax ?? new NameSyntax(
                [((SelfSyntax)value).Token], [], value.Span);
            var right = ParseExpression();
            return new BindSyntax(target, colon, right, Through(value.Span, Terminator().Span));
        }
        if (At("ise"))
        {
            var keyword = Take();
            if (At(TokenKind.Colon))
                Take();
            var body = Nested(ParseStatement);
            return new ConditionalSyntax(value, keyword, body, Through(value.Span, body.Span));
        }
        if (At("tut"))
        {
            var keep = Take();
            return new EmitSyntax(value, keep, Through(value.Span, Terminator().Span));
        }

        if (value is NameSyntax targetName && HasLeftPipelineAfterQualifiedName(targetName))
            value = ParseQualifiedTail(targetName);
        value = At(TokenKind.ShiftRight) || At(TokenKind.ShiftLeft)
            ? ParsePipeline(value) : ParseInvocationTail(value);
        if (value is RoleSyntax)
            throw Error("A postfix role needs a call or Tut.");
        return new ExpressionStatementSyntax(value, Through(value.Span, Terminator().Span));
    }

    private SyntaxToken Terminator()
    {
        var dot = Expect(TokenKind.Dot);
        if (Adjacent(dot, Current) && Current.Kind is not (
            TokenKind.EndOfFile or TokenKind.RightBrace or TokenKind.RightParen or TokenKind.RightBracket))
            throw Error("A statement dot must be followed by trivia, a closing delimiter, or EOF.", dot.Span);
        return dot;
    }

    private SyntaxNode ParsePipeline(SyntaxNode left)
    {
        var op = Take();
        if (op.Kind == TokenKind.ShiftRight)
        {
            var target = ParseQualifiedName();
            return new PipelineSyntax(left, op, target, Through(left.Span, target.Span));
        }
        if (left is not (NameSyntax or QualifiedNameSyntax))
            throw Error("A left pipeline needs a callable name.", left.Span);
        var argument = ParseExpression();
        return new PipelineSyntax(argument, op, left, Through(left.Span, argument.Span));
    }

    private SyntaxNode ParseExpression()
    {
        var left = ParseWith();
        if (At(TokenKind.Equals))
        {
            var op = Take();
            var right = ParseWith();
            left = new BinarySyntax(left, op, right, Through(left.Span, right.Span));
        }
        if (At("değil"))
        {
            var op = Take();
            left = new UnarySyntax(op, left, Through(left.Span, op.Span));
        }
        return left;
    }

    private SyntaxNode ParseWith()
    {
        var first = ParseSum();
        if (!At("ile"))
            return first;
        var values = ImmutableArray.CreateBuilder<SyntaxNode>();
        var operators = ImmutableArray.CreateBuilder<SyntaxToken>();
        values.Add(first);
        while (At("ile"))
        {
            operators.Add(Take());
            values.Add(ParseSum());
        }
        return new WithSyntax(values.ToImmutable(), operators.ToImmutable(), Through(first.Span, values[^1].Span));
    }

    private SyntaxNode ParseSum()
    {
        var left = ParseProduct();
        while (Current.Kind is TokenKind.Plus or TokenKind.Minus)
        {
            var op = Take();
            var right = ParseProduct();
            left = new BinarySyntax(left, op, right, Through(left.Span, right.Span));
        }
        return left;
    }

    private SyntaxNode ParseProduct()
    {
        var left = ParseUnary();
        while (Current.Kind is TokenKind.Star or TokenKind.Slash)
        {
            var op = Take();
            var right = ParseUnary();
            left = new BinarySyntax(left, op, right, Through(left.Span, right.Span));
        }
        return left;
    }

    private SyntaxNode ParseUnary()
    {
        if (!At(TokenKind.Minus))
            return ParsePostfix();
        var op = Take();
        var operand = Nested(ParseUnary);
        return new UnarySyntax(op, operand, Through(op.Span, operand.Span));
    }

    private SyntaxNode ParsePostfix()
    {
        var value = ParsePrimary();
        while (At(TokenKind.SubscriptDigits) || OpensSelector())
        {
            if (At(TokenKind.SubscriptDigits))
            {
                var digits = Take();
                value = new SelectorSyntax(value, [], digits, Through(value.Span, digits.Span));
                continue;
            }

            Take();
            selectorDepth++;
            try
            {
                var coordinates = Nested(() => ParseSeparated(TokenKind.Underscore, allowEmpty: false));
                var close = Expect(TokenKind.Underscore);
                value = new SelectorSyntax(value, coordinates, null, Through(value.Span, close.Span));
            }
            finally { selectorDepth--; }
        }
        return value;
    }

    private bool OpensSelector()
    {
        if (!At(TokenKind.Underscore))
            return false;
        if (selectorDepth == 0)
            return true;
        var next = Peek(1);
        if (next.Kind == TokenKind.Identifier && Adjacent(Current, next) &&
            IsPostfixRole(FindSuffix(next.CanonicalName)) && Peek(2).Kind != TokenKind.Underscore)
            return false;
        return StartsPrimary(next);
    }

    private static bool StartsPrimary(SyntaxToken token) =>
        token.Literal is not null || token.Kind is TokenKind.Identifier or TokenKind.LeftParen or TokenKind.LeftBracket ||
        Keyword(token, "bu");

    private SyntaxNode ParsePrimary()
    {
        if (At(TokenKind.IntegerLiteral) && Peek(1).Kind == TokenKind.Dot &&
            Adjacent(Current, Peek(1)) && Peek(2).Kind == TokenKind.Identifier &&
            IsParameterAccess())
        {
            var ordinal = Take();
            var dot = Take();
            var name = ParseName(singleWord: true);
            return new ParameterSyntax(ordinal, dot, name, Through(ordinal.Span, name.Span));
        }
        if (Current.Literal is not null)
            return new LiteralSyntax(input.Source, Take());
        if (At(TokenKind.Identifier) || (At("bu") && Peek(1).Kind == TokenKind.Apostrophe))
            return ParseName();
        if (At("bu"))
            return new SelfSyntax(Take());
        if (At(TokenKind.LeftBracket))
        {
            var open = Take();
            var items = Nested(() => ParseSeparated(TokenKind.RightBracket, allowEmpty: true));
            return new ListSyntax(items, Through(open.Span, Expect(TokenKind.RightBracket).Span));
        }
        if (At(TokenKind.LeftParen))
            return ParseGroup();

        throw Error("Expected an expression.");
    }

    private bool IsParameterAccess() =>
        Peek(2).CanonicalName is "parametrenin" or "parametreyi" or "parametreye" ||
        (Peek(2).CanonicalName == "parametre" && Peek(3).Kind == TokenKind.Apostrophe &&
         IsPostfixRole(FindSuffix(Peek(4).CanonicalName)));

    private ImmutableArray<SyntaxNode> ParseSeparated(TokenKind closing, bool allowEmpty)
    {
        var items = ImmutableArray.CreateBuilder<SyntaxNode>();
        if (allowEmpty && At(closing))
            return [];
        do
        {
            items.Add(ParseExpression());
            if (!At(TokenKind.Comma))
                return items.ToImmutable();
            Take();
        } while (true);
    }

    private GroupSyntax ParseGroup() => Nested(() =>
    {
        var open = Expect(TokenKind.LeftParen);
        var value = At(TokenKind.LeftBrace) ? ParseBlock() : ParseInvocationTail(ParseRole(ParseExpression()));
        if (value is RoleSyntax)
            throw Error("A postfix role in a group needs a callable.", value.Span);
        return new GroupSyntax(value, Through(open.Span, Expect(TokenKind.RightParen).Span));
    });

    private static readonly (string Text, SuffixRole Role)[] Suffixes =
    [
        ("ın", SuffixRole.Read), ("in", SuffixRole.Read), ("un", SuffixRole.Read), ("ün", SuffixRole.Read),
        ("nın", SuffixRole.Read), ("nin", SuffixRole.Read), ("nun", SuffixRole.Read), ("nün", SuffixRole.Read),
        ("a", SuffixRole.Transfer), ("e", SuffixRole.Transfer), ("ya", SuffixRole.Transfer), ("ye", SuffixRole.Transfer),
        ("ı", SuffixRole.Configure), ("i", SuffixRole.Configure), ("u", SuffixRole.Configure), ("ü", SuffixRole.Configure),
        ("yı", SuffixRole.Configure), ("yi", SuffixRole.Configure), ("yu", SuffixRole.Configure), ("yü", SuffixRole.Configure),
        ("nı", SuffixRole.Configure), ("ni", SuffixRole.Configure), ("nu", SuffixRole.Configure), ("nü", SuffixRole.Configure),
        ("dan", SuffixRole.Inner), ("den", SuffixRole.Inner), ("tan", SuffixRole.Inner), ("ten", SuffixRole.Inner),
        ("ndan", SuffixRole.Inner), ("nden", SuffixRole.Inner),
        ("daki", SuffixRole.Enter), ("deki", SuffixRole.Enter), ("taki", SuffixRole.Enter), ("teki", SuffixRole.Enter),
        ("ndaki", SuffixRole.Enter), ("ndeki", SuffixRole.Enter),
        ("mek", SuffixRole.Explicit), ("mak", SuffixRole.Explicit)
    ];

    private static SuffixRole? FindSuffix(string? canonical)
    {
        foreach (var suffix in Suffixes)
            if (suffix.Text == canonical)
                return suffix.Role;
        return null;
    }

    private static bool IsPostfixRole(SuffixRole? role) =>
        role is SuffixRole.Read or SuffixRole.Transfer or SuffixRole.Configure;

    private NameSyntax ParseName(bool singleWord = false)
    {
        var tokens = ImmutableArray.CreateBuilder<SyntaxToken>();
        var candidates = ImmutableArray.CreateBuilder<SuffixCandidate>();
        var start = Current.Span;
        do
        {
            var token = Take();
            tokens.Add(token);
            if (At(TokenKind.Apostrophe))
            {
                var apostrophe = Take();
                var suffix = Expect(TokenKind.Identifier);
                if (FindSuffix(suffix.CanonicalName) is not { } role)
                    throw Error("Unknown explicit suffix.", suffix.Span);
                tokens.Add(apostrophe);
                tokens.Add(suffix);
                candidates.Add(new(role, token.Span, apostrophe.Span, suffix.Span));
            }
            else
                AddWordCandidates(token, candidates);
        } while (!singleWord && At(TokenKind.Identifier));

        return new(tokens.ToImmutable(), candidates.ToImmutable(), Through(start, tokens[^1].Span));
    }

    private void AddWordCandidates(SyntaxToken token,
        ImmutableArray<SuffixCandidate>.Builder candidates)
    {
        // Inspect only a bounded tail. Computing splitting coordinates from the token end avoids
        // rescanning the entire line for each candidate (including decomposed Turkish suffixes).
        if (token.CanonicalName is not { } canonical ||
            !Suffixes.Any(suffix => canonical.EndsWith(suffix.Text, StringComparison.Ordinal)))
            return;
        var raw = input.Source.GetText(token.Span);
        const int maxSuffixCodeUnits = 6;
        for (var count = 1; count <= Math.Min(maxSuffixCodeUnits, raw.Length - 1); count++)
        {
            var tail = raw.AsSpan(raw.Length - count);
            if (char.IsLowSurrogate(tail[0]))
                continue;
            if (FindSuffix(Unicode15.Canonicalize(tail.ToString())) is not { } role)
                continue;
            var scalarCount = 0;
            foreach (var _ in tail.EnumerateRunes())
                scalarCount++;
            var split = token.Span.End with
            {
                ByteOffset = token.Span.End.ByteOffset - Encoding.UTF8.GetByteCount(tail),
                Column = token.Span.End.Column - scalarCount
            };
            candidates.Add(new(role, new(token.Span.Start, split), null, new(split, token.Span.End)));
        }
    }

    private bool HasLeftPipelineAfterQualifiedName(NameSyntax first)
    {
        var offset = 0;
        var end = first.Span;
        while (Peek(offset).Kind == TokenKind.Dot && Adjacent(end, Peek(offset).Span) &&
            Peek(offset + 1).Kind == TokenKind.Identifier && Adjacent(Peek(offset), Peek(offset + 1)))
        {
            end = Peek(++offset).Span;
            while (Peek(offset + 1).Kind == TokenKind.Identifier)
                end = Peek(++offset).Span;
            offset++;
        }
        return offset > 0 && Peek(offset).Kind == TokenKind.ShiftLeft;
    }

    private SyntaxNode ParseQualifiedName()
    {
        if (!At(TokenKind.Identifier))
            throw Error("Expected a name.");
        return ParseQualifiedTail(ParseName());
    }

    private SyntaxNode ParseQualifiedTail(NameSyntax first)
    {
        if (!At(TokenKind.Dot) || !Adjacent(first.Span, Current.Span) ||
            Peek(1).Kind != TokenKind.Identifier || !Adjacent(Current, Peek(1)))
            return first;
        var segments = ImmutableArray.CreateBuilder<NameSyntax>();
        var dots = ImmutableArray.CreateBuilder<SyntaxToken>();
        segments.Add(first);
        while (At(TokenKind.Dot) && Adjacent(segments[^1].Span, Current.Span) &&
            Peek(1).Kind == TokenKind.Identifier && Adjacent(Current, Peek(1)))
        {
            dots.Add(Take());
            segments.Add(ParseName());
        }
        return new QualifiedNameSyntax(segments.ToImmutable(), dots.ToImmutable(),
            Through(first.Span, segments[^1].Span));
    }

    private SyntaxNode ParseRole(SyntaxNode value)
    {
        if (value is NameSyntax || !At(TokenKind.Identifier) || !Adjacent(value.Span, Current.Span) ||
            FindSuffix(Current.CanonicalName) is not { } role || !IsPostfixRole(role))
            return value;
        var token = Take();
        return new RoleSyntax(value, token, role, Through(value.Span, token.Span));
    }

    private static bool EndsWithRole(NameSyntax name, Func<SuffixRole, bool> test) =>
        name.Candidates.Any(candidate => candidate.Suffix.End == name.Span.End && test(candidate.Role));

    private static bool CanPrecedeFirstArgument(SyntaxNode value) => value switch
    {
        NameSyntax name => EndsWithRole(name, role => role is SuffixRole.Inner or SuffixRole.Transfer or SuffixRole.Configure),
        ParameterSyntax => true,
        _ => false
    };

    private SyntaxNode ParseInvocationTail(SyntaxNode first)
    {
        if (!At(TokenKind.Comma) && !StartsPrimary(Current))
        {
            if (first is NameSyntax words && words.Candidates.Any(candidate =>
                candidate.Suffix.End.ByteOffset < words.Span.End.ByteOffset &&
                candidate.Role is SuffixRole.Inner or SuffixRole.Transfer or SuffixRole.Configure) &&
                ParseQualifiedTail(words) is QualifiedNameSyntax qualified)
                return new InvocationSyntax([qualified], [], qualified.Span);
            return first;
        }

        var parts = ImmutableArray.CreateBuilder<SyntaxNode>();
        var commas = ImmutableArray.CreateBuilder<SyntaxToken>();
        parts.Add(first);
        var previous = first;
        while (At(TokenKind.Comma) || StartsPrimary(Current))
        {
            if (At(TokenKind.Comma))
            {
                commas.Add(Take());
                if (!StartsPrimary(Current))
                    throw Error("Expected an argument after comma.");
            }
            else if (!At(TokenKind.Identifier) && (parts.Count != 1 || !CanPrecedeFirstArgument(first)))
                throw Error("Expected a comma or callable name.");
            else if (At(TokenKind.Identifier) && previous is not (NameSyntax or QualifiedNameSyntax or RoleSyntax or ParameterSyntax or WithSyntax) &&
                     parts.Count == 1)
                throw Error("A callable requires a receiver or a suffixed operand.");

            var part = ParseRole(ParsePostfix());
            if (part is NameSyntax name)
                part = ParseQualifiedTail(name);
            parts.Add(part);
            previous = part;
        }

        if (parts[^1] is not (NameSyntax or QualifiedNameSyntax))
            throw Error("Expected a callable name.");
        return new InvocationSyntax(parts.ToImmutable(), commas.ToImmutable(), Through(first.Span, parts[^1].Span));
    }
}
