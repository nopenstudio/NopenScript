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
    private readonly int[] underscoresAfter;
    private readonly int[] wordRunEnd;
    private long remainingWork;
    private SyntaxSearch? search;

    // Budgets for speculative syntax work, independent of grammar nesting.
    private const int MaxCandidateStates = 64;
    private const int WorkPerToken = 32;

    private sealed class SyntaxSearch
    {
        private ImmutableArray<bool> prefix;
        private Queue<ImmutableArray<bool>>? pending;
        private ImmutableArray<bool>.Builder? decisions;

        public void Begin(ImmutableArray<bool> choices)
        {
            prefix = choices;
            decisions?.Clear();
        }

        public bool TryNext(out ImmutableArray<bool> choices)
        {
            if (pending is not null && pending.TryDequeue(out choices))
                return true;
            choices = default;
            return false;
        }

        public bool Choose(bool preferred, Func<SourceException> exhausted)
        {
            decisions ??= ImmutableArray.CreateBuilder<bool>();
            var index = decisions.Count;
            if (index < prefix.Length)
            {
                decisions.Add(prefix[index]);
                return prefix[index];
            }

            pending ??= new Queue<ImmutableArray<bool>>();
            if (pending.Count == MaxCandidateStates)
                throw exhausted();
            decisions.Add(!preferred);
            pending.Enqueue(decisions.ToImmutable());
            decisions[index] = preferred;
            return preferred;
        }
    }

    private Parser(LexedSource input, int maxDepth)
    {
        this.input = input;
        this.maxDepth = maxDepth;
        remainingWork = (long)input.Tokens.Length * WorkPerToken;
        (underscoresAfter, wordRunEnd) = IndexTokens(input.Tokens);
    }

    public const int DefaultMaxDepth = 256;

    public static ProgramSyntax Parse(SourceText source, int maxDepth = DefaultMaxDepth) =>
        Parse(Lexer.Lex(source), maxDepth);

    public static SyntaxNode Parse(SourceText source, SourceDialect dialect, V6SyntaxContext? context = null) => dialect switch
    {
        SourceDialect.V051 when context is null => Parse(source),
        SourceDialect.V60 => V6Parser.Parse(source, context),
        _ => throw new ArgumentException("Unsupported dialect or syntax context.")
    };

    /// <summary>Hosts may lower the resource budget. Lexed input must come from the accepted lexer.</summary>
    public static ProgramSyntax Parse(LexedSource input, int maxDepth = DefaultMaxDepth)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (input.Dialect != SourceDialect.V051)
            throw new ArgumentException("Use V6Parser for an explicit v6.0 token stream.", nameof(input));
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
    private SyntaxToken Take()
    {
        if (--remainingWork < 0)
            throw BudgetError();
        return input.Tokens[position++];
    }

    private static (int[] UnderscoresAfter, int[] WordRunEnd) IndexTokens(ImmutableArray<SyntaxToken> tokens)
    {
        var counts = new int[tokens.Length];
        var wordEnds = new int[tokens.Length];
        wordEnds[^1] = tokens.Length - 1;
        var count = 0;
        var delimiters = new Stack<(TokenKind Open, int Outside)>();
        for (var i = tokens.Length - 2; i >= 0; i--)
        {
            var token = tokens[i];
            var next = tokens[i + 1];
            wordEnds[i] = token.Kind == TokenKind.Identifier ? wordEnds[i + 1] : i;
            // A statement terminator can only cut off suffix viability in its own
            // balanced region. Retain the suffix outside the group/block.
            switch (token.Kind)
            {
                case TokenKind.RightParen: delimiters.Push((TokenKind.LeftParen, count)); break;
                case TokenKind.RightBracket: delimiters.Push((TokenKind.LeftBracket, count)); break;
                case TokenKind.RightBrace: delimiters.Push((TokenKind.LeftBrace, count)); break;
                case TokenKind.LeftParen:
                case TokenKind.LeftBracket:
                case TokenKind.LeftBrace:
                    if (delimiters.TryPeek(out var frame) && frame.Open == token.Kind)
                        delimiters.Pop();
                    break;
                case TokenKind.Dot when !(next.Kind == TokenKind.Identifier &&
                    (Adjacent(token, next) || IsParameterWord(next))):
                    count = delimiters.TryPeek(out var region) ? region.Outside : 0;
                    break;
            }
            counts[i] = count;
            if (token.Kind == TokenKind.Underscore)
                count++;
        }
        return (counts, wordEnds);
    }

    private SourceException BudgetError() =>
        Error("Parser candidate work budget exceeded.", code: "E_RESOURCE");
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
            statements.Add(ParseStatementCandidates());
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

    private SyntaxNode ParseStatementCandidates()
    {
        var enclosing = search;
        var start = position;
        var localSearch = new SyntaxSearch();
        search = localSearch;
        var prefix = ImmutableArray<bool>.Empty;
        SourceException? failure = null;
        SyntaxNode? first = null;
        ImmutableArray<SyntaxNode>.Builder? alternatives = null;
        var bestEnd = start;
        var attempts = 0;
        try
        {
            do
            {
                position = start;
                if (++attempts > MaxCandidateStates)
                    throw BudgetError();
                localSearch.Begin(prefix);
                try
                {
                    var result = ParseStatement();
                    if (first is null)
                    {
                        first = result;
                        bestEnd = position;
                    }
                    else if (position == bestEnd)
                    {
                        alternatives ??= ImmutableArray.CreateBuilder<SyntaxNode>();
                        alternatives.Add(result);
                    }
                    else
                        throw BudgetError();
                }
                catch (SourceException error) when (error.Diagnostic.Code == "E_PARSE")
                {
                    if (failure is null || error.Diagnostic.Span.Start.ByteOffset > failure.Diagnostic.Span.Start.ByteOffset)
                        failure = error;
                }
            } while (localSearch.TryNext(out prefix));

            if (first is null)
                throw failure!;
            position = bestEnd;
            return alternatives is null ? first : new SyntaxAlternatives([first, .. alternatives], first.Span);
        }
        finally { search = enclosing; }
    }

    private bool Choose(bool preferred) => search?.Choose(preferred, BudgetError) ?? preferred;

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
            var right = RequireValue(ParseExpression());
            return new BindSyntax(target, colon, right, Through(value.Span, Terminator().Span));
        }
        if (At("ise"))
        {
            RequireValue(value);
            var keyword = Take();
            if (At(TokenKind.Colon))
                Take();
            var body = Nested(ParseStatement);
            return new ConditionalSyntax(value, keyword, body, Through(value.Span, body.Span));
        }
        if (At("tut"))
        {
            var keep = Take();
            RequireValue(value is RoleSyntax role ? role.Value : value);
            return new EmitSyntax(value, keep, Through(value.Span, Terminator().Span));
        }

        if (value is NameSyntax targetName && HasLeftPipelineAfterQualifiedName(targetName))
            value = ParseQualifiedTail(targetName);
        value = At(TokenKind.ShiftRight) || At(TokenKind.ShiftLeft)
            ? ParsePipeline(value) : ParseInvocationTail(value);
        RequireValue(value);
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
            RequireValue(left);
            var target = ParseQualifiedName();
            return new PipelineSyntax(left, op, target, Through(left.Span, target.Span));
        }
        if (left is not (NameSyntax or QualifiedNameSyntax))
            throw Error("A left pipeline needs a callable name.", left.Span);
        var argument = RequireValue(ParseExpression());
        return new PipelineSyntax(argument, op, left, Through(left.Span, argument.Span));
    }

    private SyntaxNode ParseExpression()
    {
        var left = ParseWith();
        if (At(TokenKind.Equals))
        {
            var op = Take();
            var right = ParseWith();
            left = new BinarySyntax(RequireValue(left), op, RequireValue(right), Through(left.Span, right.Span));
        }
        if (At("değil"))
        {
            var op = Take();
            left = new UnarySyntax(op, RequireValue(left), Through(left.Span, op.Span));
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
        values.Add(RequireValue(first));
        while (At("ile"))
        {
            operators.Add(Take());
            values.Add(RequireValue(ParseSum()));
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
            left = new BinarySyntax(RequireValue(left), op, RequireValue(right), Through(left.Span, right.Span));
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
            left = new BinarySyntax(RequireValue(left), op, RequireValue(right), Through(left.Span, right.Span));
        }
        return left;
    }

    private SyntaxNode ParseUnary()
    {
        if (!At(TokenKind.Minus))
            return ParsePostfix();
        var op = Take();
        var operand = RequireValue(Nested(ParseUnary));
        return new UnarySyntax(op, operand, Through(op.Span, operand.Span));
    }

    private SyntaxNode ParsePostfix(bool splitDestination = false)
    {
        var value = ParsePrimary(splitDestination);
        while (At(TokenKind.SubscriptDigits) || OpensSelector())
        {
            RequireValue(value);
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
        if (underscoresAfter[position] <= selectorDepth ||
            (!StartsPrimary(next) && next.Kind != TokenKind.Minus))
            return false;
        var roleOrOperator = next.Kind == TokenKind.Minus ||
            (next.Kind == TokenKind.Identifier && IsPostfixRole(FindSuffix(next.CanonicalName)));
        if (!roleOrOperator && next.Kind == TokenKind.Identifier &&
            input.Tokens[wordRunEnd[position + 1]].Kind is TokenKind.Underscore or TokenKind.SubscriptDigits)
            return true;
        return Choose(!roleOrOperator);
    }

    private static bool StartsPrimary(SyntaxToken token) =>
        token.Literal is not null || token.Kind is TokenKind.Identifier or TokenKind.LeftParen or TokenKind.LeftBracket ||
        Keyword(token, "bu");

    private SyntaxNode ParsePrimary(bool splitDestination)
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
            return ParseName(splitPostfix: true, splitDestination: splitDestination);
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

    private static bool IsParameterWord(SyntaxToken token) => token.CanonicalName is
        "parametrenin" or "parametreyi" or "parametreye" or "parametre";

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
            items.Add(RequireValue(ParseExpression()));
            if (!At(TokenKind.Comma))
                return items.ToImmutable();
            Take();
        } while (true);
    }

    private GroupSyntax ParseGroup() => Nested(() =>
    {
        var open = Expect(TokenKind.LeftParen);
        var value = At(TokenKind.LeftBrace) ? ParseBlock() : ParseInvocationTail(ParseRole(ParseExpression()));
        RequireValue(value);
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

    private NameSyntax ParseName(bool singleWord = false, bool splitPostfix = false, bool splitDestination = false)
    {
        var tokens = ImmutableArray.CreateBuilder<SyntaxToken>();
        var candidates = ImmutableArray.CreateBuilder<SuffixCandidate>();
        var start = Current.Span;
        do
        {
            var token = Take();
            var firstCandidate = candidates.Count;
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
            if (splitPostfix && !singleWord && At(TokenKind.Identifier) &&
                HasLeadingSplit(candidates, firstCandidate, splitDestination))
                break;
        } while (!singleWord && At(TokenKind.Identifier));

        return new(tokens.ToImmutable(), candidates.ToImmutable(), Through(start, tokens[^1].Span));
    }

    private bool HasLeadingSplit(ImmutableArray<SuffixCandidate>.Builder candidates, int start, bool splitDestination)
    {
        var end = wordRunEnd[position];
        var following = input.Tokens[end];
        var indexed = following.Kind is TokenKind.Underscore or TokenKind.SubscriptDigits;
        var explicitDestination = following.Kind == TokenKind.Apostrophe &&
            end + 1 < input.Tokens.Length && FindSuffix(input.Tokens[end + 1].CanonicalName) == SuffixRole.Transfer;
        var implicitDestination = !explicitDestination && Current.CanonicalName is { Length: > 1 } word &&
            Suffixes.Any(suffix => suffix.Role == SuffixRole.Transfer &&
                word.Length > suffix.Text.Length && word.EndsWith(suffix.Text, StringComparison.Ordinal));
        for (var i = start; i < candidates.Count; i++)
        {
            var candidate = candidates[i];
            if (candidate.Role == SuffixRole.Inner && implicitDestination && !indexed)
                return Choose(true);
            if (IsLeadingRole(candidate.Role) && (indexed ||
                (candidate.Role == SuffixRole.Inner && explicitDestination) ||
                (candidate.Role == SuffixRole.Transfer && splitDestination)))
                return candidate.Apostrophe is not null || Choose(true);
        }
        return false;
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

    private static bool IsTransferParameter(SyntaxNode syntax) =>
        syntax is ParameterSyntax parameter && parameter.Parameter.Candidates.Any(candidate =>
            candidate.Role == SuffixRole.Transfer &&
            (candidate.Apostrophe is not null ||
             candidate.Base.ByteLength == "parametre".Length));

    private static bool IsExplicitNonValueName(SyntaxNode value) =>
        value is NameSyntax name && name.Candidates.Any(candidate =>
            candidate.Apostrophe is not null && candidate.Suffix.End == name.Span.End &&
            (IsLeadingRole(candidate.Role) || candidate.Role == SuffixRole.Enter));

    private SyntaxNode RequireValue(SyntaxNode value)
    {
        if (IsTransferParameter(value) || value is RoleSyntax || IsExplicitNonValueName(value))
            throw Error("This role is not valid in a value expression.", value.Span);
        return value;
    }

    private static bool IsPostfix(SyntaxNode syntax) => syntax is
        LiteralSyntax or NameSyntax or SelfSyntax or GroupSyntax or ListSyntax or SelectorSyntax or ParameterSyntax;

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

    private static bool IsLeadingRole(SuffixRole role) =>
        role is SuffixRole.Inner or SuffixRole.Transfer or SuffixRole.Configure;

    private static bool CanPrecedeFirstArgument(SyntaxNode value) => value switch
    {
        NameSyntax name => EndsWithRole(name, IsLeadingRole),
        ParameterSyntax => true,
        _ => false
    };

    private static bool IsCombined(WithSyntax group) =>
        group.Operands is [NameSyntax, var argument] && IsPostfix(argument);

    private static bool IsCallableName(SyntaxNode syntax) => syntax switch
    {
        NameSyntax name => name.Tokens.All(token => token.Kind == TokenKind.Identifier),
        QualifiedNameSyntax qualified => qualified.Segments.All(IsCallableName),
        _ => false
    };

    private static ImmutableArray<OperandCallableSplit> TerminalSplits(SyntaxNode terminal)
    {
        var name = terminal switch
        {
            NameSyntax bare => bare,
            QualifiedNameSyntax qualified when qualified.Segments.Skip(1).All(IsCallableName) =>
                qualified.Segments[0],
            _ => null
        };
        if (name is null)
            return [];

        // A glued apostrophe and its suffix form one word unit. Only a complete
        // postfix operand before a plain callable word boundary is a split.
        var lastNonCallable = -1;
        for (var i = 0; i < name.Tokens.Length; i++)
            if (name.Tokens[i].Kind != TokenKind.Identifier)
                lastNonCallable = i;
        var splits = ImmutableArray.CreateBuilder<OperandCallableSplit>();
        for (var i = 0; i < name.Tokens.Length;)
        {
            var end = name.Tokens[i++].Span.End;
            SuffixRole? role = null;
            if (i < name.Tokens.Length && name.Tokens[i].Kind == TokenKind.Apostrophe)
            {
                role = FindSuffix(name.Tokens[i + 1].CanonicalName);
                end = name.Tokens[i + 1].Span.End;
                i += 2;
            }

            if (i < name.Tokens.Length && i > lastNonCallable &&
                (role is null || IsPostfixRole(role) || role == SuffixRole.Explicit))
                splits.Add(new(new(name.Span.Start, end), new(name.Tokens[i].Span.Start, terminal.Span.End)));

            // An explicit terminal role completes this operand. Enter can
            // continue the operand through another child path segment.
            if (role is not (null or SuffixRole.Enter))
                break;
        }
        return splits.ToImmutable();
    }

    private SyntaxNode ParseInvocationTail(SyntaxNode first)
    {
        if (!At(TokenKind.Comma) && !StartsPrimary(Current))
        {
            if (first is not NameSyntax words)
                return first;
            var explicitTerminal = words.Candidates.Any(candidate =>
                candidate.Apostrophe is not null && candidate.Suffix.End == words.Span.End);
            if (explicitTerminal && words.Candidates.Any(candidate => candidate.Apostrophe is not null &&
                candidate.Suffix.End.ByteOffset < words.Span.End.ByteOffset && IsLeadingRole(candidate.Role)))
                throw Error("Expected a callable after the operand.", words.Span);
            if (!explicitTerminal && words.Candidates.Any(candidate =>
                candidate.Suffix.End.ByteOffset < words.Span.End.ByteOffset && IsLeadingRole(candidate.Role)) &&
                ParseQualifiedTail(words) is QualifiedNameSyntax qualified)
            {
                if (!qualified.Segments.Skip(1).All(IsCallableName))
                    throw Error("Expected a qualified callable name.", qualified.Span);
                return new InvocationSyntax([qualified], [], qualified.Span);
            }
            return first;
        }

        bool HasCallPrefix(SyntaxNode syntax) => CanPrecedeFirstArgument(syntax) ||
            syntax is RoleSyntax decorated && IsPostfix(decorated.Value) ||
            syntax is RoleSyntax { Value: WithSyntax with } && IsCombined(with) ||
            syntax is WithSyntax combined && IsCombined(combined);
        var commaAfterInlineOperand = At(TokenKind.Comma) && first is NameSyntax inline &&
            inline.Candidates.Any(c => IsLeadingRole(c.Role) && c.Suffix.End.ByteOffset < inline.Span.End.ByteOffset);
        if (!HasCallPrefix(first) && !commaAfterInlineOperand)
            throw first is NameSyntax ? Error("Expected a comma or a callable name.") :
                Error("A call needs a syntactically valid receiver or suffixed operand.", first.Span);
        if (At(TokenKind.Comma) && !commaAfterInlineOperand)
            throw Error("A comma must separate explicit call arguments.", Current.Span);

        var parts = ImmutableArray.CreateBuilder<SyntaxNode>();
        var commas = ImmutableArray.CreateBuilder<SyntaxToken>();
        parts.Add(first);
        var singleOperandCall = first is RoleSyntax or WithSyntax;
        var innerOwner = first is NameSyntax owner && EndsWithRole(owner, role => role == SuffixRole.Inner);
        var hasExplicitOperand = commaAfterInlineOperand;
        NameSyntax? destination = null;
        var lastSeparated = false;
        var terminalAllowsOperand = false;
        while (At(TokenKind.Comma) || StartsPrimary(Current))
        {
            var separated = At(TokenKind.Comma);
            if (separated)
            {
                if (!hasExplicitOperand)
                    throw Error("A comma must separate explicit call arguments.");
                commas.Add(Take());
                if (!StartsPrimary(Current))
                    throw Error("Expected an argument after comma.");
            }
            else if (!At(TokenKind.Identifier) && (hasExplicitOperand || !CanPrecedeFirstArgument(first)))
                throw Error("Expected a comma or callable name.");

            // A destination does not fill the first explicit operand slot. A later
            // operand needs a comma, and grouped/combined calls already have one.
            terminalAllowsOperand = !singleOperandCall && (separated || !hasExplicitOperand);
            var part = ParseRole(ParsePostfix(splitDestination: !separated && innerOwner && parts.Count == 1));
            if (part is NameSyntax name)
                part = ParseQualifiedTail(name);
            if (singleOperandCall && (parts.Count > 1 || separated ||
                part is not (NameSyntax or QualifiedNameSyntax)))
                throw Error("This call form requires one operand followed by a callable.", part.Span);
            if (!separated && hasExplicitOperand && part is not (NameSyntax or QualifiedNameSyntax))
                throw Error("Expected comma before the next operand.", part.Span);
            if (!separated && innerOwner && parts.Count == 1 &&
                part is NameSyntax possibleDestination &&
                EndsWithRole(possibleDestination, role => role == SuffixRole.Transfer) &&
                (At(TokenKind.Comma) || StartsPrimary(Current)) && Choose(true))
            {
                destination = possibleDestination;
            }
            else
                hasExplicitOperand = true;
            parts.Add(part);
            lastSeparated = separated;
        }

        var terminal = parts[^1];
        if (terminal is not (NameSyntax or QualifiedNameSyntax))
            throw Error("Expected a callable name.");
        var splits = terminalAllowsOperand ? TerminalSplits(terminal) : [];
        var bareCallableAllowed = !lastSeparated && IsCallableName(terminal);
        if (!bareCallableAllowed && splits.IsEmpty)
            throw Error("Expected a callable name after the operand.", terminal.Span);
        return new InvocationSyntax(parts.ToImmutable(), commas.ToImmutable(), Through(first.Span, terminal.Span))
        {
            Destination = destination,
            TerminalSplits = splits
        };
    }
}
