using System.Buffers;
using System.Text;

namespace Nopen.Compiler.Syntax;

/// <summary>
/// Canonical Unicode 15 spelling normalization for NopenScript identifiers,
/// module names, export symbols, and qualified host policy paths.
/// </summary>
public static class CanonicalNames
{
    public static string CanonicalWord(ReadOnlySpan<char> word) =>
        Unicode15.Canonicalize(word.ToString());

    public static string CanonicalSpelling(string spelling)
    {
        ArgumentNullException.ThrowIfNull(spelling);
        var text = spelling.AsSpan();
        var key = new StringBuilder(text.Length);
        var offset = 0;
        while (offset < text.Length)
        {
            var start = offset;
            if (Rune.DecodeFromUtf16(text[offset..], out var first, out var size) != OperationStatus.Done ||
                !Unicode15.IsLetter(first))
                throw InvalidSpelling();
            offset += size;
            while (offset < text.Length &&
                   Rune.DecodeFromUtf16(text[offset..], out var next, out size) == OperationStatus.Done &&
                   Unicode15.IsContinuation(next))
                offset += size;
            key.Append(CanonicalWord(text[start..offset]));
            if (offset == text.Length)
                return key.ToString();

            if (text[offset] == '.')
            {
                key.Append('.');
                offset++;
            }
            else
            {
                var separator = offset;
                while (offset < text.Length && text[offset] is ' ' or '\t')
                    offset++;
                if (offset == separator)
                    throw InvalidSpelling();
                key.Append(' ');
            }
        }
        throw InvalidSpelling();

        static ArgumentException InvalidSpelling() =>
            new("A canonical spelling must contain name words separated by ASCII horizontal whitespace or adjacent dots.", nameof(spelling));
    }
}
