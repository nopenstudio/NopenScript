using Nopen.Compiler.Declarations;
using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.Binding;

/// <summary>Source-only entry point for static binding. A failure never publishes a partial graph.</summary>
internal static partial class V6StaticBinder
{
    internal static V6BoundNode Bind(V6ProgramSyntax syntax, V6DeclarationResult declarations,
        IReadOnlyList<V6CallableFrame> frames, IReadOnlyList<V6HostBinding> hosts, V6BindingWork work,
        bool deferUncertainCallDiagnostics = false)
    {
        ArgumentNullException.ThrowIfNull(syntax);
        ArgumentNullException.ThrowIfNull(declarations);
        if (declarations.Diagnostics.Count != 0)
            throw new ArgumentException("Static binding requires a successful declaration result.", nameof(declarations));
        return new Analysis(syntax, declarations, frames, hosts, work, deferUncertainCallDiagnostics).Bind();
    }

    private sealed partial class Analysis
    {
        private readonly V6ProgramSyntax syntax;
        private readonly V6BindingWork work;
        private readonly bool deferUncertainCallDiagnostics;
        private readonly string moduleId;
        private readonly V6PackedChildren packed;
        private readonly Dictionary<SourceSpan, Scope> bodies = [];
        private readonly Dictionary<int, Scope> scopes = [];
        private readonly Dictionary<string, int> ownerScopeIds = new(StringComparer.Ordinal);
        private readonly Dictionary<string, V6CallableFrame> conventions = new(StringComparer.Ordinal);

        private sealed record Scope(int Id, Scope? Parent, string? OwnerSymbolId, Dictionary<string, V6DeclaredSymbol> Symbols);
        private sealed class Frame(V6DeclarationSignature signature, V6Route? receiver, string? borrowFrameId)
        {
            internal V6DeclarationSignature Signature { get; } = signature;
            internal V6Route? Receiver { get; } = receiver;
            internal string? BorrowFrameId { get; } = borrowFrameId;
        }

        private readonly Dictionary<(V6SyntaxCandidate Node, int Scope, Frame? Frame, int Flow), V6BoundNode> bound = [];
        private int flow;
        private int nextFlow;
        private readonly Dictionary<string,int> resultLengths = new(StringComparer.Ordinal);

        internal Analysis(V6ProgramSyntax syntax, V6DeclarationResult declarations,
            IReadOnlyList<V6CallableFrame> frames, IReadOnlyList<V6HostBinding> hosts, V6BindingWork work,
            bool deferUncertainCallDiagnostics)
        {
            this.syntax = syntax;
            this.work = work;
            this.deferUncertainCallDiagnostics = deferUncertainCallDiagnostics;
            moduleId = declarations.Scopes[0].ModuleId;
            packed = new(work);
            var declaredCallables = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in declarations.Scopes)
            {
                work.Charge(item.Span ?? syntax.Span);
                var scope = new Scope(item.ScopeId, item.ParentScopeId is int parent ? scopes[parent] : null,
                    item.OwnerSymbolId, new(StringComparer.Ordinal));
                scopes.Add(scope.Id, scope);
                if (item.OwnerSymbolId is { } ownerSymbolId)
                {
                    work.ChargeLength(item.Span ?? syntax.Span, ownerSymbolId.Length);
                    ownerScopeIds.Add(ownerSymbolId, scope.Id);
                }
                foreach (var symbol in item.Symbols)
                {
                    work.ChargeLength(item.Span ?? syntax.Span, symbol.CanonicalName.Length);
                    scope.Symbols.Add(symbol.CanonicalName, symbol);
                    if (symbol.Signatures.Count != 0)
                    {
                        work.ChargeLength(item.Span ?? syntax.Span, symbol.SymbolId.Length);
                        declaredCallables.Add(symbol.SymbolId);
                    }
                }
                if (item.Span is { } span)
                    bodies.TryAdd(span, scope);
            }
            RegisterHosts(hosts);
            foreach (var frame in frames)
            {
                work.Charge(syntax.Span);
                if (frame is null || frame.CallableSymbolId is null || !Enum.IsDefined(frame.Convention))
                    throw new ArgumentException("Invalid source callable frame metadata.", nameof(frames));
                work.ChargeLength(syntax.Span, frame.CallableSymbolId.Length);
                if (!declaredCallables.Contains(frame.CallableSymbolId) ||
                    !conventions.TryAdd(frame.CallableSymbolId, frame))
                    throw new ArgumentException("A callable frame must identify one source declaration.", nameof(frames));
            }
        }

        internal V6BoundNode Bind() => ValidateSelectedCalls(PropagateEffects(Node(syntax.Root, scopes[0], null, 0)));

        private V6BoundNode ValidateSelectedCalls(V6BoundNode root)
        {
            var sourceByEntity = new Dictionary<string, IReadOnlyList<V6ManifestSignature>>(StringComparer.Ordinal);
            var hostByEntity = new Dictionary<string, List<V6ManifestSignature>>(StringComparer.Ordinal);
            foreach (var host in hostBySymbol.Values)
            {
                if (host.Signatures.Count == 0)
                    continue;
                work.ChargeLength(root.Span, host.EntityId.Length);
                if (!hostByEntity.TryGetValue(host.EntityId, out var list))
                    hostByEntity.Add(host.EntityId, list = []);
                list.AddRange(host.Signatures);
            }

            var calls = new List<V6BoundNode>();
            var visited = new HashSet<V6BoundNode>(ReferenceEqualityComparer.Instance);
            var pending = new Stack<V6BoundNode>();
            pending.Push(root);
            while (pending.TryPop(out var node))
            {
                work.Charge(node.Span);
                if (!visited.Add(node))
                    continue;
                if (node.Kind == V6BoundKind.Declaration && node.DeclaredSignatures is { Count: > 0 } declared &&
                    node.Route is { } declRoute)
                {
                    work.ChargeLength(node.Span, declRoute.EntityId.Length);
                    sourceByEntity[declRoute.EntityId] = declared;
                }
                if (node.Kind == V6BoundKind.Call && node.Call is not null && node.DeferredCallFailure is null)
                    calls.Add(node);
                work.Charge(node.Span, node.Children.Count);
                for (var i = node.Children.Count - 1; i >= 0; i--)
                    pending.Push(node.Children[i]);
            }

            V6BindFailure? earliest = null;
            foreach (var node in calls)
            {
                var call = node.Call!;
                var reference = node.Children[^1];
                var callSpan = node.OperatorSpan ?? node.Span;
                if (reference.OperationBinding is not { PayloadValid: true } binding)
                    continue;
                if (binding.Value.Kind is not (V6ValueKind.Command or V6ValueKind.Unknown))
                {
                    var err = work.Error("binder", "E_NOT_CALLABLE", "Selected target is not callable.", callSpan);
                    if (earliest is null || Compare(err, earliest) < 0)
                        earliest = err;
                    continue;
                }
                if (binding.Value.Kind == V6ValueKind.Command && binding.Storage.Version == 0)
                {
                    work.ChargeLength(callSpan, binding.Storage.Entity.Length);
                    IReadOnlyList<V6ManifestSignature>? live = sourceByEntity.TryGetValue(binding.Storage.Entity, out var src)
                        ? src
                        : hostByEntity.TryGetValue(binding.Storage.Entity, out var hst) ? hst : null;
                    if (live is { Count: > 0 } && !live.Any(sig => V6SignatureCompatibility.Matches(sig, call.Signature, callSpan, work)))
                    {
                        var arityMatch = live.Any(sig => V6SignatureCompatibility.MatchesArity(sig, call.Signature));
                        var err = work.Error("binder", arityMatch ? "E_TYPE" : "E_ARITY",
                            arityMatch ? "Live callable signature is incompatible with the call."
                                       : "Live callable arity is incompatible with the call.",
                            callSpan);
                        if (earliest is null || Compare(err, earliest) < 0)
                            earliest = err;
                    }
                }
            }
            if (earliest is not null &&
                (root.FirstDeferredFailure is not { } firstDeferred ||
                 earliest.Diagnostic.Location.Span!.Value.Start.ByteOffset <
                 firstDeferred.Diagnostic.Location.Span!.Value.Start.ByteOffset))
                throw earliest;
            return root;
        }

        private V6BoundNode Node(V6SyntaxCandidate node, Scope scope, Frame? frame, int depth)
        {
            work.Charge(node.Span);
            if (depth >= 192)
                throw work.Error("binder", "E_RESOURCE", "Static binding semantic nesting limit exceeded.", node.Span);
            var key = (node, scope.Id, frame, flow);
            if (bound.TryGetValue(key, out var cached))
                return cached;
            if (node.Surface is { } surface)
            {
                var terminal = AnnotateEffects(Surface(node, surface, scope, frame));
                bound.Add(key, terminal);
                return terminal;
            }
            V6BoundNode? selected = null;
            V6BoundNode? deferred = null;
            V6BindFailure? failure = null;
            foreach (var family in packed.Of(node))
            {
                V6BoundNode value;
                try { value = Production(node, family, scope, frame, depth + 1); }
                catch (V6BindFailure error) when (error.Diagnostic.Code is not ("E_RESOURCE" or "E_AMBIG" or "E_BINDER_UNSUPPORTED"))
                {
                    if (failure is null || Compare(error, failure) < 0)
                        failure = error;
                    continue;
                }

                value = AnnotateEffects(value);
                if (value.FirstDeferredFailure is { } valueDeferred)
                {
                    if (deferred is null || Compare(valueDeferred, deferred.FirstDeferredFailure!) < 0)
                        deferred = value;
                    continue;
                }
                if (selected is not null && node.Category == "statement")
                {
                    if (PreferBare(selected,value))
                        continue;
                    if (PreferBare(value,selected))
                    {
                        selected = value;
                        continue;
                    }
                }
                if (selected is not null && Divergence(selected, value) is { } different)
                {
                    var error = work.Error("binder", "E_AMBIG", "Distinct complete static alternatives.", different);
                    if (selected.Route is { } left && value.Route is { } right)
                        throw new V6BindFailure(error.Diagnostic with { Alternatives = [
                            new(left, selected.Placement, selected.Requested), new(right, value.Placement, value.Requested)
                        ] });
                    throw error;
                }
                selected ??= value;
            }
            if (selected is null)
            {
                if (deferred is not null && (failure is null || Compare(deferred.FirstDeferredFailure!, failure) <= 0))
                    selected = deferred;
                else
                    throw failure ?? work.Error("binder", "E_BINDER_UNSUPPORTED",
                        $"No supported production for {node.Category}.", node.Span);
            }
            bound.Add(key, selected);
            return selected;
        }

        private static V6BoundNode AnnotateEffects(V6BoundNode node)
        {
            var firstDeferred = node.FirstDeferredFailure ?? node.DeferredCallFailure;
            if (firstDeferred is null)
                foreach (var child in node.Children)
                    if (child.FirstDeferredFailure is { } childDeferred)
                    {
                        firstDeferred = childDeferred;
                        break;
                    }
            var hasEffects = node.HasFlowEffects || (node.DeclaredSignatures is null &&
                (node.Bind is not null || node.Call is not null || node.Children.Any(child => child.HasFlowEffects) ||
                 node.Kind == V6BoundKind.SelfBind));
            if (hasEffects == node.HasFlowEffects && ReferenceEquals(firstDeferred, node.FirstDeferredFailure))
                return node;
            return node with { HasFlowEffects = hasEffects, FirstDeferredFailure = firstDeferred };
        }

        private bool PreferBare(V6BoundNode call, V6BoundNode access)
        {
            if (call.Call is not { Bare:true, Convention:V6CallConvention.Ordinary, Explicit.Count:0 } ||
                call.Route is null || access.Kind != V6BoundKind.Evaluate ||
                access.Children is not [{ Kind:V6BoundKind.Reference, Route:{ } referenced, OperatorSpan:null,
                    Request:null or { Required:V6Rights.Access, Requested:V6Rights.Access } }])
                return false;
            work.ChargeLength(call.Span, call.Route.SymbolId.Length);
            return call.Route.SymbolId == referenced.SymbolId;
        }

        private static int Compare(V6BindFailure left, V6BindFailure right)
        {
            var gate = Gate(right.Diagnostic.Code).CompareTo(Gate(left.Diagnostic.Code));
            if (gate != 0)
                return gate;
            var spanOrder = left.Diagnostic.Location.Span!.Value.Start.ByteOffset
                .CompareTo(right.Diagnostic.Location.Span!.Value.Start.ByteOffset);
            return spanOrder != 0 ? spanOrder : StringComparer.Ordinal.Compare(left.Diagnostic.Code, right.Diagnostic.Code);

            static int Gate(string code) => code switch
            {
                "E_NOT_FOUND" => 0, "E_CONTEXT" => 1, "E_NOT_CALLABLE" => 2, "E_ARITY" => 3, _ => 4,
            };
        }

        private SourceSpan? Divergence(V6BoundNode a, V6BoundNode b)
        {
            var pending = new Stack<(V6BoundNode Left,V6BoundNode Right)>();
            var compared = new HashSet<(V6BoundNode,V6BoundNode)>(new SemanticPairIdentity());
            pending.Push((a, b));
            SourceSpan? earliest = null;
            while (pending.TryPop(out var pair))
            {
                var (x, y) = pair;
                work.Charge(x.Span);
                if (ReferenceEquals(x, y) || !compared.Add(pair))
                    continue;
                var routesEqual = RoutesEqual(x.Route, y.Route, x.Span);
                work.ChargeLength(x.Span, (x.BorrowFrameId?.Length ?? 0) + (x.NominalType?.Length ?? 0));
                if (x.Call is { } call)
                    work.ChargeLength(x.Span, call.SignatureId.Length);
                var proof = x.CarrierProof;
                var otherProof = y.CarrierProof;
                if (x.Kind != y.Kind || !ValuesEqual(x.Value, y.Value, x.Span) || x.Operator != y.Operator ||
                    x.Requested != y.Requested || x.Required != y.Required || !routesEqual ||
                    x.Borrowed != y.Borrowed || x.BorrowFrameId != y.BorrowFrameId ||
                    x.Ordinal != y.Ordinal || x.NominalType != y.NominalType || x.ListCount != y.ListCount ||
                    x.PersistenceOperand != y.PersistenceOperand || x.ScalarOnly != y.ScalarOnly ||
                    x.AuthorityMask != y.AuthorityMask || x.OwnerAuthorityMask != y.OwnerAuthorityMask ||
                    x.EvaluatedReferenceInput != y.EvaluatedReferenceInput ||
                    !CeilingsEqual(x.AliasCeilings, y.AliasCeilings, x.Span) ||
                    !BindingsEqual(x.OperationBinding, y.OperationBinding, x.Span) ||
                    !RoutesEqual(x.LocatorRoute, y.LocatorRoute, x.Span) ||
                    !RoutesEqual(x.SelectionOwnerRoute, y.SelectionOwnerRoute, x.Span) ||
                    proof.Safety != otherProof.Safety || proof.Frame != otherProof.Frame ||
                    !RoutesEqual(proof.Route, otherProof.Route, x.Span) ||
                    !RequestsEqual(x.Request, y.Request) ||
                    !Equals(x.Bind?.IsAlias,y.Bind?.IsAlias) ||
                    !RoutesEqual(x.Bind?.Source,y.Bind?.Source,x.Span) ||
                    !CallsEqual(x.Call, y.Call) || x.Children.Count != y.Children.Count ||
                    x.SelectionAlternatives?.Count != y.SelectionAlternatives?.Count ||
                    x.ResultContributions?.Count != y.ResultContributions?.Count ||
                    (x.PayloadShape is null) != (y.PayloadShape is null) ||
                    (x.SelectedCarrier is null) != (y.SelectedCarrier is null))
                {
                    var left = x.OperandSpan ?? x.Span;
                    var right = y.OperandSpan ?? y.Span;
                    // A callable route is witnessed by the verb, not by the
                    // invocation start. Earlier receiver or slot differences
                    // are still considered through the ordered children.
                    var location = x.Call is not null && y.Call is not null
                        ? Earlier(x.OperatorSpan ?? x.Span, y.OperatorSpan ?? y.Span)
                        : !routesEqual ? FirstWord(Earlier(left,right)) : x.OperatorSpan ?? x.Span;
                    if (earliest is null || location.Start.ByteOffset < earliest.Value.Start.ByteOffset)
                        earliest = location;
                }
                if (x.Kind != y.Kind || x.Children.Count != y.Children.Count)
                    continue;
                work.Charge(x.Span, x.Children.Count);
                for (var i = x.Children.Count - 1; i >= 0; i--)
                    pending.Push((x.Children[i], y.Children[i]));
                PushShape(x.PayloadShape, y.PayloadShape);
                PushShape(x.SelectedCarrier, y.SelectedCarrier);
                PushShape(x.OperationBinding?.Shape, y.OperationBinding?.Shape);
                PushShapes(x.SelectionAlternatives, y.SelectionAlternatives);
                PushShapes(x.ResultContributions, y.ResultContributions);

                void PushShape(V6BoundNode? left, V6BoundNode? right)
                {
                    if (left is not null && right is not null && !ReferenceEquals(left, right))
                        pending.Push((left, right));
                }
                void PushShapes(IReadOnlyList<V6BoundNode>? left, IReadOnlyList<V6BoundNode>? right)
                {
                    if (left is null || right is null || left.Count != right.Count)
                        return;
                    work.Charge(x.Span, left.Count);
                    for (var i = left.Count - 1; i >= 0; i--)
                        PushShape(left[i], right[i]);
                }
            }
            return earliest;

            static SourceSpan Earlier(SourceSpan left, SourceSpan right) =>
                left.Start.ByteOffset <= right.Start.ByteOffset ? left : right;
        }

        private static bool CallsEqual(V6BoundCall? left, V6BoundCall? right) =>
            left is null || right is null ? left is null && right is null :
            left.SignatureId == right.SignatureId && left.Convention == right.Convention &&
            left.Bare == right.Bare && (left.Receiver is null) == (right.Receiver is null) &&
            (left.Destination is null) == (right.Destination is null) && left.Explicit.Count == right.Explicit.Count;

        private bool ValuesEqual(V6BoundValue left,V6BoundValue right,SourceSpan span)
        {
            if (ReferenceEquals(left,right))
                return true;
            var pending = new Stack<(V6BoundValue Left,V6BoundValue Right)>();
            pending.Push((left,right));
            while (pending.TryPop(out var item))
            {
                work.Charge(span);
                if (ReferenceEquals(item.Left,item.Right))
                    continue;
                if (item.Left.Constant is string text)
                    work.ChargeLength(span,text.Length);
                if (item.Left.Kind != item.Right.Kind || !Equals(item.Left.Constant,item.Right.Constant) ||
                    item.Left.Items?.Count != item.Right.Items?.Count)
                    return false;
                if (item.Left.Items is not { } elements)
                    continue;
                work.Charge(span,elements.Count);
                for (var i=0;i<elements.Count;i++)
                    pending.Push((elements[i],item.Right.Items![i]));
            }
            return true;
        }

        private sealed class SemanticPairIdentity : IEqualityComparer<(V6BoundNode,V6BoundNode)>
        {
            public bool Equals((V6BoundNode,V6BoundNode) x,(V6BoundNode,V6BoundNode) y) =>
                ReferenceEquals(x.Item1,y.Item1) && ReferenceEquals(x.Item2,y.Item2);
            public int GetHashCode((V6BoundNode,V6BoundNode) item) => HashCode.Combine(
                System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(item.Item1),
                System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(item.Item2));
        }

        private SourceSpan FirstWord(SourceSpan span)
        {
            var text = Raw(span);
            int offset = 0, scalars = 0;
            foreach (var rune in text.EnumerateRunes())
            {
                if (!Unicode15.IsContinuation(rune))
                    break;
                offset += rune.Utf8SequenceLength;
                scalars++;
            }
            return offset == 0 ? span : new(span.Start, span.Start with
            { ByteOffset = span.Start.ByteOffset + offset, Column = span.Start.Column + scalars });
        }

        private bool RoutesEqual(V6Route? left,V6Route? right,SourceSpan span)
        {
            if (ReferenceEquals(left,right))
                return true;
            if (left is null || right is null || left.ScopeId != right.ScopeId || left.Path.Count != right.Path.Count)
                return false;
            work.ChargeLength(span,left.SymbolId.Length);
            work.ChargeLength(span,left.EntityId.Length);
            if (left.SymbolId != right.SymbolId || left.EntityId != right.EntityId)
                return false;
            for (var i = 0; i < left.Path.Count; i++)
            {
                work.ChargeLength(span,left.Path[i].Length);
                if (left.Path[i] != right.Path[i])
                    return false;
            }
            return true;
        }

        private bool RequestsEqual(V6PermissionRequest? left, V6PermissionRequest? right)
        {
            if (left is null || right is null)
                return left is null && right is null;
            if (!RoutesEqual(left.Route,right.Route,left.Span) || left.Requested != right.Requested ||
                left.Required != right.Required || left.Borrowed != right.Borrowed ||
                left.AuthorityMask != right.AuthorityMask ||
                left.ReceiverRebind != right.ReceiverRebind || left.Tuple?.Count != right.Tuple?.Count)
                return false;
            if (!CeilingsEqual(left.SourceCeilings, right.SourceCeilings, left.Span))
                return false;
            if (left.Tuple is null)
                return true;
            work.Charge(left.Span, left.Tuple.Count);
            return left.Tuple.SequenceEqual(right.Tuple!);
        }

        private bool BindingsEqual(V6CaptureValue? left, V6CaptureValue? right, SourceSpan span)
        {
            if (ReferenceEquals(left, right))
                return true;
            return left is not null && right is not null && left.Storage == right.Storage &&
                left.PayloadValid == right.PayloadValid && left.AuthorityMask == right.AuthorityMask &&
                RoutesEqual(left.Route, right.Route, span) &&
                ValuesEqual(left.Value, right.Value, span) && CeilingsEqual(left.Alias, right.Alias, span) &&
                (left.Shape is null) == (right.Shape is null);
        }

        private bool CeilingsEqual(V6RouteCeiling? left, V6RouteCeiling? right, SourceSpan span)
        {
            while (!ReferenceEquals(left, right))
            {
                work.Charge(span);
                if (left is null || right is null || left.Entity != right.Entity || left.Mask != right.Mask ||
                    !RoutesEqual(left.Route, right.Route, span))
                    return false;
                left = left.Previous;
                right = right.Previous;
            }
            return true;
        }

        private V6BoundNode Production(V6SyntaxCandidate node, V6SyntaxCandidate[] children, Scope scope, Frame? frame, int depth)
        {
            V6BoundNode BindAt(int index) => Node(children[index], scope, frame, depth);
            V6BoundNode Wrap(V6BoundKind kind, params V6BoundNode[] parts) =>
                new(kind, node.Span, new(V6ValueKind.Unknown), parts);

            switch (node.Category)
            {
                case "program":
                {
                    var saved = flowState;
                    var savedFlow = flow;
                    flow = ++nextFlow;
                    ApplyLoopHeader(children, scope, node.Span);
                    try
                    {
                        var statements = new List<V6BoundNode>(children.Length);
                        V6BindFailure? deferredInProgram = null;
                        for (var index = 0; index < children.Length; index++)
                        {
                            V6BoundNode statement;
                            try { statement = BindChild(children[index]); }
                            catch (V6BindFailure error) when (deferredInProgram is not null &&
                                error.Diagnostic.Code is not ("E_RESOURCE" or "E_BINDER_UNSUPPORTED"))
                            {
                                break;
                            }
                            statements.Add(statement);
                            deferredInProgram ??= statement.FirstDeferredFailure;
                            ApplyEffects(statement, statement.Bind is null);
                            if (statement.Bind is not null)
                                ApplyBinding(statement);
                        }
                        return Wrap(V6BoundKind.Program, statements.ToArray());
                    }
                    finally
                    {
                        flowState = saved;
                        flow = savedFlow;
                    }
                }
                case "body":
                {
                    var program = Node(children[1], bodies[node.Span], frame, depth);
                    work.Charge(node.Span, program.Children.Count);
                    var body = Wrap(V6BoundKind.Body, program) with { Value = new(V6ValueKind.Result) };
                    // A conditional body can mark the enclosing iteration for repetition.
                    // In that case even a directly listed contribution has a dynamic count.
                    if (program.Children.Any(statement => statement.Kind is V6BoundKind.Conditional or V6BoundKind.Repeat))
                        return body;
                    var contributions = program.Children.Where(statement => statement.Kind == V6BoundKind.Emit)
                        .Select(statement => V6CarrierProjection.ExportShape(
                            statement.Children[statement.PersistenceOperand!.Value], work)).ToArray();
                    return body with
                    {
                        ResultContributions = contributions, ListCount = contributions.Length,
                        Provenance = V6CarrierProof.Aggregate(contributions, node.Span, work),
                    };
                }
                case "declaration":
                {
                    var sourceName = Raw(children[1].Span);
                    var symbol = Lookup(scope, V6SyntaxContext.CanonicalSpelling(sourceName[1..^1]), children[1].Span);
                    if (children[^1].Category != "body")
                        return Wrap(V6BoundKind.Declaration) with { Route = Route(scope, symbol, node.Span) };
                    if (symbol.Signatures.Count > 1)
                        throw work.Error("binder", "E_BINDER_UNSUPPORTED", "Callable declaration has packed signature alternatives.", node.Span);
                    Frame? callee = symbol.Signatures.SingleOrDefault() is { } signature
                        ? new(signature, Receiver(symbol, signature, scope), conventions.GetValueOrDefault(symbol.SymbolId)?.BorrowFrameId) : null;
                    var saved = flowState;
                    var savedVersion = flow;
                    if (callee is not null)
                    {
                        var explicitFrame = conventions.GetValueOrDefault(symbol.SymbolId);
                        ChangeFlow(FlowState.Empty with
                        {
                            UnknownEntityEffects = true,
                            SnapshotReceiver = explicitFrame is { ReceiverSymbolId: not null, BorrowFrameId: not null }
                                ? callee.Receiver : null,
                        });
                    }
                    V6BoundNode body;
                    try { body = Node(children[^1], scope, callee, depth); }
                    finally { flowState = saved; flow = savedVersion; }
                    if (callee is not null && body.ListCount is int contributions)
                    {
                        work.ChargeLength(node.Span, symbol.SymbolId.Length);
                        resultLengths[symbol.SymbolId] = contributions;
                    }
                    return Wrap(V6BoundKind.Declaration, body) with
                    {
                        Route = Route(scope, symbol, node.Span),
                        DeclaredSignatures = symbol.Signatures.Count > 0 ? SourceSignatures(symbol) : null,
                    };
                }
                case "bind":
                {
                    if (children[0].Category == "SELF")
                    {
                        var receiver = frame?.Receiver ?? throw work.Error("binder", "E_CONTEXT",
                            "SELF requires an implicit receiver.", children[0].Span);
                        return Wrap(V6BoundKind.SelfBind, BindAt(2)) with
                        {
                            Route = receiver, Request = new(receiver, V6Rights.Bind, V6Rights.Bind,
                                children[0].Span, Borrowed: true, ReceiverRebind: true)
                        };
                    }
                    var target = BindAt(0) with { IsBindingTarget = true };
                    var rhs = BindAt(2);
                    var targetRoute = target.Route!;
                    work.ChargeLength(target.Span, targetRoute.SymbolId.Length);
                    var imported = symbolById[targetRoute.SymbolId].EntityId is not null;
                    var carrier = ReferenceCarrier(rhs);
                    var alias = carrier?.Route is not null;
                    if (alias && carrier!.Request is null)
                        rhs = rhs with { Request = new(carrier.Route!, V6Rights.Access, V6Rights.Access,
                            carrier.OperandSpan ?? carrier.Span, Borrowed:carrier.Borrowed) { SourceCeilings = carrier.AliasCeilings, AuthorityMask = carrier.AuthorityMask } };
                    return Wrap(V6BoundKind.Bind, target, rhs) with
                    {
                        OperatorSpan = children[1].Span,
                        Route = targetRoute, PersistenceOperand = 1,
                        Bind = new(targetRoute, alias ? carrier!.Route : null, alias),
                        Request = imported ? new(targetRoute,V6Rights.Bind,V6Rights.Bind,target.Span) : null,
                    };
                }
                case "statement":
                    return children.Length == 1 ? BindAt(0) : Wrap(V6BoundKind.Evaluate, BindAt(0));
                case "emit":
                {
                    if (children.Length == 3)
                        return Wrap(V6BoundKind.Emit, BindAt(0)) with
                        { PersistenceOperand = 0, OperatorSpan = children[^2].Span };
                    if (children.Length == 4 && RoleTerminal(children[1]) is not null)
                        return Wrap(V6BoundKind.Emit, ApplyRole(BindAt(0), children[1])) with
                        { PersistenceOperand = 0, OperatorSpan = children[^2].Span };
                    throw work.Error("binder", "E_BINDER_UNSUPPORTED", "Unsupported emit operand shape.", node.Span);
                }
                case "conditional":
                {
                    var test = BindConstrained(children[0],scope,frame,depth,
                        value => RequireBoolean(value,children[1].Span));
                    return Wrap(V6BoundKind.Conditional, test, Following(test, () => BindAt(children.Length - 1))) with
                    {
                        Operator = "IF", OperatorSpan = children[1].Span
                    };
                }
                case "repetition":
                    return Wrap(V6BoundKind.Repeat) with { OperatorSpan = children[0].Span };
                case "list_value":
                {
                    var elements = BindOrdered(children.Where(static child => child.Category == "expression"), BindChild);
                    return new V6BoundNode(V6BoundKind.List,node.Span,new(V6ValueKind.List),elements,ListCount:elements.Length)
                    { Provenance = V6CarrierProof.Aggregate(elements, node.Span, work) };
                }
                case "group":
                {
                    var child = BindAt(1);
                    return Group(node.Span, child);
                }
                case "operand" when children.Length == 2 && RoleTerminal(children[1]) is not null:
                    return ApplyRole(BindAt(0), children[1]);
                case "sum":
                case "product":
                    return FoldChain(children,scope,frame,depth);
                case "grouping":
                {
                    if (children.Length == 1)
                        return BindAt(0);
                    // The grammar exposes a flat WITH chain. An explicit
                    // parenthesized group is one operand, never flattened.
                    var parts = BindOrdered(children.Where((_, index) => index % 2 == 0), BindChild);
                    work.Charge(node.Span, parts.Length);
                    return new V6BoundNode(V6BoundKind.GroupedResult, node.Span,
                        new(V6ValueKind.List), parts, "WITH", children[1].Span, ListCount: parts.Length)
                    { Provenance = V6CarrierProof.Aggregate(parts, node.Span, work),
                        HasFlowEffects = parts.Any(part => part.HasFlowEffects) };
                }
                case "equality":
                {
                    if (children.Length == 1)
                        return BindAt(0);
                    var left = Consume(BindAt(0));
                    var right = Following(left, () => Consume(BindAt(2)));
                    return Binary(left, children[1], right);
                }
                case "unary" when children.Length == 2:
                    return Negate(node, children[0], children[1], scope, frame, depth);
                case "expression" when children.Length == 2 && children[1].Category == "NOT":
                {
                    var value = BindConstrained(children[0], scope, frame, depth,
                        candidate => RequireBoolean(candidate, children[1].Span));
                    return new(V6BoundKind.Unary, node.Span,
                        V6Arithmetic.Evaluate("NOT", value.Value, null, children[1].Span, work),
                        [value], "NOT", children[1].Span);
                }
                case "postfix" when children.Length > 1 && children[1].Category == "selector":
                {
                    var result = BindAt(0);
                    for (var i = 1; i < children.Length; i++)
                        result = Select(result, children[i], scope, frame, depth);
                    return result;
                }
                case "command" when children.Length == 2:
                    return BindAt(0);
                case "external":
                case "inner":
                case "grouped":
                case "combined":
                case "pipeline":
                    return Call(node, children, scope, frame, depth);
                case "read":
                case "reference":
                case "named_postfix":
                case "qualified_selection":
                case "prefixed_named":
                    return Scoped(node, children, scope, frame, depth);
                case "parameter_transfer":
                case "parameter_value":
                    return Parameter(node, children, scope, frame);
                default:
                    if (children.Length == 1)
                        return BindAt(0);
                    throw work.Error("binder", "E_BINDER_UNSUPPORTED",
                        $"The {node.Category} production has no static binding implementation.", node.Span);
            }
            V6BoundNode BindChild(V6SyntaxCandidate child) => Node(child, scope, frame, depth);
        }

        private V6Route? Receiver(V6DeclaredSymbol callable, V6DeclarationSignature signature, Scope scope)
        {
            work.ChargeLength(signature.Span, callable.SymbolId.Length);
            conventions.TryGetValue(callable.SymbolId, out var frame);
            var convention = frame?.Convention ?? (scope.OwnerSymbolId is not null ? V6CallConvention.Inner : V6CallConvention.Ordinary);
            if (convention == V6CallConvention.Ordinary)
                return null;
            if (convention == V6CallConvention.Inner)
            {
                if (scope.OwnerSymbolId is not { } ownerId || scope.Parent is null)
                    throw work.Error("binder", "E_CONTEXT", "Inner callable requires a lexical object owner.", signature.Span);
                work.ChargeLength(signature.Span, ownerId.Length);
                var owner = symbolById[ownerId];
                if (frame?.ReceiverSymbolId is not null && frame.ReceiverSymbolId != ownerId)
                    throw new ArgumentException("An inner receiver must be its declared object owner.");
                return Route(scope.Parent, owner, signature.Span);
            }
            if (signature.Parameters.Count == 0)
                throw work.Error("binder", "E_ARITY", "An external signature requires a receiver slot.", signature.Span);
            if (frame!.ReceiverSymbolId is { } receiverId)
            {
                work.ChargeLength(signature.Span, receiverId.Length);
                if (frame.BorrowFrameId is not { } borrowId)
                    throw new ArgumentException("A concrete receiver requires a borrow-frame witness.");
                work.ChargeLength(signature.Span, borrowId.Length);
                if (string.IsNullOrWhiteSpace(borrowId) || !symbolById.TryGetValue(receiverId, out var symbol) ||
                    symbol.Kind != V6DeclarationKind.Object || symbol.EntityId is null ||
                    !hostBySymbol.TryGetValue(receiverId, out var host) || host.NominalName is null)
                    throw new ArgumentException("Receiver must identify a declared host object with nominal provenance.");
                work.ChargeLength(signature.Span, host.NominalName.Length);
                var receiverType = signature.Parameters[0].TypeText;
                work.ChargeLength(signature.Parameters[0].Span, receiverType.Length);
                if (V6SyntaxContext.CanonicalSpelling(host.NominalName) != V6SyntaxContext.CanonicalSpelling(receiverType))
                    throw new ArgumentException("Receiver nominal type disagrees with the callable signature.");
                if (!scopes[0].Symbols.TryGetValue(symbol.CanonicalName, out var rootSymbol) || !ReferenceEquals(rootSymbol, symbol))
                    throw new ArgumentException("Concrete external receiver must name its exact root route.");
                return Route(scopes[0], symbol, signature.Span);
            }
            if (frame.BorrowFrameId is not null)
                throw new ArgumentException("A concrete borrow frame requires a receiver.");
            // This identity denotes a verified frame slot, not a concrete runtime entity.
            work.ChargeLength(signature.Span, signature.Id.Length);
            var slot = signature.Id + ":receiver";
            return new(scope.Id, slot, slot, ["bu"]);
        }

        private V6BoundNode Surface(V6SyntaxCandidate node, V6Surface surface, Scope scope, Frame? frame)
        {
            if (surface.Literal is { } literal)
                return Literal(literal);
            if (node.Category == "SELF")
            {
                var receiver = frame?.Receiver ?? throw work.Error("binder", "E_CONTEXT",
                    "SELF requires an implicit receiver.", node.Span);
                return new V6BoundNode(V6BoundKind.Reference, node.Span, new(V6ValueKind.Reference), [],
                    Route: receiver, Borrowed: true, BorrowFrameId: frame?.BorrowFrameId,
                    Request: new(receiver, V6Rights.Access, V6Rights.Access, node.Span, Borrowed: true))
                { IsSelfReference = true, Provenance = V6CarrierProof.ForReference(node.Span, receiver, true, frame?.BorrowFrameId) };
            }
            if (node.Category is "NAME" or "TARGET" or "READ" or "TRANSFER" or "CONFIGURE" or "INNER" or "ENTER")
                return NamedSurface(node, scope);
            if (node.Category is "BARE" or "EXPLICIT")
                return CallWithTarget(node, scope, V6CallConvention.Ordinary, null, null, [], null);
            throw work.Error("binder", "E_BINDER_UNSUPPORTED",
                $"The {node.Category} surface has no static binding implementation.", node.Span);
        }

        private V6DeclaredSymbol Lookup(Scope? scope, string key, SourceSpan span)
        {
            for (; scope is not null; scope = scope.Parent)
            {
                work.ChargeLength(span, key.Length);
                if (scope.Symbols.TryGetValue(key, out var symbol))
                    return symbol;
            }
            throw work.Error("binder", "E_NOT_FOUND", "Name does not resolve in its lexical scope.", span);
        }

        private V6Route Route(Scope scope, V6DeclaredSymbol symbol, SourceSpan span)
        {
            for (Scope? current = scope; current is not null; current = current.Parent)
            {
                work.ChargeLength(span, symbol.CanonicalName.Length);
                if (current.Symbols.TryGetValue(symbol.CanonicalName, out var entry) && ReferenceEquals(entry, symbol))
                    return new(current.Id, symbol.SymbolId, symbol.EntityId ?? symbol.SymbolId, symbol.Path);
            }
            throw new InvalidOperationException("The selected symbol must belong to the lexical chain.");
        }

        private string Raw(SourceSpan span)
        {
            work.ChargeLength(span, span.ByteLength);
            return syntax.Source.GetText(span);
        }
    }
}
