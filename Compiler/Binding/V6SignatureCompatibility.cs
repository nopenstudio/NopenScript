using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.Binding;

/// <summary>Shared structural signature matching between static call sites and live callable identities.</summary>
internal static class V6SignatureCompatibility
{
    internal static bool Matches(V6ManifestSignature candidate, V6ManifestSignature expected,
        SourceSpan span, V6BindingWork work)
    {
        work.Charge(span);
        if (!MatchesArity(candidate, expected) || candidate.Result != expected.Result)
            return false;
        if (!SameParameter(candidate.Receiver, expected.Receiver, span, work) ||
            !SameParameter(candidate.Destination, expected.Destination, span, work))
            return false;
        work.Charge(span, candidate.Explicit.Count);
        for (var i = 0; i < candidate.Explicit.Count; i++)
            if (!SameParameter(candidate.Explicit[i], expected.Explicit[i], span, work))
                return false;
        return true;
    }

    internal static bool MatchesArity(V6ManifestSignature candidate, V6ManifestSignature expected) =>
        candidate.Convention == expected.Convention &&
        (candidate.Receiver is null) == (expected.Receiver is null) &&
        (candidate.Destination is null) == (expected.Destination is null) &&
        candidate.Explicit.Count == expected.Explicit.Count;

    private static bool SameParameter(V6ManifestParameter? left, V6ManifestParameter? right,
        SourceSpan span, V6BindingWork work)
    {
        if (left is null || right is null)
            return left is null && right is null;
        work.Charge(span);
        if (left.Mode != right.Mode || left.Type != right.Type || left.Required != right.Required ||
            left.NominalModule != right.NominalModule || left.ExactOwnerSymbolId != right.ExactOwnerSymbolId)
            return false;
        if (left.NominalName is null || right.NominalName is null)
            return left.NominalName is null && right.NominalName is null;
        work.ChargeLength(span, left.NominalName.Length + right.NominalName.Length);
        return V6SyntaxContext.CanonicalSpelling(left.NominalName) ==
            V6SyntaxContext.CanonicalSpelling(right.NominalName);
    }
}
