using System.Collections;

namespace Nopen.Compiler.Binding;

/// <summary>A shared coordinate prefix plus the axes introduced by one selector.</summary>
internal sealed class V6Coordinates(IReadOnlyList<V6BoundNode>? prior, IReadOnlyList<V6BoundNode> axes)
    : IReadOnlyList<V6BoundNode>
{
    private IReadOnlyList<V6BoundNode>? Prior { get; } = prior;
    private IReadOnlyList<V6BoundNode> Axes { get; } = axes;
    public int Count { get; } = (prior?.Count ?? 0) + axes.Count - 1;

    public V6BoundNode this[int index]
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfNegative(index);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Count);
            IReadOnlyList<V6BoundNode> current = this;
            while (current is V6Coordinates segment)
            {
                var prefix = segment.Prior?.Count ?? 0;
                if (index >= prefix)
                    return segment.Axes[index - prefix + 1];
                current = segment.Prior!;
            }
            return current[index];
        }
    }

    public IEnumerator<V6BoundNode> GetEnumerator()
    {
        var suffixes = new Stack<IReadOnlyList<V6BoundNode>>();
        IReadOnlyList<V6BoundNode>? current = this;
        while (current is V6Coordinates segment)
        {
            suffixes.Push(segment.Axes);
            current = segment.Prior;
        }
        if (current is not null)
            foreach (var item in current)
                yield return item;
        while (suffixes.TryPop(out var suffix))
            for (var i = 1; i < suffix.Count; i++)
                yield return suffix[i];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
