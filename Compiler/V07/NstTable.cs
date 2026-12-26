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

    public static readonly NstTable Empty = new(ImmutableDictionary<string, V07TokenKind>.Empty);

    private readonly ImmutableDictionary<string, V07TokenKind> bindings;

    private NstTable(ImmutableDictionary<string, V07TokenKind> bindings)
    {
        this.bindings = bindings;
    }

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
            ParseLine(rawLine, lineSpan, source.Name, builder);
            lineNumber++;
        }

        return builder.Count == 0 ? Empty : new NstTable(builder.ToImmutable());
    }

    private static void ParseLine(
        string rawLine,
        SourceSpan lineSpan,
        string sourceName,
        ImmutableDictionary<string, V07TokenKind>.Builder builder)
    {
        var trimmed = rawLine.Trim(' ', '\t');
        if (trimmed.Length == 0 || trimmed[0] == '#')
            return;

        var fields = trimmed.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        V07TokenKind targetKind;
        string rawBinder;
        if (fields.Length == 3 &&
            Unicode15.Canonicalize(fields[0]) == "temel" &&
            Unicode15.Canonicalize(fields[1]) == "al")
        {
            ValidateSingleWord(fields[0], "Kanonik operatör", sourceName, lineSpan);
            ValidateSingleWord(fields[1], "Kanonik operatör", sourceName, lineSpan);
            rawBinder = fields[2];
            ValidateSingleWord(rawBinder, "Bağlayıcı", sourceName, lineSpan);
            targetKind = V07TokenKind.KwTemelAl;
        }
        else if (fields.Length == 2)
        {
            var rawOp = fields[0];
            rawBinder = fields[1];

            ValidateSingleWord(rawOp, "Kanonik operatör", sourceName, lineSpan);
            ValidateSingleWord(rawBinder, "Bağlayıcı", sourceName, lineSpan);

            var canonOp = Unicode15.Canonicalize(rawOp);
            if (!V07Lexer.TryResolveCoreKeyword(canonOp, out targetKind))
            {
                throw new SourceException(new(
                    "E_TABLE",
                    $"Bilinmeyen kanonik operatör: '{rawOp}'.",
                    sourceName,
                    lineSpan));
            }
        }
        else
        {
            throw new SourceException(new(
                "E_TABLE",
                $"Geçersiz .nst satırı: tam olarak 2 alan (<kanonik_operatör> <bağlayıcı>) bekleniyor, {fields.Length} alan bulundu.",
                sourceName,
                lineSpan));
        }

        var canonBinder = Unicode15.Canonicalize(rawBinder);
        if (V07Lexer.IsCoreKeyword(canonBinder) || builder.ContainsKey(canonBinder))
        {
            throw new SourceException(new(
                "E_TABLE",
                DuplicateOperatorMessage,
                sourceName,
                lineSpan));
        }

        builder.Add(canonBinder, targetKind);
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
