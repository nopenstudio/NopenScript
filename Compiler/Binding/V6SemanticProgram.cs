using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.Binding;

public enum V6CarrierSafety { KnownSafe, KnownBorrowed, Unknown }

public sealed record V6CarrierProof(V6CarrierSafety Safety, SourceSpan Witness, V6Route? Route, string? Frame)
{
    internal static V6CarrierProof ForValue(V6BoundValue value, SourceSpan span, V6Route? route = null) =>
        new(value.Kind is V6ValueKind.Int or V6ValueKind.Decimal or V6ValueKind.Byte or
            V6ValueKind.Character or V6ValueKind.Text or V6ValueKind.Null
            ? V6CarrierSafety.KnownSafe : V6CarrierSafety.Unknown, span, route, null);

    internal static V6CarrierProof ForReference(SourceSpan span, V6Route route, bool borrowed, string? frame) =>
        new(borrowed ? V6CarrierSafety.KnownBorrowed : V6CarrierSafety.Unknown, span, route, frame);

    internal static V6CarrierProof ForSnapshot(V6BoundValue value, SourceSpan span, V6Route? route,
        V6BindingWork work)
    {
        if (value.Items is null)
            return ForValue(value, span, route);
        var pending = new Stack<V6BoundValue>();
        var visited = new HashSet<V6BoundValue>(ReferenceEqualityComparer.Instance);
        pending.Push(value);
        while (pending.TryPop(out var item))
        {
            work.Charge(span);
            if (!visited.Add(item))
                continue;
            if (item.Items is { } children)
            {
                work.Charge(span, children.Count);
                foreach (var child in children)
                    pending.Push(child);
            }
            else if (ForValue(item, span, route).Safety != V6CarrierSafety.KnownSafe)
                return new(V6CarrierSafety.Unknown, span, route, null);
        }
        return new(V6CarrierSafety.KnownSafe, span, route, null);
    }

    internal static V6CarrierProof Aggregate(IReadOnlyList<V6BoundNode> children, SourceSpan span, V6BindingWork work)
    {
        var result = new V6CarrierProof(V6CarrierSafety.KnownSafe, span, null, null);
        work.Charge(span, children.Count);
        foreach (var child in children)
        {
            var proof = child.CarrierProof;
            if (proof.Safety == V6CarrierSafety.KnownBorrowed &&
                (result.Safety != V6CarrierSafety.KnownBorrowed ||
                 proof.Witness.Start.ByteOffset < result.Witness.Start.ByteOffset))
                result = proof;
            else if (proof.Safety == V6CarrierSafety.Unknown && result.Safety == V6CarrierSafety.KnownSafe)
                result = proof;
        }
        return result;
    }
}

public sealed record V6SemanticOperation(int Id, V6BoundNode Value, V6PermissionRequest? Permission,
    IReadOnlyList<int> Inputs, V6Rights Required, V6Rights Requested,
    int? PersistentOperandId, V6CarrierProof? Escape);

internal static class V6SemanticProgram
{
    internal static IReadOnlyList<V6SemanticOperation> FromSelected(V6BoundNode root, V6BindingWork work)
    {
        var operations = new List<V6SemanticOperation>();
        var ids = new Dictionary<V6BoundNode, int>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<(V6BoundNode Node, bool Exit)>();
        pending.Push((root, false));
        while (pending.TryPop(out var entry))
        {
            var (node, exit) = entry;
            work.Charge(node.Span);
            if (ids.ContainsKey(node))
                continue;
            if (!exit)
            {
                work.Charge(node.Span, node.Children.Count + 1);
                pending.Push((node, true));
                for (var i = node.Children.Count - 1; i >= 0; i--)
                    pending.Push((node.Children[i], false));
                continue;
            }

            int? operandId = null;
            V6CarrierProof? escape = null;
            if (node.PersistenceOperand is int operandIndex)
            {
                var operand = node.Children[operandIndex];
                operandId = ids[operand];
                escape = operand.CarrierProof;
            }
            work.Charge(node.Span, 2 + node.Children.Count);
            var id = operations.Count;
            ids.Add(node, id);
            operations.Add(new(id, node, node.Request, node.Children.Select(child => ids[child]).ToArray(),
                node.Required, node.Requested, operandId, escape));
        }
        return operations;
    }
}
