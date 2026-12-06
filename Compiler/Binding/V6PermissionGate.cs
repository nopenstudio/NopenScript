using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.Binding;

/// <summary>Checks obligations only after a static candidate has been selected.</summary>
internal static class V6PermissionGate
{
    private const V6Rights ValidRights = (V6Rights)1023;

    internal static IReadOnlyList<V6PermissionFact> Verify(V6BoundNode root,
        IReadOnlyList<V6Capability> capabilities, bool denyUnlisted, V6BindingWork work)
    {
        // A route may have a general policy and narrower tuple policies.
        var policies = new Dictionary<(int Scope, string Symbol), List<V6Capability>>();
        foreach (var item in capabilities)
        {
            work.Charge(root.Span);
            if (item is null || item.Route is null || item.Route.ScopeId < 0 ||
                item.Route.SymbolId is null || item.Route.EntityId is null || item.Route.Path is null)
                throw new ArgumentException("Incomplete capability route.", nameof(capabilities));
            ChargeRoute(item.Route, root.Span);
            if (string.IsNullOrWhiteSpace(item.Route.SymbolId) || string.IsNullOrWhiteSpace(item.Route.EntityId) ||
                item.Route.Path.Count == 0 || item.Route.Path.Any(string.IsNullOrWhiteSpace) ||
                ((item.Path | item.Entity | item.Host | item.Inherited | item.TupleMask.GetValueOrDefault()) & ~ValidRights) != 0 ||
                (item.Tuple is null) != (item.TupleMask is null))
                throw new ArgumentException("Invalid capability route or rights.", nameof(capabilities));
            if (item.Tuple is { } tuple)
            {
                work.Charge(root.Span, tuple.Count);
                if (tuple.Count == 0 || tuple.Any(index => index <= 0))
                    throw new ArgumentException("Tuple policy requires one-based coordinates.", nameof(capabilities));
            }
            var key = (item.Route.ScopeId, item.Route.SymbolId);
            if (!policies.TryGetValue(key, out var bucket))
                policies.Add(key, bucket = []);
            foreach (var policy in bucket)
            {
                work.Charge(root.Span);
                if (EqualRoute(policy.Route, item.Route, root.Span) && EqualTuple(policy.Tuple, item.Tuple, root.Span))
                    throw new ArgumentException("Duplicate exact capability policy.", nameof(capabilities));
            }
            bucket.Add(item);
        }

        var pending = new Stack<V6BoundNode>();
        pending.Push(root);
        var results = new List<V6PermissionFact>();
        while (pending.TryPop(out var node))
        {
            work.Charge(node.Span);
            if (node.Request is { } request)
                results.Add(Check(request));
            else if ((node.Required & node.Requested) != node.Required)
                throw work.Error("permission", "E_PERMISSION", "Operand does not request the manifest rights.", node.OperatorSpan ?? node.Span);
            if (node.Kind is V6BoundKind.Bind or V6BoundKind.Emit)
                CheckEscapes(node.Children[^1], node.Span);
            work.Charge(node.Span, node.Children.Count);
            for (var i = node.Children.Count - 1; i >= 0; i--)
                pending.Push(node.Children[i]);
        }
        return results.ToArray();

        void CheckEscapes(V6BoundNode value, SourceSpan span)
        {
            var values = new Stack<V6BoundNode>();
            values.Push(value);
            while (values.TryPop(out var check))
            {
                work.Charge(check.Span);
                if (check.Borrowed && check.Kind is V6BoundKind.Reference or V6BoundKind.Group)
                    throw work.Error("permission", "E_PERMISSION", "Borrowed reference cannot escape into a persistent value.",
                        check.OperatorSpan ?? check.Span);
                if (check.Kind is V6BoundKind.List or V6BoundKind.Group or V6BoundKind.GroupedResult)
                {
                    work.Charge(span, check.Children.Count);
                    foreach (var child in check.Children)
                        values.Push(child);
                }
            }
        }

        V6PermissionFact Check(V6PermissionRequest req)
        {
            if (req.ReceiverRebind && req.Borrowed)
                throw work.Error("permission", "E_PERMISSION", "A borrowed receiver cannot be rebound.", req.Span);

            ChargeRoute(req.Route, req.Span);
            V6Capability? basis = null, exactTuple = null;
            if (policies.TryGetValue((req.Route.ScopeId, req.Route.SymbolId), out var bucket))
                foreach (var policy in bucket)
                {
                    work.Charge(req.Span);
                    if (!EqualRoute(policy.Route, req.Route, req.Span))
                        continue;
                    if (policy.Tuple is null)
                        basis = policy;
                    else if (EqualTuple(policy.Tuple, req.Tuple, req.Span))
                        exactTuple = policy;
                }
            if (basis is null || req.Tuple is not null && exactTuple is null)
            {
                if (denyUnlisted)
                    throw work.Error("permission", "E_PERMISSION", "Exact route has no required policy.", req.Span);
                return new(req, null, true);
            }

            var effective = req.Requested & basis.Path & basis.Entity & basis.Host & basis.Inherited;
            if (exactTuple is not null)
                effective &= exactTuple.Path & exactTuple.Entity & exactTuple.Host & exactTuple.Inherited & exactTuple.TupleMask!.Value;
            if ((effective & req.Required) != req.Required || req.Borrowed && basis.BorrowActive == false)
                throw work.Error("permission", "E_PERMISSION", "Exact route does not carry the required rights or has expired.", req.Span);
            return new(req, req.Tuple is null && (req.Required & V6Rights.Row) != 0 ? null : effective, true);
        }

        void ChargeRoute(V6Route route, SourceSpan span)
        {
            work.ChargeLength(span, route.SymbolId.Length);
            work.ChargeLength(span, route.EntityId.Length);
            work.Charge(span, route.Path.Count);
            foreach (var component in route.Path)
            {
                if (component is null)
                    throw new ArgumentException("Route segment is required.", nameof(capabilities));
                work.ChargeLength(span, component.Length);
            }
        }

        bool EqualRoute(V6Route a, V6Route b, SourceSpan span)
        {
            work.ChargeLength(span, Math.Min(a.EntityId.Length, b.EntityId.Length));
            if (a.EntityId != b.EntityId || a.Path.Count != b.Path.Count)
                return false;
            for (var i = 0; i < a.Path.Count; i++)
            {
                work.ChargeLength(span, Math.Min(a.Path[i].Length, b.Path[i].Length));
                if (a.Path[i] != b.Path[i])
                    return false;
            }
            return true;
        }

        bool EqualTuple(IReadOnlyList<long>? a, IReadOnlyList<long>? b, SourceSpan span)
        {
            if (a is null || b is null)
                return a is null && b is null;
            work.Charge(span, Math.Min(a.Count, b.Count));
            return a.SequenceEqual(b);
        }
    }
}
