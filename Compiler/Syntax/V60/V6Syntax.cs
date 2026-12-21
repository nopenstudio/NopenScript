using System.Buffers;
using System.Collections.Immutable;
using System.Text;

namespace Nopen.Compiler.Syntax;

/// <summary>Optional explicit surface catalogue. It provides categories, not identity, signatures or grants.</summary>
public sealed class V6SyntaxContext
{
    internal HashSet<string> Names { get; }
    internal HashSet<string> Verbs { get; }
    internal bool UnrestrictedNames { get; }
    internal IReadOnlyDictionary<string, string> TerminalAliases { get; } =
        new Dictionary<string, string>(StringComparer.Ordinal);

    // Production project input can contribute core-terminal alternatives
    // without replacing original tokens, spans or unrestricted name candidates.
    internal V6SyntaxContext(IReadOnlyDictionary<string, string> aliases)
    {
        Names = new(StringComparer.Ordinal);
        Verbs = new(StringComparer.Ordinal);
        UnrestrictedNames = true;
        TerminalAliases = aliases;
    }

    public V6SyntaxContext(IEnumerable<string> names, IEnumerable<string> callableNames)
    {
        Names = names.Select(CanonicalSpelling).ToHashSet(StringComparer.Ordinal);
        Verbs = callableNames.Select(CanonicalSpelling).ToHashSet(StringComparer.Ordinal);
    }

    internal static string CanonicalWord(ReadOnlySpan<char> word) => Unicode15.Canonicalize(word.ToString());

    internal static string CanonicalSpelling(string spelling)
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
            while (offset < text.Length && Rune.DecodeFromUtf16(text[offset..], out var next, out size) == OperationStatus.Done &&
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
            new("A catalogue spelling must contain name words separated by ASCII horizontal trivia or adjacent dots.", nameof(spelling));
    }
}

public sealed record V6ProgramSyntax(SourceText Source, V6SyntaxCandidate Root) : SyntaxNode(Root.Span);

public enum RolePlacement { PrefixJoined, PrefixSeparated, PostfixJoined, PostfixSeparated }

/// <summary>A terminal keeps real source locations for the base, operator and full source surface.</summary>
public sealed record V6Surface(string Category, SourceSpan Span, SourceSpan? NameSpan = null,
    SourceSpan? RoleSpan = null, SuffixRole? Role = null, RolePlacement? Placement = null,
    SyntaxToken? Literal = null);

/// <summary>
/// Packed syntax alternatives. Each alternative is a sequence of shared nodes and must not be
/// expanded into a Cartesian product. Internal sequence productions start with '@'.
/// </summary>
public sealed class V6SyntaxCandidate
{
    private List<ImmutableArray<V6SyntaxCandidate>>? alternatives;
    private IReadOnlyList<ImmutableArray<V6SyntaxCandidate>>? view;

    internal V6SyntaxCandidate(string category, SourceSpan span, V6Surface? surface = null)
    {
        Category = category;
        Span = span;
        Surface = surface;
    }

    public string Category { get; }
    public SourceSpan Span { get; }
    public V6Surface? Surface { get; }
    public IReadOnlyList<ImmutableArray<V6SyntaxCandidate>> Alternatives =>
        alternatives is null ? [] : view ??= alternatives.AsReadOnly();

    internal void Add(V6SyntaxCandidate child) => (alternatives ??= []).Add([child]);
    internal void Add(V6SyntaxCandidate first, V6SyntaxCandidate second) => (alternatives ??= []).Add([first, second]);
}
