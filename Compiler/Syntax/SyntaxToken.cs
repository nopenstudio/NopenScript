using System.Collections.Immutable;

namespace Nopen.Compiler.Syntax;

public enum TokenKind
{
    EndOfFile, Identifier, MacroName, Keyword,
    IntegerLiteral, DecimalLiteral, ByteLiteral, CharacterLiteral, TextLiteral,
    Apostrophe, SubscriptDigits, Underscore, Dot, Comma, Colon,
    LeftBracket, RightBracket, LeftBrace, RightBrace, LeftParen, RightParen,
    Plus, Minus, Star, Slash, Equals, ShiftRight, ShiftLeft,
}

public enum SourceDialect { V051, V60 }

public enum LiteralKind { Integer, Decimal, Byte, Character, Text }

/// <summary>Numeric spelling stays in the token span. Quoted scalars are decoded without using a terminator.</summary>
public readonly record struct LiteralLexeme(LiteralKind Kind, string? DecodedText);

public readonly record struct SyntaxToken(
    TokenKind Kind, SourceSpan Span, string? CanonicalName = null, LiteralLexeme? Literal = null);

/// <summary>Lexer input and immutable token sequence. A later parser owns syntax interpretation.</summary>
public sealed record LexedSource(SourceText Source, ImmutableArray<SyntaxToken> Tokens)
{
    public SourceDialect Dialect { get; init; }
}

public abstract record SyntaxNode
{
    public SourceSpan Span { get; }

    protected SyntaxNode(SourceSpan span) => Span = span;
}

public sealed record LiteralSyntax : SyntaxNode
{
    public SyntaxToken Token { get; }
    public LiteralLexeme Literal { get; }
    public string RawText { get; }

    public LiteralSyntax(SourceText source, SyntaxToken token) : base(token.Span)
    {
        Literal = token.Literal ?? throw new ArgumentException("A literal token is required.", nameof(token));
        Token = token;
        RawText = source.GetText(token.Span);
    }
}
