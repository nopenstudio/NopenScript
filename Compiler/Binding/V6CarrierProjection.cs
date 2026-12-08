using System.Runtime.CompilerServices;
using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.Binding;

// Non-executable persistent shape witnesses. B2 and capture transfer use the
// same axis projection, including a concatenation's possible segment offsets.
internal static class V6CarrierProjection
{
    private readonly record struct Range(long First, long Last);
    private readonly record struct Position(V6BoundNode Node, Range Range, bool Segment);
    private sealed class PositionIdentity : IEqualityComparer<Position>
    {
        public bool Equals(Position a, Position b) => ReferenceEquals(a.Node, b.Node) &&
            a.Range == b.Range && a.Segment == b.Segment;
        public int GetHashCode(Position value) =>
            HashCode.Combine(RuntimeHelpers.GetHashCode(value.Node), value.Range, value.Segment);
    }
    private readonly record struct SnapshotKey(V6BoundValue Value, SourceSpan Span, V6Route? Locator);
    private sealed class SnapshotIdentity : IEqualityComparer<SnapshotKey>
    {
        public bool Equals(SnapshotKey a, SnapshotKey b) => ReferenceEquals(a.Value, b.Value) &&
            a.Span == b.Span && ReferenceEquals(a.Locator, b.Locator);
        public int GetHashCode(SnapshotKey value) => HashCode.Combine(
            RuntimeHelpers.GetHashCode(value.Value), value.Span,
            value.Locator is null ? 0 : RuntimeHelpers.GetHashCode(value.Locator));
    }
    private sealed record Lengths(int[] Known, bool Unknown)
    {
        internal static readonly Lengths Singleton = new([1], false);
        internal static readonly Lengths Opaque = new([], true);
    }

    internal static V6Route? Locator(V6BoundNode node) =>
        node.LocatorRoute ?? node.Route ?? node.CarrierProof.Route;

    internal static V6BoundNode Snapshot(V6BoundValue value, SourceSpan span, V6Route? route, V6BindingWork work) =>
        new V6BoundNode(V6BoundKind.Literal, span, value, [])
        { LocatorRoute = route, Provenance = V6CarrierProof.ForSnapshot(value, span, route, work) };

    internal static IReadOnlyList<V6BoundNode> ProjectAxis(IReadOnlyList<V6BoundNode> inputs,
        V6BoundNode coordinate, V6BindingWork work)
    {
        var index = coordinate.Value.Constant as long?;
        var span = coordinate.Span;
        if (index is <= 0)
            throw work.Error("binder", "E_INDEX", "Coordinates are one-based.", span);

        // Common case: a fixed coordinate over a single directly addressable
        // witness. A choice child still goes through the relational path.
        if (index is long fixedIndex && inputs.Count == 1)
        {
            var direct = inputs[0];
            while (true)
            {
                work.Charge(span);
                if (direct.SelectionAlternatives is { Count: 1 } one)
                    direct = one[0];
                else if (direct.PayloadShape is { } payload)
                    direct = payload;
                else if (direct.Kind == V6BoundKind.Group)
                    direct = direct.Children[0];
                else
                    break;
            }
            var children = direct.ResultContributions ??
                (direct.Kind is V6BoundKind.List or V6BoundKind.GroupedResult ? direct.Children : null);
            if (children is not null)
            {
                if (fixedIndex > children.Count)
                    throw work.Error("binder", "E_INDEX", "Coordinate exceeds the verified list length.", span);
                var selected = children[(int)fixedIndex - 1];
                if (selected.SelectionAlternatives is null)
                    return [selected];
            }
            if (direct.SelectionAlternatives is null && direct.PayloadShape is null &&
                direct.Value.Items is { } items)
            {
                if (fixedIndex > items.Count)
                    throw work.Error("binder", "E_INDEX", "Coordinate exceeds the verified list length.", span);
                return [Snapshot(items[(int)fixedIndex - 1], direct.Span, Locator(direct), work)];
            }
        }

        var result = new List<V6BoundNode>();
        var outputSeen = new HashSet<V6BoundNode>(ReferenceEqualityComparer.Instance);
        var expanded = new HashSet<Position>(new PositionIdentity());
        var pending = new Stack<Position>();
        Dictionary<V6BoundNode, Lengths>? lengthMemo = null;
        Dictionary<SnapshotKey, V6BoundNode>? snapshots = null;
        Dictionary<(string? Route, V6CarrierSafety Safety), V6BoundNode>? unknowns = null;
        V6BindFailure? rejected = null;
        var initial = index is long exact ? new Range(exact, exact) : new Range(1, long.MaxValue);
        work.Charge(span, inputs.Count);
        for (var i = inputs.Count - 1; i >= 0; i--)
            pending.Push(new(inputs[i], initial, false));

        while (pending.TryPop(out var position))
        {
            work.Charge(span);
            if (!expanded.Add(position))
                continue;
            var (node, range, segment) = position;
            if (node.SelectionAlternatives is { } choices)
            {
                work.Charge(span, choices.Count);
                for (var i = choices.Count - 1; i >= 0; i--)
                    pending.Push(new(choices[i], range, segment));
                continue;
            }
            if (node.PayloadShape is { } payload)
            {
                pending.Push(new(payload, range, segment));
                continue;
            }
            if (node.Kind == V6BoundKind.Group)
            {
                pending.Push(new(node.Children[0], range, segment));
                continue;
            }
            if (node.Value.Kind == V6ValueKind.Null)
            {
                Reject("E_NULL", "The selected value is null.");
                continue;
            }
            if (segment && node.Value.Kind != V6ValueKind.List)
            {
                if (node.Value.Kind == V6ValueKind.Unknown)
                    AddUnknown(node);
                else if (range.First == 1)
                    Add(node);
                else
                    Reject("E_INDEX", "Coordinate exceeds the singleton segment.");
                continue;
            }
            if (node.Value.Kind is not (V6ValueKind.Unknown or V6ValueKind.List or V6ValueKind.Result or V6ValueKind.Reference))
            {
                Reject("E_TYPE", "Selection requires a list or result.");
                continue;
            }
            var count = node.ListCount ?? node.Value.Items?.Count;
            if (count is int length && (length == 0 || range.First > length))
            {
                Reject("E_INDEX", "Coordinate exceeds the verified list length.");
                continue;
            }
            if (node.ResultContributions is { } contributions)
                AddChildren(contributions, range);
            else if (node.Kind is V6BoundKind.List or V6BoundKind.GroupedResult)
                AddChildren(node.Children, range);
            else if (node.Kind == V6BoundKind.Binary && node.Value.Kind == V6ValueKind.List)
                Concat(node, range);
            else if (node.Value.Items is { } items)
            {
                var first = range.First;
                var last = Math.Min(range.Last, items.Count);
                if (first > last)
                {
                    Reject("E_INDEX", "Coordinate exceeds the verified list length.");
                    continue;
                }
                work.Charge(span, (int)(last - first + 1));
                for (var i = first; i <= last; i++)
                {
                    var key = new SnapshotKey(items[(int)i - 1], node.Span, Locator(node));
                    snapshots ??= new(new SnapshotIdentity());
                    if (!snapshots.TryGetValue(key, out var witness))
                        snapshots.Add(key, witness = Snapshot(key.Value, key.Span, key.Locator, work));
                    Add(witness);
                }
            }
            else
                AddUnknown(node);
        }

        if (result.Count == 0)
            throw rejected ?? work.Error("binder", "E_INDEX", "No successful coordinate.", span);
        return result.ToArray();

        void Add(V6BoundNode value)
        {
            // A nested selected value can itself be a choice. Keep its
            // successful leaves, not the safety summary of the wrapper.
            work.Charge(span);
            if (!outputSeen.Add(value))
                return;
            if (value.SelectionAlternatives is { } alternatives)
            {
                work.Charge(span, alternatives.Count);
                // Iterative expansion also handles shared nested choices.
                var leaves = new Stack<V6BoundNode>();
                for (var i = alternatives.Count - 1; i >= 0; i--)
                    leaves.Push(alternatives[i]);
                while (leaves.TryPop(out var leaf))
                {
                    work.Charge(span);
                    if (!outputSeen.Add(leaf))
                        continue;
                    if (leaf.SelectionAlternatives is { } nested)
                    {
                        work.Charge(span, nested.Count);
                        for (var i = nested.Count - 1; i >= 0; i--)
                            leaves.Push(nested[i]);
                    }
                    else
                        result.Add(leaf);
                }
            }
            else
                result.Add(value);
        }

        void AddUnknown(V6BoundNode source)
        {
            var locator = Locator(source);
            var safety = source.CarrierProof.Safety == V6CarrierSafety.KnownSafe
                ? V6CarrierSafety.KnownSafe : V6CarrierSafety.Unknown;
            var key = (locator?.SymbolId, safety);
            unknowns ??= new();
            if (!unknowns.TryGetValue(key, out var witness))
            {
                work.Charge(span);
                witness = new V6BoundNode(V6BoundKind.Literal, span, new(V6ValueKind.Unknown), [])
                { LocatorRoute = locator, Provenance = new(safety, span, locator, null) };
                unknowns.Add(key, witness);
            }
            Add(witness);
        }

        void AddChildren(IReadOnlyList<V6BoundNode> children, Range range)
        {
            var last = Math.Min(range.Last, children.Count);
            if (range.First > last)
            {
                Reject("E_INDEX", "Coordinate exceeds the verified list length.");
                return;
            }
            work.Charge(span, (int)(last - range.First + 1));
            for (var i = range.First; i <= last; i++)
                Add(children[(int)i - 1]);
        }

        void Concat(V6BoundNode node, Range range)
        {
            var left = node.Children[0];
            var right = node.Children[1];
            lengthMemo ??= new(ReferenceEqualityComparer.Instance);
            var l = SegmentLengths(left, lengthMemo, span, work);
            var r = SegmentLengths(right, lengthMemo, span, work);
            if (!l.Unknown && !l.Known.Any(length => length > 0) ||
                !r.Unknown && !r.Known.Any(length => length > 0))
            {
                Reject("E_INDEX", "No successful concatenation segment.");
                return;
            }
            // Only distinct reachable offsets matter; do not pair every left
            // carrier with every right carrier or enumerate selector histories.
            var ranges = new List<Range>();
            work.Charge(span, l.Known.Length + 1);
            foreach (var length in l.Known)
            {
                if (length <= 0 || range.Last <= length)
                    continue;
                ranges.Add(new(Math.Max(1, range.First - length), range.Last - length));
            }
            if (l.Unknown && range.Last > 1)
                ranges.Add(new(1, range.Last - 1));
            work.Charge(span, ranges.Count);
            var merged = new List<Range>();
            foreach (var candidate in ranges.OrderBy(value => value.First).ThenBy(value => value.Last))
            {
                if (merged.Count != 0 && (merged[^1].Last == long.MaxValue || candidate.First <= merged[^1].Last + 1))
                    merged[^1] = merged[^1] with { Last = Math.Max(merged[^1].Last, candidate.Last) };
                else
                    merged.Add(candidate);
            }
            work.Charge(span, merged.Count + 1);
            for (var i = merged.Count - 1; i >= 0; i--)
                pending.Push(new(right, merged[i], true));
            var max = l.Unknown ? range.Last : Math.Min(range.Last, l.Known.Max());
            if (range.First <= max)
                pending.Push(new(left, new(range.First, max), true));
            else if (merged.Count == 0)
                Reject("E_INDEX", "Coordinate exceeds the verified concatenation length.");
        }

        void Reject(string code, string message)
        {
            // Every rejection here is at the same coordinate and gate.
            // Allocate only the deterministic best diagnostic.
            if (rejected is null || StringComparer.Ordinal.Compare(code, rejected.Diagnostic.Code) < 0)
                rejected = work.Error("binder", code, message, span);
        }
    }

    // Length domains are memoized by shape identity. Concat convolution
    // combines distinct lengths, never materializes the value cross-product.
    // Charge the full amount before expanding an adversarial domain.
    private static Lengths SegmentLengths(V6BoundNode root, Dictionary<V6BoundNode, Lengths> memo,
        SourceSpan span, V6BindingWork work)
    {
        if (memo.TryGetValue(root, out var existing))
            return existing;
        var pending = new Stack<(V6BoundNode Node, bool Exit)>();
        pending.Push((root, false));
        while (pending.TryPop(out var item))
        {
            var node = item.Node;
            work.Charge(span);
            if (memo.ContainsKey(node))
                continue;
            IReadOnlyList<V6BoundNode>? dependencies = node.SelectionAlternatives ??
                (node.PayloadShape is { } payload ? [payload] :
                    node.Kind == V6BoundKind.Group ? node.Children :
                    node.Kind == V6BoundKind.Binary && node.Value.Kind == V6ValueKind.List &&
                    node.ListCount is null ? node.Children : null);
            if (dependencies is null)
            {
                memo.Add(node, node.Value.Kind switch
                {
                    V6ValueKind.Unknown => Lengths.Opaque,
                    V6ValueKind.Null => new([], false),
                    V6ValueKind.List when (node.ListCount ?? node.Value.Items?.Count) is int count => new([count], false),
                    V6ValueKind.List when node.Kind == V6BoundKind.List => new([node.Children.Count], false),
                    V6ValueKind.List => Lengths.Opaque,
                    _ => Lengths.Singleton
                });
                continue;
            }
            if (!item.Exit)
            {
                work.Charge(span, dependencies.Count + 1);
                pending.Push((node, true));
                for (var i = dependencies.Count - 1; i >= 0; i--)
                    if (!memo.ContainsKey(dependencies[i]))
                        pending.Push((dependencies[i], false));
                continue;
            }
            if (node.Kind == V6BoundKind.Binary && node.Value.Kind == V6ValueKind.List &&
                node.SelectionAlternatives is null && node.PayloadShape is null)
            {
                var left = memo[dependencies[0]];
                var right = memo[dependencies[1]];
                var product = (long)left.Known.Length * right.Known.Length;
                if (product > work.Limit - work.Used)
                    throw work.Error("binder", "E_RESOURCE", "Concatenation length domain exceeds the work budget.", span);
                work.Charge(span, (int)product);
                var sums = new HashSet<int>();
                foreach (var a in left.Known)
                    foreach (var b in right.Known)
                        if (a > 0 && b > 0 && b <= int.MaxValue - a)
                            sums.Add(a + b);
                memo.Add(node, new(sums.Order().ToArray(), left.Unknown || right.Unknown));
            }
            else if (dependencies.Count == 1)
                memo.Add(node, memo[dependencies[0]]);
            else
            {
                var lengths = new HashSet<int>();
                var unknown = false;
                foreach (var child in dependencies)
                {
                    var domain = memo[child];
                    work.Charge(span, domain.Known.Length + 1);
                    unknown |= domain.Unknown;
                    lengths.UnionWith(domain.Known);
                }
                memo.Add(node, new(lengths.Order().ToArray(), unknown));
            }
        }
        return memo[root];
    }

    internal static int? ListLength(V6BoundNode value, V6BindingWork work)
    {
        if (value.Value.Kind != V6ValueKind.List)
            return 1;
        while (true)
        {
            work.Charge(value.Span);
            if ((value.ListCount ?? value.Value.Items?.Count) is int count)
                return count;
            if (value.PayloadShape is { } payload)
                value = payload;
            else if (value.Kind == V6BoundKind.Group)
                value = value.Children[0];
            else if (value.SelectionAlternatives is { Count: 1 } one)
                value = one[0];
            else
                break;
        }
        var lengths = SegmentLengths(value, new(ReferenceEqualityComparer.Instance), value.Span, work);
        return !lengths.Unknown && lengths.Known.Length == 1 ? lengths.Known[0] : null;
    }

    internal static V6BoundNode? SelectedElement(V6BoundNode? carrier, long? oneBased, V6BindingWork work)
    {
        if (carrier is null || oneBased is not long index || index <= 0)
            return null;
        try
        {
            var coordinate = new V6BoundNode(V6BoundKind.Literal, carrier.Span, new(V6ValueKind.Int, index), []);
            var alternatives = ProjectAxis([carrier], coordinate, work);
            return alternatives.Count == 1 ? alternatives[0] : null;
        }
        catch (V6BindFailure failure) when (failure.Diagnostic.Code is "E_INDEX" or "E_TYPE" or "E_NULL")
        {
            return null;
        }
    }
}
