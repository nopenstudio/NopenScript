using System.Runtime.CompilerServices;
using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.Binding;

// Non-executable persistent shape witnesses. B2 and capture transfer use the
// same axis projection, including a concatenation's possible segment offsets.
internal static class V6CarrierProjection
{
    private readonly record struct Range(long First, long Last);
    private readonly record struct Position(V6BoundNode Node, Range Range, bool Segment,
        int MinLength = 1, int MaxLength = int.MaxValue);
    private sealed class PositionIdentity : IEqualityComparer<Position>
    {
        public bool Equals(Position a, Position b) => ReferenceEquals(a.Node, b.Node) &&
            a.Range == b.Range && a.Segment == b.Segment && a.MinLength == b.MinLength && a.MaxLength == b.MaxLength;
        public int GetHashCode(Position value) =>
            HashCode.Combine(RuntimeHelpers.GetHashCode(value.Node), value.Range, value.Segment, value.MinLength, value.MaxLength);
    }
    private readonly record struct SnapshotKey(V6BoundValue Value, SourceSpan Span, V6Route? Locator, V6Rights Mask);
    private sealed class SnapshotIdentity : IEqualityComparer<SnapshotKey>
    {
        public bool Equals(SnapshotKey a, SnapshotKey b) => ReferenceEquals(a.Value, b.Value) &&
            a.Span == b.Span && ReferenceEquals(a.Locator, b.Locator) && a.Mask == b.Mask;
        public int GetHashCode(SnapshotKey value) => HashCode.Combine(
            RuntimeHelpers.GetHashCode(value.Value), value.Span,
            value.Locator is null ? 0 : RuntimeHelpers.GetHashCode(value.Locator), value.Mask);
    }
    private sealed record Lengths(int[] Known, bool Unknown)
    {
        internal static readonly Lengths Singleton = new([1], false);
        internal static readonly Lengths Opaque = new([], true);
    }

    internal static V6Route? Locator(V6BoundNode node) =>
        node.LocatorRoute ?? node.Route ?? node.CarrierProof.Route;

    internal static V6BoundNode Snapshot(V6BoundValue value, SourceSpan span, V6Route? route,
        V6BindingWork work, V6Rights mask = (V6Rights)1023) =>
        new V6BoundNode(V6BoundKind.Literal, span, value, [])
        {
            LocatorRoute = route, Provenance = V6CarrierProof.ForSnapshot(value, span, route, work),
            AuthorityMask = V6CarrierProof.IsScalar(value.Kind) ? (V6Rights)1023 : mask
        };

    internal static IReadOnlyList<V6BoundNode> ProjectAxis(IReadOnlyList<V6BoundNode> inputs,
        V6BoundNode coordinate, V6BindingWork work, bool segmentInput = false,
        int minimumLength = 1, int maximumLength = int.MaxValue)
    {
        var index = coordinate.Value.Constant as long?;
        var span = coordinate.Span;
        if (index is <= 0)
            throw work.Error("binder", "E_INDEX", "Coordinates are one-based.", span);

        // Common case: a fixed coordinate over a single directly addressable
        // witness. A choice child still goes through the relational path.
        if (!segmentInput && index is long fixedIndex && inputs.Count == 1)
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
                else if (direct.Kind == V6BoundKind.Reference && direct.OperationBinding is { } binding)
                    direct = binding.Shape ?? Snapshot(binding.Value, direct.Span, binding.Route, work, binding.AuthorityMask);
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
                return [Snapshot(items[(int)fixedIndex - 1], direct.Span, Locator(direct), work, direct.AuthorityMask)];
            }
        }

        var result = new List<V6BoundNode>();
        var outputSeen = new HashSet<V6BoundNode>(ReferenceEqualityComparer.Instance);
        var expanded = new HashSet<Position>(new PositionIdentity());
        var pending = new Stack<Position>();
        Dictionary<V6BoundNode, Lengths>? lengthMemo = null;
        Dictionary<SnapshotKey, V6BoundNode>? snapshots = null;
        Dictionary<(V6Route? Route, V6CarrierSafety Safety, V6Rights Mask), V6BoundNode>? unknowns = null;
        V6BindFailure? rejected = null;
        var initial = index is long exact ? new Range(exact, exact) : new Range(1, long.MaxValue);
        work.Charge(span, inputs.Count);
        work.Reserve(span, inputs.Count * 2L);
        for (var i = inputs.Count - 1; i >= 0; i--)
            pending.Push(new(inputs[i], initial, segmentInput, minimumLength, maximumLength));

        while (pending.TryPop(out var position))
        {
            work.Charge(span);
            work.Reserve(span, 3);
            if (!expanded.Add(position))
                continue;
            var (node, range, segment, minLength, maxLength) = position;
            if (node.SelectionAlternatives is { } choices)
            {
                work.Charge(span, choices.Count);
                work.Reserve(span, choices.Count * 2L);
                for (var i = choices.Count - 1; i >= 0; i--)
                    pending.Push(new(choices[i], range, segment, minLength, maxLength));
                continue;
            }
            if (node.PayloadShape is { } payload)
            {
                pending.Push(new(payload, range, segment, minLength, maxLength));
                continue;
            }
            if (node.Kind == V6BoundKind.Group)
            {
                pending.Push(new(node.Children[0], range, segment, minLength, maxLength));
                continue;
            }
            if (!segment && node.Kind == V6BoundKind.Reference && node.OperationBinding is { } binding)
            {
                var snapshot = binding.Shape ?? Snapshot(binding.Value, node.Span, binding.Route, work, binding.AuthorityMask);
                pending.Push(new(snapshot, range, false, minLength, maxLength));
                continue;
            }
            if (node.Value.Kind == V6ValueKind.Null)
            {
                Reject("E_NULL", "The selected value is null.");
                continue;
            }
            if (segment && node.Value.Kind != V6ValueKind.List)
            {
                if (node.Value.Kind == V6ValueKind.Unknown && !node.ScalarOnly)
                    AddUnknown(node);
                else if (range.First == 1 && minLength <= 1 && maxLength >= 1)
                    Add(node);
                else
                    Reject("E_INDEX", "Coordinate exceeds the singleton segment.");
                continue;
            }
            if (node.ScalarOnly ||
                node.Value.Kind is not (V6ValueKind.Unknown or V6ValueKind.List or V6ValueKind.Result or V6ValueKind.Reference))
            {
                Reject("E_TYPE", "Selection requires a list or result.");
                continue;
            }
            var count = node.ListCount ?? node.Value.Items?.Count;
            if (count is int length && (length < minLength || length > maxLength || range.First > length))
            {
                Reject("E_INDEX", "Coordinate exceeds the verified list length.");
                continue;
            }
            if (node.ResultContributions is { } contributions)
                AddChildren(contributions, range);
            else if (node.Kind is V6BoundKind.List or V6BoundKind.GroupedResult)
                AddChildren(node.Children, range);
            else if (node.Kind == V6BoundKind.Binary && node.Value.Kind == V6ValueKind.List)
            {
                if (maxLength < 3)
                    Reject("E_INDEX", "A concatenation is not a singleton segment.");
                else
                    Concat(node, range);
            }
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
                    var key = new SnapshotKey(items[(int)i - 1], node.Span, Locator(node), node.AuthorityMask);
                    snapshots ??= new(new SnapshotIdentity());
                    if (!snapshots.TryGetValue(key, out var witness))
                        snapshots.Add(key, witness = Snapshot(key.Value, key.Span, key.Locator, work, key.Mask));
                    Add(witness);
                }
            }
            else
                AddUnknown(node);
        }

        if (result.Count == 0)
            throw rejected ?? work.Error("binder", "E_INDEX", "No successful coordinate.", span);
        work.Reserve(span, result.Count);
        return result.ToArray();

        void Add(V6BoundNode value)
        {
            // A nested selected value can itself be a choice. Keep its
            // successful leaves, not the safety summary of the wrapper.
            work.Charge(span);
            work.Reserve(span, 3);
            if (!outputSeen.Add(value))
                return;
            if (value.SelectionAlternatives is { } alternatives)
            {
                work.Charge(span, alternatives.Count);
                work.Reserve(span, alternatives.Count * 2L);
                // Iterative expansion also handles shared nested choices.
                var leaves = new Stack<V6BoundNode>();
                for (var i = alternatives.Count - 1; i >= 0; i--)
                    leaves.Push(alternatives[i]);
                while (leaves.TryPop(out var leaf))
                {
                    work.Charge(span);
                    work.Reserve(span, 3);
                    if (!outputSeen.Add(leaf))
                        continue;
                    if (leaf.SelectionAlternatives is { } nested)
                    {
                        work.Charge(span, nested.Count);
                        work.Reserve(span, nested.Count * 2L);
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
            var key = (locator, safety, source.AuthorityMask);
            unknowns ??= new();
            if (!unknowns.TryGetValue(key, out var witness))
            {
                work.Charge(span);
                witness = new V6BoundNode(V6BoundKind.Literal, span, new(V6ValueKind.Unknown), [])
                {
                    LocatorRoute = locator, Provenance = new(safety, span, locator, null),
                    AuthorityMask = source.AuthorityMask
                };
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
            var leftMulti = CanLength(l, 2, int.MaxValue);
            var rightMulti = CanLength(r, 2, int.MaxValue);
            var leftPositive = CanLength(l, 1, int.MaxValue);
            var rightPositive = CanLength(r, 1, int.MaxValue);
            if (!leftPositive || !rightPositive || !leftMulti && !rightMulti)
            {
                Reject("E_INDEX", "No successful concatenation segment.");
                return;
            }

            // A concat exists only for a positive-length pair with at
            // least one multi-element operand. In particular 1+1 is scalar
            // arithmetic, not a two-element list. Keep that correlation
            // when projecting across unknown segment offsets.
            var ranges = new List<Range>();
            work.Charge(span, l.Known.Length + 1);
            foreach (var length in l.Known)
                if (length >= 2 && range.Last > length)
                    ranges.Add(new(Math.Max(1, range.First - length), range.Last - length));
            if (l.Unknown && range.Last > 2)
                ranges.Add(new(1, range.Last - 2));
            work.Charge(span, ranges.Count);
            var merged = new List<Range>();
            if (ranges.Count > 1)
                work.ChargeProduct(span, ranges.Count, System.Numerics.BitOperations.Log2((uint)ranges.Count) + 1);
            foreach (var candidate in ranges.OrderBy(value => value.First).ThenBy(value => value.Last))
            {
                if (merged.Count != 0 && (merged[^1].Last == long.MaxValue || candidate.First <= merged[^1].Last + 1))
                    merged[^1] = merged[^1] with { Last = Math.Max(merged[^1].Last, candidate.Last) };
                else
                    merged.Add(candidate);
            }
            work.Charge(span, merged.Count + 2);
            for (var i = merged.Count - 1; i >= 0; i--)
                pending.Push(new(right, merged[i], true));
            if (rightMulti && CanLength(l, 1, 1) && range.Last > 1)
                pending.Push(new(right, new(Math.Max(1, range.First - 1), range.Last - 1), true, 2));

            // Selection on the left may use singleton segments only when
            // a successful right-hand multi segment exists.
            var minimum = rightMulti ? 1 : 2;
            var max = l.Unknown ? range.Last : Math.Min(range.Last, l.Known.Max());
            if (range.First <= max)
                pending.Push(new(left, new(range.First, max), true, minimum));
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
                    V6ValueKind.Unknown when node.ScalarOnly => Lengths.Singleton,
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
                work.Reserve(span, product * 2);
                var sums = new HashSet<int>();
                foreach (var a in left.Known)
                    foreach (var b in right.Known)
                        if (a > 0 && b > 0 && (a > 1 || b > 1) && b <= int.MaxValue - a)
                            sums.Add(a + b);
                if (sums.Count > 1)
                    work.ChargeProduct(span, sums.Count, System.Numerics.BitOperations.Log2((uint)sums.Count) + 1);
                memo.Add(node, new(sums.Order().ToArray(),
                    left.Unknown && CanLength(right, 1, int.MaxValue) ||
                    right.Unknown && CanLength(left, 1, int.MaxValue)));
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
                    work.Reserve(span, domain.Known.Length * 2L);
                    unknown |= domain.Unknown;
                    lengths.UnionWith(domain.Known);
                }
                if (lengths.Count > 1)
                    work.ChargeProduct(span, lengths.Count, System.Numerics.BitOperations.Log2((uint)lengths.Count) + 1);
                memo.Add(node, new(lengths.Order().ToArray(), unknown));
            }
        }
        return memo[root];
    }

    internal static int? ListLength(V6BoundNode value, V6BindingWork work)
    {
        if (value.Value.Kind != V6ValueKind.List && value.SelectionAlternatives is null)
            return value.Value.Kind == V6ValueKind.Unknown && !value.ScalarOnly ? null : 1;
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

    private static bool CanLength(Lengths lengths, int minimum, int maximum)
    {
        if (lengths.Unknown)
            return true;
        // Known domains are sorted; a lower-bound lookup is sufficient.
        var at = Array.BinarySearch(lengths.Known, minimum);
        if (at < 0)
            at = ~at;
        return at < lengths.Known.Length && lengths.Known[at] <= maximum;
    }

    // A shared, non-executable relation for PLUS. The B2 producer and the
    // invocation transfer use the same concatenation/singleton partition.
    // Null means only singleton arithmetic is possible and the scalar
    // producer remains responsible for normal type/range diagnostics.
    internal static V6BoundNode? AdditionShape(V6BoundNode operation, V6BoundNode left,
        V6BoundNode right, V6BindingWork work)
    {
        var span = operation.Span;
        if (left.Value.Kind == V6ValueKind.Null || right.Value.Kind == V6ValueKind.Null)
            throw work.Error("binder", "E_NULL", "Cannot consume a null value.", operation.OperatorSpan ?? span);
        if (IsDirectScalarSingleton(left) && IsDirectScalarSingleton(right))
        {
            work.Charge(span, 2);
            return null;
        }
        var memo = new Dictionary<V6BoundNode, Lengths>(ReferenceEqualityComparer.Instance);
        var l = SegmentLengths(left, memo, span, work);
        var r = SegmentLengths(right, memo, span, work);
        if (!CanLength(l, 1, int.MaxValue) || !CanLength(r, 1, int.MaxValue))
            throw work.Error("binder", "E_EMPTY", "Cannot add an empty list.", operation.OperatorSpan ?? span);
        var multiLeft = CanLength(l, 2, int.MaxValue);
        var multiRight = CanLength(r, 2, int.MaxValue);
        if (!multiLeft && !multiRight)
            return null;

        // Each class represents all successful combinations within it.
        // Permission/escape provenance is joined only after this partition.
        var proofs = new List<V6BoundNode>(2);
        if (multiLeft)
            proofs.Add(ProofNode(Pair(Proof(left, 2), Proof(right, 1))));
        if (multiRight && CanLength(l, 1, 1))
            proofs.Add(ProofNode(Pair(Proof(left, 1, 1), Proof(right, 2))));
        int? count = null;
        if (!l.Unknown && !r.Unknown && l.Known.Length == 1 && r.Known.Length == 1)
        {
            var total = (long)l.Known[0] + r.Known[0];
            if (total > int.MaxValue)
                throw work.Error("binder", "E_RESOURCE", "List shape exceeds supported length.", operation.OperatorSpan ?? span);
            count = (int)total;
        }
        var concat = operation with
        {
            Value = new(V6ValueKind.List), Children = [left, right], ListCount = count,
            SelectionAlternatives = null, ScalarOnly = false,
            Provenance = V6CarrierProof.ForChoice(proofs, span, null, work)
        };
        if (!CanLength(l, 1, 1) || !CanLength(r, 1, 1))
            return concat;
        var scalarKind = SingletonArithmeticKind(left, right, span, work);
        if (scalarKind is null)
            return concat;
        var scalar = new V6BoundNode(V6BoundKind.Literal, span, new(scalarKind.Value), [])
        {
            ScalarOnly = true, Provenance = new(V6CarrierSafety.KnownSafe, span, null, null)
        };
        V6BoundNode[] alternatives = [concat, scalar];
        return operation with
        {
            Value = new(V6ValueKind.Unknown), Children = [left, right], ListCount = null,
            SelectionAlternatives = alternatives,
            Provenance = V6CarrierProof.ForChoice(alternatives, span, null, work)
        };

        V6CarrierProof Pair(V6CarrierProof a, V6CarrierProof b) =>
            V6CarrierProof.Aggregate([ProofNode(a), ProofNode(b)], span, work);
        V6BoundNode ProofNode(V6CarrierProof proof) =>
            new(V6BoundKind.Literal, span, new(V6ValueKind.Unknown), []) { Provenance = proof };

        V6CarrierProof Proof(V6BoundNode root, int minimum, int maximum = int.MaxValue)
        {
            var pending = new Stack<V6BoundNode>();
            var seen = new HashSet<V6BoundNode>(ReferenceEqualityComparer.Instance);
            var leaves = new List<V6BoundNode>();
            pending.Push(root);
            while (pending.TryPop(out var current))
            {
                work.Charge(span);
                if (!seen.Add(current) || !CanLength(SegmentLengths(current, memo, span, work), minimum, maximum))
                    continue;
                IReadOnlyList<V6BoundNode>? children = current.SelectionAlternatives ??
                    (current.PayloadShape is { } shape ? [shape] :
                    current.Kind == V6BoundKind.Group ? current.Children : null);
                if (children is null)
                    leaves.Add(current);
                else
                {
                    work.Charge(span, children.Count);
                    for (var i = children.Count - 1; i >= 0; i--)
                        pending.Push(children[i]);
                }
            }
            return V6CarrierProof.ForChoice(leaves, span, Locator(root), work);
        }
    }

    private static bool IsDirectScalarSingleton(V6BoundNode node) =>
        node.SelectionAlternatives is null && node.PayloadShape is null &&
        node.ResultContributions is null && node.Kind != V6BoundKind.Group &&
        (node.ScalarOnly || V6CarrierProof.IsScalar(node.Value.Kind) && node.Value.Kind != V6ValueKind.Null);

    internal static V6ValueKind? SingletonArithmeticKind(V6BoundNode left, V6BoundNode right,
        SourceSpan span, V6BindingWork work)
    {
        var coordinate = new V6BoundNode(V6BoundKind.Literal, span, new(V6ValueKind.Int, 1L), []);
        var a = Domain(left);
        var b = Domain(right);
        var integer = (a & b & 1) != 0;
        var real = (a & 2) != 0 && (b & 3) != 0 || (b & 2) != 0 && (a & 3) != 0;
        var text = (a & b & 4) != 0;
        var kinds = (integer ? 1 : 0) + (real ? 1 : 0) + (text ? 1 : 0);
        return kinds == 0 ? null : kinds > 1 ? V6ValueKind.Unknown :
            integer ? V6ValueKind.Int : real ? V6ValueKind.Decimal : V6ValueKind.Text;

        int Domain(V6BoundNode node)
        {
            try
            {
                var leaves = ProjectAxis([node], coordinate, work, true, 1, 1);
                work.Charge(span, leaves.Count);
                var mask = 0;
                foreach (var leaf in leaves)
                    mask |= leaf.Value.Kind switch
                    {
                        V6ValueKind.Int or V6ValueKind.Byte => 1,
                        V6ValueKind.Decimal => 2,
                        V6ValueKind.Text => 4,
                        V6ValueKind.Unknown => 7,
                        _ => 0
                    };
                return mask;
            }
            catch (V6BindFailure failure) when (failure.Diagnostic.Code is "E_INDEX" or "E_NULL" or "E_TYPE")
            {
                return 0;
            }
        }
    }

    // Rewrite only non-executable shape edges. The caller supplies the
    // evaluated reference payload edge; it is separate from structural list
    // children and from the operation graph. Sharing is preserved.
    internal static V6BoundNode MapShape(V6BoundNode root, V6BindingWork work,
        Func<V6BoundNode, V6BoundNode?> referencePayload,
        Func<V6BoundNode, V6BoundNode, V6BoundNode?, V6BoundNode> rewrite)
    {
        var mapped = new Dictionary<V6BoundNode, V6BoundNode>(ReferenceEqualityComparer.Instance);
        var active = new HashSet<V6BoundNode>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<(V6BoundNode Node, bool Exit)>();
        pending.Push((root, false));
        while (pending.TryPop(out var item))
        {
            var node = item.Node;
            work.Charge(node.Span);
            if (mapped.ContainsKey(node))
                continue;
            var structural = node.Kind is V6BoundKind.List or V6BoundKind.Group or V6BoundKind.GroupedResult ||
                node.Kind == V6BoundKind.Binary && node.Value.Kind == V6ValueKind.List;
            var payload = referencePayload(node);
            if (!item.Exit)
            {
                if (!active.Add(node))
                    throw work.Error("binder", "E_RESOURCE", "Cyclic carrier shape.", node.Span);
                work.Reserve(node.Span, 4);
                pending.Push((node, true));
                Push(payload);
                Push(node.PayloadShape);
                Push(node.SelectedCarrier);
                PushAll(node.SelectionAlternatives);
                PushAll(node.ResultContributions);
                if (structural)
                    PushAll(node.Children);
                continue;
            }
            active.Remove(node);
            var children = structural ? MapList(node.Children)! : node.Children;
            var alternatives = MapList(node.SelectionAlternatives);
            var contributions = MapList(node.ResultContributions);
            var shape = Map(node.PayloadShape);
            var selected = Map(node.SelectedCarrier);
            var updated = ReferenceEquals(children, node.Children) &&
                ReferenceEquals(alternatives, node.SelectionAlternatives) &&
                ReferenceEquals(contributions, node.ResultContributions) &&
                ReferenceEquals(shape, node.PayloadShape) && ReferenceEquals(selected, node.SelectedCarrier)
                ? node : node with
                {
                    Children = children, SelectionAlternatives = alternatives, ResultContributions = contributions,
                    PayloadShape = shape, SelectedCarrier = selected
                };
            mapped.Add(node, rewrite(node, updated, Map(payload)));
        }
        return mapped[root];

        void Push(V6BoundNode? node)
        {
            if (node is not null && !mapped.ContainsKey(node))
                pending.Push((node, false));
        }
        void PushAll(IReadOnlyList<V6BoundNode>? nodes)
        {
            if (nodes is null)
                return;
            work.Charge(root.Span, nodes.Count);
            for (var i = nodes.Count - 1; i >= 0; i--)
                Push(nodes[i]);
        }
        V6BoundNode? Map(V6BoundNode? node) => node is null ? null : mapped[node];
        IReadOnlyList<V6BoundNode>? MapList(IReadOnlyList<V6BoundNode>? nodes)
        {
            if (nodes is null)
                return null;
            work.Charge(root.Span, nodes.Count);
            if (nodes.All(node => ReferenceEquals(node, mapped[node])))
                return nodes;
            work.Reserve(root.Span, nodes.Count + 1L);
            return nodes.Select(node => mapped[node]).ToArray();
        }
    }

    internal static V6BoundNode ExportShape(V6BoundNode root, V6BindingWork work) =>
        MapShape(root, work, node => node.Kind == V6BoundKind.Reference ? node.OperationBinding?.Shape : null,
            (original, node, payload) =>
            {
                var mask = node.AuthorityMask & (V6Rights.Access | V6Rights.Read);
                if (!node.ScalarOnly && !V6CarrierProof.IsScalar(node.Value.Kind))
                    node = node with { AuthorityMask = mask };
                if (node.Kind == V6BoundKind.Reference && node.Route is { } route)
                {
                    var binding = node.OperationBinding;
                    work.Reserve(node.Span, 3);
                    var ceiling = new V6RouteCeiling(route, node.AliasCeilings, binding?.Storage,
                        V6Rights.Access | V6Rights.Read);
                    return node with
                    {
                        AliasCeilings = ceiling,
                        OperationBinding = binding is null ? null : binding with
                            { Alias = ceiling, Shape = payload, AuthorityMask = binding.AuthorityMask & mask }
                    };
                }
                var carrier = node.SelectedCarrier ?? (node.Kind == V6BoundKind.Group ? node.Children[0] : null);
                return carrier is null ? node : node with
                {
                    AliasCeilings = carrier.AliasCeilings, OperationBinding = carrier.OperationBinding,
                    AuthorityMask = carrier.AuthorityMask
                };
            });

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
