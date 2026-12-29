using System.Text;
using System.Text.RegularExpressions;

namespace Nopen.Compiler.V07;

internal static partial class V2Naming
{
    private static readonly HashSet<string> Misspellings = new(StringComparer.Ordinal)
    {
        "sayac", "artir", "genislik", "yukseklik", "icerik", "yardim", "kirmizi", "dugme",
        "yazdir", "olustur", "sabitlemek", "tikla", "gonder", "yukselt", "baslat",
        "calistir", "bagla", "sayfaadresi", "buton", "renksayaci",
        "sayi", "gecici", "islem", "ılk", "ıkıncı", "deger", "sonuc", "acik", "sinir",
    };

    [GeneratedRegex(@"\p{Ll}\p{Lu}", RegexOptions.CultureInvariant)]
    private static partial Regex JoinedWords();

    internal static bool StartsUpper(string name) =>
        Rune.TryGetRuneAt(name, 0, out var first) && Rune.IsUpper(first);

    internal static bool IsShortSpelling(string name) =>
        name.Length <= 40 && !name.Contains('_') && !JoinedWords().IsMatch(name) &&
        !name.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Any(word => Misspellings.Contains(Nopen.Compiler.Syntax.Unicode15.Canonicalize(word)));
}
