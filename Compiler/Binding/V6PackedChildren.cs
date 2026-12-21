using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.Binding;

/// <summary>Projects direct grammar children only. Descendant choices remain packed.</summary>
internal sealed class V6PackedChildren(V6BindingWork work)
{
    private readonly record struct Pending(V6SyntaxCandidate Node, int Rest);
    private readonly record struct Selection(V6SyntaxCandidate Node, int Previous);
    private readonly record struct Search(int Pending, int Selection, int Length);

    internal IEnumerable<V6SyntaxCandidate[]> Of(V6SyntaxCandidate root)
    {
        if (root.Surface is not null)
            throw new InvalidOperationException("A surface has no productions.");
        var pending = new List<Pending> { default };
        var selected = new List<Selection> { default };
        var search = new Stack<Search>();
        foreach (var family in root.Alternatives.Reverse())
            Add(family, default);
        while (search.TryPop(out var branch))
        {
            work.Charge(root.Span);
            if (branch.Pending == 0)
            {
                work.Charge(root.Span, branch.Length);
                var children = new V6SyntaxCandidate[branch.Length];
                var item = branch.Selection;
                for (var i = children.Length - 1; i >= 0; i--)
                {
                    children[i] = selected[item].Node;
                    item = selected[item].Previous;
                }
                yield return children;
                continue;
            }
            var (node, rest) = pending[branch.Pending];
            branch = branch with { Pending = rest };
            if (!node.Category.StartsWith('@'))
            {
                work.Charge(root.Span);
                selected.Add(new(node, branch.Selection));
                search.Push(branch with { Selection = selected.Count - 1, Length = branch.Length + 1 });
            }
            else if (node.Category == "@sequence" && node.Alternatives.Count == 0)
                search.Push(branch);
            else
                for (var i = node.Alternatives.Count - 1; i >= 0; i--)
                    Add(node.Alternatives[i], branch);
        }

        void Add(IReadOnlyList<V6SyntaxCandidate> family, Search branch)
        {
            work.Charge(root.Span, family.Count + 1);
            var next = branch.Pending;
            for (var i = family.Count - 1; i >= 0; i--)
            {
                pending.Add(new(family[i], next));
                next = pending.Count - 1;
            }
            search.Push(branch with { Pending = next });
        }
    }
}
