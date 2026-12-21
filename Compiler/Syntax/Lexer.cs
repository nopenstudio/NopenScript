using System.Collections.Immutable;
using System.Text;

namespace Nopen.Compiler.Syntax;

/// <summary>Single-pass scanner. Context-dependent name and punctuation roles belong to the parser.</summary>
public sealed class Lexer
{
    private readonly SourceText source;
    private readonly string text;
    private int cursor, bytes, line = 1, column = 1;
    private SyntaxToken previous;
    private readonly SourceDialect dialect;

    public const string UnicodeVersion = Unicode15.Version;

    public Lexer(SourceText source) : this(source, SourceDialect.V051) { }

    public Lexer(SourceText source, SourceDialect dialect)
    {
        if (dialect is not (SourceDialect.V051 or SourceDialect.V60))
            throw new ArgumentOutOfRangeException(nameof(dialect));
        this.dialect = dialect;
        this.source = source;
        text = source.Text;
        bytes = source.BomLength;
        cursor = bytes == 0 ? 0 : 1;
    }

    public static LexedSource Lex(SourceText source) => Lex(source, SourceDialect.V051);

    public static LexedSource Lex(SourceText source, SourceDialect dialect)
    {
        var lexer = new Lexer(source, dialect);
        var tokens = ImmutableArray.CreateBuilder<SyntaxToken>();
        SyntaxToken token;
        do
        {
            token = lexer.ReadNext();
            tokens.Add(token);
        }
        while (token.Kind != TokenKind.EndOfFile);
        return new(source, tokens.ToImmutable()) { Dialect = dialect };
    }

    public SyntaxToken ReadNext()
    {
        previous = ReadToken();
        return previous;
    }

    private SyntaxToken ReadToken()
    {
        SkipTrivia();
        var start = Position;
        if (cursor == text.Length)
            return new(TokenKind.EndOfFile, new(start, start));

        var current = text[cursor];
        if (Unicode15.IsLetter(CurrentRune))
            return ReadName(start);
        if (Digit(current))
            return ReadNumber(start);
        if (Unicode15.IsSubscript(current))
        {
            do Advance(); while (Unicode15.IsSubscript(Peek()));
            return Finish(TokenKind.SubscriptDigits, start);
        }

        if (current == '|')
            return ReadMacroName(start);
        if (dialect == SourceDialect.V051 && current is ('\'' or '’') && IsApostropheBoundary())
        {
            Advance();
            if (cursor == text.Length || !Unicode15.IsLetter(CurrentRune))
                throw Error("E_TAG", "An attached apostrophe must be followed by a name segment.", start);
            return Finish(TokenKind.Apostrophe, start);
        }
        if (current is '"' or '\'')
            return ReadQuoted(start, current);

        var kind = current switch
        {
            '_' => TokenKind.Underscore,
            '.' => TokenKind.Dot,
            ',' => TokenKind.Comma,
            ':' => TokenKind.Colon,
            '[' => TokenKind.LeftBracket,
            ']' => TokenKind.RightBracket,
            '{' => TokenKind.LeftBrace,
            '}' => TokenKind.RightBrace,
            '(' => TokenKind.LeftParen,
            ')' => TokenKind.RightParen,
            '+' => TokenKind.Plus,
            '-' => TokenKind.Minus,
            '*' => TokenKind.Star,
            '/' => TokenKind.Slash,
            '=' => TokenKind.Equals,
            '>' when Peek(1) == '>' => TokenKind.ShiftRight,
            '<' when Peek(1) == '<' => TokenKind.ShiftLeft,
            _ => TokenKind.EndOfFile,
        };
        Advance();
        if (kind == TokenKind.EndOfFile)
            throw Error("E_TAG", current == '\0' ? "NUL is only permitted inside a literal." : "Unexpected source character.", start);
        if (kind is TokenKind.ShiftLeft or TokenKind.ShiftRight)
            Advance();
        return Finish(kind, start);
    }

    private SyntaxToken ReadName(SourcePosition start)
    {
        var first = cursor;
        ReadWord();
        var canonical = Unicode15.Canonicalize(text[first..cursor]);
        var kind = canonical is "oluştur" or "ise" or "değil" or "tekrarla" or "tut" or "ile" or "bu"
            ? TokenKind.Keyword : TokenKind.Identifier;
        return new(kind, new(start, Position), canonical);
    }

    private void ReadWord()
    {
        do Advance(); while (cursor < text.Length && Unicode15.IsContinuation(CurrentRune));
    }

    private SyntaxToken ReadMacroName(SourcePosition start)
    {
        Advance();
        var canonical = new StringBuilder();
        while (cursor < text.Length && Unicode15.IsLetter(CurrentRune))
        {
            var first = cursor;
            ReadWord();
            if (canonical.Length != 0)
                canonical.Append(' ');
            canonical.Append(Unicode15.Canonicalize(text[first..cursor]));
            if (Peek() == '|')
            {
                Advance();
                return new(TokenKind.MacroName, new(start, Position), canonical.ToString());
            }
            if (Peek() is not (' ' or '\t'))
                break;
            do Advance(); while (Peek() is ' ' or '\t');
        }

        if (Peek() == '\uFEFF')
        {
            var bom = Position;
            Advance();
            throw Error("E_TAG", "BOM is only permitted at the start of the source or inside a literal.", bom);
        }

        throw Error("E_TAG", "Expected a delimited Macro Name with one or more words.", start);
    }

    private SyntaxToken ReadNumber(SourcePosition start)
    {
        if (Peek() == '0' && Peek(1) == 'x')
        {
            Advance();
            Advance();
            for (var i = 0; i < 2; i++)
            {
                if (!HexDigit(Peek()))
                    throw Error("E_LITERAL", "A Byte literal requires two ASCII hexadecimal digits.", start);
                Advance();
            }
            if (HexDigit(Peek()) && !IsStandaloneByteSuffixCandidate())
            {
                do Advance(); while (HexDigit(Peek()));
                throw Error("E_LITERAL", "A Byte literal has exactly two hexadecimal digits.", start);
            }
            // A standalone a/e remains an adjacent name token. Roles are for the parser.
            return Literal(TokenKind.ByteLiteral, LiteralKind.Byte, start);
        }

        do Advance(); while (Digit(Peek()));
        if (Peek() == '.' && Digit(Peek(1)))
        {
            Advance();
            do Advance(); while (Digit(Peek()));
            return Literal(TokenKind.DecimalLiteral, LiteralKind.Decimal, start);
        }

        return Literal(TokenKind.IntegerLiteral, LiteralKind.Integer, start);
    }

    private bool IsStandaloneByteSuffixCandidate()
    {
        if ((Peek() | 32) is not ('a' or 'e'))
            return false;
        var afterSuffix = cursor + 1;
        return afterSuffix == text.Length ||
            !Unicode15.IsContinuation(Rune.GetRuneAt(text, afterSuffix));
    }

    private SyntaxToken ReadQuoted(SourcePosition start, char quote)
    {
        Advance();
        var segment = cursor;
        var scalarCount = 0;
        StringBuilder? builder = null;
        while (cursor < text.Length && Peek() != quote && Peek() is not ('\r' or '\n'))
        {
            scalarCount++;
            if (Peek() != '\\')
            {
                Advance();
                continue;
            }

            builder ??= new StringBuilder();
            builder.Append(text.AsSpan(segment, cursor - segment));
            var escapeStart = Position;
            Advance();
            var escape = Peek() switch
            {
                '\\' => '\\', '"' => '"', '\'' => '\'',
                'n' => '\n', 'r' => '\r', 't' => '\t',
                _ => (char?)null
            };
            if (!escape.HasValue)
            {
                if (cursor < text.Length && Peek() is not ('\r' or '\n'))
                    Advance();
                throw Error("E_LITERAL", "Invalid literal escape.", escapeStart);
            }
            builder.Append(escape.Value);
            Advance();
            segment = cursor;
        }
        if (cursor == text.Length || Peek() != quote)
            throw Error("E_LITERAL", "Unterminated quoted literal.", start);
        string decoded;
        if (builder is null)
            decoded = text[segment..cursor];
        else
        {
            builder.Append(text.AsSpan(segment, cursor - segment));
            decoded = builder.ToString();
        }
        Advance();
        if (quote == '\'' && scalarCount != 1)
            throw Error("E_LITERAL", dialect == SourceDialect.V60 && scalarCount == 0
                ? "Empty Character literal." : "A Character literal requires exactly one Unicode scalar.", start);
        return quote == '\''
            ? Literal(TokenKind.CharacterLiteral, LiteralKind.Character, start, decoded)
            : Literal(TokenKind.TextLiteral, LiteralKind.Text, start, decoded);
    }

    private bool IsApostropheBoundary() =>
        previous.Kind is TokenKind.Identifier or TokenKind.Keyword &&
        previous.Span.End.ByteOffset == bytes;

    private void SkipTrivia()
    {
        while (cursor < text.Length)
        {
            if (Peek() is ' ' or '\t' or '\r' or '\n')
                Advance();
            else if (Peek() == '/' && Peek(1) == '/')
            {
                do
                {
                    if (Peek() is '\0' or '\uFEFF')
                    {
                        var start = Position;
                        var message = Peek() == '\0'
                            ? "NUL is only permitted inside a literal."
                            : "BOM is only permitted at the start of the source or inside a literal.";
                        Advance();
                        throw Error("E_TAG", message, start);
                    }
                    Advance();
                }
                while (cursor < text.Length && Peek() is not ('\r' or '\n'));
            }
            else
                return;
        }
    }

    private SourcePosition Position => new(bytes, line, column);
    private Rune CurrentRune => Rune.GetRuneAt(text, cursor);
    private char Peek(int offset = 0) => offset < text.Length - cursor ? text[cursor + offset] : '\0';
    private static bool Digit(char c) => c is >= '0' and <= '9';
    private static bool HexDigit(char c) => Digit(c) || (c | 32) is >= 'a' and <= 'f';

    private void Advance()
    {
        var ch = text[cursor];
        if (ch is '\r' or '\n')
        {
            if (ch == '\r' && Peek(1) == '\n')
            {
                cursor++;
                bytes++;
            }
            cursor++;
            bytes++;
            line++;
            column = 1;
            return;
        }
        if (ch <= 127)
        {
            cursor++;
            bytes++;
        }
        else
        {
            var rune = CurrentRune;
            cursor += rune.Utf16SequenceLength;
            bytes += rune.Utf8SequenceLength;
        }
        column++;
    }

    private SyntaxToken Finish(TokenKind kind, SourcePosition start) => new(kind, new(start, Position));

    private SyntaxToken Literal(TokenKind token, LiteralKind kind, SourcePosition start, string? decoded = null) =>
        new(token, new(start, Position), Literal: new(kind, decoded));

    private SourceException Error(string code, string message, SourcePosition start) =>
        new(new(code, message, source.Name, new(start, Position)));
}
