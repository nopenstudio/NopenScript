using System.Collections.Immutable;
using Nopen.Compiler.Declarations;
using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.Binding;

/// <summary>
/// Abstract binding transfer over the selected operation graph. A context is
/// keyed by outer invocation and syntactic call edge, never by call depth.
/// Callee CFGs are shared; entry/return edges and loop joins are solved by a
/// charged worklist. No source callable is executed or inlined.
/// </summary>
internal sealed class V6CaptureFlow
{
    internal sealed record Result(IReadOnlyList<V6InvocationCaptures> Invocations,
        IReadOnlyDictionary<int, V6CarrierProof> Escapes,
        IReadOnlyList<V6CaptureBinding> DirectPermissions,
        IReadOnlyDictionary<int, List<V6EvaluatedBind>> Bindings);

    private readonly IReadOnlyList<V6SemanticOperation> plan;
    private readonly V6BindingWork work;
    private readonly SourceSpan sourceSpan;
    private readonly Dictionary<string, V6Route> routes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, V6HostBinding> hosts = new(StringComparer.Ordinal);
    private readonly HashSet<string> fixedSlots = new(StringComparer.Ordinal);
    private readonly Dictionary<int, int?> parents = [];
    private readonly Dictionary<SourceSpan, int> bodyScopes = [];
    private readonly Dictionary<(int Scope, int Owner), bool> inside = [];
    private readonly Dictionary<string, Graph> graphs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Graph> graphsByEntity = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<V6ManifestSignature>> hostSignaturesByEntity = new(StringComparer.Ordinal);
    private readonly HashSet<string> reboundCallables = new(StringComparer.Ordinal);
    private readonly HashSet<int> externalInvocations = [];
    private readonly Dictionary<(int Root, int Site, int DeclarationId), Context> contexts = [];
    private readonly Queue<(Context Context, int Pc)> queue = [];
    private readonly HashSet<(Context Context, int Pc)> scheduled = [];
    private readonly bool[] needed;
    private readonly Dictionary<int, int[]> bodyEmits = [];
    private readonly V6TextTable texts;

    // Identity is an abstract allocation site, not a runtime generation.
    // Alias ceilings are interned, with repeated intersections idempotent.
    private sealed record Ceiling(int Id, V6RouteCeiling Value, Ceiling? Previous);
    private sealed record Fact(int Id, V6Route Route, V6StorageIdentity Storage,
        Ceiling? Alias, bool Exact, bool Borrowed, Witness Payload, bool Valid, bool HostDirect,
        V6Rights AuthorityMask, string? BorrowFrame);
    private const int MaxTrackedTuples = 64;
    private sealed record Witness(int Id, V6BoundNode Shape, Fact? Binding, bool CarriesReference, int Depth = 0,
        Fact[]? LocatorAuthority = null, long[][]? Tuples = null);
    // VALUE payload and REF/ROW authority are distinct. A row's authority
    // names its owner; its snapshot is the selected element, not that owner.
    private sealed record Formal(V6ArgumentMode Mode, Witness[] Values, Fact[] Authority);
    private readonly record struct FactKey(V6Route Route, V6StorageIdentity Storage, int Alias,
        bool Exact, bool Borrowed, int Payload, bool Valid, bool HostDirect,
        V6Rights AuthorityMask, string? BorrowFrame);
    private readonly record struct ProjectedKey(int Site, V6BoundValue Value, V6CarrierSafety Safety,
        SourceSpan Span, V6Route? ProofRoute, V6Route? Locator, string? Frame, bool ScalarOnly, int? ListCount,
        V6Rights AuthorityMask);
    private readonly Dictionary<FactKey, Fact> facts = [];
    private readonly Dictionary<(V6Route Route, int Previous, V6StorageIdentity Storage, V6Rights Mask), Ceiling> ceilings = [];
    private readonly Dictionary<string, Fact> defaults = new(StringComparer.Ordinal);
    private readonly Dictionary<(int Site, string Key), Witness> witnesses = [];
    private readonly Dictionary<V6BoundNode, Witness> byNode = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<ProjectedKey, Witness> projected = [];
    private readonly Dictionary<(int Site, int Witness), Witness> exported = [];
    private int nextWitness;

    private sealed record State(ImmutableDictionary<string, Fact[]> Slots,
        ImmutableDictionary<int, Witness[]> Values, ImmutableHashSet<int> Repeat,
        ImmutableHashSet<string> MutatedHosts, bool UnknownHost,
        ImmutableDictionary<int, Formal> Formals,
        ImmutableHashSet<V6StorageIdentity> Mutations, bool UnknownMutation, bool UnknownRebind)
    {
        internal static readonly State Empty = new(
            ImmutableDictionary.Create<string, Fact[]>(StringComparer.Ordinal),
            ImmutableDictionary<int, Witness[]>.Empty, ImmutableHashSet<int>.Empty,
            ImmutableHashSet.Create<string>(StringComparer.Ordinal), false,
            ImmutableDictionary<int, Formal>.Empty, ImmutableHashSet<V6StorageIdentity>.Empty, false, false);
    }

    private enum StepKind { Operation, Branch, FrameExit, Repeat }
    private sealed record Step(int Operation, StepKind Kind, int Alternate = -1, int Frame = -1, int Scope = -1);
    private sealed record Graph(int Root, int Owner, Step[] Steps, bool[] Retain, V6CallableSummary? Summary,
        bool Pure, HashSet<int> ResultSites);
    private sealed class Context(int root, int site, Graph graph)
    {
        internal int Root { get; } = root;
        internal int Site { get; } = site;
        internal Graph Graph { get; } = graph;
        internal Dictionary<int, State> Inputs { get; } = [];
        internal HashSet<(Context Context, int Pc)> Waiters { get; } = [];
        internal State? Exit { get; set; }
    }

    internal static Result Build(IReadOnlyList<V6SemanticOperation> plan,
        IReadOnlyList<V6CallableSummary> summaries, V6DeclarationResult declarations,
        IReadOnlyList<V6HostBinding> hostBindings, V6BindingWork work)
    {
        // Root blocks, selections and aliases have the same transfer rules
        // regardless of whether a source callable happens to be declared.
        return new V6CaptureFlow(plan, summaries, declarations, hostBindings, work).Solve();
    }

    private V6CaptureFlow(IReadOnlyList<V6SemanticOperation> plan,
        IReadOnlyList<V6CallableSummary> summaries, V6DeclarationResult declarations,
        IReadOnlyList<V6HostBinding> hostBindings, V6BindingWork work)
    {
        this.plan = plan;
        this.work = work;
        sourceSpan = plan[^1].Value.Span;
        texts = new(work, sourceSpan);
        var byPath = new Dictionary<string, string>(StringComparer.Ordinal);
        var callableSymbols = new HashSet<string>(StringComparer.Ordinal);
        foreach (var scope in declarations.Scopes)
        {
            work.Charge(scope.Span ?? sourceSpan);
            work.Reserve(scope.Span ?? sourceSpan, 4);
            parents.Add(scope.ScopeId, scope.ParentScopeId);
            if (scope.Span is { } span)
                bodyScopes.TryAdd(span, scope.ScopeId);
            foreach (var symbol in scope.Symbols)
            {
                work.ChargeLength(sourceSpan, symbol.SymbolId.Length);
                work.Reserve(sourceSpan, 6);
                routes.Add(symbol.SymbolId, new(scope.ScopeId, symbol.SymbolId,
                    symbol.EntityId ?? symbol.SymbolId, symbol.Path));
                if (symbol.Kind == V6DeclarationKind.Callable)
                    callableSymbols.Add(symbol.SymbolId);
                if (symbol.EntityId is not null)
                {
                    fixedSlots.Add(symbol.SymbolId);
                    byPath.Add(PathKey(symbol.Path, false), symbol.SymbolId);
                }
            }
        }
        foreach (var host in hostBindings)
        {
            work.Charge(sourceSpan);
            if (byPath.TryGetValue(PathKey(host.Path, true), out var slot))
                hosts.Add(slot, host);
            if (host.Signatures.Count != 0)
            {
                work.ChargeLength(sourceSpan, host.EntityId.Length);
                if (!hostSignaturesByEntity.TryGetValue(host.EntityId, out var list))
                    hostSignaturesByEntity.Add(host.EntityId, list = []);
                list.AddRange(host.Signatures);
            }
        }
        work.Charge(sourceSpan, plan.Count);
        work.Reserve(sourceSpan, plan.Count);
        needed = new bool[plan.Count];
        foreach (var op in plan)
        {
            work.Charge(op.Value.Span);
            if (op.Place is { } place)
                routes.TryAdd(place.Route.SymbolId, place.Route);
            if (op.Permission is { } request)
                routes.TryAdd(request.Route.SymbolId, request.Route);
            if (op.Value.Bind is { } bind && callableSymbols.Contains(bind.Target.SymbolId))
                reboundCallables.Add(bind.Target.SymbolId);
            if (op.Execution == V6ExecutionShape.Frame && op.Inputs.Count == 1)
            {
                var emits = FrameEmits(op.Inputs[0]);
                bodyEmits.Add(op.Id, emits);
                foreach (var emit in emits)
                    needed[emit] = true;
            }
            if (op.Execution == V6ExecutionShape.Branch && op.Inputs.Count == 2)
            {
                work.Charge(op.Value.Span);
                needed[op.Inputs[0]] = true;
            }
            if (op.Value.Kind != V6BoundKind.Evaluate &&
                op.Execution is V6ExecutionShape.Value or V6ExecutionShape.Transparent or
                V6ExecutionShape.Write or V6ExecutionShape.Invocation or V6ExecutionShape.Contribution)
            {
                work.Charge(op.Value.Span, op.Inputs.Count);
                foreach (var id in op.Inputs)
                    needed[id] = true;
            }
        }
        foreach (var summary in summaries)
        {
            var declaration = plan[summary.DeclarationId];
            if (declaration.Inputs.Count != 1)
                continue;
            var body = plan[declaration.Inputs[0]];
            var owner = bodyScopes.GetValueOrDefault(body.Value.Span, -1);
            needed[body.Id] = true;
            var compiled = Compile(body.Id, owner, summary);
            graphs.Add(summary.SymbolId, compiled);
            graphsByEntity[routes[summary.SymbolId].EntityId] = compiled;
        }
    }

    private string PathKey(IReadOnlyList<string> path, bool canonicalize)
    {
        work.Charge(sourceSpan, path.Count);
        foreach (var part in path)
            work.ChargeLength(sourceSpan, part.Length);
        return string.Join("\u0000", canonicalize ? path.Select(V6SyntaxContext.CanonicalSpelling) : path);
    }

    private bool Inside(int scope, int owner)
    {
        if (owner < 0)
            return false;
        if (inside.TryGetValue((scope, owner), out var result))
            return result;
        for (int? current = scope; current is int id; current = parents.GetValueOrDefault(id))
        {
            work.Charge(sourceSpan);
            if (id == owner)
                return inside[(scope, owner)] = true;
        }
        return inside[(scope, owner)] = false;
    }

    // Build a small control graph once per body. Branches join after the
    // body; repeat marks the enclosing frame and takes its edge at frame exit.
    private Graph Compile(int root, int owner, V6CallableSummary? summary)
    {
        var steps = new List<Step>();
        var starts = new Dictionary<int, int>();
        var branches = new Dictionary<int, int>();
        var pending = new Stack<(int Id, int Phase, int Frame)>();
        pending.Push((root, 0, root));
        while (pending.TryPop(out var task))
        {
            var op = plan[task.Id];
            var span = op.Value.Span;
            work.Charge(span);
            work.Reserve(span, 3);
            if (task.Phase == 1)
            {
                steps.Add(new(op.Id, StepKind.Operation));
                continue;
            }
            if (task.Phase == 2)
            {
                branches[op.Id] = steps.Count;
                steps.Add(new(op.Id, StepKind.Branch));
                continue;
            }
            if (task.Phase == 3)
            {
                var at = branches[op.Id];
                steps[at] = steps[at] with { Alternate = steps.Count };
                continue;
            }
            if (task.Phase == 4)
            {
                steps.Add(new(op.Id, StepKind.FrameExit, starts[op.Id], op.Id,
                    bodyScopes.GetValueOrDefault(span, op.Id == root ? owner : -1)));
                continue;
            }
            if (op.Execution == V6ExecutionShape.CallableBody)
            {
                steps.Add(new(op.Id, StepKind.Operation));
                continue;
            }
            if (op.Execution == V6ExecutionShape.Branch && op.Inputs.Count == 2)
            {
                work.Charge(span, 4);
                pending.Push((op.Id, 3, task.Frame));
                pending.Push((op.Inputs[1], 0, task.Frame));
                pending.Push((op.Id, 2, task.Frame));
                pending.Push((op.Inputs[0], 0, task.Frame));
                continue;
            }
            if (op.Execution == V6ExecutionShape.RepeatMarker)
            {
                steps.Add(new(op.Id, StepKind.Repeat, Frame: task.Frame));
                continue;
            }
            var frame = op.Execution == V6ExecutionShape.Frame || op.Id == root;
            var frameId = frame ? op.Id : task.Frame;
            if (frame)
                starts[op.Id] = steps.Count;
            work.Charge(span, op.Inputs.Count + 1);
            pending.Push((op.Id, frame ? 4 : 1, frameId));
            if (op.Execution == V6ExecutionShape.Invocation && op.Inputs.Count > 0)
            {
                // The selected callable is fixed before evaluating operands.
                // Its request still carries live-generation revalidation.
                for (var i = op.Inputs.Count - 2; i >= 0; i--)
                    pending.Push((op.Inputs[i], 0, frameId));
                pending.Push((op.Inputs[^1], 0, frameId));
            }
            else
                for (var i = op.Inputs.Count - 1; i >= 0; i--)
                    pending.Push((op.Inputs[i], 0, frameId));
        }
        work.Charge(sourceSpan, steps.Count);
        work.Reserve(sourceSpan, steps.Count * 3L + 6);
        var callsReboundable = reboundCallables.Count != 0 &&
            steps.Any(step => plan[step.Operation].Execution == V6ExecutionShape.Invocation);
        var pure = summary is not null && !callsReboundable &&
            (summary.Effects & (V6CallableEffects.Binding | V6CallableEffects.Mutation |
                V6CallableEffects.Destruction | V6CallableEffects.External)) == 0 &&
            !summary.Signatures.Any(signature => Mutates(signature.Receiver) || Mutates(signature.Destination) ||
                signature.Explicit.Any(Mutates));
        // Straight-line intermediate states are transient. Keep only
        // join headers, call waiters and actual proof observation points.
        work.Charge(sourceSpan, steps.Count);
        var retain = new bool[steps.Count];
        if (retain.Length != 0)
            retain[0] = true;
        for (var pc = 0; pc < steps.Count; pc++)
        {
            var step = steps[pc];
            var op = plan[step.Operation];
            retain[pc] |= step.Kind == StepKind.Branch || op.Permission is not null || op.Place is not null ||
                op.Selection is not null || op.PersistentOperandId is not null ||
                op.Execution == V6ExecutionShape.Invocation || (V6Arithmetic.IsOperator(op.Value.Operator) || op.Value.Operator == "EQ") ||
                op.Value.EvaluatedReferenceInput || op.Value.Required != V6Rights.None;
            if (step.Alternate >= 0 && step.Alternate < retain.Length)
                retain[step.Alternate] = true;
        }
        var resultSites = new HashSet<int>();
        if (summary is not null)
        {
            work.Charge(sourceSpan, summary.ResultOperations.Count);
            work.Reserve(sourceSpan, summary.ResultOperations.Count * 3L);
            foreach (var id in summary.ResultOperations)
                resultSites.Add(id);
        }
        return new(root, owner, steps.ToArray(), retain, summary, pure, resultSites);
    }

    private int[] FrameEmits(int program)
    {
        var result = new List<int>();
        var pending = new Stack<int>();
        var seen = new HashSet<int>();
        pending.Push(program);
        while (pending.TryPop(out var id))
        {
            var op = plan[id];
            work.Charge(op.Value.Span);
            if (!seen.Add(id) || op.Execution is V6ExecutionShape.Frame or V6ExecutionShape.CallableBody)
                continue;
            if (op.Execution == V6ExecutionShape.Contribution)
            {
                work.Reserve(op.Value.Span, 1);
                result.Add(id);
                continue;
            }
            // Only statements/branches can contribute to this frame.
            if (op.Execution is not (V6ExecutionShape.Sequence or V6ExecutionShape.Branch))
                continue;
            work.Charge(op.Value.Span, op.Inputs.Count);
            for (var i = op.Inputs.Count - 1; i >= 0; i--)
                pending.Push(op.Inputs[i]);
        }
        return result.ToArray();
    }

    private static bool Mutates(V6ManifestParameter? parameter) =>
        parameter is { Mode: not V6ArgumentMode.Value } &&
        (parameter.Required & (V6Rights.Configure | V6Rights.Destroy)) != 0;

    private IEnumerable<(int Ordinal, int Id, V6ManifestParameter Parameter, bool Receiver)> Arguments(V6SemanticOperation op)
    {
        var call = op.Value.Call!;
        var index = 0;
        var ordinal = 1;
        if (call.Receiver is not null)
        {
            yield return (call.Convention == V6CallConvention.External ? ordinal++ : 0,
                op.Inputs[index++], call.Signature.Receiver!, true);
        }
        if (call.Destination is not null)
            yield return (ordinal++, op.Inputs[index++], call.Signature.Destination!, false);
        work.Charge(op.Value.Span, call.Explicit.Count);
        foreach (var parameter in call.Signature.Explicit)
            yield return (ordinal++, op.Inputs[index++], parameter, false);
    }

    private Fact[] Authority(State state, int id, Witness[] values)
    {
        var node = plan[id].Value;
        work.Charge(node.Span, values.Length);
        if (node.Request?.Required.HasFlag(V6Rights.Row) == true)
            return OwnerFacts(values, node.Span);
        return BindingFacts(values, node.Span, includeOwners: false);
    }

    private Fact[] OwnerFacts(Witness[] values, SourceSpan span)
    {
        var facts = new List<Fact>();
        foreach (var value in values)
        {
            work.Charge(span);
            if (value.LocatorAuthority is { } owners)
            {
                work.Charge(span, owners.Length);
                work.Reserve(span, owners.Length);
                facts.AddRange(owners);
            }
        }
        return OrderedFacts(facts, span);
    }

    private Fact[] BindingFacts(Witness[] values, SourceSpan span, bool includeOwners)
    {
        var facts = new List<Fact>();
        foreach (var value in values)
        {
            work.Charge(span);
            if (value.Binding is { } binding)
            {
                work.Reserve(span, 1);
                facts.Add(binding);
            }
            else if (includeOwners && value.LocatorAuthority is { } owners)
            {
                work.Charge(span, owners.Length);
                work.Reserve(span, owners.Length);
                facts.AddRange(owners);
            }
        }
        return OrderedFacts(facts, span);
    }

    private Fact[] OrderedFacts(List<Fact> facts, SourceSpan span)
    {
        work.Reserve(span, facts.Count * 3L);
        if (facts.Count > 1)
            work.ChargeProduct(span, facts.Count, System.Numerics.BitOperations.Log2((uint)facts.Count) + 1);
        return facts.DistinctBy(fact => fact.Id).OrderBy(fact => fact.Id).ToArray();
    }

    private ImmutableDictionary<int, Formal> Formals(V6SemanticOperation op, State state)
    {
        var formals = State.Empty.Formals;
        foreach (var argument in Arguments(op))
        {
            var values = Values(state, argument.Id);
            var parameter = argument.Parameter;
            work.Charge(op.Value.Span, values.Length + 1);
            work.Reserve(op.Value.Span, values.Length * 3L + 4);
            work.ReserveMap(op.Value.Span, formals.Count, 2);
            Fact[] authority = parameter.Mode == V6ArgumentMode.Value ? [] : Authority(state, argument.Id, values);
            if (parameter.Mode == V6ArgumentMode.Value)
                values = values.Select(value => value.Binding is { } fact ? Read(argument.Id, plan[argument.Id].Value, fact) : value)
                    .DistinctBy(value => value.Id).OrderBy(value => value.Id).ToArray();
            var formal = new Formal(parameter.Mode, values, authority);
            formals = formals.SetItem(argument.Ordinal, formal);
            if (argument.Receiver)
                formals = formals.SetItem(0, formal);
        }
        return formals;
    }

    private Fact[] OperationFacts(V6SemanticOperation op, State state, V6Route? route)
    {
        var ordinal = op.Value.Ordinal ??
            (route?.SymbolId.EndsWith(":receiver", StringComparison.Ordinal) == true ? 0 : -1);
        if (ordinal >= 0 && state.Formals.TryGetValue(ordinal, out var formal) && formal.Authority.Length != 0)
            return formal.Authority;
        if (op.Value.EvaluatedReferenceInput && op.Inputs.Count == 1)
            return BindingFacts(Values(state, op.Inputs[0]), op.Value.Span, includeOwners: false);
        if (op.Selection is { } selection)
        {
            var selected = EvaluateSelection(op, selection, state, validate: false);
            return op.Permission?.Required.HasFlag(V6Rights.Row) == true
                ? OwnerFacts(selected, op.Value.Span)
                : BindingFacts(selected, op.Value.Span, includeOwners: true);
        }
        if (op.Value.Kind == V6BoundKind.Group && op.Inputs.Count == 1)
            return BindingFacts(Values(state, op.Inputs[0]), op.Value.Span, includeOwners: true);
        // Only a direct lexical operation may look up a lexical slot. An
        // evaluated selection or wrapper with no exact binding stays unknown.
        return route is null ? [] : Get(state, route);
    }

    private Context ContextFor(int root, int site, Graph graph)
    {
        var key = (root, site, graph.Summary?.DeclarationId ?? -1);
        if (!contexts.TryGetValue(key, out var context))
        {
            work.Charge(sourceSpan);
            work.Reserve(sourceSpan, 16);
            contexts.Add(key, context = new(root, site, graph));
        }
        return context;
    }

    private readonly record struct CallTargets(List<Graph> Sources, bool HasExternal, V6BindFailure? Failure);

    private CallTargets ResolveCallTargets(V6SemanticOperation op, State state)
    {
        var call = op.Value.Call!;
        var callSpan = op.Value.OperatorSpan ?? op.Value.Span;
        var selected = op.Inputs.Count > 0 ? Values(state, op.Inputs[^1]) : [];
        var live = Get(state, call.Callable);
        work.Charge(callSpan, selected.Length + live.Length);
        var sources = new List<Graph>();
        var seenGraphs = new HashSet<int>();
        var hasExternal = false;
        V6BindFailure? failure = null;

        foreach (var witness in selected)
        {
            work.Charge(callSpan);
            if (witness.Binding is not { } fact)
            {
                var kind = witness.Shape.Value.Kind;
                if (kind is not (V6ValueKind.Command or V6ValueKind.Unknown))
                    failure = Earlier(failure, work.Error("binder", "E_NOT_CALLABLE",
                        "Selected target is not callable.", callSpan));
                else
                    hasExternal = true;
                continue;
            }
            if (fact.Valid && fact.Payload.Shape.Value.Kind is not (V6ValueKind.Command or V6ValueKind.Unknown))
            {
                failure = Earlier(failure, work.Error("binder", "E_NOT_CALLABLE",
                    "Selected target is not callable.", callSpan));
                continue;
            }
            if (fact.Exact && !LiveMatchesStorage(live, fact.Storage, callSpan))
            {
                failure = Earlier(failure, work.Error("binder", "E_NOT_CALLABLE",
                    "Selected callable binding changed before invocation.", callSpan));
                continue;
            }
            if (fact.Exact && fact.Storage.Version == 0)
            {
                work.ChargeLength(callSpan, fact.Storage.Entity.Length);
                if (graphsByEntity.TryGetValue(fact.Storage.Entity, out var sourceGraph))
                {
                    var sigs = sourceGraph.Summary!.Signatures;
                    if (sigs.Any(sig => V6SignatureCompatibility.Matches(sig, call.Signature, callSpan, work)))
                    {
                        if (seenGraphs.Add(sourceGraph.Summary!.DeclarationId))
                            sources.Add(sourceGraph);
                    }
                    else
                    {
                        var arityMatch = sigs.Any(sig => V6SignatureCompatibility.MatchesArity(sig, call.Signature));
                        failure = Earlier(failure, work.Error("binder", arityMatch ? "E_TYPE" : "E_ARITY",
                            arityMatch ? "Live callable signature is incompatible with the call."
                                       : "Live callable arity is incompatible with the call.", callSpan));
                    }
                    continue;
                }
                if (hostSignaturesByEntity.TryGetValue(fact.Storage.Entity, out var hostSigs) && hostSigs.Count != 0)
                {
                    if (hostSigs.Any(sig => V6SignatureCompatibility.Matches(sig, call.Signature, callSpan, work)))
                        hasExternal = true;
                    else
                    {
                        var arityMatch = hostSigs.Any(sig => V6SignatureCompatibility.MatchesArity(sig, call.Signature));
                        failure = Earlier(failure, work.Error("binder", arityMatch ? "E_TYPE" : "E_ARITY",
                            arityMatch ? "Live callable signature is incompatible with the call."
                                       : "Live callable arity is incompatible with the call.", callSpan));
                    }
                    continue;
                }
            }
            hasExternal = true;
        }
        if (sources.Count == 0 && !hasExternal && selected.Length == 0)
            hasExternal = true;
        return new(sources, hasExternal, sources.Count == 0 && !hasExternal ? failure : null);
    }

    private V6BindFailure? SelectionNonCallable(V6SemanticOperation op, State state)
    {
        var callSpan = op.Value.OperatorSpan ?? op.Value.Span;
        var selected = op.Inputs.Count > 0 ? Values(state, op.Inputs[^1]) : [];
        work.Charge(callSpan, selected.Length);
        if (selected.Length == 0)
            return null;
        foreach (var witness in selected)
        {
            work.Charge(callSpan);
            if (witness.Binding is not { } fact)
            {
                var kind = witness.Shape.Value.Kind;
                if (kind is V6ValueKind.Command or V6ValueKind.Unknown)
                    return null;
                continue;
            }
            if (!fact.Valid || fact.Payload.Shape.Value.Kind is V6ValueKind.Command or V6ValueKind.Unknown)
                return null;
        }
        return work.Error("binder", "E_NOT_CALLABLE", "Selected target is not callable.", callSpan);
    }

    private bool LiveMatchesStorage(Fact[] live, V6StorageIdentity selectedStorage, SourceSpan span)
    {
        work.Charge(span, live.Length);
        foreach (var fact in live)
            if (!fact.Exact || fact.Storage == selectedStorage)
                return true;
        return false;
    }

    private void Schedule(Context context, int pc)
    {
        work.Charge(sourceSpan);
        if (!scheduled.Contains((context, pc)))
        {
            work.Reserve(sourceSpan, 3);
            scheduled.Add((context, pc));
            queue.Enqueue((context, pc));
        }
    }

    private void Send(Context context, int pc, State state)
    {
        work.Charge(sourceSpan);
        if (pc == context.Graph.Steps.Length)
        {
            var next = context.Exit is { } old ? Join(old, state) : state;
            if (ReferenceEquals(next, context.Exit))
                return;
            context.Exit = next;
            foreach (var waiter in context.Waiters)
                Schedule(waiter.Context, waiter.Pc);
            return;
        }
        if (context.Inputs.TryGetValue(pc, out var prior))
        {
            state = Join(prior, state);
            if (ReferenceEquals(state, prior))
                return;
        }
        work.Reserve(sourceSpan, 3);
        context.Inputs[pc] = state;
        Schedule(context, pc);
    }

    private Result Solve()
    {
        Send(ContextFor(-1, -1, Compile(plan[^1].Id, -1, null)), 0, State.Empty);
        // Independent symbolic templates retain obligations for dynamic or
        // not-yet-invoked source callables. They do not contaminate actual entries.
        foreach (var graph in graphs.Values)
            Send(ContextFor(-1, -graph.Summary!.DeclarationId - 2, graph), 0,
                State.Empty with { UnknownHost = true });

        while (queue.TryDequeue(out var item))
        {
            scheduled.Remove(item);
            work.Charge(sourceSpan);
            var context = item.Context;
            var pc = item.Pc;
            var state = context.Inputs[pc];
            if (!context.Graph.Retain[pc])
                context.Inputs.Remove(pc);
            var step = context.Graph.Steps[pc];
            var op = plan[step.Operation];
            switch (step.Kind)
            {
                case StepKind.Branch:
                {
                    // Source checking covers both syntactically possible arms.
                    // Never turn a temporary scalar fold into a reachability oracle.
                    var branchState = state;
                    if (op.Inputs.Count > 0 && state.Values.ContainsKey(op.Inputs[0]))
                    {
                        work.ReserveMap(op.Value.Span, state.Values.Count);
                        branchState = state with { Values = state.Values.Remove(op.Inputs[0]) };
                    }
                    Send(context, pc + 1, branchState);
                    Send(context, step.Alternate, branchState);
                    break;
                }
                case StepKind.Repeat:
                    Send(context, pc + 1, state with { Repeat = state.Repeat.Add(step.Frame) });
                    break;
                case StepKind.FrameExit:
                {
                    var next = Complete(op, state);
                    if (state.Repeat.Contains(step.Frame))
                        Send(context, step.Alternate, next with
                        {
                            Repeat = next.Repeat.Remove(step.Frame),
                            Values = next.Values.Remove(op.Id)
                        });
                    // A repeat may be conditional. The exit arm is also a
                    // structural proof path for static obligations.
                    next = next with { Repeat = next.Repeat.Remove(step.Frame) };
                    if (step.Scope >= 0 && op.Id != context.Graph.Root)
                        next = DropScope(next, step.Scope);
                    Send(context, pc + 1, next);
                    break;
                }
                default:
                    if (op.Value.Call is not null)
                    {
                        if (op.Value.DeferredCallFailure is not null)
                        {
                            externalInvocations.Add(op.Id);
                            Send(context, pc + 1, Complete(op, state, externalCall: true));
                            break;
                        }
                        var resolved = ResolveCallTargets(op, state);
                        if (resolved.Sources.Count == 0)
                        {
                            if (resolved.HasExternal)
                                externalInvocations.Add(op.Id);
                            Send(context, pc + 1, Complete(op, state, externalCall: true));
                            break;
                        }
                        var formals = Formals(op, state);
                        foreach (var target in resolved.Sources)
                        {
                            var callee = ContextFor(context.Root < 0 ? op.Id : context.Root, op.Id, target);
                            work.Charge(op.Value.Span);
                            if (!callee.Waiters.Contains((context, pc)))
                            {
                                work.Reserve(op.Value.Span, 3);
                                callee.Waiters.Add((context, pc));
                            }
                            var entry = DropScope(state, target.Owner) with
                            {
                                Values = State.Empty.Values, Repeat = State.Empty.Repeat,
                                Formals = formals, Mutations = State.Empty.Mutations,
                                UnknownMutation = false, UnknownRebind = false
                            };
                            Send(callee, 0, entry);
                            if (callee.Exit is { } exit)
                            {
                                var next = target.Pure ? state : Return(state, exit, target.Owner);
                                Send(context, pc + 1, Complete(op, next,
                                    exit.Values.GetValueOrDefault(target.Root)));
                            }
                            else if (target.Pure && !needed[op.Id])
                            {
                                // A pure recursive edge has an identity binding
                                // transfer even before its result summary converges.
                                Send(context, pc + 1, Complete(op, state, []));
                            }
                            // Otherwise wait for the callee exit. No speculative
                            // caller-entry substitution is published as a proof.
                        }
                        if (resolved.HasExternal)
                        {
                            externalInvocations.Add(op.Id);
                            Send(context, pc + 1, Complete(op, state, externalCall: true));
                        }
                    }
                    else
                        Send(context, pc + 1, Complete(op, state));
                    break;
            }
        }
        return Observe();
    }

    private State DropScope(State state, int owner)
    {
        if (owner < 0)
            return state;
        var slots = state.Slots;
        foreach (var pair in state.Slots)
        {
            work.Charge(sourceSpan);
            if (Inside(routes[pair.Key].ScopeId, owner))
            {
                work.ReserveMap(sourceSpan, slots.Count);
                slots = slots.Remove(pair.Key);
            }
        }
        return ReferenceEquals(slots, state.Slots) ? state : state with { Slots = slots };
    }

    private State Return(State caller, State exit, int owner)
    {
        // Returning a recursive frame restores the caller's lexical slots,
        // not an old payload snapshot of an entity mutated by the callee.
        if (exit.UnknownMutation || exit.Mutations.Count != 0 || exit.UnknownRebind)
        {
            work.Charge(sourceSpan, exit.Mutations.Count);
            caller = Invalidate(caller, exit.UnknownMutation ? null : exit.Mutations.ToHashSet(), exit.UnknownRebind);
        }
        var slots = DropScope(exit, owner).Slots;
        foreach (var pair in caller.Slots)
        {
            work.Charge(sourceSpan);
            if (Inside(routes[pair.Key].ScopeId, owner))
            {
                work.ReserveMap(sourceSpan, slots.Count);
                slots = slots.SetItem(pair.Key, pair.Value);
            }
        }
        work.Charge(sourceSpan, exit.MutatedHosts.Count);
        work.ReserveMap(sourceSpan, caller.MutatedHosts.Count, exit.MutatedHosts.Count);
        return caller with { Slots = slots, MutatedHosts = caller.MutatedHosts.Union(exit.MutatedHosts),
            UnknownHost = caller.UnknownHost || exit.UnknownHost };
    }

    private State Join(State left, State right)
    {
        if (ReferenceEquals(left, right))
            return left;
        var slots = left.Slots;
        work.Charge(sourceSpan, left.Slots.Count + right.Slots.Count);
        work.Reserve(sourceSpan, left.Slots.Count + (long)right.Slots.Count);
        foreach (var key in left.Slots.Keys.Concat(right.Slots.Keys).Distinct(StringComparer.Ordinal))
        {
            var route = routes[key];
            var merged = Merge(Get(left, route), Get(right, route), static fact => fact.Id);
            if (!left.Slots.TryGetValue(key, out var old) || !Same(old, merged, static fact => fact.Id))
            {
                work.ReserveMap(sourceSpan, slots.Count);
                slots = slots.SetItem(key, merged);
            }
        }
        var values = left.Values;
        work.Charge(sourceSpan, right.Values.Count);
        foreach (var pair in right.Values)
        {
            var old = left.Values.GetValueOrDefault(pair.Key);
            var merged = old is null ? pair.Value : Merge(old, pair.Value, static value => value.Id);
            if (old is null || !Same(old, merged, static value => value.Id))
            {
                work.ReserveMap(sourceSpan, values.Count);
                values = values.SetItem(pair.Key, merged);
            }
        }
        work.Charge(sourceSpan, right.Repeat.Count + right.MutatedHosts.Count);
        work.ReserveMap(sourceSpan, left.Repeat.Count, right.Repeat.Count);
        work.ReserveMap(sourceSpan, left.MutatedHosts.Count, right.MutatedHosts.Count);
        var repeat = left.Repeat.Union(right.Repeat);
        var mutated = left.MutatedHosts.Union(right.MutatedHosts);
        var unknown = left.UnknownHost || right.UnknownHost;
        var formals = left.Formals;
        work.Charge(sourceSpan, right.Formals.Count);
        foreach (var pair in right.Formals)
        {
            if (!formals.TryGetValue(pair.Key, out var old))
            {
                work.ReserveMap(sourceSpan, formals.Count);
                formals = formals.Add(pair.Key, pair.Value);
                continue;
            }
            var supplied = Merge(old.Values, pair.Value.Values, static value => value.Id);
            var authority = Merge(old.Authority, pair.Value.Authority, static fact => fact.Id);
            if (!ReferenceEquals(supplied, old.Values) || !ReferenceEquals(authority, old.Authority))
            {
                work.ReserveMap(sourceSpan, formals.Count);
                formals = formals.SetItem(pair.Key, old with { Values = supplied, Authority = authority });
            }
        }
        work.Charge(sourceSpan, right.Mutations.Count);
        work.ReserveMap(sourceSpan, left.Mutations.Count, right.Mutations.Count);
        var mutations = left.Mutations.Union(right.Mutations);
        var unknownMutation = left.UnknownMutation || right.UnknownMutation;
        var unknownRebind = left.UnknownRebind || right.UnknownRebind;
        if (ReferenceEquals(slots, left.Slots) && ReferenceEquals(values, left.Values) &&
            ReferenceEquals(formals, left.Formals) && repeat.Count == left.Repeat.Count &&
            mutated.Count == left.MutatedHosts.Count && unknown == left.UnknownHost &&
            mutations.Count == left.Mutations.Count && unknownMutation == left.UnknownMutation &&
            unknownRebind == left.UnknownRebind)
            return left;
        return new(slots, values, repeat, mutated, unknown, formals, mutations, unknownMutation, unknownRebind);
    }

    private T[] Merge<T>(T[] left, T[] right, Func<T, int> id)
    {
        if (ReferenceEquals(left, right))
            return left;
        work.Charge(sourceSpan, left.Length + right.Length);
        if (Same(left, right, id))
            return left;
        // Inputs are ordered, interned alternatives. Linear merge, no sort
        // or hash table at hot CFG joins.
        work.Reserve(sourceSpan, 2L * (left.Length + (long)right.Length));
        var result = new T[left.Length + right.Length];
        var l = 0;
        var r = 0;
        var count = 0;
        while (l < left.Length || r < right.Length)
        {
            if (r == right.Length || l < left.Length && id(left[l]) < id(right[r]))
                result[count++] = left[l++];
            else if (l == left.Length || id(right[r]) < id(left[l]))
                result[count++] = right[r++];
            else
            {
                result[count++] = left[l++];
                r++;
            }
        }
        if (count == left.Length)
            return left;
        if (count != result.Length)
            Array.Resize(ref result, count);
        return result;
    }

    private bool Same<T>(T[] left, T[] right, Func<T, int> id)
    {
        if (ReferenceEquals(left, right))
            return true;
        if (left.Length != right.Length)
            return false;
        work.Charge(sourceSpan, left.Length);
        for (var i = 0; i < left.Length; i++)
            if (id(left[i]) != id(right[i]))
                return false;
        return true;
    }

    private Fact[] Get(State state, V6Route route)
    {
        work.ChargeLength(sourceSpan, route.SymbolId.Length);
        if (state.Slots.TryGetValue(route.SymbolId, out var known))
            return known;
        var fact = Default(route);
        if (state.UnknownHost && (fact.HostDirect || graphs.ContainsKey(route.SymbolId)) ||
            state.MutatedHosts.Contains(fact.Storage.Entity))
            fact = Invalid(fact);
        return [fact];
    }

    private Fact Default(V6Route route)
    {
        if (defaults.TryGetValue(route.SymbolId, out var fact))
            return fact;
        work.ChargeLength(sourceSpan, route.SymbolId.Length);
        hosts.TryGetValue(route.SymbolId, out var host);
        var initial = host?.Value ?? (graphs.ContainsKey(route.SymbolId) ? new V6BoundValue(V6ValueKind.Command) : null);
        var payload = initial is not null
            ? Static(V6CarrierProjection.Snapshot(initial, sourceSpan, route, work))
            : Opaque(-1, new(V6ValueKind.Unknown), sourceSpan, route, "entry");
        fact = InternFact(route, new(route.EntityId, 0), null,
            fixedSlots.Contains(route.SymbolId) || graphs.ContainsKey(route.SymbolId),
            host?.Borrowed == true, payload, initial is not null, host is not null);
        defaults.Add(route.SymbolId, fact);
        return fact;
    }

    private Fact UnknownEntry(V6Route route) =>
        InternFact(route, new(route.EntityId, 0), null, false,
            hosts.GetValueOrDefault(route.SymbolId)?.Borrowed == true,
            Opaque(-1, new(V6ValueKind.Unknown), sourceSpan, route, "entry"), false, false);

    private Fact InternFact(V6Route route, V6StorageIdentity storage, Ceiling? alias,
        bool exact, bool borrowed, Witness payload, bool valid, bool hostDirect = false,
        V6Rights authorityMask = (V6Rights)1023, string? borrowFrame = null)
    {
        work.ChargeLength(sourceSpan, route.SymbolId.Length + storage.Entity.Length);
        var key = new FactKey(route, storage, alias?.Id ?? -1, exact, borrowed, payload.Id, valid, hostDirect,
            authorityMask, borrowFrame);
        if (!facts.TryGetValue(key, out var fact))
        {
            work.Reserve(sourceSpan, 8);
            facts.Add(key, fact = new(facts.Count, route, storage, alias, exact, borrowed, payload, valid, hostDirect,
                authorityMask, borrowFrame));
        }
        return fact;
    }

    private Ceiling PushCeiling(V6Route route, Fact source, V6Rights mask = (V6Rights)1023)
    {
        for (var existing = source.Alias; existing is not null; existing = existing.Previous)
        {
            work.ChargeLength(sourceSpan, existing.Value.Route.SymbolId.Length);
            if (SameRoute(existing.Value.Route, route) && existing.Value.Entity == source.Storage &&
                (existing.Value.Mask & mask) == existing.Value.Mask)
                return source.Alias!;
        }
        work.ChargeLength(sourceSpan, route.SymbolId.Length);
        var key = (route, source.Alias?.Id ?? -1, source.Storage, mask);
        if (!ceilings.TryGetValue(key, out var ceiling))
        {
            work.Reserve(sourceSpan, 6);
            ceilings.Add(key, ceiling = new(ceilings.Count,
                new(route, source.Alias?.Value, source.Storage, mask), source.Alias));
        }
        return ceiling;
    }

    private bool SameRoute(V6Route a, V6Route b)
    {
        if (ReferenceEquals(a, b))
            return true;
        work.ChargeLength(sourceSpan, a.SymbolId.Length + a.EntityId.Length);
        if (a.SymbolId != b.SymbolId || a.EntityId != b.EntityId || a.ScopeId != b.ScopeId ||
            a.Path.Count != b.Path.Count)
            return false;
        for (var i = 0; i < a.Path.Count; i++)
        {
            work.ChargeLength(sourceSpan, a.Path[i].Length);
            if (a.Path[i] != b.Path[i])
                return false;
        }
        return true;
    }

    private Witness Static(V6BoundNode node)
    {
        if (byNode.TryGetValue(node, out var value))
            return value;
        work.Charge(node.Span);
        work.Reserve(node.Span, 5);
        value = new(nextWitness++, node, null, !node.ScalarOnly && !V6CarrierProof.IsScalar(node.Value.Kind));
        byNode.Add(node, value);
        return value;
    }

    private Witness Intern(int site, string key, V6BoundNode node, Fact? binding, bool carriesReference,
        int depth = 0, Fact[]? owners = null, long[][]? tuples = null)
    {
        work.ChargeLength(node.Span, key.Length);
        if (witnesses.TryGetValue((site, key), out var found))
            return found;
        var tupleCost = 0L;
        if (tuples is not null)
            foreach (var item in tuples)
                tupleCost += item.Length + 1;
        work.Reserve(node.Span, 7L + key.Length / 8 + (owners?.Length ?? 0) + tupleCost);
        var value = new Witness(nextWitness++, node, binding, carriesReference, depth, owners, tuples);
        witnesses.Add((site, key), value);
        byNode.TryAdd(node, value);
        return value;
    }

    private Witness Opaque(int site, V6BoundValue value, SourceSpan span, V6Route? route, string reason,
        V6Rights mask = (V6Rights)1023)
    {
        work.ChargeLength(span, reason.Length + (route?.SymbolId.Length ?? 0));
        var key = reason + ":" + (int)value.Kind + ":" + route?.SymbolId + ":" + (int)mask;
        if (witnesses.TryGetValue((site, key), out var found))
            return found;
        return Intern(site, key, new(V6BoundKind.Literal, span, new(value.Kind), [])
        {
            LocatorRoute = route, Provenance = V6CarrierProof.ForValue(new(value.Kind), span, route),
            AuthorityMask = V6CarrierProof.IsScalar(value.Kind) ? (V6Rights)1023 : mask
        }, null, !V6CarrierProof.IsScalar(value.Kind));
    }

    private Witness Reference(int site, V6BoundNode node, Fact fact)
    {
        var borrowed = node.Borrowed || fact.Borrowed;
        var frame = fact.BorrowFrame ?? node.BorrowFrameId;
        if (borrowed != fact.Borrowed || frame != fact.BorrowFrame)
            fact = InternFact(fact.Route, fact.Storage, fact.Alias, fact.Exact, borrowed, fact.Payload,
                fact.Valid, fact.HostDirect, fact.AuthorityMask, frame);
        var key = FormattableString.Invariant($"ref:{fact.Id}:{(int)node.Value.Kind}:{node.CarrierProof.Witness.Start.ByteOffset}:{node.CarrierProof.Witness.End.ByteOffset}");
        if (witnesses.TryGetValue((site, key), out var found))
            return found;
        var span = node.CarrierProof.Witness;
        var payload = fact.Payload.Shape.CarrierProof;
        var proof = node.Borrowed || fact.Borrowed
            ? V6CarrierProof.ForReference(span, fact.Route, true, frame)
            : fact.Valid && payload.Safety == V6CarrierSafety.KnownBorrowed ? payload
            : V6CarrierProof.ForReference(span, fact.Route, false, null,
                exactNonBorrowed: fact.Exact && (fact.HostDirect ||
                    fact.Valid && payload.Safety == V6CarrierSafety.KnownSafe));
        return Intern(site, key, new(V6BoundKind.Reference, node.Span, new(node.Value.Kind), [],
            Route: fact.Route, Borrowed: borrowed, BorrowFrameId: frame)
        {
            LocatorRoute = fact.Route, Provenance = proof, AliasCeilings = fact.Alias?.Value,
            AuthorityMask = fact.AuthorityMask,
            OperationBinding = new(fact.Route, fact.Valid ? fact.Payload.Shape.Value : new(V6ValueKind.Unknown),
                fact.Storage, fact.Alias?.Value, Shape: fact.Valid ? fact.Payload.Shape : null, PayloadValid: fact.Valid,
                AuthorityMask: fact.AuthorityMask)
        }, fact, true);
    }

    private Witness Read(int site, V6BoundNode node, Fact fact)
    {
        var key = "read:" + fact.Id;
        if (witnesses.TryGetValue((site, key), out var found))
            return found;
        if (!fact.Valid)
            return Opaque(site, new(V6ValueKind.Unknown), node.Span, fact.Route, key, fact.AuthorityMask);
        var payload = fact.Payload.Shape;
        // A read of a detached scalar is the existing value witness. This
        // avoids growing a chain of read wrappers on a repeat back-edge.
        if (V6CarrierProof.IsScalar(payload.Value.Kind))
            return fact.Payload;
        var proof = payload.CarrierProof;
        if (proof.Safety != V6CarrierSafety.KnownBorrowed)
            proof = proof with { Witness = node.Span, Route = proof.Route ?? fact.Route };
        return Intern(site, key, new(V6BoundKind.Literal, node.Span, payload.Value, [], ListCount: payload.ListCount)
        {
            LocatorRoute = fact.Route, PayloadShape = payload, Provenance = proof,
            AuthorityMask = payload.AuthorityMask
        }, null, fact.Payload.CarriesReference, fact.Payload.Depth);
    }

    private Witness Choice(int site, Witness[] options, SourceSpan span, V6Route? locator)
    {
        if (options.Length == 1)
            return options[0];
        if (options.Length == 0)
            return Opaque(site, new(V6ValueKind.Unknown), span, locator, "absent");
        work.ChargeProduct(span, options.Length, 2);
        work.Reserve(span, options.Length * 4L);
        var key = "choice:" + string.Join(",", options.Select(value => value.Id));
        if (witnesses.TryGetValue((site, key), out var found))
            return found;
        var children = options.Select(value => value.Shape).ToArray();
        var kind = children[0].Value.Kind;
        if (children.Any(child => child.Value.Kind != kind))
            kind = V6ValueKind.Unknown;
        return Intern(site, key, new(V6BoundKind.Literal, span, new(kind), [])
        {
            LocatorRoute = locator, SelectionAlternatives = children,
            Provenance = V6CarrierProof.ForChoice(children, span, locator, work)
        }, null, options.Any(value => value.CarriesReference), options.Max(value => value.Depth));
    }

    private Witness Aggregate(V6SemanticOperation op, Witness[] children, bool result, bool exactLength)
    {
        work.ChargeProduct(op.Value.Span, children.Length, 2);
        work.Reserve(op.Value.Span, children.Length * 4L + 2);
        var key = "aggregate:" + result + ":" + exactLength + ":" + string.Join(",", children.Select(value => value.Id));
        if (witnesses.TryGetValue((op.Id, key), out var found))
            return found;
        var depth = children.Length == 0 ? 1 : children.Max(value => value.Depth) +
            (op.Value.Kind == V6BoundKind.Binary && !result ? 0 : 1);
        if (depth >= 192)
            throw work.Error("binder", "E_RESOURCE", "Capture payload shape nesting limit exceeded.", op.Value.Span);
        var nodes = children.Select(value => value.Shape).ToArray();
        var count = exactLength ? nodes.Length : (int?)null;
        if (op.Value.Kind == V6BoundKind.Binary && !result)
        {
            var a = V6CarrierProjection.ListLength(nodes[0], work);
            var b = V6CarrierProjection.ListLength(nodes[1], work);
            count = a is int l && b is int r && r <= int.MaxValue - l ? l + r : null;
        }
        var shape = new V6BoundNode(result ? V6BoundKind.Body : op.Value.Kind, op.Value.Span,
            new(result ? V6ValueKind.Result : V6ValueKind.List), result ? [] : nodes, ListCount: count)
        {
            ResultContributions = result && exactLength ? nodes : null,
            Provenance = result && !exactLength
                ? new(children.All(value => value.Shape.CarrierProof.Safety == V6CarrierSafety.KnownSafe)
                    ? V6CarrierSafety.KnownSafe : V6CarrierSafety.Unknown, op.Value.Span, null, null)
                : V6CarrierProof.Aggregate(nodes, op.Value.Span, work)
        };
        return Intern(op.Id, key, shape, null, children.Any(value => value.CarriesReference), depth);
    }

    private Witness Projected(int site, V6BoundNode node)
    {
        if (byNode.TryGetValue(node, out var existing))
            return existing;
        var proof = node.CarrierProof;
        if (node.Value.Constant is string text)
            work.ChargeLength(node.Span, text.Length);
        work.Charge(node.Span);
        // Only plain snapshots are structurally interned here. Shape
        // witnesses (including evaluated storage and ceiling chains) cannot
        // be equated merely because their summary value/proof is equal.
        if (node.Children.Count != 0 || node.PayloadShape is not null || node.SelectionAlternatives is not null ||
            node.ResultContributions is not null || node.SelectedCarrier is not null ||
            node.OperationBinding is not null || node.AliasCeilings is not null)
            return Static(node);
        var key = new ProjectedKey(site, node.Value, proof.Safety, proof.Witness,
            proof.Route, node.LocatorRoute, proof.Frame, node.ScalarOnly, node.ListCount, node.AuthorityMask);
        if (!projected.TryGetValue(key, out var value))
        {
            work.Reserve(node.Span, 4);
            value = Static(node);
            projected.Add(key, value);
        }
        return value;
    }

    private Witness[] Values(State state, int id)
    {
        if (state.Values.TryGetValue(id, out var value))
            return value;
        var node = plan[id].Value;
        return [Opaque(id, new(V6ValueKind.Unknown), node.Span, V6CarrierProjection.Locator(node), "missing")];
    }

    private Witness[] Evaluate(V6SemanticOperation op, State state)
    {
        var node = op.Value;
        var span = node.Span;
        work.Charge(span);
        if (node.EvaluatedReferenceInput && op.Inputs.Count == 1)
        {
            var values = Values(state, op.Inputs[0]);
            if (node.Kind != V6BoundKind.Read && node.Requested != V6Rights.Read)
                return values;
            work.Charge(span, values.Length);
            work.Reserve(span, values.Length * 3L);
            return values.Select(value => value.Binding is { } fact ? Read(op.Id, node, fact) : value)
                .DistinctBy(value => value.Id).OrderBy(value => value.Id).ToArray();
        }
        if (node.Kind == V6BoundKind.Parameter && node.Ordinal is int ordinal &&
            state.Formals.TryGetValue(ordinal, out var formal))
        {
            work.Charge(span, formal.Values.Length + formal.Authority.Length);
            if (node.Borrowed && formal.Authority.Length != 0)
                return formal.Authority.Select(fact => Reference(op.Id, node, fact))
                    .DistinctBy(value => value.Id).OrderBy(value => value.Id).ToArray();
            if (formal.Mode == V6ArgumentMode.Ref && formal.Authority.Length != 0)
                return formal.Authority.Select(fact => Read(op.Id, node, fact))
                    .DistinctBy(value => value.Id).OrderBy(value => value.Id).ToArray();
            if (formal.Mode == V6ArgumentMode.Row && formal.Authority.Any(fact => !fact.Valid))
                return [Opaque(op.Id, new(V6ValueKind.Unknown), span, node.Route, "row-mutation")];
            return formal.Values;
        }
        // A read wrapper may retain a selection check. Project first so the
        // selected element's binding is consumed, never its owner's payload.
        if (op.Selection is { } selection)
        {
            var selected = EvaluateSelection(op, selection, state, validate: false);
            if (node.Kind == V6BoundKind.Read || node.Requested == V6Rights.Read)
            {
                work.Charge(span, selected.Length);
                return selected.Select(value => value.Binding is { } fact ? Read(op.Id, node, fact) : value)
                    .DistinctBy(value => value.Id).OrderBy(value => value.Id).ToArray();
            }
            return selected;
        }
        if (node.Kind is V6BoundKind.Reference or V6BoundKind.Read && node.Route is { } route)
        {
            var bindings = OperationFacts(op, state, route);
            work.Charge(span, bindings.Length);
            return bindings.Select(fact => node.Kind == V6BoundKind.Read ? Read(op.Id, node, fact) :
                Reference(op.Id, node, fact)).DistinctBy(value => value.Id).OrderBy(value => value.Id).ToArray();
        }
        if (node.Kind == V6BoundKind.Group && op.Inputs.Count == 1)
        {
            var child = Values(state, op.Inputs[0]);
            if (node.Requested == V6Rights.Read)
                return child.Select(value => value.Binding is { } fact ? Read(op.Id, node, fact) : value)
                    .DistinctBy(value => value.Id).OrderBy(value => value.Id).ToArray();
            return child;
        }
        if (V6Arithmetic.IsOperator(node.Operator) && op.Inputs.Count is 1 or 2)
            return [EvaluateArithmetic(op, state, validate: false)];
        if (node.Operator == "EQ" && op.Inputs.Count == 2)
            return [EvaluateEquality(op, state)];
        if (node.Kind is V6BoundKind.List or V6BoundKind.GroupedResult)
        {
            work.Charge(span, op.Inputs.Count);
            var children = op.Inputs.Select(id => Choice(id, Values(state, id), plan[id].Value.Span,
                V6CarrierProjection.Locator(plan[id].Value))).ToArray();
            return [Aggregate(op, children, false, true)];
        }
        if (op.Execution == V6ExecutionShape.Frame)
        {
            var emits = bodyEmits.GetValueOrDefault(op.Id) ?? [];
            work.Charge(span, emits.Length);
            var children = emits.Where(state.Values.ContainsKey).Select(id =>
                Choice(id, Values(state, id), plan[id].Value.Span, null)).ToArray();
            if (node.ResultContributions is not null && children.Length == emits.Length)
                return [Aggregate(op, children, true, true)];
            // A variable count is not itself an escape hazard. Unobserved
            // contribution sites retain their template proof; a conditional
            // borrowed contribution is not an inevitable borrowed result.
            if (children.Length != emits.Length)
                children = emits.Select(id => state.Values.ContainsKey(id)
                    ? Choice(id, Values(state, id), plan[id].Value.Span, null)
                    : Static(plan[plan[id].PersistentOperandId!.Value].Value)).ToArray();
            return [Aggregate(op, children, true, false)];
        }
        if (op.Execution == V6ExecutionShape.Contribution && op.PersistentOperandId is int operand)
        {
            var values = Values(state, operand);
            work.Charge(span, values.Length);
            work.Reserve(span, values.Length * 3L);
            return values.Select(value => Export(op.Id, value)).DistinctBy(value => value.Id)
                .OrderBy(value => value.Id).ToArray();
        }
        if (node.Kind == V6BoundKind.Call)
            return [Opaque(op.Id, new(V6ValueKind.Result), span, node.Route, "external-result")];
        // A B2 scalar fold is reusable only while its evaluated input
        // witnesses still match. Invocation transfer never executes source.
        if (node.Kind is V6BoundKind.Binary or V6BoundKind.Unary && !InputsMatch(op, state))
            return [Scalar(op.Id, node, node.Operator is "EQ" or "NOT" ? V6ValueKind.Int : V6ValueKind.Unknown,
                "changed-input")];
        return [Static(node)];
    }

    private bool InputsMatch(V6SemanticOperation op, State state)
    {
        foreach (var input in op.Inputs)
        {
            var expected = plan[input].Value;
            var actual = Values(state, input);
            work.Charge(op.Value.Span, actual.Length);
            foreach (var witness in actual)
            {
                var shape = witness.Shape;
                if (ReferenceEquals(expected, shape))
                    continue;
                if (expected.Value.Kind == V6ValueKind.List && op.Value.Operator == "PLUS")
                {
                    // A folded singleton calculation depends on the actual
                    // leaf, not just the nominal list tag.
                    if (V6CarrierProjection.ListLength(expected, work) != 1 ||
                        V6CarrierProjection.ListLength(shape, work) != 1)
                        return false;
                    var left = V6CarrierProjection.SelectedElement(expected, 1, work)?.Value;
                    var right = V6CarrierProjection.SelectedElement(shape, 1, work)?.Value;
                    if (left is null || right is null || left.Kind != right.Kind ||
                        left.Constant is null || !V6Arithmetic.SameConstant(left.Constant, right.Constant))
                        return false;
                    continue;
                }
                if (!V6CarrierProof.IsScalar(expected.Value.Kind) ||
                    shape.Value.Kind != expected.Value.Kind ||
                    !V6Arithmetic.SameConstant(shape.Value.Constant, expected.Value.Constant) ||
                    expected.Value.Constant is null && op.Value.Value.Constant is not null)
                    return false;
            }
        }
        return true;
    }

    private Witness Scalar(int site, V6BoundNode node, V6ValueKind kind, string reason) =>
        Intern(site, reason + ":" + (int)kind, new(V6BoundKind.Literal, node.Span, new(kind), [])
        {
            ScalarOnly = true,
            Provenance = new(V6CarrierSafety.KnownSafe, node.Span, null, null)
        }, null, false);

    private List<V6BoundValue> SummarizeScalars(Witness[] inputs, SourceSpan span, bool unwrapList)
    {
        const int maxDistinctConstants = 16;
        work.Charge(span, inputs.Length);
        var values = new List<V6BoundValue>(Math.Min(inputs.Length, maxDistinctConstants));
        foreach (var input in inputs)
        {
            var shape = input.Shape;
            var value = shape.Value;
            if (unwrapList && value.Kind == V6ValueKind.List)
                value = V6CarrierProjection.SelectedElement(shape, 1, work)?.Value ?? new(V6ValueKind.Unknown);
            if (value.Kind == V6ValueKind.Text && value.Constant is string rawText)
                value = new(V6ValueKind.Text, texts.Intern(rawText, span));
            var duplicate = false;
            var hasNullOfKind = false;
            for (var i = 0; i < values.Count; i++)
            {
                var existing = values[i];
                if (existing.Kind != value.Kind)
                    continue;
                if (existing.Constant is null)
                    hasNullOfKind = true;
                if (V6Arithmetic.SameConstant(existing.Constant, value.Constant))
                {
                    duplicate = true;
                    break;
                }
            }
            if (duplicate || value.Constant is not null && hasNullOfKind)
                continue;
            if (value.Constant is not null && values.Count >= maxDistinctConstants)
            {
                values.RemoveAll(existing => existing.Kind == value.Kind);
                values.Add(new(value.Kind));
                continue;
            }
            values.Add(value);
        }
        if (values.Count == 0)
            values.Add(new(V6ValueKind.Unknown));
        return values;
    }

    private Witness EvaluateEquality(V6SemanticOperation op, State state)
    {
        var node = op.Value;
        var span = node.OperatorSpan ?? node.Span;
        var leftValues = SummarizeScalars(Values(state, op.Inputs[0]), span, unwrapList: false);
        var rightValues = SummarizeScalars(Values(state, op.Inputs[1]), span, unwrapList: false);
        work.ChargeProduct(span, leftValues.Count, rightValues.Count);
        V6BoundValue? merged = null;
        var uncertain = false;
        foreach (var a in leftValues)
            foreach (var b in rightValues)
            {
                try
                {
                    var outcome = V6Arithmetic.EvaluateEquality(a, b, span, work);
                    if (outcome.Constant is null)
                    {
                        uncertain = true;
                        break;
                    }
                    if (merged is null)
                        merged = outcome;
                    else if (!V6Arithmetic.SameConstant(merged.Constant, outcome.Constant))
                    {
                        uncertain = true;
                        break;
                    }
                }
                catch (V6BindFailure failure) when (V6Arithmetic.IsDiagnostic(failure.Diagnostic.Code))
                {
                    uncertain = true;
                    break;
                }
            }
        if (uncertain || merged is null || merged.Constant is null)
            return Scalar(op.Id, node, V6ValueKind.Int, "evaluated-equality");
        return ArithmeticResult(op, node, span, merged);
    }

    private Witness EvaluateArithmetic(V6SemanticOperation op, State state, bool validate)
    {
        var node = op.Value;
        var span = node.OperatorSpan ?? node.Span;
        var first = Values(state, op.Inputs[0]);
        var second = op.Inputs.Count == 2 ? Values(state, op.Inputs[1]) : null;
        try
        {
            if (node.Operator == "PLUS" && second is not null)
            {
                var left = Choice(op.Inputs[0], first, plan[op.Inputs[0]].Value.Span, null);
                var right = Choice(op.Inputs[1], second, plan[op.Inputs[1]].Value.Span, null);
                var key = "addition:" + left.Id + ":" + right.Id;
                if (witnesses.TryGetValue((op.Id, key), out var existing))
                    return existing;
                if (V6CarrierProjection.AdditionShape(node, left.Shape, right.Shape, work) is { } relation)
                    return Intern(op.Id, key, relation, null, left.CarriesReference || right.CarriesReference,
                        Math.Max(left.Depth, right.Depth));

                var leftValues = SummarizeScalars(first, span, unwrapList: true);
                var rightValues = SummarizeScalars(second, span, unwrapList: true);
                var merged = EvaluatePairs("PLUS", leftValues, rightValues, span, validate);
                if (merged is null)
                    return Opaque(op.Id, new(V6ValueKind.Unknown), node.Span, null, "arithmetic");
                if (merged.Kind == V6ValueKind.Unknown)
                {
                    var kind = V6CarrierProjection.SingletonArithmeticKind(left.Shape, right.Shape, node.Span, work);
                    if (kind is null)
                        throw work.Error("binder", "E_TYPE", "Arithmetic requires compatible operands.", span);
                    return Scalar(op.Id, node, kind.Value, "evaluated-arithmetic");
                }
                return ArithmeticResult(op, node, span, merged);
            }
            var unaryOrLeft = SummarizeScalars(first, span, unwrapList: false);
            var rightOperands = second is null ? null : SummarizeScalars(second, span, unwrapList: false);
            var result = EvaluatePairs(node.Operator!, unaryOrLeft, rightOperands, span, validate);
            return result is null
                ? Opaque(op.Id, new(V6ValueKind.Unknown), node.Span, null, "arithmetic")
                : ArithmeticResult(op, node, span, result);
        }
        catch (V6BindFailure failure) when (!validate && V6Arithmetic.IsDiagnostic(failure.Diagnostic.Code))
        {
            return Opaque(op.Id, new(V6ValueKind.Unknown), node.Span, null, "arithmetic");
        }
    }

    private V6BoundValue? EvaluatePairs(string op, List<V6BoundValue> leftValues,
        List<V6BoundValue>? rightValues, SourceSpan span, bool validate)
    {
        work.ChargeProduct(span, leftValues.Count, rightValues?.Count ?? 1);
        var totalPairs = 0;
        var succeededPairs = 0;
        V6BoundValue? merged = null;
        V6BindFailure? failure = null;
        foreach (var a in leftValues)
        {
            if (rightValues is null)
                Step(a, null);
            else
                foreach (var b in rightValues)
                    Step(a, b);
        }
        if (succeededPairs == 0)
        {
            if (validate && failure is not null)
                throw failure;
            return null;
        }
        if (succeededPairs < totalPairs && merged!.Constant is not null)
            merged = new(merged.Kind);
        return merged;

        void Step(V6BoundValue a, V6BoundValue? b)
        {
            totalPairs++;
            try
            {
                var outcome = V6Arithmetic.Evaluate(op, a, b, span, work, texts);
                succeededPairs++;
                if (merged is null)
                    merged = outcome;
                else if (merged.Kind != outcome.Kind)
                    merged = new(V6ValueKind.Unknown);
                else if (!V6Arithmetic.SameConstant(merged.Constant, outcome.Constant))
                    merged = new(merged.Kind);
            }
            catch (V6BindFailure err) when (V6Arithmetic.IsDiagnostic(err.Diagnostic.Code))
            {
                failure = Earlier(failure, err);
            }
        }
    }

    private Witness ArithmeticResult(V6SemanticOperation op, V6BoundNode node, SourceSpan span, V6BoundValue value)
    {
        if (value.Constant is not V6TextRope && value.Kind == node.Value.Kind &&
            V6Arithmetic.SameConstant(value.Constant, node.Value.Constant))
            return Static(node);
        if (value.Constant is null)
            return Scalar(op.Id, node, value.Kind, "evaluated-arithmetic");
        if (value.Constant is string text)
            work.ChargeLength(span, text.Length);
        var key = value.Constant is double decimalValue
            ? FormattableString.Invariant($"arithmetic:decimal:{BitConverter.DoubleToInt64Bits(decimalValue)}")
            : value.Constant is V6TextRope rope
                ? FormattableString.Invariant($"arithmetic:text:#{rope.Id}")
                : FormattableString.Invariant($"arithmetic:{value.Kind}:{value.Constant}");
        return Intern(op.Id, key, new(V6BoundKind.Literal, node.Span, value, [])
        {
            ScalarOnly = true,
            Provenance = new(V6CarrierSafety.KnownSafe, node.Span, null, null)
        }, null, false);
    }

    private Witness Located(int site, Witness value, Fact[] owners, long[][]? tuples = null)
    {
        if (owners.Length == 0)
            return value;
        var tupleLen = 0;
        if (tuples is not null)
            foreach (var item in tuples)
                tupleLen += item.Length + 1;
        work.Charge(value.Shape.Span, owners.Length + tupleLen);
        work.Reserve(value.Shape.Span, owners.Length * 3L + tupleLen * 3L);
        var tupleKey = tuples is null
            ? "dynamic"
            : string.Join(";", tuples.Select(item => string.Join(",", item)));
        var key = "selected:" + value.Id + ":" + string.Join(",", owners.Select(owner => owner.Id)) + ":" + tupleKey;
        return Intern(site, key, value.Shape with { }, value.Binding, value.CarriesReference, value.Depth, owners, tuples);
    }

    private static int CompareTuples(long[] a, long[] b)
    {
        var cmp = a.Length.CompareTo(b.Length);
        if (cmp != 0)
            return cmp;
        for (var i = 0; i < a.Length; i++)
        {
            cmp = a[i].CompareTo(b[i]);
            if (cmp != 0)
                return cmp;
        }
        return 0;
    }

    private List<long[]>? ExtendTuples(List<long[]>? prefixes, long index, SourceSpan span)
    {
        if (prefixes is null)
            return null;
        work.Charge(span, prefixes.Count);
        var extended = new List<long[]>(prefixes.Count);
        foreach (var prefix in prefixes)
        {
            work.Charge(span, prefix.Length + 1);
            work.Reserve(span, prefix.Length + 2L);
            var next = new long[prefix.Length + 1];
            Array.Copy(prefix, next, prefix.Length);
            next[^1] = index;
            extended.Add(next);
        }
        return extended;
    }

    private List<long[]>? MergeTuples(List<long[]>? left, List<long[]>? right, SourceSpan span)
    {
        if (left is null || right is null)
            return null;
        work.Charge(span, right.Count);
        foreach (var candidate in right)
        {
            var exists = false;
            foreach (var existing in left)
            {
                work.Charge(span, candidate.Length);
                if (CompareTuples(existing, candidate) == 0)
                {
                    exists = true;
                    break;
                }
            }
            if (exists)
                continue;
            if (left.Count >= MaxTrackedTuples)
                return null;
            work.Reserve(span, candidate.Length + 1L);
            left.Add(candidate);
        }
        return left;
    }

    private long[][]? NormalizeTuples(List<long[]>? tuples, SourceSpan span)
    {
        if (tuples is null || tuples.Count == 0)
            return null;
        work.Charge(span, tuples.Count);
        if (tuples.Count > 1)
        {
            work.ChargeProduct(span, tuples.Count, System.Numerics.BitOperations.Log2((uint)tuples.Count) + 1);
            tuples.Sort(CompareTuples);
        }
        var unique = new List<long[]>(tuples.Count);
        foreach (var item in tuples)
        {
            if (unique.Count > 0 && CompareTuples(unique[^1], item) == 0)
                continue;
            unique.Add(item);
        }
        work.Reserve(span, unique.Count);
        return unique.ToArray();
    }

    private Witness[] EvaluateSelection(V6SemanticOperation op, V6SelectionCheck selection,
        State state, bool validate)
    {
        var node = op.Value;
        var span = node.Span;
        var basis = Values(state, selection.BaseId);
        work.Charge(span, basis.Length);
        var baseNode = plan[selection.BaseId].Value;
        var result = new List<Witness>();
        V6BindFailure? rejected = null;
        foreach (var value in basis)
        {
            work.Charge(span);
            // Keep successful projection leaves related to their evaluated
            // owner. A failed base alternative supplies no owner authority.
            Fact[] owners = value.LocatorAuthority ??
                (value.Binding is { } owner ? [owner] : []);
            List<long[]>? initialTuples = value.LocatorAuthority is null
                ? [[]]
                : value.Tuples is { Length: > 0 } existingTuples
                    ? new List<long[]>(existingTuples)
                    : null;
            var frontier = new List<(V6BoundNode Node, List<long[]>? Tuples)> { (value.Shape, initialTuples) };
            try
            {
                foreach (var axis in selection.AxisIds)
                {
                    var coordinate = plan[axis].Value;
                    var alternatives = Values(state, axis);
                    work.Charge(coordinate.Span, alternatives.Length);
                    var indices = new SortedSet<long>();
                    var dynamic = false;
                    var wrongType = false;
                    var wrongIndex = false;
                    foreach (var alternative in alternatives)
                    {
                        var current = alternative.Shape.Value;
                        if (current.Kind == V6ValueKind.Unknown || current.Kind == V6ValueKind.Int && current.Constant is null)
                            dynamic = true;
                        else if (current.Kind != V6ValueKind.Int)
                            wrongType = true;
                        else if (current.Constant is long index && index > 0)
                            indices.Add(index);
                        else
                            wrongIndex = true;
                    }
                    if (dynamic)
                    {
                        var dynamicInputs = new V6BoundNode[frontier.Count];
                        for (var i = 0; i < frontier.Count; i++)
                            dynamicInputs[i] = frontier[i].Node;
                        var projectedDynamic = V6CarrierProjection.ProjectAxis(dynamicInputs,
                            coordinate with { Value = new(V6ValueKind.Int) }, work);
                        var dynamicNext = new List<(V6BoundNode Node, List<long[]>? Tuples)>(projectedDynamic.Count);
                        foreach (var option in projectedDynamic)
                            dynamicNext.Add((option, null));
                        frontier = dynamicNext;
                        continue;
                    }
                    if (indices.Count == 0)
                        throw work.Error("binder", wrongType && !wrongIndex ? "E_TYPE" : "E_INDEX",
                            "No successful invocation-local coordinate.", coordinate.Span);
                    var next = new List<(V6BoundNode Node, List<long[]>? Tuples)>();
                    var seen = new Dictionary<int, int>();
                    V6BindFailure? axisRejected = null;
                    foreach (var item in frontier)
                    {
                        foreach (var index in indices)
                        {
                            work.Charge(coordinate.Span);
                            try
                            {
                                var selected = V6CarrierProjection.ProjectAxis([item.Node],
                                    coordinate with { Value = new(V6ValueKind.Int, index) }, work);
                                work.Charge(coordinate.Span, selected.Count);
                                work.Reserve(coordinate.Span, selected.Count * 2L);
                                var extended = ExtendTuples(item.Tuples, index, coordinate.Span);
                                foreach (var option in selected)
                                {
                                    var optionId = Projected(op.Id, option).Id;
                                    if (!seen.TryGetValue(optionId, out var slot))
                                    {
                                        seen.Add(optionId, next.Count);
                                        next.Add((option, extended is null ? null : new List<long[]>(extended)));
                                    }
                                    else
                                    {
                                        var merged = MergeTuples(next[slot].Tuples, extended, coordinate.Span);
                                        next[slot] = (next[slot].Node, merged);
                                    }
                                }
                            }
                            catch (V6BindFailure failure) when (failure.Diagnostic.Code is "E_INDEX" or "E_TYPE" or "E_NULL")
                            {
                                axisRejected = Earlier(axisRejected, failure);
                            }
                        }
                    }
                    if (next.Count == 0)
                        throw axisRejected ?? work.Error("binder", "E_INDEX", "No successful invocation-local selection.", coordinate.Span);
                    frontier = next;
                }
                work.Charge(span, frontier.Count);
                work.Reserve(span, frontier.Count);
                var count = result.Count;
                var locator = V6CarrierProjection.Locator(baseNode);
                foreach (var (leaf, leafTuples) in frontier)
                {
                    if (leaf.Value.Kind == V6ValueKind.Null)
                        continue;
                    var witness = Projected(op.Id, leaf);
                    var proof = leaf.CarrierProof;
                    if (proof.Safety == V6CarrierSafety.Unknown && proof.Route is null && locator is not null)
                    {
                        var key = "located:" + witness.Id + ":" + locator.SymbolId;
                        witness = Intern(op.Id, key,
                            leaf with { LocatorRoute = locator, Provenance = proof with { Route = locator } },
                            witness.Binding, witness.CarriesReference, witness.Depth, witness.LocatorAuthority, witness.Tuples);
                    }
                    var knownTuples = NormalizeTuples(leafTuples, span);
                    result.Add(Located(op.Id, witness, owners, knownTuples));
                }
                if (result.Count == count)
                    throw work.Error("binder", "E_NULL", "The selected invocation-local value is null.",
                        plan[selection.AxisIds[^1]].Value.Span);
            }
            catch (V6BindFailure failure) when (failure.Diagnostic.Code is "E_INDEX" or "E_TYPE" or "E_NULL")
            {
                rejected = Earlier(rejected, failure);
            }
        }
        if (result.Count != 0)
        {
            work.Reserve(span, result.Count * 3L);
            if (result.Count > 1)
                work.ChargeProduct(span, result.Count, System.Numerics.BitOperations.Log2((uint)result.Count) + 1);
            return result.DistinctBy(value => value.Id).OrderBy(value => value.Id).ToArray();
        }
        if (validate)
            throw rejected ?? work.Error("binder", "E_INDEX", "No successful invocation-local selection.", span);
        // Intermediate lattice states cannot publish a diagnostic.
        return [Opaque(op.Id, new(V6ValueKind.Unknown), span, V6CarrierProjection.Locator(node), "selection")];
    }

    private static V6BindFailure Earlier(V6BindFailure? prior, V6BindFailure next)
    {
        if (prior is null)
            return next;
        var a = prior.Diagnostic.Location.Span!.Value.Start.ByteOffset;
        var b = next.Diagnostic.Location.Span!.Value.Start.ByteOffset;
        return b < a || b == a && StringComparer.Ordinal.Compare(next.Diagnostic.Code, prior.Diagnostic.Code) < 0
            ? next : prior;
    }

    private Witness Export(int site, Witness value)
    {
        if (!value.CarriesReference && value.LocatorAuthority is null)
            return value;
        if (exported.TryGetValue((site, value.Id), out var cached))
            return cached;
        var rewritten = RewriteCarrier(site, value, export: true, _ => false);
        work.Reserve(value.Shape.Span, 3);
        exported.Add((site, value.Id), rewritten);
        return rewritten;
    }

    // Transform authority or payload validity without replacing a shape by
    // its three-state safety summary. Reference identity and the whole
    // ceiling chain survive a rebind, a mutation and a contribution.
    private Witness RewriteCarrier(int site, Witness value, bool export, Func<Fact, bool> affected)
    {
        if (!value.CarriesReference && value.LocatorAuthority is null)
            return value;
        var mapped = V6CarrierProjection.MapShape(value.Shape, work,
            node =>
            {
                var witness = Projected(site, node);
                return witness.Binding is { Valid: true } fact && fact.Payload.CarriesReference &&
                    (export || !affected(fact)) ? fact.Payload.Shape : null;
            },
            (original, shape, payloadShape) =>
            {
                var prior = Projected(site, original);
                var owners = prior.LocatorAuthority;
                var tuples = prior.Tuples;
                if (export)
                {
                    owners = null; // an exported value is not a ROW handle
                    tuples = null;
                }
                else if (owners is not null)
                {
                    work.Charge(shape.Span, owners.Length);
                    work.Reserve(shape.Span, owners.Length * 2L);
                    var updated = owners.Select(owner => affected(owner) ? Invalid(owner) : owner)
                        .DistinctBy(owner => owner.Id).OrderBy(owner => owner.Id).ToArray();
                    if (!Same(owners, updated, owner => owner.Id))
                        owners = updated;
                }

                if (prior.Binding is { } fact)
                {
                    var next = fact;
                    if (!export && affected(fact))
                        next = Invalid(fact);
                    else
                    {
                        var payload = payloadShape is not null ? Projected(site, payloadShape) : fact.Payload;
                        var ceiling = export ? PushCeiling(fact.Route, fact, V6Rights.Access | V6Rights.Read) : fact.Alias;
                        var mask = export ? fact.AuthorityMask & (V6Rights.Access | V6Rights.Read) : fact.AuthorityMask;
                        if (!ReferenceEquals(payload, fact.Payload) || !ReferenceEquals(ceiling, fact.Alias) ||
                            mask != fact.AuthorityMask)
                            next = InternFact(fact.Route, fact.Storage, ceiling, fact.Exact, fact.Borrowed,
                                payload, fact.Valid, fact.HostDirect, mask, fact.BorrowFrame);
                    }
                    if (ReferenceEquals(next, fact) && ReferenceEquals(owners, prior.LocatorAuthority))
                        return original;
                    var reference = Reference(site, original, next);
                    return (owners is { Length: > 0 } ? Located(site, reference, owners, tuples) : reference).Shape;
                }

                if (export && !shape.ScalarOnly && !V6CarrierProof.IsScalar(shape.Value.Kind))
                {
                    var mask = shape.AuthorityMask & (V6Rights.Access | V6Rights.Read);
                    if (mask != shape.AuthorityMask)
                        shape = shape with { AuthorityMask = mask };
                }
                if (ReferenceEquals(shape, original) && ReferenceEquals(owners, prior.LocatorAuthority))
                    return original;
                if (!ReferenceEquals(shape, original))
                    shape = RefreshProof(shape);
                // Key the rebuilt DAG by its actual rewritten edges rather
                // than summary Value/Kind/Safety, so fixed points can converge.
                var key = new System.Text.StringBuilder(export ? "export-shape:" : "invalidate-shape:");
                key.Append(prior.Id).Append(':').Append((int)shape.AuthorityMask);
                if (shape.Kind is V6BoundKind.List or V6BoundKind.Group or V6BoundKind.GroupedResult ||
                    shape.Kind == V6BoundKind.Binary && shape.Value.Kind == V6ValueKind.List)
                    Edges(shape.Children);
                Edges(shape.SelectionAlternatives);
                Edges(shape.ResultContributions);
                Edges(shape.PayloadShape is { } p ? [p] : null);
                Edges(shape.SelectedCarrier is { } s ? [s] : null);
                key.Append("|owners:");
                if (owners is not null)
                    foreach (var owner in owners)
                        key.Append(owner.Id).Append(',');
                return Intern(site, key.ToString(), shape with { }, null, prior.CarriesReference,
                    prior.Depth, owners, tuples).Shape;

                void Edges(IReadOnlyList<V6BoundNode>? nodes)
                {
                    key.Append('|');
                    if (nodes is null)
                        return;
                    work.Charge(shape.Span, nodes.Count);
                    foreach (var child in nodes)
                        key.Append(Projected(site, child).Id).Append(',');
                }
            });
        return Projected(site, mapped);
    }

    private V6BoundNode RefreshProof(V6BoundNode shape)
    {
        V6CarrierProof? proof = null;
        if (shape.SelectionAlternatives is { } alternatives)
            proof = V6CarrierProof.ForChoice(alternatives, shape.Span, V6CarrierProjection.Locator(shape), work);
        else if (shape.ResultContributions is { } contributions)
            proof = V6CarrierProof.Aggregate(contributions, shape.Span, work);
        else if (shape.PayloadShape is { } payload)
            proof = payload.CarrierProof;
        else if (shape.Kind == V6BoundKind.Group)
            proof = shape.Children[0].CarrierProof;
        else if (shape.Kind is V6BoundKind.List or V6BoundKind.GroupedResult)
            proof = V6CarrierProof.Aggregate(shape.Children, shape.Span, work);
        else if (shape.Kind == V6BoundKind.Binary && shape.Value.Kind == V6ValueKind.List)
        {
            var relation = V6CarrierProjection.AdditionShape(shape, shape.Children[0], shape.Children[1], work);
            var concat = relation?.SelectionAlternatives?.FirstOrDefault(node => node.Value.Kind == V6ValueKind.List) ?? relation;
            proof = concat?.CarrierProof ?? new(V6CarrierSafety.Unknown, shape.Span, V6CarrierProjection.Locator(shape), null);
        }
        return proof is null ? shape : shape with
        {
            Provenance = proof.Route is null && shape.LocatorRoute is { } route ? proof with { Route = route } : proof
        };
    }

    private State Complete(V6SemanticOperation op, State state, Witness[]? callResult = null, bool externalCall = false)
    {
        var node = op.Value;
        var span = node.Span;
        var value = needed[op.Id] ? callResult is { Length: > 0 } ? callResult :
            Evaluate(op, state) : null;
        if (node.Bind is { } bind && op.PersistentOperandId is int operand)
        {
            var rhs = Values(state, operand);
            work.Charge(span, rhs.Length);
            work.Reserve(span, rhs.Length * 4L);
            var assigned = new List<Fact>();
            foreach (var item in rhs)
            {
                // The executable witness decides the binding. A static
                // lexical source hint cannot replace a missing witness.
                if (item.Binding is { } source)
                    assigned.Add(InternFact(bind.Target, source.Storage, PushCeiling(source.Route, source),
                        source.Exact, source.Borrowed, source.Payload, source.Valid,
                        authorityMask: source.AuthorityMask, borrowFrame: source.BorrowFrame));
                else
                {
                    // Read wrappers carry the operation locator, not new storage.
                    var payload = item.Shape.PayloadShape is { } shape ? Projected(op.Id, shape) : item;
                    var detached = payload.Shape.Value.Kind is not (V6ValueKind.Unknown or V6ValueKind.Reference or V6ValueKind.Command) ||
                        payload.Shape.ScalarOnly || payload.Shape.SelectionAlternatives is not null;
                    assigned.Add(InternFact(bind.Target, new(bind.Target.EntityId, -op.Id - 1), null,
                        detached, false, payload, detached || payload.Shape.Value.Kind == V6ValueKind.Command,
                        authorityMask: payload.Shape.Value.Kind is V6ValueKind.Reference or V6ValueKind.Command ||
                            payload.Shape.Value.Kind == V6ValueKind.Unknown && !payload.Shape.ScalarOnly
                            ? payload.Shape.AuthorityMask : (V6Rights)1023));
                }
            }
            work.ReserveMap(span, state.Slots.Count);
            state = state with { Slots = state.Slots.SetItem(bind.Target.SymbolId,
                OrderedFacts(assigned, span)) };
        }
        else if (node.Kind == V6BoundKind.SelfBind)
            state = Invalidate(state, null, false);
        else if (node.Call is { } call)
        {
            if (externalCall || !graphs.ContainsKey(call.Callable.SymbolId))
            {
                // Host effects are opaque; do not erase known route ceilings.
                // Unknown closure writes add an alternative, not a forged grant.
                state = Invalidate(state, null, call.Explicit.Any(value => value.Value.Kind == V6ValueKind.Command));
            }
            else
            {
                // Source signature effects are applied to the actual authority
                // (including a ROW owner), never to an ordinal's lexical name.
                var mutations = new HashSet<V6StorageIdentity>();
                var unknown = false;
                foreach (var argument in Arguments(op))
                {
                    if (!Mutates(argument.Parameter))
                        continue;
                    var authority = Authority(state, argument.Id, Values(state, argument.Id));
                    work.Charge(span, authority.Length);
                    unknown |= authority.Length == 0 || authority.Any(fact => !fact.Exact);
                    foreach (var fact in authority)
                        mutations.Add(fact.Storage);
                }
                if (unknown || mutations.Count != 0)
                    state = Invalidate(state, unknown ? null : mutations, false);
            }
        }

        var values = state.Values;
        work.Charge(span, op.Inputs.Count);
        work.ReserveMap(span, values.Count, op.Inputs.Count + 1);
        foreach (var child in op.Inputs)
            if (op.Execution != V6ExecutionShape.Sequence || plan[child].Execution != V6ExecutionShape.Contribution)
                values = values.Remove(child);
        if (op.Execution == V6ExecutionShape.Frame && bodyEmits.TryGetValue(op.Id, out var emits))
        {
            work.Charge(span, emits.Length);
            work.ReserveMap(span, values.Count, emits.Length);
            foreach (var emit in emits)
                values = values.Remove(emit);
        }
        if (value is { Length: > 0 })
            values = values.SetItem(op.Id, value);
        return ReferenceEquals(values, state.Values) ? state : state with { Values = values };
    }

    private Fact Invalid(Fact fact)
    {
        if (!fact.Valid)
            return fact;
        var payload = Opaque(-1, new(V6ValueKind.Unknown), sourceSpan, fact.Route, "invalidated", fact.AuthorityMask);
        return InternFact(fact.Route, fact.Storage, fact.Alias, fact.Exact, fact.Borrowed,
            payload, false, fact.HostDirect, fact.AuthorityMask, fact.BorrowFrame);
    }

    private State Invalidate(State state, HashSet<V6StorageIdentity>? storage, bool mayRebind)
    {
        var slots = state.Slots;
        var mutated = state.MutatedHosts;
        var updatedValues = new Dictionary<int, Witness>();
        var updatedFacts = new Dictionary<int, Fact>();
        if (storage is not null)
            foreach (var entity in storage)
            {
                work.Charge(sourceSpan);
                if (entity.Version == 0)
                    mutated = mutated.Add(entity.Entity);
            }
        foreach (var pair in state.Slots)
        {
            work.Charge(sourceSpan, pair.Value.Length + 1);
            work.Reserve(sourceSpan, pair.Value.Length * 3L);
            var updated = pair.Value.Select(UpdateFact).DistinctBy(fact => fact.Id).OrderBy(fact => fact.Id).ToArray();
            if (mayRebind && !fixedSlots.Contains(pair.Key))
                updated = Merge(updated, new[] { UnknownEntry(routes[pair.Key]) }, static fact => fact.Id);
            if (!Same(pair.Value, updated, static fact => fact.Id))
            {
                work.ReserveMap(sourceSpan, slots.Count);
                slots = slots.SetItem(pair.Key, updated);
            }
        }
        var values = state.Values;
        foreach (var pair in state.Values)
        {
            work.Charge(sourceSpan, pair.Value.Length + 1);
            work.Reserve(sourceSpan, pair.Value.Length * 3L);
            var updated = pair.Value.Select(UpdateValue).DistinctBy(value => value.Id).OrderBy(value => value.Id).ToArray();
            if (!Same(pair.Value, updated, static value => value.Id))
            {
                work.ReserveMap(sourceSpan, values.Count);
                values = values.SetItem(pair.Key, updated);
            }
        }
        var formals = state.Formals;
        foreach (var pair in state.Formals)
        {
            work.Charge(sourceSpan, pair.Value.Authority.Length + 1);
            work.Charge(sourceSpan, pair.Value.Values.Length);
            work.Reserve(sourceSpan, (pair.Value.Authority.Length + (long)pair.Value.Values.Length) * 3);
            var authority = pair.Value.Authority.Select(UpdateFact)
                .DistinctBy(fact => fact.Id).OrderBy(fact => fact.Id).ToArray();
            var supplied = pair.Value.Values.Select(UpdateValue)
                .DistinctBy(value => value.Id).OrderBy(value => value.Id).ToArray();
            if (!Same(pair.Value.Authority, authority, static fact => fact.Id) ||
                !Same(pair.Value.Values, supplied, static value => value.Id))
            {
                work.ReserveMap(sourceSpan, formals.Count);
                formals = formals.SetItem(pair.Key, pair.Value with { Authority = authority, Values = supplied });
            }
        }
        work.ReserveMap(sourceSpan, state.Mutations.Count, storage?.Count ?? 0);
        return state with { Slots = slots, Values = values, MutatedHosts = mutated, Formals = formals,
            UnknownHost = state.UnknownHost || storage is null,
            Mutations = storage is null ? state.Mutations : state.Mutations.Union(storage),
            UnknownMutation = state.UnknownMutation || storage is null,
            UnknownRebind = state.UnknownRebind || mayRebind };

        bool Affected(Fact fact) => storage is null || storage.Contains(fact.Storage);
        Witness UpdateValue(Witness value)
        {
            if (updatedValues.TryGetValue(value.Id, out var known))
                return known;
            work.Reserve(value.Shape.Span, 2);
            var updated = RewriteCarrier(-1, value, export: false, Affected);
            updatedValues.Add(value.Id, updated);
            return updated;
        }
        Fact UpdateFact(Fact fact)
        {
            if (updatedFacts.TryGetValue(fact.Id, out var known))
                return known;
            work.Reserve(sourceSpan, 2);
            var updated = Affected(fact) ? Invalid(fact) : fact;
            if (ReferenceEquals(updated, fact) && fact.Valid && fact.Payload.CarriesReference)
            {
                var payload = UpdateValue(fact.Payload);
                if (!ReferenceEquals(payload, fact.Payload))
                    updated = InternFact(fact.Route, fact.Storage, fact.Alias, fact.Exact, fact.Borrowed,
                        payload, true, fact.HostDirect, fact.AuthorityMask, fact.BorrowFrame);
            }
            updatedFacts.Add(fact.Id, updated);
            return updated;
        }
    }

    private Result Observe()
    {
        var escapes = new Dictionary<int, V6CarrierProof>();
        var bindings = new Dictionary<int, List<V6EvaluatedBind>>();
        var captureSets = new Dictionary<int, List<V6CaptureBinding>>();
        var persistenceSets = new Dictionary<int, List<V6InvocationPersistence>>();
        var contributionSets = new Dictionary<int, Dictionary<int, V6CarrierProof>>();
        var captureKeys = new HashSet<(int Root, int Site, int Template, int Fact)>();
        var direct = new List<V6CaptureBinding>();
        var deferredCalls = new Dictionary<int, (bool AllNonCallable, V6BindFailure? NonCallableFailure)>();
        V6BindFailure? rejected = null;
        work.Charge(sourceSpan, contexts.Count);
        work.Reserve(sourceSpan, contexts.Count * 3L);
        if (contexts.Count > 1)
            work.ChargeProduct(sourceSpan, contexts.Count, System.Numerics.BitOperations.Log2((uint)contexts.Count) + 1);
        foreach (var context in contexts.Values
            .OrderBy(value => value.Root)
            .ThenBy(value => value.Site)
            .ThenBy(value => value.Graph.Summary?.DeclarationId ?? -1))
        {
            work.Charge(sourceSpan, context.Inputs.Count);
            work.Reserve(sourceSpan, context.Inputs.Count * 3L);
            if (context.Inputs.Count > 1)
                work.ChargeProduct(sourceSpan, context.Inputs.Count, System.Numerics.BitOperations.Log2((uint)context.Inputs.Count) + 1);
            foreach (var entry in context.Inputs.OrderBy(pair => pair.Key))
            {
                var op = plan[context.Graph.Steps[entry.Key].Operation];
                var state = entry.Value;
                work.Charge(op.Value.Span);
                // Validate only the converged incoming state, never a
                // provisional pass of a recursive or repeat summary.
                if (op.Selection is { } selection)
                {
                    try { _ = EvaluateSelection(op, selection, state, validate: true); }
                    catch (V6BindFailure failure) when (failure.Diagnostic.Code is "E_INDEX" or "E_TYPE" or "E_NULL")
                    {
                        var at = failure.Diagnostic.Location.Span!.Value.Start.ByteOffset;
                        var before = rejected is null ? (long?)null : rejected.Diagnostic.Location.Span!.Value.Start.ByteOffset;
                        if (before is null || at < before.Value || at == before.Value &&
                            StringComparer.Ordinal.Compare(failure.Diagnostic.Code, rejected!.Diagnostic.Code) < 0)
                            rejected = failure;
                    }
                }
                if (op.Value.Operator == "EQ" && op.Inputs.Count == 2)
                {
                    var left = Values(state, op.Inputs[0]);
                    var right = Values(state, op.Inputs[1]);
                    work.Charge(op.Value.Span, left.Length + right.Length);
                    // Reject only an inevitably noncomparable operand. A
                    // mixed or unresolved dynamic selection is not a proof.
                    // Preserve the earlier null-consumption diagnostic gate.
                    if (!left.All(value => value.Shape.Value.Kind == V6ValueKind.Null) &&
                        !right.All(value => value.Shape.Value.Kind == V6ValueKind.Null) &&
                        (KnownCommand(left) || KnownCommand(right)))
                        rejected = Earlier(rejected, work.Error("binder", "E_TYPE", "Commands cannot be compared.",
                            op.Value.OperatorSpan ?? op.Value.Span));

                    bool KnownCommand(Witness[] values) => values.Length != 0 &&
                        values.All(value => V6EqualityTypes.ContainsCommand(value.Shape, work, inspectReferences: true));
                }
                if (V6Arithmetic.IsOperator(op.Value.Operator) && op.Inputs.Count is 1 or 2)
                {
                    try { _ = EvaluateArithmetic(op, state, validate: true); }
                    catch (V6BindFailure failure) when (V6Arithmetic.IsDiagnostic(failure.Diagnostic.Code))
                    {
                        rejected = Earlier(rejected, failure);
                    }
                }
                if (context.Graph.Steps[entry.Key].Kind == StepKind.Branch && op.Inputs.Count == 2)
                {
                    var conditionSpan = op.Value.OperatorSpan ?? op.Value.Span;
                    var candidates = SummarizeScalars(Values(state, op.Inputs[0]), conditionSpan, unwrapList: false);
                    V6BindFailure? conditionFailure = null;
                    var valid = false;
                    foreach (var candidate in candidates)
                    {
                        try
                        {
                            V6Arithmetic.ValidateCondition(candidate, conditionSpan, work);
                            valid = true;
                        }
                        catch (V6BindFailure failure) when (V6Arithmetic.IsDiagnostic(failure.Diagnostic.Code))
                        {
                            conditionFailure = Earlier(conditionFailure, failure);
                        }
                    }
                    if (!valid && conditionFailure is not null)
                        rejected = Earlier(rejected, conditionFailure);
                }
                if (context.Graph.Steps[entry.Key].Kind == StepKind.Operation && op.Value.Call is not null)
                {
                    if (op.Value.DeferredCallFailure is not null)
                    {
                        var selectionFailure = SelectionNonCallable(op, state);
                        var prior = deferredCalls.TryGetValue(op.Id, out var existing)
                            ? existing : (AllNonCallable: true, NonCallableFailure: (V6BindFailure?)null);
                        deferredCalls[op.Id] = selectionFailure is not null
                            ? (prior.AllNonCallable, Earlier(prior.NonCallableFailure, selectionFailure))
                            : (false, prior.NonCallableFailure);
                    }
                    else if (ResolveCallTargets(op, state).Failure is { } callFailure)
                        rejected = Earlier(rejected, callFailure);
                }
                if (op.PersistentOperandId is int operand && op.Escape is not null)
                {
                    var operands = Values(state, operand);
                    if (op.Value.Bind is not null)
                    {
                        work.Charge(op.Value.Span, operands.Length);
                        work.Reserve(op.Value.Span, 8L * operands.Length + 2);
                        if (!bindings.TryGetValue(op.Id, out var observedBindings))
                            bindings.Add(op.Id, observedBindings = []);
                        foreach (var item in operands)
                        {
                            var fact = item.Binding;
                            observedBindings.Add(new(context.Root, context.Site, operand, fact?.Route,
                                fact?.Storage.Entity, fact?.Storage.Version, fact?.Alias?.Value,
                                fact?.AuthorityMask ?? item.Shape.AuthorityMask, fact?.BorrowFrame,
                                fact is null ? item.CarriesReference : !fact.Exact));
                        }
                    }
                    var proof = Choice(operand, operands, plan[operand].Value.Span,
                        V6CarrierProjection.Locator(plan[operand].Value)).Shape.CarrierProof;
                    if (context.Root < 0)
                        AddProof(escapes, op.Id, proof);
                    else
                    {
                        if (!persistenceSets.TryGetValue(context.Root, out var persistent))
                            persistenceSets.Add(context.Root, persistent = []);
                        work.Charge(op.Value.Span);
                        work.Reserve(op.Value.Span, 5);
                        persistent.Add(new(context.Site, op.Id, operand, proof));
                        if (context.Site == context.Root && op.Execution == V6ExecutionShape.Contribution &&
                            context.Graph.ResultSites.Contains(op.Id))
                        {
                            if (!contributionSets.TryGetValue(context.Root, out var contributions))
                                contributionSets.Add(context.Root, contributions = []);
                            AddProof(contributions, op.Id, proof);
                        }
                    }
                }
                if (op.Execution == V6ExecutionShape.CallableBody)
                    continue;
                if (op.Value.Bind is { } bindOp)
                {
                    // Rebinding a lexical slot checks Bind permission on the target
                    // slot itself, never inheriting source ceilings from its prior occupant.
                    var slotDefault = Default(bindOp.Target);
                    var slotRequest = op.Permission is { } perm && slotDefault.Borrowed && !perm.Borrowed
                        ? perm with { Borrowed = true } : op.Permission;
                    if (context.Root < 0)
                    {
                        if (slotRequest is not null && !SameRequest(op.Permission, slotRequest) &&
                            captureKeys.Add((context.Root, context.Site, op.Id, -1)))
                        {
                            work.Reserve(op.Value.Span, 6);
                            direct.Add(new V6CaptureBinding(op.Id, bindOp.Target, V6ValueKind.Unknown, null,
                                !slotDefault.Exact, slotRequest)
                            {
                                InvocationOperationId = context.Site,
                                StorageVersion = slotDefault.Storage.Version,
                                StorageEntityId = slotDefault.Storage.Entity
                            });
                        }
                    }
                    else if (context.Graph.Owner >= 0 &&
                        !Inside(bindOp.Target.ScopeId, context.Graph.Owner) &&
                        captureKeys.Add((context.Root, context.Site, op.Id, -1)))
                    {
                        work.Reserve(op.Value.Span, 6);
                        var binding = new V6CaptureBinding(op.Id, bindOp.Target, V6ValueKind.Unknown, null,
                            !slotDefault.Exact, slotRequest)
                        {
                            InvocationOperationId = context.Site,
                            StorageVersion = slotDefault.Storage.Version,
                            StorageEntityId = slotDefault.Storage.Entity
                        };
                        if (!captureSets.TryGetValue(context.Root, out var captures))
                            captureSets.Add(context.Root, captures = []);
                        captures.Add(binding);
                    }
                    continue;
                }
                var route = op.Permission?.Route ?? op.Place?.Route;
                var deferred = op.Permission is null && op.Value.Required != V6Rights.None;
                if (route is null && !op.Value.EvaluatedReferenceInput && !deferred)
                    continue;
                var actual = OperationFacts(op, state, route);
                work.Charge(op.Value.Span, actual.Length);
                var directAt = context.Root < 0 ? new List<V6CaptureBinding>() : null;
                var changedRequest = false;
                foreach (var fact in actual)
                {
                    var lexical = context.Graph.Owner >= 0 && !Inside(fact.Route.ScopeId, context.Graph.Owner) ||
                        op.Value.Ordinal is not null && state.Formals.ContainsKey(op.Value.Ordinal.Value);
                    if (context.Root >= 0 && !lexical && fact.Alias is null && !op.Value.EvaluatedReferenceInput && !deferred)
                        continue;
                    work.Reserve(op.Value.Span, 2);
                    if (!captureKeys.Add((context.Root, context.Site, op.Id, fact.Id)))
                        continue;
                    var request = op.Permission;
                    if (request is null && (deferred ||
                        op.Value.EvaluatedReferenceInput && op.Value.Kind == V6BoundKind.Read))
                        request = new(fact.Route, op.Value.Requested == V6Rights.None ? V6Rights.Read : op.Value.Requested,
                            op.Value.Required == V6Rights.None ? V6Rights.Read : op.Value.Required,
                            op.Value.OperatorSpan ?? op.Value.Span, Borrowed: fact.Borrowed);
                    if (request is null && op.Value.Kind == V6BoundKind.Reference && !op.Value.IsBindingTarget &&
                        (context.Root >= 0 || fact.Alias is not null))
                        request = new(fact.Route, V6Rights.Access, V6Rights.Access, op.Value.OperandSpan ?? op.Value.Span,
                            Borrowed: op.Value.Borrowed);
                    if (request is not null)
                    {
                        var tuples = request.Required.HasFlag(V6Rights.Row)
                            ? EvaluatedTuples(op, state, fact)
                            : (Single: request.Tuple, Alternatives: request.TupleAlternatives, HasUnknown: request.HasUnknownTuple);
                        request = request with
                        {
                            Route = fact.Route, SourceCeilings = fact.Alias?.Value,
                            Borrowed = request.Borrowed || fact.Borrowed,
                            AuthorityMask = fact.AuthorityMask,
                            Tuple = tuples.Single,
                            TupleAlternatives = tuples.Alternatives,
                            HasUnknownTuple = tuples.HasUnknown
                        };
                    }
                    work.Reserve(op.Value.Span, 6);
                    var binding = new V6CaptureBinding(op.Id, fact.Route, fact.Payload.Shape.Value.Kind, fact.Alias?.Value,
                        !fact.Exact || actual.Length > 1, request)
                    {
                        InvocationOperationId = context.Site, StorageVersion = fact.Storage.Version,
                        StorageEntityId = fact.Storage.Entity
                    };
                    work.Charge(op.Value.Span);
                    if (context.Root < 0)
                    {
                        // A call can rebind an outer slot. Its subsequent
                        // ordinary request must also see the returned ceilings.
                        if (request is not null)
                        {
                            directAt!.Add(binding);
                            changedRequest |= !SameRequest(op.Permission, request);
                        }
                    }
                    else
                    {
                        if (!captureSets.TryGetValue(context.Root, out var captures))
                            captureSets.Add(context.Root, captures = []);
                        captures.Add(binding);
                    }
                }
                if (changedRequest)
                {
                    work.Charge(op.Value.Span, directAt!.Count);
                    work.Reserve(op.Value.Span, directAt.Count);
                    direct.AddRange(directAt);
                }
            }
        }

        foreach (var op in plan)
        {
            if (op.Value.DeferredCallFailure is not { } deferredFailure)
                continue;
            work.Charge(op.Value.Span);
            if (deferredCalls.TryGetValue(op.Id, out var status) &&
                status.AllNonCallable && status.NonCallableFailure is { } nonCallable)
                rejected = Earlier(rejected, nonCallable);
            else
                rejected = Earlier(rejected, deferredFailure);
        }

        if (rejected is not null)
            throw rejected;
        var rootInvocations = new Dictionary<int, List<Context>>();
        foreach (var context in contexts.Values)
        {
            if (context.Root < 0 || context.Site != context.Root || context.Graph.Summary is null)
                continue;
            work.Charge(sourceSpan);
            if (!rootInvocations.TryGetValue(context.Root, out var list))
                rootInvocations.Add(context.Root, list = []);
            list.Add(context);
        }
        var invocations = new List<V6InvocationCaptures>();
        foreach (var op in plan)
        {
            work.Charge(op.Value.Span);
            if (op.Value.Call is not { } call)
                continue;
            if (!rootInvocations.TryGetValue(op.Id, out var invoked) || invoked.Count == 0)
                continue;
            if (invoked.Count > 1)
                invoked.Sort((a, b) => a.Graph.Summary!.DeclarationId.CompareTo(b.Graph.Summary!.DeclarationId));
            var primary = invoked.Count == 1
                ? invoked[0].Graph.Summary!
                : invoked.FirstOrDefault(c => c.Graph.Summary!.SymbolId == call.Callable.SymbolId)?.Graph.Summary
                    ?? invoked[0].Graph.Summary!;
            var resultOps = invoked.Count == 1
                ? primary.ResultOperations
                : invoked.SelectMany(c => c.Graph.Summary!.ResultOperations).Distinct().Order().ToArray();
            var captures = captureSets.GetValueOrDefault(op.Id) ?? [];
            var persistence = persistenceSets.GetValueOrDefault(op.Id) ?? [];
            var observed = contributionSets.GetValueOrDefault(op.Id);
            work.Charge(op.Value.Span, captures.Count + persistence.Count + resultOps.Count);
            work.Reserve(op.Value.Span, 3L * captures.Count + 2L * persistence.Count +
                4L * resultOps.Count + 8);
            if (captures.Count > 1)
                work.ChargeProduct(op.Value.Span, captures.Count, System.Numerics.BitOperations.Log2((uint)captures.Count) + 1);
            var contributions = resultOps.Select(id =>
                new V6InvocationContribution(id, observed?.GetValueOrDefault(id) ??
                    plan[id].Escape ?? plan[plan[id].PersistentOperandId!.Value].Value.CarrierProof)).ToArray();
            var safe = !externalInvocations.Contains(op.Id) &&
                invoked.All(invocation => invocation.Exit is not null) &&
                contributions.All(value => value.Carrier.Safety == V6CarrierSafety.KnownSafe);
            invocations.Add(new(op.Id, primary.DeclarationId,
                captures.OrderBy(value => value.Permission?.Span.Start.ByteOffset ?? plan[value.TemplateOperationId].Value.Span.Start.ByteOffset)
                    .ThenBy(value => value.InvocationOperationId).ThenBy(value => value.TemplateOperationId).ToArray(),
                contributions, safe)
            { Persistence = persistence.ToArray() });
        }
        work.Charge(sourceSpan, direct.Count);
        work.Reserve(sourceSpan, direct.Count * 2L);
        if (direct.Count > 1)
            work.ChargeProduct(sourceSpan, direct.Count, System.Numerics.BitOperations.Log2((uint)direct.Count) + 1);
        return new(invocations, escapes, direct.OrderBy(value => value.TemplateOperationId).ToArray(), bindings);
    }

    private (IReadOnlyList<long>? Single, IReadOnlyList<IReadOnlyList<long>>? Alternatives, bool HasUnknown)
        EvaluatedTuples(V6SemanticOperation op, State state, Fact fact)
    {
        if (op.Selection is not { } selection)
            return (null, null, false);
        var collected = new List<long[]>();
        var hasUnknown = false;
        var overflow = false;
        foreach (var witness in EvaluateSelection(op, selection, state, validate: false))
        {
            if (witness.LocatorAuthority is not { } owners)
                continue;
            work.Charge(op.Value.Span, owners.Length);
            if (!owners.Any(owner => owner.Id == fact.Id))
                continue;
            if (witness.Tuples is not { Length: > 0 } knownTuples)
            {
                hasUnknown = true;
                continue;
            }
            if (overflow)
                continue;
            work.Charge(op.Value.Span, knownTuples.Length);
            foreach (var known in knownTuples)
            {
                var exists = false;
                foreach (var existing in collected)
                {
                    work.Charge(op.Value.Span, known.Length);
                    if (CompareTuples(existing, known) == 0)
                    {
                        exists = true;
                        break;
                    }
                }
                if (exists)
                    continue;
                if (collected.Count >= MaxTrackedTuples)
                {
                    overflow = true;
                    hasUnknown = true;
                    break;
                }
                work.Reserve(op.Value.Span, known.Length + 1L);
                collected.Add(known);
            }
        }
        if (overflow || collected.Count == 0)
            return (null, null, hasUnknown);
        if (collected.Count == 1 && !hasUnknown)
            return (collected[0], null, false);
        var normalized = NormalizeTuples(collected, op.Value.Span);
        return (null, normalized, hasUnknown);
    }

    private bool SameRequest(V6PermissionRequest? original, V6PermissionRequest actual)
    {
        if (original is null || !SameRoute(original.Route, actual.Route) ||
            original.Borrowed != actual.Borrowed || original.Requested != actual.Requested ||
            original.Required != actual.Required || original.ReceiverRebind != actual.ReceiverRebind ||
            original.AuthorityMask != actual.AuthorityMask || original.Tuple?.Count != actual.Tuple?.Count ||
            original.HasUnknownTuple != actual.HasUnknownTuple ||
            original.TupleAlternatives?.Count != actual.TupleAlternatives?.Count)
            return false;
        if (original.Tuple is { } tuple)
        {
            work.Charge(actual.Span, tuple.Count);
            if (!tuple.SequenceEqual(actual.Tuple!))
                return false;
        }
        if (original.TupleAlternatives is { } alternatives)
        {
            work.Charge(actual.Span, alternatives.Count);
            for (var i = 0; i < alternatives.Count; i++)
            {
                work.Charge(actual.Span, alternatives[i].Count);
                if (!alternatives[i].SequenceEqual(actual.TupleAlternatives![i]))
                    return false;
            }
        }
        var left = original.SourceCeilings;
        var right = actual.SourceCeilings;
        while (!ReferenceEquals(left, right))
        {
            work.Charge(actual.Span);
            if (left is null || right is null || !SameRoute(left.Route, right.Route) ||
                left.Entity != right.Entity || left.Mask != right.Mask)
                return false;
            left = left.Previous;
            right = right.Previous;
        }
        return true;
    }

    private void AddProof(Dictionary<int, V6CarrierProof> proofs, int id, V6CarrierProof proof)
    {
        work.Charge(plan[id].Value.Span);
        if (!proofs.TryGetValue(id, out var old))
        {
            work.Reserve(plan[id].Value.Span, 3);
            proofs.Add(id, proof);
        }
        else if (old.Safety != proof.Safety)
            proofs[id] = new(V6CarrierSafety.Unknown, plan[id].Value.Span,
                old.Route?.SymbolId == proof.Route?.SymbolId ? old.Route : null, null);
        else if (proof.Witness.Start.ByteOffset < old.Witness.Start.ByteOffset)
            proofs[id] = proof;
    }
}
