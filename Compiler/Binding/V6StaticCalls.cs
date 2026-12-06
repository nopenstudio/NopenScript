using Nopen.Compiler.Declarations;
using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.Binding;

internal static partial class V6StaticBinder
{
    private sealed partial class Analysis
    {
        private readonly Dictionary<string, V6HostBinding> hostBySymbol = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Scope> ownerBySymbol = new(StringComparer.Ordinal);
        private readonly Dictionary<string, V6DeclaredSymbol> symbolById = new(StringComparer.Ordinal);

        private void RegisterHosts(IReadOnlyList<V6HostBinding> hosts)
        {
            var span = syntax.Span;
            foreach (var scope in scopes.Values)
                foreach (var symbol in scope.Symbols.Values)
                {
                    work.ChargeLength(span, symbol.SymbolId.Length);
                    symbolById.Add(symbol.SymbolId, symbol);
                }

            // B1 owner's canonical path and immutable symbol identity are the authoritative route.
            foreach (var item in scopes.Values)
                foreach (var symbol in item.Symbols.Values)
                    if (symbol.Kind == V6DeclarationKind.Object)
                    {
                        work.ChargeLength(span, symbol.SymbolId.Length);
                        if (ownerScopeIds.TryGetValue(symbol.SymbolId, out var owner))
                            ownerBySymbol.Add(symbol.SymbolId, scopes[owner]);
                    }

            foreach (var host in hosts)
            {
                work.Charge(span);
                if (host?.Path is null || host.Path.Count == 0 || host.Signatures is null ||
                    host.EntityId is null || host.Value is null)
                    throw new ArgumentException("Incomplete static host binding.", nameof(hosts));
                var current = scopes[0];
                V6DeclaredSymbol? symbol = null;
                for (var i = 0; i < host.Path.Count; i++)
                {
                    var component = host.Path[i] ?? throw new ArgumentException("Missing host path component.", nameof(hosts));
                    work.ChargeLength(span, component.Length);
                    var key = V6SyntaxContext.CanonicalSpelling(component);
                    if (!current.Symbols.TryGetValue(key, out symbol))
                        throw new ArgumentException("Host path is absent from declaration inventory.", nameof(hosts));
                    if (i + 1 < host.Path.Count)
                    {
                        work.ChargeLength(span, symbol.SymbolId.Length);
                        if (!ownerBySymbol.TryGetValue(symbol.SymbolId, out current!))
                            throw new ArgumentException("Host path has no qualified owner in declaration inventory.", nameof(hosts));
                    }
                }
                work.ChargeLength(span, host.EntityId.Length);
                work.ChargeLength(span, symbol!.SymbolId.Length);
                if (symbol.EntityId != host.EntityId || !hostBySymbol.TryAdd(symbol.SymbolId, host) ||
                    host.Signatures.Count != 0 && symbol.Kind != V6DeclarationKind.Callable)
                    throw new ArgumentException("Host binding identity or kind disagrees with declarations.", nameof(hosts));
                if (!Enum.IsDefined(host.Value.Kind) || host.Value.Constant is not null)
                    throw new ArgumentException("Host payload kinds must be valid and cannot include unchecked constants.", nameof(hosts));
                foreach (var signature in host.Signatures)
                    ValidateSignature(signature, span);
            }
        }

        private void ValidateSignature(V6ManifestSignature signature, SourceSpan span)
        {
            work.Charge(span);
            if (signature?.Id is null || signature.Explicit is null ||
                !Enum.IsDefined(signature.Convention) ||
                (signature.Convention == V6CallConvention.Ordinary) != (signature.Receiver is null) ||
                signature.Destination is not null && signature.Convention != V6CallConvention.Inner)
                throw new ArgumentException("Invalid callable signature.", nameof(signature));
            work.ChargeLength(span, signature.Id.Length);
            if (string.IsNullOrWhiteSpace(signature.Id))
                throw new ArgumentException("Callable signature identity is required.", nameof(signature));
            if (signature.Receiver is { } receiver)
                Slot(receiver);
            if (signature.Destination is { } destination)
                Slot(destination);
            foreach (var parameter in signature.Explicit)
                Slot(parameter);

            void Slot(V6ManifestParameter slot)
            {
                work.Charge(span);
                if (slot is null || !Enum.IsDefined(slot.Mode) || !Enum.IsDefined(slot.Type) ||
                    ((int)slot.Required & ~1023) != 0 ||
                    slot.Mode == V6ArgumentMode.Value && (slot.Required & ~(V6Rights.Configure | V6Rights.Read)) != 0 ||
                    slot.Mode == V6ArgumentMode.Ref && (slot.Required & V6Rights.Row) != 0 ||
                    slot.Mode == V6ArgumentMode.Row && ((slot.Required & V6Rights.Row) == 0 ||
                        (slot.Required & (V6Rights.Configure | V6Rights.Read)) == 0))
                    throw new ArgumentException("Invalid parameter mode or manifest roles.", nameof(signature));
                if (slot.NominalName is { } nominal)
                    work.ChargeLength(span, nominal.Length);
            }
        }

        private V6BoundNode NamedSurface(V6SyntaxCandidate node, Scope scope, Scope? qualified = null)
        {
            var surface = node.Surface!;
            var span = surface.NameSpan ?? node.Span;
            var key = V6SyntaxContext.CanonicalSpelling(Raw(span));
            var symbol = qualified is null ? Lookup(scope, key, span) :
                qualified.Symbols.GetValueOrDefault(key) ?? throw work.Error("binder", "E_NOT_FOUND", "Owner has no member with this name.", span);
            var route = Route(qualified ?? scope, symbol, span);
            var rights = surface.Role switch
            {
                SuffixRole.Read => V6Rights.Read, SuffixRole.Configure => V6Rights.Configure,
                SuffixRole.Transfer => V6Rights.Transfer, SuffixRole.Enter => V6Rights.Enter,
                SuffixRole.Inner => V6Rights.Inner, _ => V6Rights.None
            };
            var read = rights == V6Rights.Read;
            work.ChargeLength(span, route.SymbolId.Length);
            hostBySymbol.TryGetValue(route.SymbolId, out var host);
            var value = read && host is not null ? host.Value :
                new(read ? V6ValueKind.Unknown : symbol.Kind == V6DeclarationKind.Callable ? V6ValueKind.Command : V6ValueKind.Reference);
            var roleSpan = surface.RoleSpan ?? span;
            return new(read ? V6BoundKind.Read : V6BoundKind.Reference, node.Span, value, [],
                OperatorSpan: surface.RoleSpan, Route: route,
                Request: rights == V6Rights.None ? null : new(route, rights, rights, roleSpan, Borrowed: host?.Borrowed == true),
                Requested: rights, Borrowed: !read && host?.Borrowed == true);
        }

        private V6BoundNode ApplyRole(V6BoundNode operand, V6SyntaxCandidate terminal)
        {
            var role = terminal.Surface!.Role switch
            {
                SuffixRole.Read => V6Rights.Read, SuffixRole.Configure => V6Rights.Configure,
                SuffixRole.Transfer => V6Rights.Transfer, _ => V6Rights.None,
            };
            var span = terminal.Surface.RoleSpan ?? terminal.Span;
            return operand with
            {
                OperatorSpan = span, Requested = role,
                Request = operand.Route is { } route ? new(route, role, role, span, Borrowed: operand.Borrowed) : null,
            };
        }

        private V6BoundNode Call(V6SyntaxCandidate node, V6SyntaxCandidate[] children, Scope scope, Frame? frame, int depth)
        {
            var target = children.FirstOrDefault(c => c.Category == "VERB") ??
                throw work.Error("binder", "E_BINDER_UNSUPPORTED", "Missing connected callable terminal.", node.Span);
            V6BoundNode? owner = null, receiver = null, destination = null;
            V6BoundNode[] args = [];
            Scope? exactOwner = null;
            var convention = node.Category switch
            {
                "external" or "combined" => V6CallConvention.External,
                "inner" => V6CallConvention.Inner,
                _ => V6CallConvention.Ordinary,
            };

            if (children.Any(c => c.Category == "ENTER"))
                throw work.Error("binder", "E_BINDER_UNSUPPORTED", "Scoped invocation requires full owner projection.", node.Span);
            if (node.Category == "inner")
            {
                owner = Node(children.Single(c => c.Category == "INNER"), scope, frame, depth);
                work.ChargeLength(node.Span, owner.Route!.SymbolId.Length);
                if (!ownerBySymbol.TryGetValue(owner.Route.SymbolId, out exactOwner))
                    throw work.Error("binder", "E_NOT_FOUND", "The owner does not declare a callable scope.", owner.Span);
                receiver = owner;
                var destinationNode = children.SingleOrDefault(c => c.Category == "destination");
                if (destinationNode is not null)
                    destination = Node(destinationNode, scope, frame, depth);
            }
            else if (node.Category == "external")
                receiver = Node(children.First(), scope, frame, depth);
            else if (node.Category == "combined")
            {
                receiver = Node(children.First(), scope, frame, depth);
                var rights = V6Rights.Transfer | V6Rights.Configure;
                receiver = receiver with { Request = new(receiver.Route!, rights, rights, receiver.Span), Requested = rights };
                args = [Node(children.Single(c => c.Category == "operand"), scope, frame, depth)];
            }
            else if (node.Category == "pipeline")
                args = [Node(children.Single(c => c.Category == "expression"), scope, frame, depth)];
            else
            {
                if (children.Length != 3 || children[1].Surface?.Role is null)
                    throw work.Error("binder", "E_BINDER_UNSUPPORTED", "Scoped grouped operand requires complete route projection.", node.Span);
                args = [ApplyRole(Node(children[0], scope, frame, depth), children[1])];
            }

            if (children.SingleOrDefault(c => c.Category == "arguments") is { } argumentNode)
            {
                var families = packed.Of(argumentNode).Take(2).ToArray();
                if (families.Length != 1)
                    throw work.Error("binder", "E_BINDER_UNSUPPORTED", "Packed argument alternatives require complete candidate resolution.", argumentNode.Span);
                args = families[0].Where(c => c.Category == "operand").Select(c => Node(c, scope, frame, depth)).ToArray();
            }
            return CallWithTarget(target, scope, convention, receiver, destination, args, exactOwner, node.Span);
        }

        private V6BoundNode CallWithTarget(V6SyntaxCandidate target, Scope scope, V6CallConvention convention,
            V6BoundNode? receiver, V6BoundNode? destination, V6BoundNode[] args, Scope? owner, SourceSpan? fullSpan = null)
        {
            var reference = NamedSurface(target, scope, owner);
            var route = reference.Route!;
            var callSpan = target.Surface?.RoleSpan ?? target.Span;
            work.ChargeLength(callSpan, route.SymbolId.Length);
            var symbol = symbolById[route.SymbolId];
            if (symbol.Kind != V6DeclarationKind.Callable)
                throw work.Error("binder", "E_NOT_CALLABLE", "Selected entity is not callable.", callSpan);
            var signatures = hostBySymbol.TryGetValue(route.SymbolId, out var host) ? host.Signatures : [];
            if (signatures.Count == 0 && convention == V6CallConvention.Ordinary &&
                symbol.Signatures.Count == 1 && symbol.Signatures[0].Parameters.Count == 0)
                signatures = [new(symbol.Signatures[0].Id, convention, null, null, [])];
            if (signatures.Count == 0)
                throw work.Error("binder", "E_BINDER_UNSUPPORTED", "Callable has no supported static signature.", callSpan);

            V6ManifestSignature? accepted = null;
            V6BoundNode[]? acceptedArgs = null;
            var shapeMatched = false;
            foreach (var signature in signatures)
            {
                work.Charge(callSpan);
                var actualArgs = args;
                if (args.Length == 1 && args[0].Kind == V6BoundKind.Group &&
                    args[0].Children[0].Kind == V6BoundKind.GroupedResult && signature.Explicit.Count > 1)
                    actualArgs = SplitGrouped(args[0], callSpan);
                if (signature.Convention != convention || signature.Explicit.Count != actualArgs.Length ||
                    (signature.Receiver is null) != (receiver is null) ||
                    (signature.Destination is null) != (destination is null))
                    continue;
                shapeMatched = true;
                if (!Fits(signature.Receiver, receiver) || !Fits(signature.Destination, destination))
                    continue;
                var fit = true;
                for (var i = 0; fit && i < actualArgs.Length; i++)
                    fit = Fits(signature.Explicit[i], actualArgs[i]);
                if (!fit)
                    continue;
                if (accepted is not null)
                    throw work.Error("binder", "E_AMBIG", "Distinct static signatures match.", callSpan);
                accepted = signature;
                acceptedArgs = actualArgs;
            }
            if (accepted is null)
                throw work.Error("binder", shapeMatched ? "E_TYPE" : "E_ARITY", "No signature accepts the arguments.", callSpan);
            args = acceptedArgs!;
            if (receiver is not null)
            {
                if (convention == V6CallConvention.Inner && receiver.Route is { } receiverRoute)
                {
                    var ownerGate = receiver;
                    var needed = accepted.Receiver!.Required;
                    receiver = receiver with
                    {
                        Children = [ownerGate], Requested = needed,
                        Request = new(receiverRoute, needed, needed, receiver.OperatorSpan ?? receiver.Span,
                            Borrowed: receiver.Borrowed),
                    };
                }
                else
                    receiver = Require(receiver, accepted.Receiver!);
            }
            if (destination is not null)
                destination = Require(destination, accepted.Destination!);
            args = args.Select((arg, index) => Require(arg, accepted.Explicit[index])).ToArray();
            reference = reference with { Request = new(route, V6Rights.Call, V6Rights.Call, callSpan) };
            var parts = new List<V6BoundNode> { reference };
            if (receiver is not null)
                parts.Add(receiver);
            if (destination is not null)
                parts.Add(destination);
            parts.AddRange(args);
            return new(V6BoundKind.Call, fullSpan ?? target.Span, new(V6ValueKind.Result), parts.ToArray(),
                OperatorSpan: callSpan, Route: route, Call: new(accepted.Id, convention, route, receiver, destination, args));
        }

        private V6BoundNode[] SplitGrouped(V6BoundNode group, SourceSpan span)
        {
            var parts = new List<V6BoundNode>();
            var pending = new Stack<V6BoundNode>();
            pending.Push(group.Children[0]);
            while (pending.TryPop(out var next))
            {
                work.Charge(span);
                if (next.Kind == V6BoundKind.GroupedResult)
                {
                    pending.Push(next.Children[1]);
                    pending.Push(next.Children[0]);
                }
                else
                {
                    var at = group.OperatorSpan ?? span;
                    parts.Add(next with
                    {
                        Requested = group.Requested, OperatorSpan = at,
                        Request = next.Route is { } route ? new(route, group.Requested, group.Requested, at,
                            Borrowed: next.Borrowed) : null,
                    });
                }
            }
            return parts.ToArray();
        }

        private static V6BoundNode Require(V6BoundNode operand, V6ManifestParameter parameter)
        {
            var requested = operand.Request?.Requested ?? operand.Requested;
            if (operand.Request is { } request)
                return operand with { Request = request with { Required = parameter.Required | request.Required } };
            return operand with { Requested = requested, Required = parameter.Required };
        }

        private bool Fits(V6ManifestParameter? slot, V6BoundNode? value)
        {
            if (slot is null || value is null)
                return slot is null && value is null;
            work.Charge(value.Span);
            if (slot.Mode == V6ArgumentMode.Row)
                return false;
            if (slot.Mode == V6ArgumentMode.Ref)
            {
                if (value.Route is not { } route)
                    return false;
                work.ChargeLength(value.Span, route.SymbolId.Length);
                if (slot.NominalName is not { } nominal)
                    return slot.Type == V6ValueKind.Command && value.Value.Kind == V6ValueKind.Command;
                work.ChargeLength(value.Span, nominal.Length);
                return hostBySymbol.TryGetValue(route.SymbolId, out var host) && host.NominalName == nominal;
            }
            return value.Value.Kind == slot.Type || value.Value.Kind == V6ValueKind.Unknown;
        }
    }
}
