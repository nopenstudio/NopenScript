using Nopen.Compiler.Declarations;

namespace Nopen.Compiler.Binding;

[Flags]
public enum V6CallableEffects
{
    None = 0, Binding = 1, Mutation = 2, Destruction = 4, Contribution = 8,
    External = 16, Repetition = 32, Capture = 64,
}

public sealed record V6CallableSummary(string SymbolId, string SignatureId, int DeclarationId,
    V6CallableEffects Effects, IReadOnlyList<V6ManifestSignature> Signatures,
    IReadOnlyList<int> ResultOperations, IReadOnlyList<int> CaptureOperations);

internal static class V6CallableAnalysis
{
    private sealed class Entry(V6SemanticOperation declaration)
    {
        internal V6SemanticOperation Declaration { get; } = declaration;
        internal V6CallableEffects Effects { get; set; }
        internal List<int> Contributions { get; } = [];
        internal HashSet<int> Captures { get; } = [];
        internal int? BodyScope { get; set; }
        internal HashSet<Entry> Callers { get; } = [];
    }

    internal static IReadOnlyList<V6CallableSummary> Build(IReadOnlyList<V6SemanticOperation> plan,
        V6DeclarationResult declarations, V6BindingWork work)
    {
        if (!declarations.Scopes.Any(static scope => scope.Symbols.Any(static symbol => symbol.Signatures.Count > 0)))
            return [];
        var entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        foreach (var operation in plan)
        {
            work.Charge(operation.Value.Span);
            if (operation.Execution == V6ExecutionShape.CallableBody && operation.Place is { } place)
            {
                work.ChargeLength(operation.Value.Span, place.Route.SymbolId.Length);
                entries.Add(place.Route.SymbolId, new(operation));
            }
        }
        if (entries.Count == 0)
            return [];

        var scopes = declarations.Scopes.ToDictionary(scope => scope.ScopeId);
        var bodies = declarations.Scopes.Where(scope => scope.ParentScopeId is not null && scope.Span is not null)
            .ToLookup(scope => scope.Span!.Value);
        foreach (var entry in entries.Values)
        {
            var declaration = entry.Declaration;
            var bodyScope = declaration.Inputs.Count == 1
                ? bodies[plan[declaration.Inputs[0]].Value.Span].FirstOrDefault()?.ScopeId : null;
            entry.BodyScope = bodyScope;
            var pending = new Stack<(int Id, bool OwnFrame)>();
            var seen = new HashSet<(int, bool)>();
            foreach (var id in declaration.Inputs)
                pending.Push((id, true));
            while (pending.TryPop(out var item))
            {
                var operation = plan[item.Id];
                var span = operation.Value.Span;
                work.Charge(span);
                if (!seen.Add(item) || operation.Execution == V6ExecutionShape.CallableBody)
                    continue;

                if (operation.Execution == V6ExecutionShape.Write)
                    entry.Effects |= V6CallableEffects.Binding;
                if (operation.Execution == V6ExecutionShape.RepeatMarker)
                    entry.Effects |= V6CallableEffects.Repetition;
                if (operation.Execution == V6ExecutionShape.Contribution)
                {
                    entry.Effects |= V6CallableEffects.Contribution;
                    if (item.OwnFrame)
                    {
                        work.Reserve(span, 1);
                        entry.Contributions.Add(operation.Id);
                    }
                }
                if (operation.Permission is { } request)
                {
                    if ((request.Required & V6Rights.Configure) != 0)
                        entry.Effects |= V6CallableEffects.Mutation;
                    if ((request.Required & V6Rights.Destroy) != 0)
                        entry.Effects |= V6CallableEffects.Destruction;
                }
                if (operation.Value.Call is { } call)
                {
                    work.ChargeLength(span, call.Callable.SymbolId.Length);
                    if (entries.TryGetValue(call.Callable.SymbolId, out var callee))
                        callee.Callers.Add(entry);
                    else
                        entry.Effects |= V6CallableEffects.External;
                }
                if (operation.Place is { } place && bodyScope is int root && !IsInside(place.Route.ScopeId, root, operation))
                {
                    entry.Effects |= V6CallableEffects.Capture;
                    work.Reserve(span, 2);
                    entry.Captures.Add(operation.Id);
                }
                work.Charge(span, operation.Inputs.Count);
                var ownFrame = item.OwnFrame &&
                    (operation.Execution != V6ExecutionShape.Frame || declaration.Inputs.Contains(operation.Id));
                for (var i = operation.Inputs.Count - 1; i >= 0; i--)
                    pending.Push((operation.Inputs[i], ownFrame));

            }
        }

        bool IsInside(int scope, int owner, V6SemanticOperation operation)
        {
            int? current = scope;
            while (current is int id)
            {
                work.Charge(operation.Value.Span);
                if (id == owner)
                    return true;
                current = scopes[id].ParentScopeId;
            }
            return false;
        }

        var queue = new Queue<Entry>(entries.Values);
        while (queue.TryDequeue(out var callee))
            foreach (var caller in callee.Callers)
            {
                work.Charge(caller.Declaration.Value.Span);
                var joined = caller.Effects | callee.Effects;
                var changed = joined != caller.Effects;
                caller.Effects = joined;
                foreach (var id in callee.Captures)
                {
                    var captured = plan[id];
                    work.Charge(captured.Value.Span);
                    if (caller.BodyScope is int owner && !IsInside(captured.Place!.Route.ScopeId, owner, captured) &&
                        !caller.Captures.Contains(id))
                    {
                        work.Reserve(captured.Value.Span, 2);
                        changed |= caller.Captures.Add(id);
                    }
                }
                if (changed)
                    queue.Enqueue(caller);
            }
        return entries.Select(pair =>
        {
            var entry = pair.Value;
            var signatures = entry.Declaration.Value.DeclaredSignatures!;
            var span = entry.Declaration.Value.Span;
            work.Reserve(span, entry.Captures.Count * 2L + entry.Contributions.Count + 4);
            if (entry.Captures.Count > 1)
                work.ChargeProduct(span, entry.Captures.Count, System.Numerics.BitOperations.Log2((uint)entry.Captures.Count) + 1);
            return new V6CallableSummary(pair.Key, signatures[0].Id, entry.Declaration.Id, entry.Effects,
                signatures, entry.Contributions, entry.Captures.Order().ToArray());
        }).ToArray();
    }
}
