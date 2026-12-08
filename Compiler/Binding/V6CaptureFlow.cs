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
        IReadOnlyList<V6CaptureBinding> DirectPermissions);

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
    private readonly Dictionary<(int Root, int Site), Context> contexts = [];
    private readonly Queue<(Context Context, int Pc)> queue = [];
    private readonly HashSet<(Context Context, int Pc)> scheduled = [];
    private readonly bool[] needed;
    private readonly Dictionary<int, int[]> bodyEmits = [];

    // Identity is an abstract allocation site, not a runtime generation.
    // Alias ceilings are interned, with repeated intersections idempotent.
    private sealed record Ceiling(int Id, V6RouteCeiling Value, Ceiling? Previous);
    private sealed record Fact(int Id, V6Route Route, V6StorageIdentity Storage,
        Ceiling? Alias, bool Exact, bool Borrowed, Witness Payload, bool Valid, bool HostDirect);
    private sealed record Witness(int Id, V6BoundNode Shape, Fact? Binding, bool CarriesReference, int Depth = 0);
    // VALUE payload and REF/ROW authority are distinct. A row's authority
    // names its owner; its snapshot is the selected element, not that owner.
    private sealed record Formal(V6ArgumentMode Mode, Witness[] Values, Fact[] Authority);
    private readonly record struct FactKey(string Slot, V6StorageIdentity Storage, int Alias,
        bool Exact, bool Borrowed, int Payload, bool Valid, bool HostDirect);
    private readonly record struct ProjectedKey(int Site, V6BoundValue Value, V6CarrierSafety Safety,
        SourceSpan Span, string? ProofRoute, string? Locator, string? Frame);
    private readonly Dictionary<FactKey, Fact> facts = [];
    private readonly Dictionary<(string Slot, int Previous, V6StorageIdentity Storage), Ceiling> ceilings = [];
    private readonly Dictionary<string, Fact> defaults = new(StringComparer.Ordinal);
    private readonly Dictionary<(int Site, string Key), Witness> witnesses = [];
    private readonly Dictionary<V6BoundNode, Witness> byNode = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<ProjectedKey, Witness> projected = [];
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
    private sealed record Graph(int Root, int Owner, Step[] Steps, bool[] Retain, V6CallableSummary? Summary, bool Pure);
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
        if (summaries.Count == 0)
            return new([], new Dictionary<int, V6CarrierProof>(), []);
        return new V6CaptureFlow(plan, summaries, declarations, hostBindings, work).Solve();
    }

    private V6CaptureFlow(IReadOnlyList<V6SemanticOperation> plan,
        IReadOnlyList<V6CallableSummary> summaries, V6DeclarationResult declarations,
        IReadOnlyList<V6HostBinding> hostBindings, V6BindingWork work)
    {
        this.plan = plan;
        this.work = work;
        sourceSpan = plan[^1].Value.Span;
        var byPath = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var scope in declarations.Scopes)
        {
            work.Charge(scope.Span ?? sourceSpan);
            parents.Add(scope.ScopeId, scope.ParentScopeId);
            if (scope.Span is { } span)
                bodyScopes.TryAdd(span, scope.ScopeId);
            foreach (var symbol in scope.Symbols)
            {
                work.ChargeLength(sourceSpan, symbol.SymbolId.Length);
                routes.Add(symbol.SymbolId, new(scope.ScopeId, symbol.SymbolId,
                    symbol.EntityId ?? symbol.SymbolId, symbol.Path));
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
        }
        work.Charge(sourceSpan, plan.Count);
        needed = new bool[plan.Count];
        foreach (var op in plan)
        {
            work.Charge(op.Value.Span);
            if (op.Place is { } place)
                routes.TryAdd(place.Route.SymbolId, place.Route);
            if (op.Permission is { } request)
                routes.TryAdd(request.Route.SymbolId, request.Route);
            if (op.Execution == V6ExecutionShape.Frame && op.Inputs.Count == 1)
            {
                var emits = FrameEmits(op.Inputs[0]);
                bodyEmits.Add(op.Id, emits);
                foreach (var emit in emits)
                    needed[emit] = true;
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
            fixedSlots.Add(summary.SymbolId);
            needed[body.Id] = true;
            graphs.Add(summary.SymbolId, Compile(body.Id, owner, summary));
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
        var pure = summary is not null &&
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
            retain[pc] |= op.Permission is not null || op.Place is not null ||
                op.Selection is not null || op.PersistentOperandId is not null ||
                op.Execution == V6ExecutionShape.Invocation;
            if (step.Alternate >= 0 && step.Alternate < retain.Length)
                retain[step.Alternate] = true;
        }
        return new(root, owner, steps.ToArray(), retain, summary, pure);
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
        // A ROW request is on its locator even when the selected payload is a
        // scalar or an opaque Reference. Never use that payload as the owner.
        if (node.Request?.Required.HasFlag(V6Rights.Row) == true &&
            (node.LocatorRoute ?? node.Route) is { } locator)
            return Get(state, locator);
        work.Charge(node.Span, values.Length);
        var bindings = values.Where(value => value.Binding is not null).Select(value => value.Binding!)
            .DistinctBy(fact => fact.Id).OrderBy(fact => fact.Id).ToArray();
        if (bindings.Length == 0 && (node.LocatorRoute ?? node.Route) is { } route)
            return Get(state, route);
        return bindings;
    }

    private ImmutableDictionary<int, Formal> Formals(V6SemanticOperation op, State state)
    {
        var formals = State.Empty.Formals;
        foreach (var argument in Arguments(op))
        {
            var values = Values(state, argument.Id);
            var parameter = argument.Parameter;
            work.Charge(op.Value.Span, values.Length + 1);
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

    private Fact[] OperationFacts(V6SemanticOperation op, State state, V6Route route)
    {
        var ordinal = op.Value.Ordinal ?? (route.SymbolId.EndsWith(":receiver", StringComparison.Ordinal) ? 0 : -1);
        if (ordinal >= 0 && state.Formals.TryGetValue(ordinal, out var formal) && formal.Authority.Length != 0)
            return formal.Authority;
        if (op.Selection is { } selection)
        {
            var basis = Values(state, selection.BaseId);
            work.Charge(op.Value.Span, basis.Length);
            var evaluated = basis.Where(value => value.Binding?.Route.SymbolId == route.SymbolId)
                .Select(value => value.Binding!).DistinctBy(fact => fact.Id).OrderBy(fact => fact.Id).ToArray();
            if (evaluated.Length != 0 && basis.All(value => value.Binding?.Route.SymbolId == route.SymbolId))
                return evaluated;
        }
        return Get(state, route);
    }

    private Context ContextFor(int root, int site, Graph graph)
    {
        if (!contexts.TryGetValue((root, site), out var context))
        {
            work.Charge(sourceSpan);
            contexts.Add((root, site), context = new(root, site, graph));
        }
        return context;
    }

    private void Schedule(Context context, int pc)
    {
        work.Charge(sourceSpan);
        if (scheduled.Add((context, pc)))
            queue.Enqueue((context, pc));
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
                    // Source checking covers both syntactically possible arms.
                    // Never turn a temporary scalar fold into a reachability oracle.
                    Send(context, pc + 1, state);
                    Send(context, step.Alternate, state);
                    break;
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
                    if (op.Value.Call is { } call && graphs.TryGetValue(call.Callable.SymbolId, out var target))
                    {
                        var callee = ContextFor(context.Root < 0 ? op.Id : context.Root, op.Id, target);
                        work.Charge(op.Value.Span);
                        callee.Waiters.Add((context, pc));
                        var entry = DropScope(state, target.Owner) with
                        {
                            Values = State.Empty.Values, Repeat = State.Empty.Repeat,
                            Formals = Formals(op, state), Mutations = State.Empty.Mutations,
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
                slots = slots.Remove(pair.Key);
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
                slots = slots.SetItem(pair.Key, pair.Value);
        }
        return caller with { Slots = slots, MutatedHosts = caller.MutatedHosts.Union(exit.MutatedHosts),
            UnknownHost = caller.UnknownHost || exit.UnknownHost };
    }

    private State Join(State left, State right)
    {
        if (ReferenceEquals(left, right))
            return left;
        var slots = left.Slots;
        work.Charge(sourceSpan, left.Slots.Count + right.Slots.Count);
        foreach (var key in left.Slots.Keys.Concat(right.Slots.Keys).Distinct(StringComparer.Ordinal))
        {
            var route = routes[key];
            var merged = Merge(Get(left, route), Get(right, route), static fact => fact.Id);
            if (!left.Slots.TryGetValue(key, out var old) || !Same(old, merged, static fact => fact.Id))
                slots = slots.SetItem(key, merged);
        }
        var values = left.Values;
        work.Charge(sourceSpan, right.Values.Count);
        foreach (var pair in right.Values)
        {
            var old = left.Values.GetValueOrDefault(pair.Key);
            var merged = old is null ? pair.Value : Merge(old, pair.Value, static value => value.Id);
            if (old is null || !Same(old, merged, static value => value.Id))
                values = values.SetItem(pair.Key, merged);
        }
        work.Charge(sourceSpan, right.Repeat.Count + right.MutatedHosts.Count);
        var repeat = left.Repeat.Union(right.Repeat);
        var mutated = left.MutatedHosts.Union(right.MutatedHosts);
        var unknown = left.UnknownHost || right.UnknownHost;
        var formals = left.Formals;
        work.Charge(sourceSpan, right.Formals.Count);
        foreach (var pair in right.Formals)
        {
            if (!formals.TryGetValue(pair.Key, out var old))
            {
                formals = formals.Add(pair.Key, pair.Value);
                continue;
            }
            var supplied = Merge(old.Values, pair.Value.Values, static value => value.Id);
            var authority = Merge(old.Authority, pair.Value.Authority, static fact => fact.Id);
            if (!ReferenceEquals(supplied, old.Values) || !ReferenceEquals(authority, old.Authority))
                formals = formals.SetItem(pair.Key, old with { Values = supplied, Authority = authority });
        }
        work.Charge(sourceSpan, right.Mutations.Count);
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

    private static bool Same<T>(T[] left, T[] right, Func<T, int> id)
    {
        if (left.Length != right.Length)
            return false;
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
        if (state.UnknownHost && fact.HostDirect || state.MutatedHosts.Contains(fact.Storage.Entity))
            fact = Invalid(fact);
        return [fact];
    }

    private Fact Default(V6Route route)
    {
        if (defaults.TryGetValue(route.SymbolId, out var fact))
            return fact;
        work.ChargeLength(sourceSpan, route.SymbolId.Length);
        hosts.TryGetValue(route.SymbolId, out var host);
        var payload = host is not null
            ? Static(V6CarrierProjection.Snapshot(host.Value, sourceSpan, route, work))
            : Opaque(-1, new(V6ValueKind.Unknown), sourceSpan, route, "entry");
        fact = InternFact(route, new(route.EntityId, 0), null, fixedSlots.Contains(route.SymbolId),
            host?.Borrowed == true, payload, host is not null, host is not null);
        defaults.Add(route.SymbolId, fact);
        return fact;
    }

    private Fact InternFact(V6Route route, V6StorageIdentity storage, Ceiling? alias,
        bool exact, bool borrowed, Witness payload, bool valid, bool hostDirect = false)
    {
        work.ChargeLength(sourceSpan, route.SymbolId.Length + storage.Entity.Length);
        var key = new FactKey(route.SymbolId, storage, alias?.Id ?? -1, exact, borrowed, payload.Id, valid, hostDirect);
        if (!facts.TryGetValue(key, out var fact))
            facts.Add(key, fact = new(facts.Count, route, storage, alias, exact, borrowed, payload, valid, hostDirect));
        return fact;
    }

    private Ceiling PushCeiling(V6Route route, Fact source)
    {
        for (var existing = source.Alias; existing is not null; existing = existing.Previous)
        {
            work.ChargeLength(sourceSpan, existing.Value.Route.SymbolId.Length);
            if (existing.Value.Route.SymbolId == route.SymbolId)
                return source.Alias!;
        }
        work.ChargeLength(sourceSpan, route.SymbolId.Length);
        var key = (route.SymbolId, source.Alias?.Id ?? -1, source.Storage);
        if (!ceilings.TryGetValue(key, out var ceiling))
            ceilings.Add(key, ceiling = new(ceilings.Count, new(route, source.Alias?.Value, source.Storage), source.Alias));
        return ceiling;
    }

    private Witness Static(V6BoundNode node)
    {
        if (byNode.TryGetValue(node, out var value))
            return value;
        work.Charge(node.Span);
        value = new(nextWitness++, node, null, !V6CarrierProof.IsScalar(node.Value.Kind));
        byNode.Add(node, value);
        return value;
    }

    private Witness Intern(int site, string key, V6BoundNode node, Fact? binding, bool carriesReference, int depth = 0)
    {
        work.ChargeLength(node.Span, key.Length);
        if (witnesses.TryGetValue((site, key), out var found))
            return found;
        var value = new Witness(nextWitness++, node, binding, carriesReference, depth);
        witnesses.Add((site, key), value);
        byNode.TryAdd(node, value);
        return value;
    }

    private Witness Opaque(int site, V6BoundValue value, SourceSpan span, V6Route? route, string reason)
    {
        work.ChargeLength(span, reason.Length + (route?.SymbolId.Length ?? 0));
        var key = reason + ":" + (int)value.Kind + ":" + route?.SymbolId;
        if (witnesses.TryGetValue((site, key), out var found))
            return found;
        return Intern(site, key, new(V6BoundKind.Literal, span, new(value.Kind), [])
        {
            LocatorRoute = route, Provenance = V6CarrierProof.ForValue(new(value.Kind), span, route)
        }, null, !V6CarrierProof.IsScalar(value.Kind));
    }

    private Witness Reference(int site, V6BoundNode node, Fact fact)
    {
        var key = "ref:" + fact.Id + ":" + (int)node.Value.Kind + ":" + node.Borrowed;
        if (witnesses.TryGetValue((site, key), out var found))
            return found;
        var span = node.CarrierProof.Witness;
        var payload = fact.Payload.Shape.CarrierProof;
        var proof = node.Borrowed || fact.Borrowed
            ? V6CarrierProof.ForReference(span, fact.Route, true, node.BorrowFrameId)
            : fact.Valid && payload.Safety == V6CarrierSafety.KnownBorrowed ? payload
            : V6CarrierProof.ForReference(span, fact.Route, false, null,
                exactNonBorrowed: fact.Exact && (fact.HostDirect ||
                    fact.Valid && payload.Safety == V6CarrierSafety.KnownSafe));
        return Intern(site, key, new(V6BoundKind.Reference, node.Span, new(node.Value.Kind), [],
            Route: fact.Route, Borrowed: proof.Safety == V6CarrierSafety.KnownBorrowed, BorrowFrameId: node.BorrowFrameId)
        { LocatorRoute = fact.Route, Provenance = proof, AliasCeilings = fact.Alias?.Value }, fact, true);
    }

    private Witness Read(int site, V6BoundNode node, Fact fact)
    {
        var key = "read:" + fact.Id;
        if (witnesses.TryGetValue((site, key), out var found))
            return found;
        if (!fact.Valid)
            return Opaque(site, new(V6ValueKind.Unknown), node.Span, fact.Route, key);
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
            LocatorRoute = fact.Route, PayloadShape = payload, Provenance = proof
        }, null, fact.Payload.CarriesReference, fact.Payload.Depth);
    }

    private Witness Choice(int site, Witness[] options, SourceSpan span, V6Route? locator)
    {
        if (options.Length == 1)
            return options[0];
        if (options.Length == 0)
            return Opaque(site, new(V6ValueKind.Unknown), span, locator, "absent");
        work.Charge(span, options.Length * 2);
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
        work.Charge(op.Value.Span, children.Length * 2 + 1);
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
        var key = new ProjectedKey(site, node.Value, proof.Safety, proof.Witness,
            proof.Route?.SymbolId, node.LocatorRoute?.SymbolId, proof.Frame);
        if (!projected.TryGetValue(key, out var value))
        {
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
        if (node.Kind is V6BoundKind.List or V6BoundKind.GroupedResult ||
            node.Kind == V6BoundKind.Binary && node.Value.Kind == V6ValueKind.List)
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
            return Values(state, operand);
        if (node.Kind == V6BoundKind.Call)
            return [Opaque(op.Id, new(V6ValueKind.Result), span, node.Route, "external-result")];
        // A B2 scalar fold is reusable only while its evaluated input
        // witnesses still match. Invocation transfer never executes source.
        if (node.Kind is V6BoundKind.Binary or V6BoundKind.Unary && node.Value.Constant is not null)
        {
            foreach (var input in op.Inputs)
            {
                var expected = plan[input].Value.Value;
                var actual = Values(state, input);
                work.Charge(span, actual.Length);
                if (actual.Any(value => value.Shape.Value.Kind != expected.Kind ||
                    !Equals(value.Shape.Value.Constant, expected.Constant)))
                    return [Opaque(op.Id, node.Value, span, node.Route, "changed-input")];
            }
        }
        return [Static(node)];
    }

    private Witness[] EvaluateSelection(V6SemanticOperation op, V6SelectionCheck selection,
        State state, bool validate)
    {
        var node = op.Value;
        var span = node.Span;
        var basis = Values(state, selection.BaseId);
        work.Charge(span, basis.Length);
        var baseNode = plan[selection.BaseId].Value;
        var dereference = baseNode.Kind is V6BoundKind.Reference or V6BoundKind.Group &&
            baseNode.SelectionAlternatives is null;
        IReadOnlyList<V6BoundNode> frontier = basis.Select(value =>
            dereference && value.Binding is { Valid: true } fact ? fact.Payload.Shape :
            dereference && value.Binding is { } invalid ? Read(op.Id, baseNode, invalid).Shape : value.Shape).ToArray();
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
                    var value = alternative.Shape.Value;
                    if (value.Kind == V6ValueKind.Unknown || value.Kind == V6ValueKind.Int && value.Constant is null)
                        dynamic = true;
                    else if (value.Kind != V6ValueKind.Int)
                        wrongType = true;
                    else if (value.Constant is long index && index > 0)
                        indices.Add(index);
                    else
                        wrongIndex = true;
                }
                if (dynamic)
                {
                    frontier = V6CarrierProjection.ProjectAxis(frontier,
                        coordinate with { Value = new(V6ValueKind.Int) }, work);
                    continue;
                }
                if (indices.Count == 0)
                    throw work.Error("binder", wrongType && !wrongIndex ? "E_TYPE" : "E_INDEX",
                        "No successful invocation-local coordinate.", coordinate.Span);
                var next = new List<V6BoundNode>();
                var seen = new HashSet<int>();
                V6BindFailure? rejected = null;
                foreach (var index in indices)
                {
                    work.Charge(coordinate.Span);
                    try
                    {
                        var selected = V6CarrierProjection.ProjectAxis(frontier,
                            coordinate with { Value = new(V6ValueKind.Int, index) }, work);
                        work.Charge(coordinate.Span, selected.Count);
                        foreach (var option in selected)
                            if (seen.Add(Projected(op.Id, option).Id))
                                next.Add(option);
                    }
                    catch (V6BindFailure failure) when (failure.Diagnostic.Code is "E_INDEX" or "E_TYPE" or "E_NULL")
                    {
                        if (rejected is null || StringComparer.Ordinal.Compare(failure.Diagnostic.Code, rejected.Diagnostic.Code) < 0)
                            rejected = failure;
                    }
                }
                if (next.Count == 0)
                    throw rejected ?? work.Error("binder", "E_INDEX", "No successful invocation-local selection.", coordinate.Span);
                frontier = next;
            }
            work.Charge(span, frontier.Count);
            var locator = V6CarrierProjection.Locator(baseNode);
            var leaves = frontier.Where(value => value.Value.Kind != V6ValueKind.Null)
                .Select(value =>
                {
                    var proof = value.CarrierProof;
                    if (proof.Safety == V6CarrierSafety.Unknown && proof.Route is null && locator is not null)
                        value = value with { LocatorRoute = locator, Provenance = proof with { Route = locator } };
                    return Projected(op.Id, value);
                }).DistinctBy(value => value.Id).OrderBy(value => value.Id).ToArray();
            if (leaves.Length != 0)
                return leaves;
            throw work.Error("binder", "E_NULL", "The selected invocation-local value is null.",
                plan[selection.AxisIds[^1]].Value.Span);
        }
        catch (V6BindFailure failure) when (!validate && failure.Diagnostic.Code is ("E_INDEX" or "E_TYPE" or "E_NULL"))
        {
            // Intermediate lattice states cannot publish a diagnostic.
            return [Opaque(op.Id, new(V6ValueKind.Unknown), span, V6CarrierProjection.Locator(node), "selection")];
        }
    }

    private State Complete(V6SemanticOperation op, State state, Witness[]? callResult = null)
    {
        var node = op.Value;
        var span = node.Span;
        var value = needed[op.Id] ? callResult is { Length: > 0 } ? callResult :
            Evaluate(op, state) : null;
        if (node.Bind is { } bind && op.PersistentOperandId is int operand)
        {
            var rhs = Values(state, operand);
            if (fixedSlots.Contains(bind.Target.SymbolId))
                state = Invalidate(state, Get(state, bind.Target).Select(fact => fact.Storage).ToHashSet(), false);
            else
            {
                work.Charge(span, rhs.Length);
                var assigned = new List<Fact>();
                foreach (var item in rhs)
                {
                    if (bind.IsAlias && bind.Source is { } origin)
                    {
                        var sources = item.Binding is { } direct ? new[] { direct } : Get(state, origin);
                        work.Charge(span, sources.Length);
                        foreach (var source in sources)
                            assigned.Add(InternFact(bind.Target, source.Storage, PushCeiling(origin, source),
                                source.Exact, source.Borrowed, source.Payload, source.Valid));
                    }
                    else
                    {
                        // Read wrappers carry the operation locator, not new
                        // storage. Canonicalize the underlying immutable shape.
                        var payload = item.Binding is null && item.Shape.PayloadShape is { } shape
                            ? Projected(op.Id, shape) : item;
                        var detached = payload.Shape.Value.Kind is not (V6ValueKind.Unknown or V6ValueKind.Reference or V6ValueKind.Command);
                        if (!detached && item.Binding is { } actualSource)
                            assigned.Add(InternFact(bind.Target, actualSource.Storage,
                                PushCeiling(actualSource.Route, actualSource), actualSource.Exact,
                                actualSource.Borrowed, actualSource.Payload, actualSource.Valid));
                        else
                            assigned.Add(InternFact(bind.Target, new(bind.Target.EntityId, -op.Id - 1), null,
                                detached, false, payload, detached));
                    }
                }
                state = state with { Slots = state.Slots.SetItem(bind.Target.SymbolId,
                    assigned.DistinctBy(fact => fact.Id).OrderBy(fact => fact.Id).ToArray()) };
            }
        }
        else if (node.Kind == V6BoundKind.SelfBind)
            state = Invalidate(state, null, false);
        else if (node.Call is { } call)
        {
            if (!graphs.ContainsKey(call.Callable.SymbolId))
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
        foreach (var child in op.Inputs)
            if (op.Execution != V6ExecutionShape.Sequence || plan[child].Execution != V6ExecutionShape.Contribution)
                values = values.Remove(child);
        if (op.Execution == V6ExecutionShape.Frame && bodyEmits.TryGetValue(op.Id, out var emits))
        {
            work.Charge(span, emits.Length);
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
        var payload = Opaque(-1, new(V6ValueKind.Unknown), sourceSpan, fact.Route, "invalidated");
        return InternFact(fact.Route, fact.Storage, fact.Alias, fact.Exact, fact.Borrowed,
            payload, false, fact.HostDirect);
    }

    private State Invalidate(State state, HashSet<V6StorageIdentity>? storage, bool mayRebind)
    {
        var slots = state.Slots;
        var mutated = state.MutatedHosts;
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
            var updated = pair.Value.Select(fact => storage is null || storage.Contains(fact.Storage) ||
                fact.Payload.CarriesReference ? Invalid(fact) : fact).DistinctBy(fact => fact.Id).OrderBy(fact => fact.Id).ToArray();
            if (mayRebind && !fixedSlots.Contains(pair.Key))
                updated = Merge(updated, new[] { Default(routes[pair.Key]) }, static fact => fact.Id);
            if (!Same(pair.Value, updated, static fact => fact.Id))
                slots = slots.SetItem(pair.Key, updated);
        }
        var values = state.Values;
        foreach (var pair in state.Values)
        {
            work.Charge(sourceSpan, pair.Value.Length + 1);
            var updated = pair.Value.Select(value =>
            {
                if (value.Binding is { } binding && (storage is null || storage.Contains(binding.Storage) ||
                    binding.Payload.CarriesReference))
                    return Reference(pair.Key, value.Shape, Invalid(binding));
                if (value.Binding is null && value.CarriesReference &&
                    value.Shape.CarrierProof.Safety != V6CarrierSafety.KnownBorrowed)
                    return Opaque(pair.Key, value.Shape.Value, value.Shape.Span,
                        V6CarrierProjection.Locator(value.Shape), "effect");
                return value;
            }).DistinctBy(value => value.Id).OrderBy(value => value.Id).ToArray();
            if (!Same(pair.Value, updated, static value => value.Id))
                values = values.SetItem(pair.Key, updated);
        }
        var formals = state.Formals;
        foreach (var pair in state.Formals)
        {
            work.Charge(sourceSpan, pair.Value.Authority.Length + 1);
            var authority = pair.Value.Authority.Select(fact =>
                storage is null || storage.Contains(fact.Storage) ? Invalid(fact) : fact)
                .DistinctBy(fact => fact.Id).OrderBy(fact => fact.Id).ToArray();
            if (!Same(pair.Value.Authority, authority, static fact => fact.Id))
                formals = formals.SetItem(pair.Key, pair.Value with { Authority = authority });
        }
        return state with { Slots = slots, Values = values, MutatedHosts = mutated, Formals = formals,
            UnknownHost = state.UnknownHost || storage is null,
            Mutations = storage is null ? state.Mutations : state.Mutations.Union(storage),
            UnknownMutation = state.UnknownMutation || storage is null,
            UnknownRebind = state.UnknownRebind || mayRebind };
    }

    private Result Observe()
    {
        var escapes = new Dictionary<int, V6CarrierProof>();
        var captureSets = new Dictionary<int, List<V6CaptureBinding>>();
        var persistenceSets = new Dictionary<int, List<V6InvocationPersistence>>();
        var contributionSets = new Dictionary<int, Dictionary<int, V6CarrierProof>>();
        var captureKeys = new HashSet<(int Root, int Site, int Template, int Fact)>();
        var direct = new List<V6CaptureBinding>();
        V6BindFailure? rejected = null;
        work.Charge(sourceSpan, contexts.Count);
        foreach (var context in contexts.Values.OrderBy(value => value.Root).ThenBy(value => value.Site))
        {
            work.Charge(sourceSpan, context.Inputs.Count);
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
                if (op.PersistentOperandId is int operand && op.Escape is not null)
                {
                    var proof = Choice(operand, Values(state, operand), plan[operand].Value.Span,
                        V6CarrierProjection.Locator(plan[operand].Value)).Shape.CarrierProof;
                    if (context.Root < 0)
                        AddProof(escapes, op.Id, proof);
                    else
                    {
                        if (!persistenceSets.TryGetValue(context.Root, out var persistent))
                            persistenceSets.Add(context.Root, persistent = []);
                        work.Charge(op.Value.Span);
                        persistent.Add(new(context.Site, op.Id, operand, proof));
                        if (context.Site == context.Root && op.Execution == V6ExecutionShape.Contribution &&
                            context.Graph.Summary!.ResultOperations.Contains(op.Id))
                        {
                            if (!contributionSets.TryGetValue(context.Root, out var contributions))
                                contributionSets.Add(context.Root, contributions = []);
                            AddProof(contributions, op.Id, proof);
                        }
                    }
                }
                if (op.Execution == V6ExecutionShape.CallableBody)
                    continue;
                var route = op.Permission?.Route ?? op.Place?.Route;
                if (route is null)
                    continue;
                var actual = OperationFacts(op, state, route);
                var lexical = context.Graph.Owner >= 0 && !Inside(route.ScopeId, context.Graph.Owner) ||
                    op.Value.Ordinal is not null && state.Formals.ContainsKey(op.Value.Ordinal.Value);
                work.Charge(op.Value.Span, actual.Length);
                foreach (var fact in actual)
                {
                    if (context.Root >= 0 && !lexical && fact.Alias is null)
                        continue;
                    if (!captureKeys.Add((context.Root, context.Site, op.Id, fact.Id)))
                        continue;
                    var request = op.Permission;
                    if (request is null && op.Value.Kind == V6BoundKind.Reference && !op.Value.IsBindingTarget &&
                        (context.Root >= 0 || fact.Alias is not null))
                        request = new(route, V6Rights.Access, V6Rights.Access, op.Value.OperandSpan ?? op.Value.Span,
                            Borrowed: op.Value.Borrowed);
                    if (request is not null)
                        request = request with { Route = fact.Route, SourceCeilings = fact.Alias?.Value,
                            Borrowed = request.Borrowed || fact.Borrowed };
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
                        if (request is not null && !SameRequest(op.Permission, request))
                            direct.Add(binding);
                    }
                    else
                    {
                        if (!captureSets.TryGetValue(context.Root, out var captures))
                            captureSets.Add(context.Root, captures = []);
                        captures.Add(binding);
                    }
                }
            }
        }

        if (rejected is not null)
            throw rejected;
        var invocations = new List<V6InvocationCaptures>();
        foreach (var op in plan)
        {
            work.Charge(op.Value.Span);
            if (op.Value.Call is not { } call || !graphs.TryGetValue(call.Callable.SymbolId, out var graph))
                continue;
            var summary = graph.Summary!;
            var captures = captureSets.GetValueOrDefault(op.Id) ?? [];
            var persistence = persistenceSets.GetValueOrDefault(op.Id) ?? [];
            var observed = contributionSets.GetValueOrDefault(op.Id);
            work.Charge(op.Value.Span, captures.Count + persistence.Count + summary.ResultOperations.Count);
            var contributions = summary.ResultOperations.Select(id =>
                new V6InvocationContribution(id, observed?.GetValueOrDefault(id) ??
                    plan[id].Escape ?? plan[plan[id].PersistentOperandId!.Value].Value.CarrierProof)).ToArray();
            var safe = contexts.TryGetValue((op.Id, op.Id), out var invocation) &&
                invocation.Exit is not null && contributions.All(value => value.Carrier.Safety == V6CarrierSafety.KnownSafe);
            invocations.Add(new(op.Id, summary.DeclarationId,
                captures.OrderBy(value => value.Permission?.Span.Start.ByteOffset ?? plan[value.TemplateOperationId].Value.Span.Start.ByteOffset)
                    .ThenBy(value => value.InvocationOperationId).ThenBy(value => value.TemplateOperationId).ToArray(),
                contributions, safe)
            { Persistence = persistence.ToArray() });
        }
        work.Charge(sourceSpan, direct.Count);
        return new(invocations, escapes, direct.OrderBy(value => value.TemplateOperationId).ToArray());
    }

    private bool SameRequest(V6PermissionRequest? original, V6PermissionRequest actual)
    {
        if (original is null || original.Route.SymbolId != actual.Route.SymbolId ||
            original.Route.EntityId != actual.Route.EntityId || original.Route.ScopeId != actual.Route.ScopeId ||
            original.Borrowed != actual.Borrowed)
            return false;
        var left = original.SourceCeilings;
        var right = actual.SourceCeilings;
        while (!ReferenceEquals(left, right))
        {
            work.Charge(actual.Span);
            if (left is null || right is null || left.Route.SymbolId != right.Route.SymbolId ||
                left.Route.EntityId != right.Route.EntityId || left.Route.ScopeId != right.Route.ScopeId)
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
            proofs.Add(id, proof);
        else if (old.Safety != proof.Safety)
            proofs[id] = new(V6CarrierSafety.Unknown, plan[id].Value.Span,
                old.Route?.SymbolId == proof.Route?.SymbolId ? old.Route : null, null);
        else if (proof.Witness.Start.ByteOffset < old.Witness.Start.ByteOffset)
            proofs[id] = proof;
    }
}
