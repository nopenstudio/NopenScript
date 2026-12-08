using System.Collections.Immutable;
using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.Binding;

internal static partial class V6StaticBinder
{
    private sealed partial class Analysis
    {
        private readonly record struct FlowState(ImmutableDictionary<string, V6CaptureValue> Slots,
            ImmutableHashSet<V6StorageIdentity> Mutated, bool UnknownEntityEffects, int PayloadEpoch = 0,
            V6Route? SnapshotReceiver = null)
        {
            internal static FlowState Empty => new(ImmutableDictionary<string, V6CaptureValue>.Empty,
                ImmutableHashSet<V6StorageIdentity>.Empty, false);
        }

        private FlowState flowState = FlowState.Empty;

        private V6BoundValue ReadValue(V6Route route, V6ValueKind fallback, SourceSpan span)
        {
            work.ChargeLength(span, route.SymbolId.Length);
            if (flowState.Slots.TryGetValue(route.SymbolId, out var fact))
            {
                if (fact.PayloadEpoch == flowState.PayloadEpoch && !flowState.Mutated.Contains(fact.Storage))
                    return fact.Value;
                return new(fact.Value.Kind);
            }
            if (hostBySymbol.TryGetValue(route.SymbolId, out var host))
                return (flowState.UnknownEntityEffects && !InReceiverSnapshot(route, span)) ||
                    flowState.Mutated.Contains(new(route.EntityId, 0)) ? new(host.Value.Kind) : host.Value;
            return new(fallback);
        }

        private V6CaptureValue? OperationFact(V6Route route, SourceSpan span)
        {
            work.ChargeLength(span, route.SymbolId.Length);
            if (!flowState.Slots.TryGetValue(route.SymbolId, out var fact))
                return null;
            return fact.PayloadEpoch == flowState.PayloadEpoch && !flowState.Mutated.Contains(fact.Storage)
                ? fact : fact with { Value = new(fact.Value.Kind), Shape = null, PayloadValid = false };
        }

        private V6CarrierProof PayloadProof(V6BoundValue value, V6BoundNode? shape, SourceSpan span, V6Route route)
        {
            var proof = shape?.CarrierProof ?? V6CarrierProof.ForSnapshot(value, span, route, work);
            return proof.Route is null ? proof with { Route = route } : proof;
        }

        private V6CarrierProof ReferenceProof(V6Route route, SourceSpan span, V6HostBinding? host,
            V6CaptureValue? binding)
        {
            if (host?.Borrowed == true)
                return V6CarrierProof.ForReference(span, route, true, null);
            // Exact fresh local storage plus a complete, still-valid payload proof.
            // Knowing only the slot or its scalar tag is not an escape proof.
            if (binding is { PayloadValid: true } &&
                (binding.Storage.Version > 0 || ExactHostOrigin(binding, span)))
            {
                var payload = PayloadProof(binding.Value, binding.Shape, span, route);
                if (payload.Safety == V6CarrierSafety.KnownBorrowed)
                    return payload;
                if (payload.Safety == V6CarrierSafety.KnownSafe)
                    return V6CarrierProof.ForReference(span, route, false, null, exactNonBorrowed: true);
            }
            return V6CarrierProof.ForReference(span, route, false, null, exactNonBorrowed: host is not null);
        }

        private bool ExactHostOrigin(V6CaptureValue binding, SourceSpan span)
        {
            for (var ceiling = binding.Alias; ceiling is not null; ceiling = ceiling.Previous)
            {
                work.ChargeLength(span, ceiling.Route.SymbolId.Length);
                if (hostBySymbol.TryGetValue(ceiling.Route.SymbolId, out var host) &&
                    host.EntityId == binding.Storage.Entity && !host.Borrowed)
                    return true;
            }
            return false;
        }

        private V6BoundNode? ReadShape(V6Route route, SourceSpan span)
        {
            work.ChargeLength(span, route.SymbolId.Length);
            return flowState.Slots.TryGetValue(route.SymbolId, out var fact) &&
                fact.PayloadEpoch == flowState.PayloadEpoch && !flowState.Mutated.Contains(fact.Storage)
                ? fact.Shape : null;
        }

        private bool InReceiverSnapshot(V6Route route, SourceSpan span)
        {
            if (flowState.SnapshotReceiver is not { } receiver || receiver.Path.Count > route.Path.Count)
                return false;
            work.Charge(span, receiver.Path.Count);
            for (var i = 0; i < receiver.Path.Count; i++)
            {
                work.ChargeLength(span, receiver.Path[i].Length);
                if (receiver.Path[i] != route.Path[i])
                    return false;
            }
            return true;
        }

        private void ChangeFlow(FlowState next)
        {
            if (next == flowState)
                return;
            flowState = next;
            flow = ++nextFlow;
        }

        private readonly record struct Effect(V6Route? Target, V6RouteCeiling? Alias, bool External, bool MayRebind = false);

        private void ApplyEffects(V6BoundNode root, bool includeRoot)
        {
            if (!MayWrite(root))
                return;
            var pending = new Stack<(V6BoundNode Node, bool Exit)>();
            pending.Push((includeRoot ? root : root.Children[^1], false));
            var visited = new HashSet<V6BoundNode>(ReferenceEqualityComparer.Instance);
            while (pending.TryPop(out var step))
            {
                var node = step.Node;
                work.Charge(node.Span);
                if (!MayWrite(node) || node.DeclaredSignatures is not null)
                    continue;
                if (!step.Exit)
                {
                    if (!visited.Add(node))
                        continue;
                    work.Charge(node.Span, node.Children.Count + 1);
                    pending.Push((node, true));
                    for (var i = node.Children.Count - 1; i >= 0; i--)
                        if (MayWrite(node.Children[i]))
                            pending.Push((node.Children[i], false));
                    continue;
                }
                if (node.Bind is { } bind)
                    Transfer(new(bind.Target, null, false),
                        mutation: symbolById[bind.Target.SymbolId].EntityId is not null);
                if (node.Kind == V6BoundKind.SelfBind)
                    Transfer(new(node.Route, null, false), mutation: true);
                if (node.Call is { } call)
                {
                    // A host or recursively defined callable may reach escaped slots.
                    // Exact ROW/REF authorities are also recorded for downstream use.
                    Transfer(new(null, null, true, symbolById[call.Callable.SymbolId].Signatures.Count > 0 ||
                        call.Explicit.Any(static operand => operand.Value.Kind == V6ValueKind.Command)));
                    if (call.Receiver is { } receiver)
                        RecordMutation(receiver, call.Signature.Receiver);
                    if (call.Destination is { } destination)
                        RecordMutation(destination, call.Signature.Destination);
                    work.Charge(node.Span, call.Explicit.Count);
                    for (var i = 0; i < call.Explicit.Count; i++)
                        RecordMutation(call.Explicit[i], call.Signature.Explicit[i]);
                }
                // Children have already transferred in evaluation order.
            }
        }

        private static bool MayWrite(V6BoundNode node) => node.HasFlowEffects;

        private void RecordMutation(V6BoundNode operand, V6ManifestParameter? slot)
        {
            if (slot is null || slot.Mode == V6ArgumentMode.Value ||
                (slot.Required & (V6Rights.Configure | V6Rights.Destroy)) == 0)
                return;
            Transfer(new(operand.LocatorRoute ?? operand.Route, operand.AliasCeilings, false), mutation: true);
        }

        private void Transfer(Effect effect, bool mutation = false)
        {
            if (effect.External || effect.Target is null)
            {
                // Preserve immutable binding origins. The payload of any entity that
                // escaped this frame is no longer available as a compile-time fact.
                ChangeFlow(flowState with
                {
                    Slots = effect.MayRebind ? FlowState.Empty.Slots : flowState.Slots,
                    UnknownEntityEffects = true, PayloadEpoch = flowState.PayloadEpoch + 1, SnapshotReceiver = null
                });
                return;
            }
            var route = effect.Target;
            if (mutation)
            {
                var entity = effect.Alias?.Entity ?? flowState.Slots.GetValueOrDefault(route.SymbolId)?.Storage ??
                    new(route.EntityId, 0);
                ChangeFlow(flowState with { Mutated = flowState.Mutated.Add(entity) });
            }
            else
                ChangeFlow(flowState with { Slots = flowState.Slots.Remove(route.SymbolId) });
        }

        private T Following<T>(V6BoundNode before, Func<T> bind)
        {
            if (!MayWrite(before))
                return bind();
            var saved = flowState;
            var version = flow;
            try
            {
                ApplyEffects(before, true);
                return bind();
            }
            finally { flowState = saved; flow = version; }
        }

        private V6BoundNode[] BindOrdered(IEnumerable<V6SyntaxCandidate> nodes,
            Func<V6SyntaxCandidate,V6BoundNode> bind)
        {
            var saved = flowState;
            var version = flow;
            try
            {
                var result = new List<V6BoundNode>();
                foreach (var node in nodes)
                {
                    var value = bind(node);
                    result.Add(value);
                    ApplyEffects(value, true);
                }
                return result.ToArray();
            }
            finally { flowState = saved; flow = version; }
        }

        private bool FrameCanRepeat(V6SyntaxCandidate[] statements, SourceSpan span)
        {
            var pending = new Stack<V6SyntaxCandidate>();
            var visited = new HashSet<V6SyntaxCandidate>(ReferenceEqualityComparer.Instance);
            foreach (var statement in statements)
                pending.Push(statement);
            while (pending.TryPop(out var node))
            {
                work.Charge(span);
                if (!visited.Add(node))
                    continue;
                if (node.Category is "repetition" or "REPEAT")
                    return true;
                // Blocks, including conditional bodies, have their own frame.
                if (node.Category is not ("statement" or "conditional" or "@sequence" or "@choice"))
                    continue;
                foreach (var family in node.Alternatives)
                {
                    work.Charge(span, family.Length);
                    foreach (var child in family)
                        pending.Push(child);
                }
            }
            return false;
        }

        private void ApplyLoopHeader(V6SyntaxCandidate[] statements, Scope scope, SourceSpan span)
        {
            if ((flowState.Slots.Count == 0 && hostBySymbol.Count == 0) || !FrameCanRepeat(statements, span))
                return;

            // The join retains an entry fact only if it is unchanged on every
            // back-edge. Rebinding kills the slot; mutation kills the entity.
            // This transfer only drops facts and is idempotent.
            var pending = new Stack<V6SyntaxCandidate>(statements);
            var visited = new HashSet<V6SyntaxCandidate>(ReferenceEqualityComparer.Instance);
            var slots = flowState.Slots;
            var mutated = flowState.Mutated;
            var missingEffects = flowState.UnknownEntityEffects;
            while (pending.TryPop(out var node))
            {
                work.Charge(node.Span);
                if (!visited.Add(node) || node.Category == "declaration")
                    continue;
                if (node.Category == "TARGET" && node.Surface is { } surface)
                {
                    var key = V6SyntaxContext.CanonicalSpelling(Raw(surface.NameSpan ?? node.Span));
                    for (Scope? current = scope; current is not null; current = current.Parent)
                    {
                        work.ChargeLength(node.Span, key.Length);
                        if (!current.Symbols.TryGetValue(key, out var symbol))
                            continue;
                        slots = slots.Remove(symbol.SymbolId);
                        if (symbol.EntityId is { } entity)
                            mutated = mutated.Add(new(entity, 0));
                        break;
                    }
                }
                if (node.Category is "external" or "inner" or "combined" or "grouped" or "pipeline" or "BARE" or "EXPLICIT")
                {
                    // Unknown capture writes on a back-edge make its entry
                    // bindings symbolic, independently of any later rebind.
                    slots = FlowState.Empty.Slots;
                    missingEffects = true;
                }
                foreach (var family in node.Alternatives)
                {
                    work.Charge(node.Span, family.Length);
                    foreach (var child in family)
                        pending.Push(child);
                }
            }
            ChangeFlow(new(slots, mutated, missingEffects, flowState.PayloadEpoch));
        }
    }
}
