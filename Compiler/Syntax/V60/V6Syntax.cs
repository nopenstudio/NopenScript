using System.Collections.Immutable;

namespace Nopen.Compiler.Syntax;

/// <summary>Optional explicit surface catalogue. It provides categories, not identity, signatures or grants.</summary>
public sealed class V6SyntaxContext
{
    internal HashSet<string> Names { get; }
    internal HashSet<string> Verbs { get; }

    public V6SyntaxContext(IEnumerable<string> names, IEnumerable<string> callableNames)
    {
        Names = names.Select(Unicode15.Canonicalize).ToHashSet(StringComparer.Ordinal);
        Verbs = callableNames.Select(Unicode15.Canonicalize).ToHashSet(StringComparer.Ordinal);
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
