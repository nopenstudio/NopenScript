using System.Collections.Immutable;
using System.Text;
using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.V07;

/// <summary>
/// Nopen Script Table (.nst) — N-way single-word operator replacement table.
/// Each non-empty, non-#-comment line maps: &lt;canonical_operator&gt; &lt;binder&gt;.
/// Original Turkish canonical operators always remain active; every binder becomes
/// a reserved keyword in the compilation and lowers to the canonical operator token.
/// </summary>
public sealed class NstTable
{
    public const string DuplicateOperatorMessage = "İki aynı operatör adı bulunamaz";

    public static readonly NstTable Empty = new(ImmutableDictionary<string, V07TokenKind>.Empty, "", ImmutableDictionary<string, SourceSpan>.Empty);

    private readonly ImmutableDictionary<string, V07TokenKind> bindings;

    private readonly ImmutableDictionary<string, SourceSpan> locations;
    internal string SourceName { get; }
    internal string CanonicalText => string.Join('\n', bindings.OrderBy(pair => pair.Key, StringComparer.Ordinal)
        .Select(pair => $"{V07Lexer.CoreSpelling(pair.Value)} {pair.Key}"));

    private NstTable(ImmutableDictionary<string, V07TokenKind> bindings, string sourceName,
        ImmutableDictionary<string, SourceSpan> locations)
    {
        this.bindings = bindings;
        this.locations = locations;
        SourceName = sourceName;
    }

    internal bool TryGetLocation(string alias, out SourceSpan span) => locations.TryGetValue(alias, out span);

    public int Count => bindings.Count;

    public bool TryResolve(string canonicalWord, out V07TokenKind kind) =>
        bindings.TryGetValue(canonicalWord, out kind);

    public bool ContainsAlias(string canonicalWord) =>
        bindings.ContainsKey(canonicalWord);

    public static NstTable LoadFile(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var source = SourceText.FromUtf8(bytes, Path.GetFileName(path));
        return Parse(source);
    }

    public static NstTable Parse(SourceText source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var text = source.Text;
        var builder = ImmutableDictionary.CreateBuilder<string, V07TokenKind>(StringComparer.Ordinal);
        var locations = ImmutableDictionary.CreateBuilder<string, SourceSpan>(StringComparer.Ordinal);

        int cursor = source.BomLength == 0 ? 0 : 1;
        int byteOffset = source.BomLength;
        int lineNumber = 1;

        while (cursor < text.Length)
        {
            int lineStartCursor = cursor;
            int lineStartByte = byteOffset;

            while (cursor < text.Length && text[cursor] is not ('\r' or '\n'))
            {
                char ch = text[cursor];
                if (ch == '\0')
                {
                    var pos = new SourcePosition(byteOffset, lineNumber, 1 + (cursor - lineStartCursor));
                    throw new SourceException(new("E_TABLE", "NUL baytı .nst dosyasında yasaktır.", source.Name, new(pos, pos)));
                }
                if (ch == '\uFEFF')
                {
                    var pos = new SourcePosition(byteOffset, lineNumber, 1 + (cursor - lineStartCursor));
                    throw new SourceException(new("E_TABLE", "BOM yalnızca .nst dosyasının başında bulunabilir.", source.Name, new(pos, pos)));
                }
                AdvanceChar(text, ref cursor, ref byteOffset);
            }

            int lineEndCursor = cursor;
            int lineEndByte = byteOffset;
            var lineSpan = new SourceSpan(
                new SourcePosition(lineStartByte, lineNumber, 1),
                new SourcePosition(lineEndByte, lineNumber, 1 + (lineEndCursor - lineStartCursor)));

            if (cursor < text.Length)
            {
                if (text[cursor] == '\r' && cursor + 1 < text.Length && text[cursor + 1] == '\n')
                {
                    cursor += 2;
                    byteOffset += 2;
                }
                else
                {
                    cursor++;
                    byteOffset++;
                }
            }

            var rawLine = text[lineStartCursor..lineEndCursor];
            ParseLine(rawLine, lineSpan, source.Name, builder, locations);
            lineNumber++;
        }

        return builder.Count == 0 ? Empty : new NstTable(builder.ToImmutable(), source.Name, locations.ToImmutable());
    }

    private static void ParseLine(
        string rawLine,
        SourceSpan lineSpan,
        string sourceName,
        ImmutableDictionary<string, V07TokenKind>.Builder builder,
        ImmutableDictionary<string, SourceSpan>.Builder locations)
    {
        var trimmed = rawLine.Trim(' ', '\t');
        if (trimmed.Length == 0 || trimmed[0] == '#')
            return;

        var fields = trimmed.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length != 2)
            throw new SourceException(new("E_TABLE", "Bir kanonik operatör ve bir bağlayıcı bekleniyor.",
                sourceName, lineSpan));

        var op = fields[0];
        var binder = fields[1];
        ValidateSingleWord(binder, "Bağlayıcı", sourceName, lineSpan);
        V07TokenKind kind;
        if (op == ">>")
            kind = V07TokenKind.KwIle;
        else
        {
            ValidateSingleWord(op, "Kanonik operatör", sourceName, lineSpan);
            if (op != Unicode15.Canonicalize(op) || !V07Lexer.TryResolveCoreKeyword(op, out kind))
                throw new SourceException(new("E_TABLE", $"Bilinmeyen kanonik operatör: '{op}'.", sourceName, lineSpan));
        }

        var key = Unicode15.Canonicalize(binder);
        int column = rawLine.LastIndexOf(binder, StringComparison.Ordinal);
        var start = new SourcePosition(lineSpan.Start.ByteOffset + Encoding.UTF8.GetByteCount(rawLine.AsSpan(0, column)),
            lineSpan.Start.Line, 1 + rawLine[..column].EnumerateRunes().Count());
        var span = new SourceSpan(start, new(start.ByteOffset + Encoding.UTF8.GetByteCount(binder),
            start.Line, start.Column + binder.EnumerateRunes().Count()));
        if (V07Lexer.IsCoreKeyword(key) || locations.TryGetValue(key, out _))
        {
            var first = locations.TryGetValue(key, out var prior)
                ? $"{sourceName}:{prior.Start.Line}:{prior.Start.Column}" : "<yerleşik>:1:1";
            throw new SourceException(new("E_ÇAKIŞMA", $"{DuplicateOperatorMessage}. İlk tanım {first}.",
                sourceName, span));
        }

        builder.Add(key, kind);
        locations.Add(key, span);
    }

    private static void ValidateSingleWord(string word, string label, string sourceName, SourceSpan span)
    {
        if (word.Length == 0)
            throw new SourceException(new("E_TABLE", $"{label} boş olamaz.", sourceName, span));

        int i = 0;
        bool first = true;
        while (i < word.Length)
        {
            char ch = word[i];
            if (ch is '\'' or '\u2019')
                throw new SourceException(new("E_TABLE", $"{label} adında kesme işareti (') yasaktır: '{word}'.", sourceName, span));
            if (char.IsWhiteSpace(ch) || ch is '\r' or '\n')
                throw new SourceException(new("E_TABLE", $"{label} adında boşluk veya yeni satır yasaktır: '{word}'.", sourceName, span));

            if (!Rune.TryGetRuneAt(word, i, out var rune))
                throw new SourceException(new("E_TABLE", $"{label} geçersiz Unicode karakter içeriyor: '{word}'.", sourceName, span));

            if (first)
            {
                if (!Unicode15.IsLetter(rune))
                    throw new SourceException(new("E_TABLE", $"{label} harf ile başlamalıdır: '{word}'.", sourceName, span));
                first = false;
            }
            else if (!Unicode15.IsContinuation(rune))
            {
                throw new SourceException(new("E_TABLE", $"{label} geçersiz karakter içeriyor: '{word}'.", sourceName, span));
            }

            i += rune.Utf16SequenceLength;
        }
    }

    private static void AdvanceChar(string text, ref int cursor, ref int byteOffset)
    {
        char ch = text[cursor];
        if (ch <= 127)
        {
            cursor++;
            byteOffset++;
        }
        else
        {
            var rune = Rune.GetRuneAt(text, cursor);
            cursor += rune.Utf16SequenceLength;
            byteOffset += rune.Utf8SequenceLength;
        }
    }
}
