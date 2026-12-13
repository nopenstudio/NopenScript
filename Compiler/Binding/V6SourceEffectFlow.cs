using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.Binding;

internal static partial class V6StaticBinder
{
    private sealed partial class Analysis
    {
        private sealed class EffectSlot(V6Rights value)
        {
            internal V6Rights Value { get; set; } = value;
            internal List<EffectSlot> Receivers { get; } = [];
        }

        private V6BoundNode PropagateEffects(V6BoundNode root)
        {
            if (sourceSignatures.Count == 0)
                return root;
            var bySignature = new Dictionary<V6ManifestSignature,EffectSlot[]>(ReferenceEqualityComparer.Instance);
            var pending = new Queue<EffectSlot>();
            foreach (var signature in sourceSignatures.Values.SelectMany(s=>s))
            {
                work.ChargeLength(root.Span,signature.Id.Length);
                var slots = Slots(signature).Select(parameter => new EffectSlot(parameter.Required)).ToArray();
                bySignature.Add(signature,slots);
                foreach (var slot in slots)
                    pending.Enqueue(slot);
            }
            var vertices = new Stack<(V6BoundNode Node,EffectSlot[]? Caller)>();
            vertices.Push((root,null));
            var walked = new HashSet<(V6BoundNode,EffectSlot[]?)>(new TraversalIdentity());
            while (vertices.TryPop(out var item))
            {
                var (node,caller) = item;
                work.Charge(node.Span);
                if (!walked.Add(item))
                    continue;
                if (node.Kind == V6BoundKind.Declaration)
                    caller = node.DeclaredSignatures is [{ } declared] ? Effects(declared,node.Span) : null;
                if (caller is not null && node.Call is { } call && node.DeferredCallFailure is null)
                {
                    var callee = Effects(call.Signature,node.Span);
                    work.Charge(node.Span,call.Explicit.Count + 2);
                    var hostSlots = callee is null ? Slots(call.Signature) : null;
                    var supplied = Arguments(call);
                    for (var i=0;i<supplied.Count;i++)
                    {
                        work.Charge(node.Span);
                        foreach (var ordinal in FormalCarriers(supplied[i]))
                        {
                            if (ordinal <= 0 || ordinal > caller.Length)
                                continue;
                            var destination = caller[ordinal - 1];
                            if (callee is null)
                                destination.Value |= hostSlots![i].Required;
                            else
                                callee[i].Receivers.Add(destination);
                        }
                    }
                }
                work.Charge(node.Span,node.Children.Count);
                foreach (var child in node.Children)
                    vertices.Push((child,caller));
            }
            while (pending.TryDequeue(out var slot))
                foreach (var receiver in slot.Receivers)
                {
                    work.Charge(root.Span);
                    var updated = receiver.Value | slot.Value;
                    if (updated == receiver.Value)
                        continue;
                    receiver.Value = updated;
                    pending.Enqueue(receiver);
                }

            // Preserve shared nodes and modify only paths whose call or
            // declaration acquired a stronger signature.
            var changed = new Dictionary<V6BoundNode,V6BoundNode>(ReferenceEqualityComparer.Instance);
            var summaries = new Dictionary<V6ManifestSignature,V6ManifestSignature>(ReferenceEqualityComparer.Instance);
            var visit = new Stack<(V6BoundNode Node,bool Exit)>();
            visit.Push((root,false));
            while (visit.TryPop(out var entry))
            {
                var node=entry.Node;
                work.Charge(node.Span);
                if (changed.ContainsKey(node))
                    continue;
                if (!entry.Exit)
                {
                    visit.Push((node,true));
                    work.Charge(node.Span,node.Children.Count);
                    foreach (var child in node.Children)
                        if (!changed.ContainsKey(child))
                            visit.Push((child,false));
                    continue;
                }
                var children=node.Children;
                if (children.Any(child=>!ReferenceEquals(changed[child],child)))
                {
                    work.Charge(node.Span,children.Count);
                    children=children.Select(child=>changed[child]).ToArray();
                }
                if (node.Call is { } call && node.DeferredCallFailure is null)
                {
                    var signature=Updated(call.Signature,node.Span);
                    if (!ReferenceEquals(signature,call.Signature) || !ReferenceEquals(children,node.Children))
                    {
                        var receiver = call.Receiver is { } oldReceiver ? Require(changed[oldReceiver],signature.Receiver!) : null;
                        var destination = call.Destination is { } oldDestination ? Require(changed[oldDestination],signature.Destination!) : null;
                        work.Charge(node.Span,call.Explicit.Count);
                        var args=call.Explicit.Select((argument,i)=>Require(changed[argument],signature.Explicit[i])).ToArray();
                        // Call children use receiver, destination, explicit arguments, callable.
                        children = [
                            ..receiver is null ? Array.Empty<V6BoundNode>() : [receiver],
                            ..destination is null ? Array.Empty<V6BoundNode>() : [destination],
                            ..args,children[^1]
                        ];
                        node=node with { Call=call with {Signature=signature,Receiver=receiver,Destination=destination,Explicit=args} };
                    }
                }
                if (node.DeclaredSignatures is [{ } declaration] && Updated(declaration,node.Span) is { } updated &&
                    !ReferenceEquals(declaration,updated))
                    node=node with { DeclaredSignatures=[updated] };
                changed.Add(entry.Node,ReferenceEquals(children,node.Children) ? node : node with {Children=children});
            }
            return changed[root];

            EffectSlot[]? Effects(V6ManifestSignature signature,SourceSpan span)
            {
                work.Charge(span);
                return bySignature.GetValueOrDefault(signature);
            }

            V6ManifestSignature Updated(V6ManifestSignature signature,SourceSpan span)
            {
                if (summaries.TryGetValue(signature,out var summary))
                    return summary;
                var effects = Effects(signature,span);
                if (effects is null)
                    return signature;
                var index=0;
                V6ManifestParameter? receiver=signature.Receiver;
                if (signature.Convention == V6CallConvention.External)
                    receiver=Update(receiver!);
                var destination=signature.Destination is { } d ? Update(d) : null;
                work.Charge(span,signature.Explicit.Count);
                var args=signature.Explicit.Select(Update).ToArray();
                summary = receiver == signature.Receiver && destination == signature.Destination && args.SequenceEqual(signature.Explicit)
                    ? signature : signature with {Receiver=receiver,Destination=destination,Explicit=args};
                summaries.Add(signature,summary);
                return summary;

                V6ManifestParameter Update(V6ManifestParameter slot)
                {
                    var roles=effects[index++].Value;
                    return slot.Required==roles ? slot : slot with {Required=roles};
                }
            }
        }

        private IEnumerable<int> FormalCarriers(V6BoundNode operand)
        {
            var pending = new Stack<V6BoundNode>();
            var visited = new HashSet<V6BoundNode>(ReferenceEqualityComparer.Instance);
            var ordinals = new HashSet<int>();
            pending.Push(operand);
            while (pending.TryPop(out var item))
            {
                work.Charge(item.Span);
                if (!visited.Add(item))
                    continue;
                if (item.Ordinal is int ordinal && ordinals.Add(ordinal))
                    yield return ordinal;
                IReadOnlyList<V6BoundNode> components = item.ResultContributions ??
                    (item.Kind is V6BoundKind.Group or V6BoundKind.List or V6BoundKind.GroupedResult ||
                     item.Kind == V6BoundKind.Binary && item.Value.Kind == V6ValueKind.List ? item.Children : []);
                work.Charge(item.Span, components.Count);
                foreach (var child in components)
                    pending.Push(child);
                if (item.SelectedCarrier is { } selected)
                    pending.Push(selected);
                if (item.SelectionAlternatives is { } alternatives)
                {
                    work.Charge(item.Span, alternatives.Count);
                    foreach (var alternative in alternatives)
                        pending.Push(alternative);
                }
                if (item.PayloadShape is { } payload)
                    pending.Push(payload);
            }
        }

        private static IReadOnlyList<V6BoundNode> Arguments(V6BoundCall call) =>
            [.. call.Receiver is not null && call.Convention == V6CallConvention.External ? [call.Receiver] : Array.Empty<V6BoundNode>(),
                .. call.Destination is { } destination ? [destination] : Array.Empty<V6BoundNode>(), ..call.Explicit];

        private static IReadOnlyList<V6ManifestParameter> Slots(V6ManifestSignature signature) =>
            [.. signature.Receiver is not null && signature.Convention == V6CallConvention.External ? [signature.Receiver] : Array.Empty<V6ManifestParameter>(),
                .. signature.Destination is { } destination ? [destination] : Array.Empty<V6ManifestParameter>(), ..signature.Explicit];

        private sealed class TraversalIdentity : IEqualityComparer<(V6BoundNode Node,EffectSlot[]? Caller)>
        {
            public bool Equals((V6BoundNode Node,EffectSlot[]? Caller) x,(V6BoundNode Node,EffectSlot[]? Caller) y) =>
                ReferenceEquals(x.Node,y.Node) && ReferenceEquals(x.Caller,y.Caller);
            public int GetHashCode((V6BoundNode Node,EffectSlot[]? Caller) item) =>
                HashCode.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(item.Node),
                    item.Caller is null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(item.Caller));
        }
    }
}
