using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.Binding;

internal static partial class V6StaticBinder
{
    private sealed partial class Analysis
    {
        private sealed record SlotFact(V6Route Route, V6BoundValue Value, int BindingVersion, V6RouteCeiling? Alias = null);

        private sealed class FlowState
        {
            internal Dictionary<string, SlotFact> Slots { get; } = new(StringComparer.Ordinal);
            internal bool UnknownEntityEffects { get; set; }
        }

        private FlowState flowState = new();

        private V6BoundValue ReadValue(V6Route route, V6ValueKind fallback, SourceSpan span)
        {
            work.ChargeLength(span, route.SymbolId.Length);
            if (hostBySymbol.TryGetValue(route.SymbolId, out var host))
                return flowState.UnknownEntityEffects
                    ? new(host.Value.Kind) : host.Value;
            return flowState.Slots.TryGetValue(route.SymbolId, out var fact) &&
                fact.Route.ScopeId == route.ScopeId && fact.Route.EntityId == route.EntityId && fact.BindingVersion <= flow
                ? fact.Value : new(fallback);
        }

        private void ApplyEffects(V6BoundNode root, bool includeRoot)
        {
            var pending = new Stack<V6BoundNode>();
            pending.Push(includeRoot ? root : root.Children[^1]);
            var visited = new HashSet<V6BoundNode>(ReferenceEqualityComparer.Instance);
            var changed = false;
            while (pending.TryPop(out var node))
            {
                work.Charge(node.Span);
                if (!visited.Add(node))
                    continue;
                if (node.Call is not null || node.Kind == V6BoundKind.Repeat)
                {
                    flowState.Slots.Clear();
                    flowState.UnknownEntityEffects = true;
                    changed = true;
                }
                if (node.Bind is { } bind)
                {
                    work.ChargeLength(node.Span, bind.Target.SymbolId.Length);
                    changed |= flowState.Slots.Remove(bind.Target.SymbolId);
                    if (symbolById[bind.Target.SymbolId].EntityId is not null)
                    {
                        flowState.UnknownEntityEffects = true;
                        changed = true;
                    }
                }
                if (node.DeclaredSignatures is not null)
                    continue;
                work.Charge(node.Span, node.Children.Count);
                foreach (var child in node.Children)
                    pending.Push(child);
            }
            if (changed)
                flow = ++nextFlow;
        }
    }
}
