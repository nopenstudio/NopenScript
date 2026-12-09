using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.Binding;

/// <summary>Checks the known noncomparable part of an equality operand.
/// The value tag alone is insufficient for a live reference or a choice.</summary>
internal static class V6EqualityTypes
{
    internal static bool ContainsCommand(V6BoundNode root, V6BindingWork work, bool inspectReferences)
    {
        // Scalars need no shape walk. A Command read/snapshot is a value,
        // while a Command-labelled Reference may name an invalidated payload.
        if (root.Kind != V6BoundKind.Reference && root.SelectionAlternatives is null &&
            root.PayloadShape is null && root.Kind != V6BoundKind.Group &&
            root.ResultContributions is null && root.Value.Items is null &&
            root.Value.Kind is not (V6ValueKind.List or V6ValueKind.Result))
            return root.Value.Kind == V6ValueKind.Command;

        var results = new Dictionary<V6BoundNode, bool>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<(V6BoundNode Node, bool Exit)>();
        pending.Push((root, false));
        while (pending.TryPop(out var item))
        {
            var node = item.Node;
            work.Charge(root.Span);
            if (results.ContainsKey(node))
                continue;

            // A choice is known noncomparable only when every successful
            // alternative contains Command. A structural aggregate contains
            // Command when at least one of its members is noncomparable.
            var all = node.SelectionAlternatives is not null;
            IReadOnlyList<V6BoundNode>? children = node.SelectionAlternatives;
            var value = node.Value;
            if (children is null && node.Kind == V6BoundKind.Reference)
            {
                if (!inspectReferences || node.OperationBinding is not { PayloadValid: true } binding)
                {
                    results.Add(node, false);
                    continue;
                }
                value = binding.Value;
                if (binding.Shape is { } shape)
                    children = [shape];
            }
            else if (children is null)
                children = node.PayloadShape is { } payload ? [payload] :
                    node.ResultContributions ??
                    (node.Kind is V6BoundKind.Group or V6BoundKind.List or V6BoundKind.GroupedResult ||
                     node.Kind == V6BoundKind.Binary && value.Kind == V6ValueKind.List
                        ? node.Children : null);

            if (children is null)
            {
                results.Add(node, ValueContainsCommand(value, root.Span, work));
                continue;
            }
            if (!item.Exit)
            {
                work.Charge(root.Span, children.Count);
                work.Reserve(root.Span, children.Count + 2L);
                pending.Push((node, true));
                for (var i = children.Count - 1; i >= 0; i--)
                    if (!results.ContainsKey(children[i]))
                        pending.Push((children[i], false));
                continue;
            }
            work.Charge(root.Span, children.Count);
            results.Add(node, all ? children.Count != 0 && children.All(child => results[child]) :
                children.Any(child => results[child]));
        }
        return results[root];
    }

    private static bool ValueContainsCommand(V6BoundValue value, SourceSpan span, V6BindingWork work)
    {
        if (value.Items is null)
            return value.Kind == V6ValueKind.Command;
        var pending = new Stack<V6BoundValue>();
        var seen = new HashSet<V6BoundValue>(ReferenceEqualityComparer.Instance);
        pending.Push(value);
        while (pending.TryPop(out var item))
        {
            work.Charge(span);
            if (!seen.Add(item))
                continue;
            if (item.Kind == V6ValueKind.Command)
                return true;
            if (item.Items is not { } children)
                continue;
            work.Charge(span, children.Count);
            work.Reserve(span, children.Count + 1L);
            foreach (var child in children)
                pending.Push(child);
        }
        return false;
    }
}
