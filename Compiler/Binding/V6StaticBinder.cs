using Nopen.Compiler.Declarations;
using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.Binding;

/// <summary>Source-only entry point for static binding. A failure never publishes a partial graph.</summary>
internal static partial class V6StaticBinder
{
    internal static V6BoundNode Bind(V6ProgramSyntax syntax, V6DeclarationResult declarations,
        IReadOnlyList<V6CallableFrame> frames, IReadOnlyList<V6HostBinding> hosts, V6BindingWork work)
    {
        ArgumentNullException.ThrowIfNull(syntax);
        ArgumentNullException.ThrowIfNull(declarations);
        if (declarations.Diagnostics.Count != 0)
            throw new ArgumentException("Static binding requires a successful declaration result.", nameof(declarations));
        return new Analysis(syntax, declarations, frames, hosts, work).Bind();
    }

    private sealed partial class Analysis
    {
        private readonly V6ProgramSyntax syntax;
        private readonly V6BindingWork work;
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

        private readonly Dictionary<(V6SyntaxCandidate Node, int Scope, Frame? Frame), V6BoundNode> bound = [];

        internal Analysis(V6ProgramSyntax syntax, V6DeclarationResult declarations,
            IReadOnlyList<V6CallableFrame> frames, IReadOnlyList<V6HostBinding> hosts, V6BindingWork work)
        {
            this.syntax = syntax;
            this.work = work;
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

        internal V6BoundNode Bind() => Node(syntax.Root, scopes[0], null, 0);

        private V6BoundNode Node(V6SyntaxCandidate node, Scope scope, Frame? frame, int depth)
        {
            work.Charge(node.Span);
            if (depth >= 192)
                throw work.Error("binder", "E_RESOURCE", "Static binding semantic nesting limit exceeded.", node.Span);
            var key = (node, scope.Id, frame);
            if (bound.TryGetValue(key, out var cached))
                return cached;
            if (node.Surface is { } surface)
            {
                var terminal = Surface(node, surface, scope, frame);
                bound.Add(key, terminal);
                return terminal;
            }
            V6BoundNode? selected = null;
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
                throw failure ?? work.Error("binder", "E_BINDER_UNSUPPORTED",
                    $"No supported production for {node.Category}.", node.Span);
            bound.Add(key, selected);
            return selected;
        }

        private bool PreferBare(V6BoundNode call, V6BoundNode access)
        {
            if (call.Call is not { Bare:true, Convention:V6CallConvention.Ordinary, Explicit.Count:0 } ||
                call.Route is null || access.Kind != V6BoundKind.Evaluate ||
                access.Children is not [{ Kind:V6BoundKind.Reference, Route:{ } referenced, Request:null }])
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
            var pending = new Stack<(V6BoundNode, V6BoundNode)>();
            pending.Push((a, b));
            SourceSpan? distinctSignature = null;
            while (pending.TryPop(out var pair))
            {
                var (x, y) = pair;
                work.Charge(x.Span);
                if (ReferenceEquals(x, y))
                    continue;
                if (x.Value.Constant is string text)
                    work.ChargeLength(x.Span, text.Length);
                var id = x.Route?.SymbolId;
                if (id is not null)
                    work.ChargeLength(x.Span, id.Length);
                if (x.Call is { } call)
                    work.ChargeLength(x.Span, call.SignatureId.Length);
                // A call's receiver and operands may diverge before its callable
                // spelling. Inspect them in source order before its call identity.
                if (x.Call is { } xc && y.Call is { } yc && x.Children.Count == y.Children.Count)
                {
                    var count = x.Children.Count;
                    work.Charge(x.Span, count * (1 + System.Numerics.BitOperations.Log2((uint)Math.Max(1,count))));
                    var xs = x.Children.OrderBy(c=>c.Span.Start.ByteOffset).ToArray();
                    var ys = y.Children.OrderBy(c=>c.Span.Start.ByteOffset).ToArray();
                    for (var i = xs.Length - 1; i >= 0; i--)
                        pending.Push((xs[i],ys[i]));
                    if (xc.SignatureId != yc.SignatureId)
                        distinctSignature ??= x.OperatorSpan ?? x.Span;
                    continue;
                }
                if (x.Kind != y.Kind || x.Value.Kind != y.Value.Kind || !Equals(x.Value.Constant, y.Value.Constant) ||
                    x.Operator != y.Operator ||
                    x.Call?.SignatureId != y.Call?.SignatureId || x.Requested != y.Requested || x.Required != y.Required ||
                    id != y.Route?.SymbolId || x.Borrowed != y.Borrowed || !RequestsEqual(x.Request, y.Request) ||
                    x.Children.Count != y.Children.Count)
                {
                    var left = x.OperandSpan ?? x.Span;
                    var right = y.OperandSpan ?? y.Span;
                    return x.Route?.SymbolId != y.Route?.SymbolId
                        ? FirstWord(left.Start.ByteOffset <= right.Start.ByteOffset ? left : right)
                        : x.OperatorSpan ?? x.Span;
                }
                work.Charge(x.Span, x.Children.Count);
                for (var i = x.Children.Count - 1; i >= 0; i--)
                    pending.Push((x.Children[i], y.Children[i]));
            }
            return distinctSignature;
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

        private bool RequestsEqual(V6PermissionRequest? left, V6PermissionRequest? right)
        {
            if (left is null || right is null)
                return left is null && right is null;
            work.ChargeLength(left.Span, left.Route.SymbolId.Length);
            work.ChargeLength(left.Span, left.Route.EntityId.Length);
            if (left.Route.ScopeId != right.Route.ScopeId || left.Route.SymbolId != right.Route.SymbolId ||
                left.Route.EntityId != right.Route.EntityId || left.Requested != right.Requested ||
                left.Required != right.Required || left.Borrowed != right.Borrowed ||
                left.ReceiverRebind != right.ReceiverRebind || left.Tuple?.Count != right.Tuple?.Count)
                return false;
            if (left.Tuple is null)
                return true;
            work.Charge(left.Span, left.Tuple.Count);
            return left.Tuple.SequenceEqual(right.Tuple!);
        }

        private V6BoundNode Production(V6SyntaxCandidate node, V6SyntaxCandidate[] children, Scope scope, Frame? frame, int depth)
        {
            V6BoundNode BindAt(int index) => Node(children[index], scope, frame, depth);
            V6BoundNode Wrap(V6BoundKind kind, params V6BoundNode[] parts) =>
                new(kind, node.Span, new(V6ValueKind.Unknown), parts);

            switch (node.Category)
            {
                case "program":
                    return Wrap(V6BoundKind.Program, children.Select(BindChild).ToArray());
                case "body":
                    return Wrap(V6BoundKind.Body, Node(children[1], bodies[node.Span], frame, depth));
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
                    var body = Node(children[^1], scope, callee, depth);
                    return Wrap(V6BoundKind.Declaration, body) with { Route = Route(scope, symbol, node.Span) };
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
                    var target = BindAt(0);
                    var rhs = BindAt(2);
                    var targetRoute = target.Route!;
                    work.ChargeLength(target.Span, targetRoute.SymbolId.Length);
                    var imported = symbolById[targetRoute.SymbolId].EntityId is not null;
                    var alias = rhs.Kind == V6BoundKind.Reference && rhs.Route is not null;
                    if (alias && rhs.Request is null)
                        rhs = rhs with { Request = new(rhs.Route!, V6Rights.Access, V6Rights.Access, rhs.Span, Borrowed:rhs.Borrowed) };
                    return Wrap(V6BoundKind.Bind, target, rhs) with
                    {
                        OperatorSpan = children[1].Span,
                        Route = targetRoute,
                        Bind = new(targetRoute, alias ? rhs.Route : null, alias),
                        Request = imported ? new(targetRoute,V6Rights.Bind,V6Rights.Bind,target.Span) : null,
                    };
                }
                case "statement":
                    return children.Length == 1 ? BindAt(0) : Wrap(V6BoundKind.Evaluate, BindAt(0));
                case "emit":
                {
                    if (children.Length == 3)
                        return Wrap(V6BoundKind.Emit, BindAt(0));
                    if (children.Length == 4 && RoleTerminal(children[1]) is not null)
                        return Wrap(V6BoundKind.Emit, ApplyRole(BindAt(0), children[1]));
                    throw work.Error("binder", "E_BINDER_UNSUPPORTED", "Unsupported emit operand shape.", node.Span);
                }
                case "conditional":
                {
                    var test = BindAt(0);
                    RequireBoolean(test, children[1].Span);
                    return Wrap(V6BoundKind.Conditional, test, BindAt(children.Length - 1));
                }
                case "repetition":
                    return Wrap(V6BoundKind.Repeat);
                case "list_value":
                    return new(V6BoundKind.List, node.Span, new(V6ValueKind.List),
                        children.Where(c => c.Category == "expression").Select(BindChild).ToArray());
                case "group":
                {
                    var child = BindAt(1);
                    return new(V6BoundKind.Group, node.Span, child.Value, [child], Route: child.Route,
                        Borrowed: child.Borrowed);
                }
                case "operand" when children.Length == 2 && RoleTerminal(children[1]) is not null:
                    return ApplyRole(BindAt(0), children[1]);
                case "sum":
                case "product":
                case "grouping":
                case "equality":
                {
                    var result = BindAt(0);
                    for (var i = 1; i < children.Length; i += 2)
                        result = Binary(result, children[i], BindAt(i + 1));
                    return result;
                }
                case "unary" when children.Length == 2:
                    return Negate(node, children[0], children[1], scope, frame, depth);
                case "expression" when children.Length == 2 && children[1].Category == "NOT":
                {
                    var value = BindAt(0);
                    RequireBoolean(value, children[1].Span);
                    return new(V6BoundKind.Unary, node.Span,
                        new(V6ValueKind.Int, value.Value.Constant is long flag ? 1 - flag : null),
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
            if (!conventions.TryGetValue(callable.SymbolId, out var frame) || frame.Convention == V6CallConvention.Ordinary)
                return null;
            if (frame.Convention == V6CallConvention.Inner)
            {
                if (scope.OwnerSymbolId is not { } ownerId || scope.Parent is null)
                    throw work.Error("binder", "E_CONTEXT", "Inner callable requires a lexical object owner.", signature.Span);
                work.ChargeLength(signature.Span, ownerId.Length);
                var owner = symbolById[ownerId];
                if (frame.ReceiverSymbolId is not null && frame.ReceiverSymbolId != ownerId)
                    throw new ArgumentException("An inner receiver must be its declared object owner.");
                return Route(scope.Parent, owner, signature.Span);
            }
            if (signature.Parameters.Count == 0)
                throw work.Error("binder", "E_ARITY", "An external signature requires a receiver slot.", signature.Span);
            if (frame.ReceiverSymbolId is { } receiverId)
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
                return new(V6BoundKind.Reference, node.Span, new(V6ValueKind.Reference), [], Route: receiver, Borrowed: true);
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
