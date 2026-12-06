using System.Globalization;
using System.Text;
using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.Binding;

/// <summary>Checks obligations only after a static candidate has been selected.</summary>
internal static class V6PermissionGate
{
    private const V6Rights ValidRights = (V6Rights)1023;

    private sealed class RoutePolicy(V6Route route)
    {
        internal V6Route Route { get; } = route;
        internal V6Capability? Base { get; set; }
        internal Dictionary<string,V6Capability> Tuples { get; } = new(StringComparer.Ordinal);
    }

    internal sealed record Verified(IReadOnlyList<V6PermissionFact> Permissions,IReadOnlyList<V6EscapeObligation> Escapes);

    internal static Verified Verify(V6BoundNode root,
        IReadOnlyList<V6Capability> capabilities, bool denyUnlisted, V6BindingWork work)
    {
        // A route may have a general policy and narrower tuple policies.
        var policies = new Dictionary<(int Scope, string Symbol), RoutePolicy>();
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
                policies.Add(key, bucket = new(item.Route));
            else if (!EqualRoute(bucket.Route, item.Route, root.Span))
                throw new ArgumentException("A symbol policy must identify one exact route.", nameof(capabilities));
            if (item.Tuple is null)
            {
                if (bucket.Base is not null)
                    throw new ArgumentException("Duplicate exact capability policy.", nameof(capabilities));
                bucket.Base = item;
            }
            else if (!bucket.Tuples.TryAdd(TupleKey(item.Tuple, root.Span), item))
                throw new ArgumentException("Duplicate exact capability policy.", nameof(capabilities));
        }

        var pending = new Stack<(V6BoundNode Node, bool Exit)>();
        var visited = new HashSet<V6BoundNode>(ReferenceEqualityComparer.Instance);
        pending.Push((root, false));
        var results = new List<V6PermissionFact>();
        var escapes = new List<V6EscapeObligation>();
        V6BindingDiagnostic? denied = null;
        while (pending.TryPop(out var entry))
        {
            var node = entry.Node;
            work.Charge(node.Span);
            if (!entry.Exit)
            {
                if (!visited.Add(node))
                    continue;
                pending.Push((node, true));
                work.Charge(node.Span, node.Children.Count);
                for (var i = node.Children.Count - 1; i >= 0; i--)
                    pending.Push((node.Children[i], false));
                continue;
            }
            try
            {
                if (node.Request is { } request)
                    results.Add(Check(request));
                else if ((node.Required & node.Requested) != node.Required)
                    throw work.Error("permission", "E_PERMISSION", "Operand does not request the manifest rights.", node.OperatorSpan ?? node.Span);
                if (node.Kind is V6BoundKind.Bind or V6BoundKind.Emit)
                    CheckEscapes(node.Children[^1], node.Span);
            }
            catch (V6BindFailure failure) when (failure.Diagnostic.Code == "E_PERMISSION")
            {
                var finding = failure.Diagnostic;
                if (finding.Permission is { } policy)
                {
                    work.Charge(node.Span,policy.Checked.Count);
                    results.AddRange(policy.Checked);
                }
                if (denied is null || finding.Location.Span!.Value.Start.ByteOffset < denied.Location.Span!.Value.Start.ByteOffset)
                    denied = finding;
            }
        }
        if (denied is not null)
        {
            if (denied.Permission is { } policy)
            {
                work.Charge(root.Span,results.Count);
                denied = denied with { Permission = policy with { Checked = results.ToArray() } };
            }
            throw new V6BindFailure(denied);
        }
        return new(results.ToArray(),escapes.ToArray());

        void CheckEscapes(V6BoundNode value, SourceSpan span)
        {
            var values = new Stack<V6BoundNode>();
            values.Push(value);
            while (values.TryPop(out var check))
            {
                work.Charge(check.Span);
                if (check.Borrowed && (check.Kind is V6BoundKind.Reference or V6BoundKind.Group ||
                    check.Kind == V6BoundKind.Parameter && check.Value.Kind == V6ValueKind.Reference))
                    throw work.Error("permission", "E_PERMISSION", "Borrowed reference cannot escape into a persistent value.",
                        check.OperatorSpan ?? check.Span);
                if (check.RequiresEscapeValidation)
                    escapes.Add(new(span, check.Span, check.Route));
                if (check.SelectedCarrier is { } selected)
                    values.Push(selected);
                if (check.Kind is V6BoundKind.List or V6BoundKind.Group or V6BoundKind.GroupedResult ||
                    check.Kind == V6BoundKind.Binary && check.Value.Kind == V6ValueKind.List)
                {
                    work.Charge(span, check.Children.Count);
                    foreach (var child in check.Children)
                        values.Push(child);
                }
            }
        }

        V6PermissionFact Check(V6PermissionRequest req)
        {
            var checks = V6RuntimeChecks.ExactBinding | V6RuntimeChecks.LiveGeneration | V6RuntimeChecks.CurrentGrant;
            if (req.Borrowed)
                checks |= V6RuntimeChecks.BorrowFrame;
            if ((req.Required & V6Rights.Row) != 0 || req.Tuple is not null)
                checks |= V6RuntimeChecks.TupleBoundsAndGrant;
            if ((req.Required & V6Rights.Call) != 0)
                checks |= V6RuntimeChecks.CallableShape;
            if (req.ReceiverRebind && req.Borrowed)
                throw work.Error("permission", "E_PERMISSION", "A borrowed receiver cannot be rebound.", req.Span);

            ChargeRoute(req.Route, req.Span);
            V6Capability? basis = null, exactTuple = null;
            if (policies.TryGetValue((req.Route.ScopeId, req.Route.SymbolId), out var bucket) &&
                EqualRoute(bucket.Route, req.Route, req.Span))
            {
                basis = bucket.Base;
                if (req.Tuple is { } tuple)
                    bucket.Tuples.TryGetValue(TupleKey(tuple, req.Span), out exactTuple);
            }
            var effective = req.Requested;
            if (basis is not null)
                effective &= basis.Path & basis.Entity & basis.Host & basis.Inherited;
            if (exactTuple is not null)
                effective &= exactTuple.Path & exactTuple.Entity & exactTuple.Host & exactTuple.Inherited & exactTuple.TupleMask!.Value;
            var expired = basis?.BorrowActive == false || exactTuple?.BorrowActive == false;
            var unresolved = basis is null || req.Tuple is not null && exactTuple is null;
            if (unresolved && !expired && (effective & req.Required) == req.Required)
            {
                if (denyUnlisted)
                    throw work.Error("permission", "E_PERMISSION", "Exact route has no required policy.", req.Span);
                return new(req, null, true) { RuntimeChecks = checks };
            }
            if ((effective & req.Required) != req.Required || expired)
            {
                work.Charge(req.Span);
                V6PermissionFact[] checkedRoutes = [new(req, effective, true) { RuntimeChecks = checks }];
                var error = work.Error("permission", "E_PERMISSION", "Exact route does not carry the required rights or has expired.", req.Span);
                throw new V6BindFailure(error.Diagnostic with {Permission = new(req.Required & ~effective, checkedRoutes)});
            }
            return new(req, req.Tuple is null && (req.Required & V6Rights.Row) != 0 ? null : effective, true)
            { RuntimeChecks = checks };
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

        string TupleKey(IReadOnlyList<long> tuple, SourceSpan span)
        {
            // A positive long occupies at most 19 invariant decimal digits.
            // Charge construction and hashing before materializing a key.
            work.Charge(span, tuple.Count);
            var key = new StringBuilder();
            foreach (var index in tuple)
            {
                key.Append(index.ToString(CultureInfo.InvariantCulture));
                key.Append('/');
            }
            return key.ToString();
        }
    }
}
