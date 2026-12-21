using System.Text;
using static Nopen.Compiler.Syntax.V6Parser;

namespace Nopen.Compiler.Syntax;

internal sealed class SourceCategories(LexedSource input, V6SyntaxContext? context, Action<Cursor, int> charge)
{
    internal sealed record Edge(Cursor Next, V6SyntaxCandidate Node);
    private readonly record struct Name(Cursor Next, SourceSpan Span, string Key, bool Qualified);
    private readonly record struct Operator(Cursor Next, SourceSpan Span, SuffixRole Role);
    private readonly string?[] spelling = new string?[input.Tokens.Length];

    private readonly Dictionary<(int, int), bool> trivia = [];

    // Bulk projection work is billed in blocks of 32 bytes or UTF-16 code units.
    private void Charge(Cursor cursor, int length = 1) =>
        charge(cursor, 1 + (length - 1) / 32);

    internal const int MaximumRoleSpelling = 6;
    internal static readonly (SuffixRole Role, string[] Words)[] Operators =
    [
        (SuffixRole.Read, ["ın", "in", "un", "ün", "nın", "nin", "nun", "nün"]),
        (SuffixRole.Transfer, ["a", "e", "ya", "ye"]),
        (SuffixRole.Configure, ["ı", "i", "u", "ü", "yı", "yi", "yu", "yü", "nı", "ni", "nu", "nü"]),
        (SuffixRole.Inner, ["dan", "den", "tan", "ten", "ndan", "nden"]),
        (SuffixRole.Enter, ["daki", "deki", "taki", "teki", "ndaki", "ndeki"]),
        (SuffixRole.Explicit, ["mek", "mak"])
    ];

    private string Raw(int index)
    {
        if (spelling[index] is { } cached)
            return cached;
        var span = input.Tokens[index].Span;
        Charge(new(index), span.ByteLength);
        return spelling[index] = input.Source.GetText(span);
    }
    private SyntaxToken Token(Cursor cursor) => input.Tokens[cursor.Token];

    private SourcePosition Position(Cursor cursor) =>
        cursor.Offset == 0 ? Token(cursor).Span.Start : Inside(cursor.Token, cursor.Offset);

    private SourcePosition Inside(int token, int length)
    {
        var raw = Raw(token);
        if (length == raw.Length)
            return input.Tokens[token].Span.End;
        Charge(new(token, length), length);
        return InteriorPosition(token, raw.AsSpan(0, length));
    }

    private SourcePosition InteriorPosition(int token, ReadOnlySpan<char> prefix)
    {
        var start = input.Tokens[token].Span.Start;
        var bytes = 0;
        var scalars = 0;
        foreach (var rune in prefix.EnumerateRunes())
        {
            bytes += rune.Utf8SequenceLength;
            scalars++;
        }
        return start with { ByteOffset = start.ByteOffset + bytes, Column = start.Column + scalars };
    }

    // A partial cursor can only originate in a decoded token. On failure, resolve
    // that single prefix without charging again or traversing the rest of the input.
    internal SourceSpan DiagnosticSpan(Cursor cursor) => new(cursor.Offset == 0 ? Token(cursor).Span.Start :
        InteriorPosition(cursor.Token, spelling[cursor.Token].AsSpan(0, cursor.Offset)), Token(cursor).Span.End);

    internal SourceSpan Span(Cursor first, Cursor next)
    {
        if (first == next)
            return new(Position(first), Position(first));
        var end = next.Offset == 0 ? input.Tokens[next.Token - 1].Span.End : Position(next);
        return new(Position(first), end);
    }

    private Cursor After(int index, int offset) =>
        offset == Raw(index).Length ? new(index + 1) : new(index, offset);

    private bool Horizontal(Cursor cursor, SourcePosition left, SourcePosition right)
    {
        if (left.Line != right.Line || left.ByteOffset >= right.ByteOffset)
            return false;
        var gap = (left.ByteOffset, right.ByteOffset);
        if (!trivia.TryGetValue(gap, out var horizontal))
        {
            Charge(cursor, gap.Item2 - gap.Item1);
            trivia.Add(gap, horizontal = input.Source.IsHorizontalTrivia(gap.Item1, gap.Item2));
        }
        return horizontal;
    }

    private bool IsKnown(Name name, string category, bool allowSelf = false) =>
        (allowSelf && name.Key == "bu") || context is null || context.UnrestrictedNames ||
        (category is "VERB" or "BARE" ? context.Verbs.Contains(name.Key) : context.Names.Contains(name.Key) || context.Verbs.Contains(name.Key));

    private bool Word(Cursor cursor, bool allowSelf) =>
        Token(cursor).Kind == TokenKind.Identifier ||
        (allowSelf && cursor.Offset == 0 && Token(cursor).CanonicalName == "bu");

    private static bool ValidNameStart(string raw, int offset) =>
        offset < raw.Length && !char.IsLowSurrogate(raw[offset]) &&
        Unicode15.IsLetter(Rune.GetRuneAt(raw, offset));

    private IEnumerable<Name> Names(Cursor cursor, bool qualified, bool allowSelf, bool fragments)
    {
        if (!Word(cursor, allowSelf) || !ValidNameStart(Raw(cursor.Token), cursor.Offset))
            yield break;

        // Do not build every multiword prefix string for an unrestricted syntax catalogue.
        // Explicit contexts need canonical keys, which are charged by token and character work.
        var key = context is { UnrestrictedNames: false } ? new StringBuilder() : null;
        var first = Position(cursor);
        var current = cursor;
        var dotted = false;
        while (Word(current, allowSelf))
        {
            Charge(current);
            var raw = Raw(current.Token);
            if (!ValidNameStart(raw, current.Offset))
                yield break;
            // A detached role never gets swallowed by a partial-name candidate.
            if (fragments && Token(current).Kind == TokenKind.Identifier)
            {
                for (var cut = Math.Max(current.Offset + 1, raw.Length - MaximumRoleSpelling); cut < raw.Length; cut++)
                {
                    if (!ValidNameStart(raw, cut))
                        continue;
                    // Keep just real role boundaries, without splitting arbitrary raw words.
                    if (!RolesAt(new(current.Token, cut), prefix: false).Any())
                        continue;
                    var partial = key is null ? "" : CopyKey(key, current) + Canonical(raw.AsSpan(current.Offset, cut - current.Offset), current);
                    yield return new(new(current.Token, cut), new(first, Inside(current.Token, cut)), partial, dotted);
                }
            }
            if (key is not null)
            {
                // Whole lexical words already carry the same pinned canonical form.
                var word = current.Offset == 0 ? Token(current).CanonicalName! :
                    Canonical(raw.AsSpan(current.Offset), current);
                Charge(current, word.Length);
                key.Append(word);
            }
            var end = Token(current).Span.End;
            var next = new Cursor(current.Token + 1);
            yield return new(next, new(first, end), key is null ? Token(current).CanonicalName == "bu" ? "bu" : "" : CopyKey(key, current), dotted);
            if (Token(current).CanonicalName == "bu")
                yield break;
            if (qualified && Token(next).Kind == TokenKind.Dot && Position(next).ByteOffset == end.ByteOffset)
            {
                var afterDot = new Cursor(next.Token + 1);
                if (Word(afterDot, false) && Position(afterDot).ByteOffset == Token(next).Span.End.ByteOffset)
                {
                    key?.Append('.');
                    dotted = true;
                    current = afterDot;
                    continue;
                }
            }
            if (!Word(next, false) || !Horizontal(current, end, Position(next)))
                yield break;
            key?.Append(' ');
            current = next;
        }
    }

    private string CopyKey(StringBuilder key, Cursor cursor)
    {
        Charge(cursor, key.Length);
        return key.ToString();
    }

    private string Canonical(ReadOnlySpan<char> text, Cursor cursor)
    {
        Charge(cursor, text.Length);
        return V6SyntaxContext.CanonicalWord(text);
    }

    private IEnumerable<Operator> RolesAt(Cursor start, bool prefix)
    {
        if (Token(start).Kind != TokenKind.Identifier)
            yield break;
        var raw = Raw(start.Token);
        for (var length = 1; length <= Math.Min(MaximumRoleSpelling, raw.Length - start.Offset); length++)
        {
            var end = start.Offset + length;
            if (end < raw.Length && (char.IsLowSurrogate(raw[end]) || !prefix))
                continue;
            var part = Canonical(raw.AsSpan(start.Offset, length), start);
            foreach (var (role, words) in Operators)
                if (Array.IndexOf(words, part) >= 0)
                    yield return new(After(start.Token, end), new(Position(start), Inside(start.Token, end)), role);
        }
    }

    private IEnumerable<(Cursor Next, V6Surface Surface)> NamedRoles(Cursor cursor, string category, SuffixRole role, bool parameter)
    {
        var allowSelf = role == SuffixRole.Enter;
        bool Valid(Name name) => parameter ? Key(name, cursor) == "parametre" :
            IsKnown(name, role == SuffixRole.Explicit ? "VERB" : "NAME", allowSelf);
        foreach (var name in Names(cursor, !parameter, allowSelf, fragments: true))
        {
            if (!Valid(name))
                continue;
            foreach (var op in RolesAt(name.Next, prefix: false))
            {
                if (op.Role != role)
                    continue;
                var joined = name.Span.End.ByteOffset == op.Span.Start.ByteOffset;
                if (joined || Horizontal(cursor, name.Span.End, op.Span.Start))
                    yield return (op.Next, new(category, new(name.Span.Start, op.Span.End), name.Span, op.Span,
                        role, joined ? RolePlacement.PostfixJoined : RolePlacement.PostfixSeparated));
            }
        }

        foreach (var op in RolesAt(cursor, prefix: true))
        {
            if (op.Role != role)
                continue;
            var next = Position(op.Next);
            var joined = op.Span.End.ByteOffset == next.ByteOffset;
            if (!joined && !Horizontal(cursor, op.Span.End, next))
                continue;
            foreach (var name in Names(op.Next, !parameter, allowSelf, fragments: false))
            {
                if (!Valid(name))
                    continue;
                // A prefix on a selected operand belongs to the complete selector
                // projection (PREFIX_*), never to the bare name's READ category.
                if (!parameter && !allowSelf && Token(name.Next).Kind is TokenKind.Underscore or TokenKind.SubscriptDigits)
                    continue;
                yield return (name.Next, new(category, new(op.Span.Start, name.Span.End), name.Span, op.Span,
                    role, joined ? RolePlacement.PrefixJoined : RolePlacement.PrefixSeparated));
            }
        }
    }

    private string Key(Name name, Cursor cursor)
    {
        if (name.Key.Length > 0)
            return name.Key;
        Charge(cursor, name.Span.ByteLength);
        return Canonical(input.Source.GetText(name.Span), cursor);
    }

    public List<Edge> Scan(Cursor cursor, string category)
    {
        var result = new List<Edge>();
        var t = Token(cursor);
        if (t.Kind == TokenKind.EndOfFile)
            return result;
        void Add(Cursor end, V6Surface surface)
        {
            Charge(cursor);
            result.Add(new(end, new V6SyntaxCandidate(surface.Category, surface.Span, surface)));
        }

        if (category is "NAME" or "TARGET" or "VERB" or "BARE" or "TYPE_NAME" or "QUALIFIED_NAME")
        {
            // Infix word boundaries are only available to a role and its own operand.
            // A callable or declaration cannot start in another lexical word.
            var selected = category == "QUALIFIED_NAME";
            if (cursor.Offset != 0 && category != "NAME" && !selected)
                return result;
            // A selector starts at a lexical token boundary, even when the
            // name starts inside a joined prefix role.
            foreach (var name in Names(cursor, selected || category is "VERB" or "TYPE_NAME", false,
                         fragments: category == "NAME"))
            {
                if (selected && (!name.Qualified || Token(name.Next).Kind is not (TokenKind.Underscore or TokenKind.SubscriptDigits)))
                    continue;
                if (category == "TYPE_NAME" || IsKnown(name, category))
                    Add(name.Next, new(selected || category == "TYPE_NAME" ? "NAME" : category, name.Span, name.Span));
            }
            return result;
        }

        var role = category switch
        {
            "ENTER" => SuffixRole.Enter, "INNER" => SuffixRole.Inner,
            "EXPLICIT" => SuffixRole.Explicit,
            "READ" or "PARAM_READ" or "PREFIX_READ" or "JOINED_READ" or "SPACED_READ" => SuffixRole.Read,
            "TRANSFER" or "PARAM_TRANSFER" or "PREFIX_TRANSFER" or "JOINED_TRANSFER" or "SPACED_TRANSFER" => SuffixRole.Transfer,
            "CONFIGURE" or "PARAM_CONFIGURE" or "PREFIX_CONFIGURE" or "JOINED_CONFIGURE" or "SPACED_CONFIGURE" => SuffixRole.Configure,
            _ => (SuffixRole?)null
        };
        if (role is { } r)
        {
            var prefix = category.StartsWith("PREFIX_", StringComparison.Ordinal);
            var joined = category.StartsWith("JOINED_", StringComparison.Ordinal);
            var spaced = category.StartsWith("SPACED_", StringComparison.Ordinal);
            if (prefix || joined || spaced)
            {
                var preceding = cursor.Offset == 0 && cursor.Token > 0 ? input.Tokens[cursor.Token - 1].Span.End : Position(cursor);
                foreach (var op in RolesAt(cursor, prefix))
                {
                    if (op.Role != r) continue;
                    var isJoinedPrefix = op.Span.End.ByteOffset == Position(op.Next).ByteOffset;
                    if (prefix && !isJoinedPrefix && !Horizontal(cursor, op.Span.End, Position(op.Next))) continue;
                    if (spaced && !Horizontal(cursor, preceding, op.Span.Start)) continue;
                    if (joined && preceding.ByteOffset != op.Span.Start.ByteOffset) continue;
                    var placement = prefix
                        ? isJoinedPrefix ? RolePlacement.PrefixJoined : RolePlacement.PrefixSeparated
                        : joined ? RolePlacement.PostfixJoined : RolePlacement.PostfixSeparated;
                    Add(op.Next, new("R_" + category[(category.IndexOf('_') + 1)..], op.Span,
                        RoleSpan: op.Span, Role: r, Placement: placement));
                }
            }
            else
                foreach (var (end, surface) in NamedRoles(cursor, category, r, category.StartsWith("PARAM_", StringComparison.Ordinal)))
                    Add(end, surface);
            return result;
        }

        if (cursor.Offset != 0)
            return result;
        if (category == "ORD" && t.Kind == TokenKind.IntegerLiteral && IsOrdinalDot(cursor.Token + 1))
        {
            var dot = input.Tokens[cursor.Token + 1];
            Add(new(cursor.Token + 2), new(category, new(t.Span.Start, dot.Span.End), Literal: t));
        }
        else if (Map(t) == category &&
                 (category != "DOT" || IsTerminator(cursor.Token)))
            Add(new(cursor.Token + 1), new(category, t.Span, Literal: t.Literal is null ? null : t));
        else if (t.Kind == TokenKind.Identifier && t.CanonicalName is { } key &&
                 context is not null && context.TerminalAliases.TryGetValue(key, out var terminal) &&
                 terminal == category && (category != "DOT" || IsTerminator(cursor.Token)))
        {
            // Keep the alias's original UTF-8 location. The terminal category
            // is the registered core terminal; no new operator or role.
            Add(new(cursor.Token + 1), new(category, t.Span));
        }
        return result;
    }

    private bool IsOrdinalDot(int index) => input.Tokens[index].Kind == TokenKind.Dot &&
        input.Tokens[index - 1].Kind == TokenKind.IntegerLiteral &&
        input.Tokens[index - 1].Span.End.ByteOffset == input.Tokens[index].Span.Start.ByteOffset &&
        (NamedRoles(new(index + 1), "PARAM_READ", SuffixRole.Read, true).Any() ||
         NamedRoles(new(index + 1), "PARAM_CONFIGURE", SuffixRole.Configure, true).Any() ||
         NamedRoles(new(index + 1), "PARAM_TRANSFER", SuffixRole.Transfer, true).Any());

    private bool IsTerminator(int index)
    {
        var next = input.Tokens[index + 1];
        if (index > 0 && IsOrdinalDot(index))
            return false;
        return input.Tokens[index].Span.End.ByteOffset != next.Span.Start.ByteOffset ||
            next.Kind is TokenKind.EndOfFile or TokenKind.RightBrace or TokenKind.RightParen or TokenKind.RightBracket;
    }

    private static string? Map(SyntaxToken token) => token.Kind switch
    {
        TokenKind.MacroName => "MACRO", TokenKind.IntegerLiteral => "INT", TokenKind.DecimalLiteral => "DEC",
        TokenKind.ByteLiteral => "BYTE", TokenKind.CharacterLiteral => "CHAR", TokenKind.TextLiteral => "TEXT",
        TokenKind.LeftParen => "LP", TokenKind.RightParen => "RP", TokenKind.LeftBrace => "LB",
        TokenKind.RightBrace => "RB", TokenKind.LeftBracket => "LS", TokenKind.RightBracket => "RS",
        TokenKind.ShiftLeft => "LEFT", TokenKind.ShiftRight => "RIGHT", TokenKind.Plus => "PLUS",
        TokenKind.Minus => "MINUS", TokenKind.Star => "STAR", TokenKind.Slash => "SLASH",
        TokenKind.Equals => "EQ", TokenKind.Underscore => "SUB", TokenKind.SubscriptDigits => "SUBDIGITS",
        TokenKind.Colon => "COLON", TokenKind.Comma => "COMMA", TokenKind.Dot => "DOT",
        TokenKind.Keyword => token.CanonicalName switch
        {
            "oluştur" => "CREATE", "ise" => "IF", "değil" => "NOT", "tekrarla" => "REPEAT",
            "tut" => "KEEP", "ile" => "WITH", "bu" => "SELF", _ => null
        },
        _ => null
    };
}
