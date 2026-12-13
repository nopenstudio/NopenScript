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

    internal static Verified Verify(SourceSpan rootSpan, IReadOnlyList<V6SemanticOperation> operations,
        IReadOnlyList<V6InvocationCaptures> invocations,
        IReadOnlyList<V6CaptureBinding> directPermissions,
        IReadOnlyList<V6Capability> capabilities, bool denyUnlisted, V6BindingWork work)
    {
        // A route may have a general policy and narrower tuple policies.
        var policies = new Dictionary<(int Scope, string Symbol), RoutePolicy>();
        foreach (var item in capabilities)
        {
            work.Charge(rootSpan);
            work.Reserve(rootSpan, 4);
            if (item is null || item.Route is null || item.Route.ScopeId < 0 ||
                item.Route.SymbolId is null || item.Route.EntityId is null || item.Route.Path is null)
                throw new ArgumentException("Incomplete capability route.", nameof(capabilities));
            ChargeRoute(item.Route, rootSpan);
            if (string.IsNullOrWhiteSpace(item.Route.SymbolId) || string.IsNullOrWhiteSpace(item.Route.EntityId) ||
                item.Route.Path.Count == 0 || item.Route.Path.Any(string.IsNullOrWhiteSpace) ||
                ((item.Path | item.Entity | item.Host | item.Inherited | item.TupleMask.GetValueOrDefault()) & ~ValidRights) != 0 ||
                (item.Tuple is null) != (item.TupleMask is null))
                throw new ArgumentException("Invalid capability route or rights.", nameof(capabilities));
            if (item.Tuple is { } tuple)
            {
                work.Charge(rootSpan, tuple.Count);
                if (tuple.Count == 0 || tuple.Any(index => index <= 0))
                    throw new ArgumentException("Tuple policy requires one-based coordinates.", nameof(capabilities));
            }
            var key = (item.Route.ScopeId, item.Route.SymbolId);
            if (!policies.TryGetValue(key, out var bucket))
                policies.Add(key, bucket = new(item.Route));
            else if (!EqualRoute(bucket.Route, item.Route, rootSpan))
                throw new ArgumentException("A symbol policy must identify one exact route.", nameof(capabilities));
            if (item.Tuple is null)
            {
                if (bucket.Base is not null)
                    throw new ArgumentException("Duplicate exact capability policy.", nameof(capabilities));
                bucket.Base = item;
            }
            else if (!bucket.Tuples.TryAdd(TupleKey(item.Tuple, rootSpan), item))
                throw new ArgumentException("Duplicate exact capability policy.", nameof(capabilities));
        }

        var results = new List<V6PermissionFact>();
        var escapes = new List<V6EscapeObligation>();
        V6BindingDiagnostic? denied = null;
        var invocationIndex = 0;
        var directIndex = 0;
        foreach (var operation in operations)
        {
            var node = operation.Value;
            work.Charge(node.Span);
            var hasObservedRequest = false;
            while (directIndex < directPermissions.Count &&
                directPermissions[directIndex].TemplateOperationId == operation.Id)
            {
                var binding = directPermissions[directIndex++];
                work.Charge(node.Span);
                if (binding.Permission is not { } directRequest)
                    continue;
                hasObservedRequest = true;
                work.Reserve(node.Span, 4);
                try
                {
                    foreach (var fact in CheckAll(directRequest))
                    {
                        work.Reserve(node.Span, 2);
                        results.Add(fact with
                        {
                            OperationId = operation.Id,
                            Effective = binding.RequiresRuntimeBinding ? null : fact.Effective,
                            RuntimeChecks = fact.RuntimeChecks | V6RuntimeChecks.CaptureBinding
                        });
                    }
                }
                catch (V6BindFailure failure) when (failure.Diagnostic.Code == "E_PERMISSION")
                {
                    RecordDenial(failure);
                }
            }
            if (invocationIndex < invocations.Count && invocations[invocationIndex].OperationId == operation.Id)
            {
                var invocation = invocations[invocationIndex++];
                foreach (var capture in invocation.Captures)
                {
                    work.Charge(node.Span);
                    if (capture.Permission is not { } captureRequest)
                        continue;
                    work.Reserve(node.Span, 4);
                    try
                    {
                        foreach (var fact in CheckAll(captureRequest))
                        {
                            work.Reserve(node.Span, 2);
                            results.Add(fact with
                            {
                                OperationId = operation.Id, TemplateOperationId = capture.TemplateOperationId,
                                CaptureInvocationOperationId = capture.InvocationOperationId,
                                Effective = capture.RequiresRuntimeBinding ? null : fact.Effective,
                                RuntimeChecks = fact.RuntimeChecks | V6RuntimeChecks.CaptureBinding |
                                    (capture.RequiresRuntimeBinding ? V6RuntimeChecks.BorrowFrame : default),
                            });
                        }
                    }
                    catch (V6BindFailure failure) when (failure.Diagnostic.Code == "E_PERMISSION")
                    {
                        RecordDenial(failure);
                    }
                }
                foreach (var persistence in invocation.Persistence)
                {
                    work.Charge(node.Span);
                    work.Reserve(node.Span, 3);
                    var template = operations[persistence.TemplateSinkId];
                    // Generic unknown sinks already have their own linked
                    // guard. Only add a contextual guard when that generic
                    // proof was safe; never duplicate the same generic guard.
                    try
                    {
                        if (persistence.Carrier.Safety == V6CarrierSafety.KnownBorrowed)
                            throw work.Error("permission", "E_PERMISSION",
                                "Borrowed capture cannot escape into a persistent value.", persistence.Carrier.Witness);
                        if (persistence.Carrier.Safety == V6CarrierSafety.Unknown &&
                            template.Escape?.Safety == V6CarrierSafety.KnownSafe)
                            escapes.Add(new(template.Value.Span, persistence.Carrier.Witness, persistence.Carrier.Route)
                            {
                                OperandId = persistence.OperandId, SinkId = persistence.TemplateSinkId,
                                InvocationOperationId = persistence.InvocationOperationId
                            });
                    }
                    catch (V6BindFailure failure) when (failure.Diagnostic.Code == "E_PERMISSION")
                    {
                        RecordDenial(failure);
                    }
                }
            }
            work.Reserve(node.Span, 4);
            try
            {
                if (!hasObservedRequest && operation.Permission is { } request)
                    foreach (var fact in CheckAll(request))
                    {
                        work.Reserve(node.Span, 2);
                        results.Add(fact with { OperationId = operation.Id });
                    }
                else if ((operation.Required & operation.Requested) != operation.Required)
                    throw work.Error("permission", "E_PERMISSION", "Operand does not request the manifest rights.", node.OperatorSpan ?? node.Span);
            }
            catch (V6BindFailure failure) when (failure.Diagnostic.Code == "E_PERMISSION")
            {
                RecordDenial(failure);
            }
            try
            {
                if (operation.Escape is { } escape)
                {
                    if (escape.Safety == V6CarrierSafety.KnownBorrowed)
                        throw work.Error("permission", "E_PERMISSION", "Borrowed reference cannot escape into a persistent value.", escape.Witness);
                    if (escape.Safety == V6CarrierSafety.Unknown)
                        escapes.Add(new(node.Span, escape.Witness, escape.Route)
                        { OperandId = operation.PersistentOperandId!.Value, SinkId = operation.Id });
                }
            }
            catch (V6BindFailure failure) when (failure.Diagnostic.Code == "E_PERMISSION")
            {
                RecordDenial(failure);
            }
        }
        void RecordDenial(V6BindFailure failure)
        {
            var finding = failure.Diagnostic;
            if (finding.Permission is { } policy)
            {
                work.Charge(rootSpan, policy.Checked.Count);
                work.Reserve(rootSpan, policy.Checked.Count);
                results.AddRange(policy.Checked);
            }
            if (denied is null || finding.Location.Span!.Value.Start.ByteOffset < denied.Location.Span!.Value.Start.ByteOffset)
                denied = finding;
        }
        if (denied is not null)
        {
            if (denied.Permission is { } policy)
            {
                work.Charge(rootSpan,results.Count);
                work.Reserve(rootSpan, results.Count);
                denied = denied with { Permission = policy with { Checked = results.ToArray() } };
            }
            throw new V6BindFailure(denied);
        }
        work.Charge(rootSpan, results.Count + escapes.Count);
        work.Reserve(rootSpan, results.Count + (long)escapes.Count);
        return new(results.ToArray(),escapes.ToArray());

        IReadOnlyList<V6PermissionFact> CheckAll(V6PermissionRequest req)
        {
            if (req.TupleAlternatives is not { Count: > 0 } alternatives)
            {
                var single = EvaluateSingle(req);
                if (single.Denied)
                {
                    if (single.UnresolvedDeny)
                        throw work.Error("permission", "E_PERMISSION", "Exact route has no required policy.", req.Span);
                    work.Charge(req.Span);
                    var error = work.Error("permission", "E_PERMISSION",
                        "Exact route does not carry the required rights or has expired.", req.Span);
                    throw new V6BindFailure(error.Diagnostic with { Permission = new(single.Missing, [single.Fact]) });
                }
                return [single.Fact];
            }

            if (req.ReceiverRebind && req.Borrowed)
                throw work.Error("permission", "E_PERMISSION", "A borrowed receiver cannot be rebound.", req.Span);

            work.Charge(req.Span, alternatives.Count + (req.HasUnknownTuple ? 1 : 0));
            work.Reserve(req.Span, (alternatives.Count + 1L) * 4);
            var outcomes = new List<(V6PermissionFact Fact, bool Denied, bool UnresolvedDeny, V6Rights Missing)>(
                alternatives.Count + (req.HasUnknownTuple ? 1 : 0));
            var anyPossible = false;
            var anyExplicitDenial = false;
            var combinedMissing = V6Rights.None;
            foreach (var tuple in alternatives)
            {
                var outcome = EvaluateSingle(req with { Tuple = tuple, TupleAlternatives = null, HasUnknownTuple = false });
                outcomes.Add(outcome);
                if (!outcome.Denied)
                    anyPossible = true;
                else if (!outcome.UnresolvedDeny)
                {
                    anyExplicitDenial = true;
                    combinedMissing |= outcome.Missing;
                }
            }
            if (req.HasUnknownTuple)
            {
                var dynamicOutcome = EvaluateSingle(req with { Tuple = null, TupleAlternatives = null, HasUnknownTuple = false });
                outcomes.Add(dynamicOutcome);
                if (!dynamicOutcome.Denied)
                    anyPossible = true;
                else if (!dynamicOutcome.UnresolvedDeny)
                {
                    anyExplicitDenial = true;
                    combinedMissing |= dynamicOutcome.Missing;
                }
            }
            if (!anyPossible)
            {
                if (!anyExplicitDenial)
                    throw work.Error("permission", "E_PERMISSION", "Exact route has no required policy.", req.Span);
                work.Charge(req.Span, outcomes.Count);
                var checkedRoutes = outcomes.Select(o => o.Fact).ToArray();
                var error = work.Error("permission", "E_PERMISSION",
                    "Exact route does not carry the required rights or has expired.", req.Span);
                throw new V6BindFailure(error.Diagnostic with { Permission = new(combinedMissing, checkedRoutes) });
            }
            return outcomes.Select(o => o.Fact).ToArray();
        }

        (V6PermissionFact Fact, bool Denied, bool UnresolvedDeny, V6Rights Missing) EvaluateSingle(V6PermissionRequest req)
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
            var tupleKey = req.Tuple is { } tuple ? TupleKey(tuple, req.Span) : null;
            if (policies.TryGetValue((req.Route.ScopeId, req.Route.SymbolId), out var bucket) &&
                EqualRoute(bucket.Route, req.Route, req.Span))
            {
                basis = bucket.Base;
                if (tupleKey is not null)
                    bucket.Tuples.TryGetValue(tupleKey, out exactTuple);
            }
            var effective = req.Requested & req.AuthorityMask;
            if (basis is not null)
                effective &= basis.Path & basis.Entity & basis.Host & basis.Inherited;
            if (exactTuple is not null)
                effective &= exactTuple.Path & exactTuple.Entity & exactTuple.Host & exactTuple.Inherited & exactTuple.TupleMask!.Value;
            var expired = basis?.BorrowActive == false || exactTuple?.BorrowActive == false;
            var unresolved = basis is null || req.Tuple is not null && exactTuple is null;
            for (var ceiling = req.SourceCeilings; ceiling is not null; ceiling = ceiling.Previous)
            {
                work.Charge(req.Span);
                effective &= ceiling.Mask;
                ChargeRoute(ceiling.Route, req.Span);
                if (!policies.TryGetValue((ceiling.Route.ScopeId, ceiling.Route.SymbolId), out var inherited) ||
                    !EqualRoute(inherited.Route, ceiling.Route, req.Span))
                {
                    unresolved = true;
                    continue;
                }
                if (inherited.Base is { } parent)
                {
                    effective &= parent.Path & parent.Entity & parent.Host & parent.Inherited;
                    expired |= parent.BorrowActive == false;
                }
                else
                    unresolved = true;
                if (tupleKey is null)
                    continue;
                if (inherited.Tuples.TryGetValue(tupleKey, out var parentTuple))
                {
                    effective &= parentTuple.Path & parentTuple.Entity & parentTuple.Host &
                        parentTuple.Inherited & parentTuple.TupleMask!.Value;
                    expired |= parentTuple.BorrowActive == false;
                }
                else
                    unresolved = true;
            }

            if (unresolved && !expired && (effective & req.Required) == req.Required)
            {
                var unresolvedFact = new V6PermissionFact(req, null, true) { RuntimeChecks = checks };
                return (unresolvedFact, denyUnlisted, denyUnlisted, V6Rights.None);
            }
            if ((effective & req.Required) != req.Required || expired)
            {
                var deniedFact = new V6PermissionFact(req, effective, true) { RuntimeChecks = checks };
                return (deniedFact, true, false, req.Required & ~effective);
            }
            var allowedFact = new V6PermissionFact(req,
                req.Tuple is null && (req.Required & V6Rights.Row) != 0 ? null : effective, true)
            { RuntimeChecks = checks };
            return (allowedFact, false, false, V6Rights.None);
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
