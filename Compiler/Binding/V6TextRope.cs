using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.Binding;

/// <summary>
/// Bounded non-recursive rope handle for B3 evaluated text constants.
/// Avoids O(N^2) intermediate string materialization and witness-key inflation
/// while preserving exact ordinal character-by-character equality.
/// </summary>
internal sealed class V6TextRope
{
    internal V6TextRope(V6TextTable table, int id, int length, ulong hash)
    {
        Table = table;
        Id = id;
        Length = length;
        Hash = hash;
    }

    internal V6TextTable Table { get; }
    internal int Id { get; }
    internal int Length { get; }
    internal ulong Hash { get; }

    public override bool Equals(object? obj) =>
        ReferenceEquals(this, obj) ||
        obj is V6TextRope other && ReferenceEquals(Table, other.Table) && Table.AreEqual(Id, other.Id) ||
        obj is string text && Table.EqualsString(Id, text);

    public override int GetHashCode() => Hash.GetHashCode();
}

internal sealed class V6TextTable(V6BindingWork work, SourceSpan defaultSpan)
{
    private const ulong HashBase = 1315423911UL;

    private readonly record struct Node(int Length, ulong Hash, string? Leaf, int Left, int Right);

    private readonly List<Node> nodes = [];
    private readonly Dictionary<string, int> byReference = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, int> byOrdinal = new(StringComparer.Ordinal);
    private readonly Dictionary<(int Left, int Right), int> concats = [];
    private readonly Dictionary<int, V6TextRope> handles = [];
    private readonly Dictionary<(int Left, int Right), bool> equalPairs = [];

    internal V6TextRope Intern(object constant, SourceSpan span)
    {
        if (constant is V6TextRope existing && ReferenceEquals(existing.Table, this))
            return existing;
        var text = (string)constant;
        if (byReference.TryGetValue(text, out var id))
            return handles[id];
        work.ChargeLength(span, text.Length);
        if (byOrdinal.TryGetValue(text, out id))
        {
            work.Reserve(span, 2);
            byReference[text] = id;
            return handles[id];
        }
        ulong hash = 0;
        foreach (var ch in text)
            hash = unchecked(hash * HashBase + ch);
        id = nodes.Count;
        work.Reserve(span, 6);
        nodes.Add(new(text.Length, hash, text, -1, -1));
        var rope = new V6TextRope(this, id, text.Length, hash);
        byOrdinal.Add(text, id);
        byReference.Add(text, id);
        handles.Add(id, rope);
        return rope;
    }

    internal V6TextRope Concat(object leftConstant, object rightConstant, SourceSpan span)
    {
        var left = Intern(leftConstant, span);
        var right = Intern(rightConstant, span);
        if (left.Length == 0)
            return right;
        if (right.Length == 0)
            return left;
        if (right.Length > int.MaxValue - left.Length)
            throw work.Error("binder", "E_RESOURCE", "Text constant exceeds supported length.", span);
        work.Charge(span);
        if (concats.TryGetValue((left.Id, right.Id), out var existing))
            return handles[existing];
        work.Reserve(span, 6);
        var length = left.Length + right.Length;
        var hash = unchecked(left.Hash * PowBase(right.Length) + right.Hash);
        var id = nodes.Count;
        nodes.Add(new(length, hash, null, left.Id, right.Id));
        var rope = new V6TextRope(this, id, length, hash);
        concats.Add((left.Id, right.Id), id);
        handles.Add(id, rope);
        return rope;
    }

    internal bool AreEqual(int leftId, int rightId)
    {
        if (leftId == rightId)
            return true;
        var leftNode = nodes[leftId];
        var rightNode = nodes[rightId];
        if (leftNode.Length != rightNode.Length || leftNode.Hash != rightNode.Hash)
            return false;
        var key = leftId < rightId ? (leftId, rightId) : (rightId, leftId);
        if (equalPairs.TryGetValue(key, out var cached))
            return cached;

        var leftStack = new Stack<int>();
        var rightStack = new Stack<int>();
        leftStack.Push(leftId);
        rightStack.Push(rightId);
        var leftLeaf = NextLeaf(leftStack);
        var rightLeaf = NextLeaf(rightStack);
        var leftOffset = 0;
        var rightOffset = 0;
        var equal = true;
        while (leftLeaf is not null && rightLeaf is not null)
        {
            var step = Math.Min(leftLeaf.Length - leftOffset, rightLeaf.Length - rightOffset);
            work.ChargeLength(defaultSpan, step);
            if (!leftLeaf.AsSpan(leftOffset, step).SequenceEqual(rightLeaf.AsSpan(rightOffset, step)))
            {
                equal = false;
                break;
            }
            leftOffset += step;
            rightOffset += step;
            if (leftOffset == leftLeaf.Length)
            {
                leftLeaf = NextLeaf(leftStack);
                leftOffset = 0;
            }
            if (rightOffset == rightLeaf.Length)
            {
                rightLeaf = NextLeaf(rightStack);
                rightOffset = 0;
            }
        }
        equal &= leftLeaf is null && rightLeaf is null;
        work.Reserve(defaultSpan, 2);
        equalPairs[key] = equal;
        return equal;
    }

    internal bool EqualsString(int id, string text)
    {
        var node = nodes[id];
        if (node.Length != text.Length)
            return false;
        if (node.Leaf is { } leaf)
        {
            work.ChargeLength(defaultSpan, text.Length);
            return string.Equals(leaf, text, StringComparison.Ordinal);
        }
        var stack = new Stack<int>();
        stack.Push(id);
        var offset = 0;
        while (NextLeaf(stack) is { } chunk)
        {
            work.ChargeLength(defaultSpan, chunk.Length);
            if (!chunk.AsSpan().SequenceEqual(text.AsSpan(offset, chunk.Length)))
                return false;
            offset += chunk.Length;
        }
        return offset == text.Length;
    }

    private string? NextLeaf(Stack<int> stack)
    {
        while (stack.TryPop(out var id))
        {
            work.Charge(defaultSpan);
            var node = nodes[id];
            if (node.Leaf is { } leaf)
            {
                if (leaf.Length != 0)
                    return leaf;
                continue;
            }
            stack.Push(node.Right);
            stack.Push(node.Left);
        }
        return null;
    }

    private static ulong PowBase(int exponent)
    {
        ulong result = 1;
        var factor = HashBase;
        var power = (uint)exponent;
        while (power != 0)
        {
            if ((power & 1) != 0)
                result = unchecked(result * factor);
            factor = unchecked(factor * factor);
            power >>= 1;
        }
        return result;
    }
}
