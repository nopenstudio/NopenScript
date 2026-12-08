using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.Binding;

public enum V6CarrierSafety { KnownSafe, KnownBorrowed, Unknown }

public sealed record V6CarrierProof(V6CarrierSafety Safety, SourceSpan Witness, V6Route? Route, string? Frame)
{
    internal static V6CarrierProof ForValue(V6BoundValue value, SourceSpan span, V6Route? route = null) =>
        new(IsScalar(value.Kind) ? V6CarrierSafety.KnownSafe : V6CarrierSafety.Unknown, span, route, null);

    internal static bool IsScalar(V6ValueKind kind) => kind is V6ValueKind.Int or V6ValueKind.Decimal or
        V6ValueKind.Byte or V6ValueKind.Character or V6ValueKind.Text or V6ValueKind.Null;

    internal static V6CarrierProof ForReference(SourceSpan span, V6Route route, bool borrowed, string? frame, bool exactNonBorrowed = false) =>
        new(borrowed ? V6CarrierSafety.KnownBorrowed :
            exactNonBorrowed ? V6CarrierSafety.KnownSafe : V6CarrierSafety.Unknown, span, route, frame);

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
            else if (!IsScalar(item.Kind))
                return new(V6CarrierSafety.Unknown, span, route, null);
        }
        return new(V6CarrierSafety.KnownSafe, span, route, null);
    }

    internal static V6CarrierProof ForChoice(IReadOnlyList<V6BoundNode> alternatives, SourceSpan selector,
        V6Route? locator, V6BindingWork work)
    {
        // Locator is the source aggregate, not an invented selected entity.
        if (locator is null && alternatives.Count > 0)
        {
            work.Charge(selector, alternatives.Count);
            locator = V6CarrierProjection.Locator(alternatives[0]);
            foreach (var option in alternatives)
                if (V6CarrierProjection.Locator(option)?.SymbolId != locator?.SymbolId)
                {
                    locator = null;
                    break;
                }
        }
        var unknown = new V6CarrierProof(V6CarrierSafety.Unknown, selector, locator, null);
        if (alternatives.Count == 0)
            return unknown;
        work.Charge(selector, alternatives.Count);
        var witness = alternatives[0].CarrierProof;
        foreach (var option in alternatives)
        {
            var proof = option.CarrierProof;
            if (witness.Safety != proof.Safety || proof.Safety == V6CarrierSafety.Unknown)
                return unknown;
            if (proof.Witness.Start.ByteOffset < witness.Witness.Start.ByteOffset)
                witness = proof;
        }
        return witness;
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

public enum V6ExecutionShape { Value, Transparent, Sequence, Frame, Branch, RepeatMarker, CallableBody, Invocation, Write, Contribution }

public sealed record V6SemanticPlace(V6Route Route, V6Route? TupleOwner, string? BorrowFrame,
    IReadOnlyList<long>? StaticTuple, bool RequiresLiveGeneration);

public sealed record V6SelectionCheck(int OperationId, int BaseId, ArraySegment<int> AxisIds,
    SourceSpan Span, bool RevalidateLiveGeneration)
{
    public V6CheckPoint CheckPoint => V6CheckPoint.BeforeSelection;
}

// B2 Bind.Source is a static hint. These are the actual B3 alternatives at
// the persistent operand, indexed by the root and site of evaluation.
public sealed record V6EvaluatedBind(int RootInvocationOperationId, int InvocationOperationId,
    int OperandId, V6Route? Source, string? StorageEntityId, int? StorageVersion,
    V6RouteCeiling? SourceCeilings, V6Rights AuthorityMask, string? BorrowFrame,
    bool RequiresRuntimeBinding);

public sealed record V6SemanticOperation(int Id, V6BoundNode Value,
    IReadOnlyList<int> Inputs,
    int? PersistentOperandId, V6CarrierProof? Escape, V6ExecutionShape Execution, V6SemanticPlace? Place)
{
    public V6PermissionRequest? Permission => Value.Request;
    public V6Rights Required => Value.Required;
    public V6Rights Requested => Value.Requested;
    public V6SelectionCheck? Selection { get; init; }
    public IReadOnlyList<V6EvaluatedBind> EvaluatedBindings { get; init; } = [];
    public V6Rights? CarrierExportCeiling => Execution == V6ExecutionShape.Contribution
        ? V6Rights.Access | V6Rights.Read : null;
}

internal static class V6SemanticProgram
{
    internal static List<V6SemanticOperation> FromSelected(V6BoundNode root, V6BindingWork work)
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
                // A scalar B2 tag is not a promise that a captured/rebound
                // operand still has that tag at the operation. B3 refines all sinks.
                escape = operand.CarrierProof;
            }
            work.Charge(node.Span, 2 + node.Children.Count);
            work.Reserve(node.Span, 6L + node.Children.Count);
            var id = operations.Count;
            ids.Add(node, id);
            var place = node.Route is { } route
                ? new V6SemanticPlace(route, node.SelectionOwnerRoute, node.BorrowFrameId, node.Request?.Tuple, true)
                : null;
            var execution = node.Kind switch
            {
                V6BoundKind.Group => V6ExecutionShape.Transparent,
                V6BoundKind.Program => V6ExecutionShape.Sequence,
                V6BoundKind.Body => V6ExecutionShape.Frame,
                V6BoundKind.Conditional => V6ExecutionShape.Branch,
                V6BoundKind.Repeat => V6ExecutionShape.RepeatMarker,
                V6BoundKind.Declaration when node.DeclaredSignatures is not null => V6ExecutionShape.CallableBody,
                V6BoundKind.Call => V6ExecutionShape.Invocation,
                V6BoundKind.Bind or V6BoundKind.SelfBind => V6ExecutionShape.Write,
                V6BoundKind.Emit => V6ExecutionShape.Contribution,
                _ => V6ExecutionShape.Value,
            };
            var inputs = node.Children.Count == 0 ? Array.Empty<int>() : new int[node.Children.Count];
            for (var i = 0; i < inputs.Length; i++)
                inputs[i] = ids[node.Children[i]];
            V6SelectionCheck? selection = null;
            if (node.Coordinates is V6Coordinates coordinates)
            {
                var count = coordinates.Axes.Count - 1;
                work.Charge(node.Span);
                var baseIndex = inputs.Length - coordinates.Axes.Count;
                var references = node.SelectionAlternatives;
                if (references is not null)
                    work.Charge(node.Span, references.Count);
                selection = new(id, inputs[baseIndex], new(inputs, baseIndex + 1, count),
                    node.SelectorSpan ?? node.Span, RevalidateLiveGeneration: node.LocatorRoute is not null ||
                        node.Route is not null || references?.Any(value =>
                            value.Value.Kind is V6ValueKind.Reference or V6ValueKind.Command or V6ValueKind.Unknown) == true);
            }
            operations.Add(new(id, node, inputs, operandId, escape, execution, place) { Selection = selection });
        }
        return operations;
    }
}
