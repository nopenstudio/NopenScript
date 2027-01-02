using System.Collections.Immutable;
using System.Text;
using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.V07;

/// <summary>
/// Single-pass UTF-8 scanner for NopenScript.
/// Normalizes attached curly apostrophe (’) to straight ('), forbids apostrophes
/// inside macro names, keeps character literals ('a') unambiguous, and applies
/// optional N-way .nst operator replacement tables.
/// </summary>
public sealed class V07Lexer
{
    public const string UnicodeVersion = Unicode15.Version;
    private readonly SourceText source;
    private readonly string text;
    private readonly NstTable table;
    private int cursor, bytes, line = 1, column = 1;
    private V07Token previous;
    private bool hasPrevious;

    private V07Lexer(SourceText source, NstTable? table)
    {
        this.source = source;
        this.table = table ?? NstTable.Empty;
        text = source.Text;
        bytes = source.BomLength;
        cursor = bytes == 0 ? 0 : 1;
    }

    public static ImmutableArray<V07Token> Lex(SourceText source, NstTable? table = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        var lexer = new V07Lexer(source, table);
        var tokens = ImmutableArray.CreateBuilder<V07Token>();
        V07Token token;
        do
        {
            token = lexer.ReadNext();
            tokens.Add(token);
        }
        while (token.Kind != V07TokenKind.EndOfFile);
        return tokens.ToImmutable();
    }

    public static bool TryResolveCoreKeyword(string canonical, out V07TokenKind kind)
    {
        kind = canonical switch
        {
            "oluştur" => V07TokenKind.KwOlustur,
            "kat" => V07TokenKind.KwKat,
            "sil" => V07TokenKind.KwSil,
            "ise" => V07TokenKind.KwIse,
            "değil" => V07TokenKind.KwDegil,
            "tekrarla" => V07TokenKind.KwTekrarla,
            "tut" => V07TokenKind.KwTut,
            "ile" => V07TokenKind.KwIle,
            "bu" => V07TokenKind.KwBu,
            "doğru" => V07TokenKind.KwDogru,
            "yanlış" => V07TokenKind.KwYanlis,
            "özel" => V07TokenKind.KwOzel,
            _ => V07TokenKind.Identifier
        };
        return kind != V07TokenKind.Identifier;
    }

    public static bool IsCoreKeyword(string canonical) => TryResolveCoreKeyword(canonical, out _);

    internal static string CoreSpelling(V07TokenKind kind) => kind switch
    {
        V07TokenKind.KwOlustur => "oluştur", V07TokenKind.KwKat => "kat", V07TokenKind.KwSil => "sil",
        V07TokenKind.KwIse => "ise", V07TokenKind.KwDegil => "değil", V07TokenKind.KwTekrarla => "tekrarla",
        V07TokenKind.KwTut => "tut", V07TokenKind.KwIle => "ile", V07TokenKind.KwBu => "bu",
        V07TokenKind.KwDogru => "doğru", V07TokenKind.KwYanlis => "yanlış",
        V07TokenKind.KwOzel => "özel",
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    public static bool IsReservedKeyword(string canonical, NstTable? table = null) =>
        IsCoreKeyword(canonical) || (table is not null && table.ContainsAlias(canonical));

    private V07Token ReadNext()
    {
        var token = ReadToken();
        previous = token;
        hasPrevious = true;
        return token;
    }

    private V07Token ReadToken()
    {
        SkipTrivia();
        var start = Position;
        bool adjacent = hasPrevious && previous.Span.End.ByteOffset == bytes;
        if (cursor == text.Length)
            return new(V07TokenKind.EndOfFile, new(start, start), AdjacentToPrevious: adjacent);

        var current = text[cursor];
        if (Unicode15.IsLetter(CurrentRune))
            return ReadWordToken(start, adjacent);
        if (Digit(current))
            return ReadNumber(start, adjacent);
        if (Unicode15.IsSubscript(current))
        {
            do Advance(); while (Unicode15.IsSubscript(Peek()));
            return Finish(V07TokenKind.SubscriptDigits, start, adjacent);
        }

        if (current == '|')
            return ReadMacroName(start, adjacent);

        // Attached apostrophe (' or curly ’) immediately after an identifier, bu, ), subscript, or _
        // acts as the v0.7 role-suffix separator and never collides with character literals ('a').
        if (current is ('\'' or '\u2019'))
        {
            if (adjacent && IsApostropheHost(previous.Kind))
            {
                Advance();
                if (cursor == text.Length || !Unicode15.IsLetter(CurrentRune))
                    throw Error("E_TAG", "Kesme işaretinden (') sonra geçerli bir Türkçe rol eki gelmelidir.", start);
                return Finish(V07TokenKind.Apostrophe, start, adjacent);
            }
            if (current == '\'')
                return ReadQuoted(start, '\'', adjacent);
            Advance();
            throw Error("E_TAG", "Eğik kesme işareti (’) yalnızca isme veya paranteze bitişik rol eki ayracı olarak kullanılabilir.", start);
        }

        if (current == '"')
            return ReadQuoted(start, '"', adjacent);

        var kind = current switch
        {
            '_' => V07TokenKind.Underscore,
            '.' => V07TokenKind.Dot,
            ',' => V07TokenKind.Comma,
            ':' => V07TokenKind.Colon,
            '[' => V07TokenKind.LeftBracket,
            ']' => V07TokenKind.RightBracket,
            '{' => V07TokenKind.LeftBrace,
            '}' => V07TokenKind.RightBrace,
            '(' => V07TokenKind.LeftParen,
            ')' => V07TokenKind.RightParen,
            '+' => V07TokenKind.Plus,
            '-' => V07TokenKind.Minus,
            '*' => V07TokenKind.Star,
            '/' => V07TokenKind.Slash,
            '=' => V07TokenKind.Equals,
            '>' when Peek(1) == '>' => V07TokenKind.ShiftRight,
            '<' when Peek(1) == '<' => V07TokenKind.ShiftLeft,
            _ => V07TokenKind.EndOfFile
        };
        Advance();
        if (kind == V07TokenKind.EndOfFile)
            throw Error("E_TAG", current == '\0' ? "NUL is only permitted inside a literal." : $"Unexpected source character '{current}'.", start);
        if (kind is V07TokenKind.ShiftLeft or V07TokenKind.ShiftRight)
            Advance();
        return Finish(kind, start, adjacent);
    }

    private static bool IsApostropheHost(V07TokenKind kind) => kind is
        V07TokenKind.Identifier or V07TokenKind.MacroName or V07TokenKind.KwBu or V07TokenKind.RightParen or
        V07TokenKind.SubscriptDigits or V07TokenKind.Underscore or
        V07TokenKind.KwDogru or V07TokenKind.KwYanlis;

    private V07Token ReadWordToken(SourcePosition start, bool adjacent)
    {
        var first = cursor;
        ReadWord();
        var canonical = Unicode15.Canonicalize(text[first..cursor]);
        var raw = text[first..cursor];
        if ((!string.Equals(raw.Normalize(NormalizationForm.FormC), canonical, StringComparison.Ordinal) &&
             canonical is not ("doğru" or "yanlış")) ||
            (!TryResolveCoreKeyword(canonical, out _) && !table.ContainsAlias(canonical)))
            return new(V07TokenKind.Identifier, new(start, Position), canonical, AdjacentToPrevious: adjacent);
        if (!TryResolveCoreKeyword(canonical, out var kind))
            table.TryResolve(canonical, out kind);
        return new(kind, new(start, Position), canonical, AdjacentToPrevious: adjacent);
    }

    private void ReadWord()
    {
        do Advance(); while (cursor < text.Length &&
            (Unicode15.IsContinuation(CurrentRune) || IsNameUnderscore()));
    }

    private bool IsNameUnderscore()
    {
        if (Peek() != '_' || cursor + 1 >= text.Length ||
            !Unicode15.IsLetter(Rune.GetRuneAt(text, cursor + 1)))
            return false;

        // A closing underscore on the same statement distinguishes selectors
        // such as A_i+1_ from underscore spellings such as Ad_Parçası.
        for (int pos = cursor + 2; pos < text.Length && text[pos] is not
             ('\r' or '\n' or '.' or ':' or ';' or '}' or '|' or '"' or '\''); pos++)
            if (text[pos] == '_' && (pos + 1 == text.Length ||
                !Unicode15.IsContinuation(Rune.GetRuneAt(text, pos + 1))))
                return false;
        return true;
    }

    private V07Token ReadMacroName(SourcePosition start, bool adjacent)
    {
        Advance();
        var canonical = new StringBuilder();
        while (cursor < text.Length && Unicode15.IsLetter(CurrentRune))
        {
            var first = cursor;
            do Advance(); while (cursor < text.Length && (Unicode15.IsContinuation(CurrentRune) || Peek() == '_'));
            var word = Unicode15.Canonicalize(text[first..cursor]);
            if (canonical.Length != 0)
                canonical.Append(' ');
            canonical.Append(word);
            if (Peek() == '|')
            {
                var full = canonical.ToString();
                Advance();
                return new(V07TokenKind.MacroName, new(start, Position), full, AdjacentToPrevious: adjacent);
            }
            if (Peek() is ('\'' or '\u2019'))
            {
                var apos = Position;
                Advance();
                throw Error("E_TAG", "Değişken veya nesne adında kesme işareti (') yasaktır.", apos);
            }
            if (Peek() is not (' ' or '\t'))
                break;
            do Advance(); while (Peek() is ' ' or '\t');
        }

        if (Peek() is ('\'' or '\u2019'))
        {
            var apos = Position;
            Advance();
            throw Error("E_TAG", "Değişken veya nesne adında kesme işareti (') yasaktır.", apos);
        }
        if (Peek() == '\uFEFF')
        {
            var bom = Position;
            Advance();
            throw Error("E_TAG", "BOM is only permitted at the start of the source or inside a literal.", bom);
        }
        throw Error("E_TAG", "Geçerli bir |Ad| bildirimi bekleniyor.", start);
    }

    private V07Token ReadNumber(SourcePosition start, bool adjacent)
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
            if (HexDigit(Peek()))
            {
                do Advance(); while (HexDigit(Peek()));
                throw Error("E_LITERAL", "A Byte literal has exactly two hexadecimal digits.", start);
            }
            return Literal(V07TokenKind.ByteLiteral, LiteralKind.Byte, start, adjacent);
        }

        do Advance(); while (Digit(Peek()));
        if (Peek() == '.' && Digit(Peek(1)))
        {
            Advance();
            do Advance(); while (Digit(Peek()));
            return Literal(V07TokenKind.DecimalLiteral, LiteralKind.Decimal, start, adjacent);
        }

        return Literal(V07TokenKind.IntegerLiteral, LiteralKind.Integer, start, adjacent);
    }

    private V07Token ReadQuoted(SourcePosition start, char quote, bool adjacent)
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
            throw Error("E_LITERAL", scalarCount == 0
                ? "Empty Character literal."
                : "A Character literal requires exactly one Unicode scalar.", start);
        return quote == '\''
            ? Literal(V07TokenKind.CharacterLiteral, LiteralKind.Character, start, adjacent, decoded)
            : Literal(V07TokenKind.TextLiteral, LiteralKind.Text, start, adjacent, decoded);
    }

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

    private V07Token Finish(V07TokenKind kind, SourcePosition start, bool adjacent) =>
        new(kind, new(start, Position), AdjacentToPrevious: adjacent);

    private V07Token Literal(V07TokenKind token, LiteralKind kind, SourcePosition start, bool adjacent, string? decoded = null) =>
        new(token, new(start, Position), Literal: new(kind, decoded), AdjacentToPrevious: adjacent);

    private SourceException Error(string code, string message, SourcePosition start) =>
        new(new(code, message, source.Name, new(start, Position)));
}
