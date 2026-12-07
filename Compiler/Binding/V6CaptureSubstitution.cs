namespace Nopen.Compiler.Binding;

public sealed record V6CaptureBinding(int TemplateOperationId, V6Route Route, V6ValueKind ValueKind,
    V6RouteCeiling? SourceCeilings, bool RequiresRuntimeBinding, V6PermissionRequest? Permission)
{
    public V6RuntimeChecks RuntimeChecks => V6RuntimeChecks.ExactBinding | V6RuntimeChecks.LiveGeneration |
        V6RuntimeChecks.CurrentGrant | V6RuntimeChecks.CaptureBinding |
        (RequiresRuntimeBinding ? V6RuntimeChecks.BorrowFrame : default);
}

public sealed record V6InvocationContribution(int TemplateOperationId, V6CarrierProof Carrier);

public sealed record V6InvocationCaptures(int OperationId, int DeclarationId,
    IReadOnlyList<V6CaptureBinding> Captures, IReadOnlyList<V6InvocationContribution> Contributions,
    bool AllContributionsProvenSafe);

internal static class V6CaptureSubstitution
{
    internal static void RefineEscapes(List<V6SemanticOperation> operations,
        IReadOnlyList<V6InvocationCaptures> invocations, V6BindingWork work)
    {
        var safe = invocations.Where(static result => result.AllContributionsProvenSafe)
            .Select(static result => result.OperationId).ToHashSet();
        if (safe.Count == 0)
            return;
        for (var i = 0; i < operations.Count; i++)
        {
            var operation = operations[i];
            work.Charge(operation.Value.Span);
            if (operation.Escape is not { Safety: V6CarrierSafety.Unknown } proof)
                continue;
            var operand = operations[operation.PersistentOperandId!.Value];
            while (operand.Execution == V6ExecutionShape.Transparent)
            {
                work.Charge(operand.Value.Span);
                operand = operations[operand.Inputs[0]];
            }
            if (safe.Contains(operand.Id))
                operations[i] = operation with { Escape = proof with { Safety = V6CarrierSafety.KnownSafe } };
        }
    }

    internal static IReadOnlyList<V6InvocationCaptures> Build(IReadOnlyList<V6SemanticOperation> operations,
        IReadOnlyList<V6CallableSummary> summaries, V6BindingWork work)
    {
        if (summaries.Count == 0)
            return [];
        var bySymbol = summaries.ToDictionary(item => item.SymbolId, StringComparer.Ordinal);
        var invocations = new List<V6InvocationCaptures>();
        foreach (var operation in operations)
        {
            if (operation.Value.Call is not { } call)
                continue;
            work.ChargeLength(operation.Value.Span, call.Callable.SymbolId.Length);
            if (!bySymbol.TryGetValue(call.Callable.SymbolId, out var summary))
                continue;
            var captures = new V6CaptureBinding[summary.CaptureOperations.Count];
            work.Charge(operation.Value.Span, captures.Length);
            for (var i = 0; i < captures.Length; i++)
            {
                var template = operations[summary.CaptureOperations[i]];
                var route = template.Place!.Route;
                work.ChargeLength(template.Value.Span, route.SymbolId.Length);
                // A fresh local binding is independent of the invocation entry.
                // Alias-dependent facts still need entry substitution; do not
                // silently treat a symbolic alias as a fresh entity.
                var local = template.Value.OperationBinding;
                var actual = local is { Alias: null, Storage.Version: > 0 } &&
                    local.Route.SymbolId == route.SymbolId
                    ? local : call.CaptureEnvironment?.Resolve(route.SymbolId);
                var alias = actual?.Alias;
                var request = template.Permission;
                if (request is not null && actual is not null)
                    request = request with { Route = actual.Route, SourceCeilings = alias };
                else if (actual is not null && !template.Value.IsBindingTarget && template.Value.Bind is null)
                    request = new(actual.Route, V6Rights.Access, V6Rights.Access, template.Value.Span)
                    { SourceCeilings = alias };
                captures[i] = new(template.Id, actual?.Route ?? route, actual?.Value.Kind ?? V6ValueKind.Unknown,
                    alias, RequiresRuntimeBinding: actual is null, request);
            }
            var contributions = new V6InvocationContribution[summary.ResultOperations.Count];
            var stable = (summary.Effects & (V6CallableEffects.Binding | V6CallableEffects.Mutation |
                V6CallableEffects.Destruction | V6CallableEffects.External | V6CallableEffects.Repetition)) == 0;
            var allSafe = stable;
            for (var i = 0; i < contributions.Length; i++)
            {
                var emission = operations[summary.ResultOperations[i]];
                var operand = operations[emission.PersistentOperandId!.Value];
                var value = operand.Value;
                work.Charge(value.Span);
                var proof = value.CarrierProof;
                if (stable && proof.Safety == V6CarrierSafety.Unknown && value.Kind == V6BoundKind.Read &&
                    value.Route is { } origin)
                {
                    work.ChargeLength(value.Span, origin.SymbolId.Length);
                    if (call.CaptureEnvironment?.Resolve(origin.SymbolId) is { } fact)
                        proof = V6CarrierProof.ForSnapshot(fact.Value, value.Span, fact.Route, work);
                }
                allSafe &= proof.Safety == V6CarrierSafety.KnownSafe;
                contributions[i] = new(emission.Id, proof);
            }
            invocations.Add(new(operation.Id, summary.DeclarationId, captures, contributions, allSafe));
        }
        return invocations;
    }
}
