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

        private bool SourceCommand(V6Route route) =>
            symbolById.TryGetValue(route.SymbolId, out var symbol) && symbol.Signatures.Count != 0;

        private V6BoundValue ReadValue(V6Route route, V6ValueKind fallback, SourceSpan span) =>
            OperationFact(route, span)?.Value ?? new(fallback);

        private V6CaptureValue? OperationFact(V6Route route, SourceSpan span)
        {
            work.ChargeLength(span, route.SymbolId.Length);
            if (!flowState.Slots.TryGetValue(route.SymbolId, out var fact))
            {
                // A source-declared callable has an initial Command payload even
                // without a host entry. Like a host payload this is a fact of
                // the current storage, not an immutable tag of its lexical name.
                var initial = hostBySymbol.TryGetValue(route.SymbolId, out var host)
                    ? host.Value : SourceCommand(route) ? new V6BoundValue(V6ValueKind.Command) : null;
                if (initial is null)
                    return null;
                var valid = (!flowState.UnknownEntityEffects || InReceiverSnapshot(route, span)) &&
                    !flowState.Mutated.Contains(new(route.EntityId, 0));
                return new(route, valid ? initial : new(V6ValueKind.Unknown), new(route.EntityId, 0),
                    PayloadEpoch: flowState.PayloadEpoch, PayloadValid: valid);
            }
            return fact.PayloadValid && fact.PayloadEpoch == flowState.PayloadEpoch
                ? fact : fact with { Value = new(V6ValueKind.Unknown), Shape = null, PayloadValid = false };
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
                fact.PayloadValid && fact.PayloadEpoch == flowState.PayloadEpoch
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
            var pending = new Stack<(V6BoundNode Node, bool Exit, bool Weak)>();
            pending.Push((includeRoot ? root : root.Children[^1], false, false));
            while (pending.TryPop(out var step))
            {
                var node = step.Node;
                work.Charge(node.Span);
                if (!MayWrite(node) || node.DeclaredSignatures is not null)
                    continue;
                if (!step.Exit)
                {
                    work.Charge(node.Span, node.Children.Count + 1);
                    pending.Push((node, true, step.Weak));
                    // Repeated frames and conditional arms cannot publish a strong
                    // last-write fact at a join. Exact transfers are solved in B3.
                    var repeat = node.Kind == V6BoundKind.Program &&
                        node.Children.Any(child => child.Kind is V6BoundKind.Conditional or V6BoundKind.Repeat);
                    for (var i = node.Children.Count - 1; i >= 0; i--)
                        if (MayWrite(node.Children[i]))
                            pending.Push((node.Children[i], false, step.Weak || repeat ||
                                node.Kind == V6BoundKind.Conditional && i > 0));
                    continue;
                }
                if (node.Bind is not null)
                    ApplyBinding(node, step.Weak, retainPayload: false);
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

        // Both an outer statement and an evaluated nested block use this
        // transfer. Rebinding a slot never mutates its previously named entity.
        private void ApplyBinding(V6BoundNode statement, bool weak = false, bool retainPayload = true)
        {
            var bind = statement.Bind!;
            var rhs = statement.Children[1];
            var value = rhs.Value;
            var target = bind.Target;
            work.ChargeLength(statement.Span, target.SymbolId.Length);
            // Source callable storage is also fixed in the B3 transfer.
            var fixedSlot = symbolById[target.SymbolId].EntityId is not null || SourceCommand(target);
            if (weak)
            {
                Transfer(new(target, null, false), mutation: fixedSlot);
                return;
            }
            var producer = ReferenceCarrier(rhs);
            if (fixedSlot)
            {
                Transfer(new(target, null, false), mutation: true);
                if (!retainPayload)
                    return;
                // The host's initial payload tag is not its nominal contract.
                // A proven direct replacement is a fresh payload of the same entity.
                var shape = value.Kind is V6ValueKind.List or V6ValueKind.Result
                    ? rhs.PayloadShape ?? rhs : null;
                if (producer is not null)
                {
                    var source = producer.OperationBinding;
                    value = source?.PayloadValid == true ? source.Value : new(V6ValueKind.Unknown);
                    shape = source?.PayloadValid == true ? source.Shape : null;
                }
                ChangeFlow(flowState with { Slots = flowState.Slots.SetItem(target.SymbolId,
                    new(target, value, new(target.EntityId, 0), PayloadEpoch: flowState.PayloadEpoch,
                        Shape: shape, PayloadValid: value.Kind != V6ValueKind.Unknown || shape is not null)) });
                return;
            }
            if (bind.Source is { } alias && producer is not null)
            {
                var evaluated = producer.OperationBinding;
                var current = OperationFact(alias, producer.Span);
                var storage = evaluated?.Storage ?? current?.Storage ?? new(alias.EntityId, 0);
                var payload = evaluated ?? current;
                var valid = retainPayload && payload?.PayloadValid == true &&
                    payload.PayloadEpoch == flowState.PayloadEpoch &&
                    (!rhs.HasFlowEffects || !flowState.Mutated.Contains(storage));
                ChangeFlow(flowState with { Slots = flowState.Slots.SetItem(target.SymbolId,
                    new(target, valid ? payload!.Value : new(V6ValueKind.Unknown), storage,
                        new(alias, producer.AliasCeilings, storage), flowState.PayloadEpoch,
                        valid ? payload!.Shape : null, valid,
                        producer.AuthorityMask)) });
                return;
            }
            var detachedShape = value.Kind is V6ValueKind.List or V6ValueKind.Result ||
                rhs.SelectionAlternatives is not null ? rhs.PayloadShape ?? rhs : null;
            if (value.Kind == V6ValueKind.Reference ||
                value.Kind == V6ValueKind.Unknown && detachedShape is null)
            {
                if (rhs.AuthorityMask == (V6Rights)1023)
                    Transfer(new(target, null, false));
                else
                    ChangeFlow(flowState with { Slots = flowState.Slots.SetItem(target.SymbolId,
                        new(target, new(V6ValueKind.Unknown), new(target.EntityId, 0),
                            PayloadEpoch: flowState.PayloadEpoch, PayloadValid: false,
                            AuthorityMask: rhs.AuthorityMask)) });
            }
            else
                ChangeFlow(flowState with { Slots = flowState.Slots.SetItem(target.SymbolId,
                    new(target, retainPayload ? value : new(V6ValueKind.Unknown),
                        new(target.EntityId, checked((int)statement.Span.Start.ByteOffset + 1)),
                        PayloadEpoch: flowState.PayloadEpoch, Shape: retainPayload ? detachedShape : null,
                        PayloadValid: retainPayload,
                        AuthorityMask: value.Kind == V6ValueKind.Command ||
                            value.Kind == V6ValueKind.Unknown && !rhs.ScalarOnly
                            ? rhs.AuthorityMask : (V6Rights)1023)) });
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
                var slots = flowState.Slots;
                work.Charge(syntax.Span, slots.Count);
                foreach (var pair in flowState.Slots)
                    if (pair.Value.Storage == entity && pair.Value.PayloadValid)
                        slots = slots.SetItem(pair.Key, pair.Value with { PayloadValid = false, Shape = null });
                ChangeFlow(flowState with { Slots = slots, Mutated = flowState.Mutated.Add(entity) });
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
            if ((flowState.Slots.Count == 0 && hostBySymbol.Count == 0 && !hasSourceCommand) ||
                !FrameCanRepeat(statements, span))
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
                        if (symbol.EntityId is not null || symbol.Signatures.Count != 0)
                            mutated = mutated.Add(new(symbol.EntityId ?? symbol.SymbolId, 0));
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
            work.Charge(span, slots.Count);
            foreach (var pair in slots)
                if (mutated.Contains(pair.Value.Storage))
                    slots = slots.SetItem(pair.Key, pair.Value with { PayloadValid = false, Shape = null });
            ChangeFlow(new(slots, mutated, missingEffects, flowState.PayloadEpoch));
        }
    }
}
