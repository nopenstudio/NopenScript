using System.Text;

namespace Nopen.Compiler.Syntax;

internal static partial class Unicode15
{
    internal const string Version = "15.0.0";
    private static readonly bool SupportsNfc =
        "I\u0307".Normalize(NormalizationForm.FormC) == "İ" &&
        "x\u0301\U00010EFD".Normalize(NormalizationForm.FormC) == "x\U00010EFD\u0301";

    internal static bool IsLetter(Rune rune) =>
        rune.IsAscii ? (rune.Value | 32) is >= 'a' and <= 'z' : Find(Letters, 2, rune.Value) >= 0;

    internal static bool IsContinuation(Rune rune) =>
        IsSubscript(rune.Value) ? false :
        rune.IsAscii ? IsLetter(rune) || rune.Value is >= '0' and <= '9' :
        Find(Continuations, 2, rune.Value) >= 0;

    internal static bool IsSubscript(int scalar) => scalar is >= 0x2080 and <= 0x2089;

    internal static string Canonicalize(string text)
    {
        // Input name characters have already been checked against the pinned tables.
        // NFC is stable for characters assigned in Unicode 15.0.
        if (text.AsSpan().IndexOfAnyExceptInRange((char)0, (char)127) < 0)
        {
            if (text.AsSpan().IndexOfAnyInRange('A', 'Z') < 0)
                return text;

            return string.Create(text.Length, text, static (output, input) =>
            {
                for (var i = 0; i < input.Length; i++)
                    output[i] = input[i] == 'I' ? 'ı' :
                        input[i] is >= 'A' and <= 'Z' ? (char)(input[i] + 32) : input[i];
            });
        }

        if (!SupportsNfc)
            throw new PlatformNotSupportedException("Nopen requires platform NFC support for the Unicode 15.0 name repertoire.");

        var normalized = text.Normalize(NormalizationForm.FormC);
        var canonical = new StringBuilder(normalized.Length);
        Span<char> utf16 = stackalloc char[2];
        foreach (var rune in normalized.EnumerateRunes())
        {
            var scalar = rune.Value;
            var delta = Find(Lowercase, 3, scalar);
            var lower = new Rune(scalar switch
            {
                'I' => 'ı',
                'İ' => 'i',
                _ => delta < 0 ? scalar : scalar + Lowercase[delta + 2],
            });
            var written = lower.EncodeToUtf16(utf16);
            canonical.Append(utf16[..written]);
        }
        return canonical.ToString().Normalize(NormalizationForm.FormC);
    }

    private static int Find(ReadOnlySpan<int> ranges, int stride, int scalar)
    {
        int low = 0, high = ranges.Length / stride - 1;
        while (low <= high)
        {
            var middle = (low + high) / 2;
            var offset = middle * stride;
            if (scalar < ranges[offset])
                high = middle - 1;
            else if (scalar > ranges[offset + 1])
                low = middle + 1;
            else
                return offset;
        }
        return -1;
    }
}
