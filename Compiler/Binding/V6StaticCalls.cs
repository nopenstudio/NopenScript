using System.Globalization;
using System.Text;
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
        private readonly Dictionary<string, Scope> scopeBySymbol = new(StringComparer.Ordinal);
        private bool hasSourceCommand;

        private void RegisterHosts(IReadOnlyList<V6HostBinding> hosts)
        {
            var span = syntax.Span;
            foreach (var scope in scopes.Values)
                foreach (var symbol in scope.Symbols.Values)
                {
                    work.ChargeLength(span, symbol.SymbolId.Length);
                    symbolById.Add(symbol.SymbolId, symbol);
                    scopeBySymbol.Add(symbol.SymbolId, scope);
                    hasSourceCommand |= symbol.Signatures.Count != 0;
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
                ValidatePayload(host.Value, span);
                var signatureIds = new HashSet<string>(StringComparer.Ordinal);
                var shapes = new HashSet<string>(StringComparer.Ordinal);
                foreach (var signature in host.Signatures)
                {
                    ValidateSignature(signature, span);
                    work.ChargeLength(span, signature.Id.Length);
                    if (!signatureIds.Add(signature.Id))
                        throw new ArgumentException("Duplicate callable signature identity.");
                    if (!shapes.Add(ShapeKey(signature,span)))
                        throw new ArgumentException("Duplicate callable signature shape.");
                }
            }
        }

        private string ShapeKey(V6ManifestSignature signature, SourceSpan span)
        {
            var key = new StringBuilder();
            Number((int)signature.Convention);
            Number(signature.Explicit.Count);
            Slot(signature.Receiver);
            Slot(signature.Destination);
            foreach (var parameter in signature.Explicit)
                Slot(parameter);
            work.ChargeLength(span,key.Length);
            return key.ToString();

            void Number(int n) => key.Append(n.ToString(CultureInfo.InvariantCulture)).Append(':');
            void Slot(V6ManifestParameter? parameter)
            {
                work.Charge(span);
                if (parameter is null)
                {
                    key.Append('X');
                    return;
                }
                Number((int)parameter.Mode);
                Number((int)parameter.Type);
                Number((int)parameter.Required);
                Text(parameter.NominalModule);
                Text(parameter.NominalName);
            }
            void Text(string? text)
            {
                Number(text?.Length ?? -1);
                if (text is null)
                    return;
                work.ChargeLength(span,text.Length);
                key.Append(text);
            }
        }

        private void ValidatePayload(V6BoundValue value, SourceSpan span)
        {
            var pending = new Stack<V6BoundValue>();
            pending.Push(value);
            while (pending.TryPop(out var item))
            {
                work.Charge(span);
                if (item?.Constant is string text)
                    work.ChargeLength(span, text.Length);
                if (item is null || !Enum.IsDefined(item.Kind) || !ValidConstant(item) ||
                    item.Items is not null && item.Kind is not (V6ValueKind.List or V6ValueKind.Result))
                    throw new ArgumentException("Host payload does not match its static kind.", nameof(value));
                if (item.Items is not { } children)
                    continue;
                work.Charge(span, children.Count);
                foreach (var child in children)
                    pending.Push(child);
            }
        }

        private static bool ValidConstant(V6BoundValue value) => value.Constant is null || value.Kind switch
        {
            V6ValueKind.Int => value.Constant is long,
            V6ValueKind.Decimal => value.Constant is double real && double.IsFinite(real),
            V6ValueKind.Byte => value.Constant is byte,
            V6ValueKind.Text => value.Constant is string,
            V6ValueKind.Character => value.Constant is string scalar && scalar.EnumerateRunes().Count() == 1,
            _ => false,
        };

        private void ValidateSignature(V6ManifestSignature signature, SourceSpan span)
        {
            work.Charge(span);
            if (signature?.Id is null || signature.Explicit is null ||
                !Enum.IsDefined(signature.Convention) || signature.Result != V6ValueKind.Result ||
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
                if (slot is null || slot.ExactOwnerSymbolId is not null || !Enum.IsDefined(slot.Mode) || !Enum.IsDefined(slot.Type) ||
                    ((int)slot.Required & ~1023) != 0 ||
                    (slot.Required & V6Rights.Destroy) != 0 && (slot.Required & V6Rights.Configure) == 0 ||
                    slot.Type is V6ValueKind.Unknown or V6ValueKind.Null ||
                    slot.Mode == V6ArgumentMode.Ref && slot.Type is not (V6ValueKind.Reference or V6ValueKind.Command) ||
                    slot.Mode == V6ArgumentMode.Value && slot.Type == V6ValueKind.Reference ||
                    (slot.Type == V6ValueKind.Reference) != (slot.NominalName is not null) ||
                    slot.NominalModule is not null && slot.NominalName is null ||
                    slot.Mode == V6ArgumentMode.Value && (slot.Required & ~(V6Rights.Configure | V6Rights.Read)) != 0 ||
                    slot.Mode == V6ArgumentMode.Ref && (slot.Required & V6Rights.Row) != 0 ||
                    slot.Mode == V6ArgumentMode.Row && ((slot.Required & V6Rights.Row) == 0 ||
                        (slot.Required & (V6Rights.Configure | V6Rights.Read)) == 0))
                    throw new ArgumentException("Invalid parameter mode or manifest roles.", nameof(signature));
                if (slot.NominalName is { } nominal)
                {
                    work.ChargeLength(span, nominal.Length);
                    _ = V6SyntaxContext.CanonicalSpelling(nominal);
                }
                if (slot.NominalModule is { } module)
                {
                    work.ChargeLength(span, module.Length);
                    if (string.IsNullOrWhiteSpace(module))
                        throw new ArgumentException("Nominal provider module must be nonblank.", nameof(signature));
                }
            }
        }

        private V6BoundNode NamedSurface(V6SyntaxCandidate node, Scope scope, Scope? qualified = null)
        {
            var surface = node.Surface!;
            var span = surface.NameSpan ?? node.Span;
            var key = V6SyntaxContext.CanonicalSpelling(Raw(span));
            var (symbol, selectedScope, traversed) = FindPath(scope, qualified, key, span);
            var route = Route(selectedScope, symbol, span);
            var rights = surface.Role switch
            {
                SuffixRole.Read => V6Rights.Read, SuffixRole.Configure => V6Rights.Configure,
                SuffixRole.Transfer => V6Rights.Transfer, SuffixRole.Enter => V6Rights.Enter,
                SuffixRole.Inner => V6Rights.Inner, _ => V6Rights.None
            };
            var read = rights == V6Rights.Read;
            work.ChargeLength(span, route.SymbolId.Length);
            hostBySymbol.TryGetValue(route.SymbolId, out var host);
            var binding = OperationFact(route, span);
            var originalHost = IsOriginalHostBinding(route, host, binding);
            var borrowedHost = originalHost && host!.Borrowed;
            var value = read ? binding?.Value ?? ReadValue(route, V6ValueKind.Unknown, span) :
                new(symbol.Kind == V6DeclarationKind.Callable ? V6ValueKind.Command : V6ValueKind.Reference);
            var roleSpan = surface.RoleSpan ?? span;
            var alias = binding?.Alias;
            var request = rights != V6Rights.None ? new V6PermissionRequest(route, rights, rights, roleSpan, Borrowed: borrowedHost) :
                node.Category == "NAME" && (symbol.EntityId is not null || alias is not null) ?
                    new(route, V6Rights.Access, V6Rights.Access, span, Borrowed: borrowedHost) : null;
            if (request is not null)
                request = request with
                { SourceCeilings = alias, AuthorityMask = binding?.AuthorityMask ?? (V6Rights)1023 };
            return new V6BoundNode(read ? V6BoundKind.Read : V6BoundKind.Reference, node.Span, value, traversed,
                OperatorSpan: surface.RoleSpan, Route: route,
                Request: request,
                Requested: rights, Borrowed: !read && borrowedHost, OperandSpan: span, Placement: surface.Placement, TerminalNameSpan: span)
            {
                AliasCeilings = alias,
                AuthorityMask = read && V6CarrierProof.IsScalar(value.Kind) ? (V6Rights)1023 :
                    binding?.AuthorityMask ?? (V6Rights)1023,
                OperationBinding = binding,
                PayloadShape = read ? binding?.Shape : null,
                ListCount = read ? binding?.Shape?.ListCount ?? value.Items?.Count : null,
                Provenance = read ? PayloadProof(value, binding?.Shape, roleSpan, route) :
                    ReferenceProof(route, roleSpan, host, binding)
            };
        }

        private V6Surface? RoleTerminal(V6SyntaxCandidate node)
        {
            if (node.Surface is { Role: not null } terminal)
                return terminal;
            if (node.Category is not ("joined_role" or "spaced_role" or "prefix_role"))
                return null;
            var parts = packed.Of(node).Take(2).ToArray();
            if (parts.Length != 1 || parts[0].Length != 1 || parts[0][0].Surface?.Role is null)
                throw work.Error("binder", "E_BINDER_UNSUPPORTED", "Role syntax has no unique terminal.", node.Span);
            return parts[0][0].Surface;
        }

        private V6BoundNode ApplyRole(V6BoundNode operand, V6SyntaxCandidate terminal)
        {
            var surface = RoleTerminal(terminal) ??
                throw work.Error("binder", "E_BINDER_UNSUPPORTED", "Operand role is missing its source terminal.", terminal.Span);
            var role = surface.Role switch
            {
                SuffixRole.Read => V6Rights.Read, SuffixRole.Configure => V6Rights.Configure,
                SuffixRole.Transfer => V6Rights.Transfer, _ => V6Rights.None,
            };
            var span = surface.RoleSpan ?? terminal.Span;
            var read = role == V6Rights.Read;
            var consumed = read ? Consume(operand) : operand;
            var value = consumed.Value;
            return consumed with
            {
                Value = value, OperatorSpan = span, Requested = role, OperandSpan = operand.OperandSpan ?? operand.Span,
                PayloadShape = consumed.PayloadShape,
                ListCount = consumed.ListCount,
                Provenance = consumed.CarrierProof,
                Placement = surface.Placement, Borrowed = role != V6Rights.Read && operand.Borrowed,
                WholePathRole = operand.WholePathRole ||
                    operand.Children.Count > 0 && operand.Children[0].Request?.Requested == V6Rights.Enter &&
                    span.End.ByteOffset <= operand.Children[0].Span.Start.ByteOffset,
                Request = (role == V6Rights.Configure ? operand.SelectionOwnerRoute ?? operand.Route : consumed.Route) is { } route
                    ? new V6PermissionRequest(route, role, role, span, Borrowed: operand.Borrowed)
                    {
                        SourceCeilings = consumed.AliasCeilings,
                        AuthorityMask = role == V6Rights.Configure && operand.Kind == V6BoundKind.Selection
                            ? operand.OwnerAuthorityMask : operand.AuthorityMask
                    } : null,
            };
        }

        private V6BoundNode Call(V6SyntaxCandidate node, V6SyntaxCandidate[] children, Scope scope, Frame? frame, int depth)
        {
            var target = children.FirstOrDefault(c => c.Category == "VERB") ??
                throw work.Error("binder", "E_BINDER_UNSUPPORTED", "Missing connected callable terminal.", node.Span);
            V6BoundNode? owner = null, receiver = null, destination = null;
            V6SyntaxCandidate? singleOperand = null, argumentRole = null;
            Scope? exactOwner = null;
            var convention = node.Category switch
            {
                "external" or "combined" => V6CallConvention.External,
                "inner" => V6CallConvention.Inner,
                _ => V6CallConvention.Ordinary,
            };

            var pathSteps = new List<V6BoundNode>();
            Scope? operandOwner = null;
            foreach (var enter in children.Where(c => c.Category == "ENTER"))
            {
                var next = NamedSurface(enter, scope, operandOwner);
                pathSteps.Add(next);
                operandOwner = Owner(next.Route!, enter.Span);
            }
            if (node.Category == "inner")
            {
                owner = NamedSurface(children.Single(c => c.Category == "INNER"), scope, operandOwner);
                owner = owner with { Children = [.. pathSteps, .. owner.Children] };
                work.ChargeLength(node.Span, owner.Route!.SymbolId.Length);
                if (!ownerBySymbol.TryGetValue(owner.Route.SymbolId, out exactOwner))
                    throw work.Error("binder", "E_NOT_FOUND", "The owner does not declare a callable scope.", owner.Span);
                receiver = owner;
                var destinationNode = children.SingleOrDefault(c => c.Category == "destination");
                if (destinationNode is not null)
                    destination = Node(destinationNode, scope, frame, depth);
            }
            else if (node.Category == "external")
            {
                var baseNode = children.First(c => c.Category is "TRANSFER" or "CONFIGURE" or "parameter_access");
                receiver = baseNode.Surface is not null ? NamedSurface(baseNode, scope, operandOwner) : Node(baseNode, scope, frame, depth);
                receiver = receiver with { Children = [.. pathSteps, .. receiver.Children] };
            }
            else if (node.Category == "combined")
            {
                receiver = Node(children.First(), scope, frame, depth);
                var rights = V6Rights.Transfer | V6Rights.Configure;
                receiver = receiver with
                {
                    Request = new(receiver.Route!, rights, rights, receiver.Span, Borrowed: receiver.Borrowed)
                        { SourceCeilings = receiver.AliasCeilings, AuthorityMask = receiver.AuthorityMask }, Requested = rights
                };
                singleOperand = children.Single(c => c.Category == "operand");
            }
            else if (node.Category == "pipeline")
                singleOperand = children.Single(c => c.Category == "expression");
            else if (children.Length == 3 && RoleTerminal(children[1]) is not null)
                {
                singleOperand = children[0];
                argumentRole = children[1];
            }
            else if (children.Length == 2)
                singleOperand = children[0];
            else
                throw work.Error("binder", "E_BINDER_UNSUPPORTED", "Unsupported grouped operand shape.", node.Span);

            if (children.SingleOrDefault(c => c.Category == "arguments") is not { } argumentNode)
                return singleOperand is null ? BindCall([]) : BindOperands([singleOperand]);

            V6BoundNode? selected = null;
            V6BoundNode? deferred = null;
            V6BindFailure? failure = null;
            foreach (var family in packed.Of(argumentNode))
            {
                V6BoundNode candidate;
                try
                {
                    var syntaxOperands = family.Where(c => c.Category == "operand").ToArray();
                    candidate = BindOperands(syntaxOperands);
                }
                catch (V6BindFailure error) when (error.Diagnostic.Code is not ("E_RESOURCE" or "E_AMBIG" or "E_BINDER_UNSUPPORTED"))
                {
                    if (failure is null || Compare(error, failure) < 0)
                        failure = error;
                    continue;
                }
                if (candidate.FirstDeferredFailure is { } candidateDeferred)
                {
                    if (deferred is null || Compare(candidateDeferred, deferred.FirstDeferredFailure!) < 0)
                        deferred = candidate;
                    continue;
                }
                if (selected is not null && Divergence(selected, candidate) is { } different)
                    throw work.Error("binder", "E_AMBIG", "Distinct complete argument alternatives.", different);
                selected ??= candidate;
            }
            if (selected is not null)
                return selected;
            if (deferred is not null && (failure is null || Compare(deferred.FirstDeferredFailure!, failure) <= 0))
                return deferred;
            throw failure ?? work.Error("binder", "E_ARITY", "Call arguments have no complete derivation.", argumentNode.Span);

            V6BoundNode BindOperands(V6SyntaxCandidate[] operands)
            {
                if (operands.Length == 0)
                    return BindCall([]);
                if (node.Category == "grouped")
                {
                    V6BoundNode? unique;
                    try { unique = Node(operands[0], scope, frame, depth); }
                    catch (V6BindFailure error) when (error.Diagnostic.Code == "E_AMBIG") { unique = null; }
                    if (unique is not null)
                        return BindCall([argumentRole is null ? unique : ApplyRole(unique, argumentRole)]);
                }
                var (callableRef, signatures) = Callable(target, scope, exactOwner);
                V6BoundNode? best = null;
                V6BindFailure? rejected = null;
                foreach (var signature in signatures)
                {
                    work.Charge(target.Span);
                    var savedFlow = flowState;
                    var savedVersion = flow;
                    try
                    {
                        V6BoundNode built;
                        if (node.Category == "grouped")
                        {
                            built = SolveOperand(operands[0], candidate =>
                                BindCall([argumentRole is null ? candidate : ApplyRole(candidate, argumentRole)], signature));
                        }
                        else
                        {
                            if (signature.Convention != convention || signature.Explicit.Count != operands.Length ||
                                (signature.Receiver is null) != (receiver is null) ||
                                (signature.Destination is null) != (destination is null))
                                continue;
                            if (!Fits(signature.Receiver, receiver) || !Fits(signature.Destination, destination))
                                throw work.Error("binder", "E_TYPE", "Receiver or destination does not match.",
                                    !Fits(signature.Receiver, receiver) ? receiver!.Span : destination!.Span);
                            work.Charge(target.Span, operands.Length);
                            var ordered = new V6BoundNode[operands.Length];
                            if (receiver is not null)
                                ApplyEffects(receiver, true);
                            if (destination is not null)
                                ApplyEffects(destination, true);
                            SourceSpan? firstDivergence = null;
                            for (var i = 0; i < ordered.Length; i++)
                            {
                                var slot = signature.Explicit[i];
                                List<V6BoundNode>? effects = null;
                                ordered[i] = SolveOperand(operands[i], candidate =>
                                    Fits(slot, candidate) ? candidate : throw work.Error("binder", "E_TYPE",
                                        "Argument does not match the callable slot.", candidate.Span),
                                    span =>
                                    {
                                        if (firstDivergence is null || span.Start.ByteOffset < firstDivergence.Value.Start.ByteOffset)
                                            firstDivergence = span;
                                    }, candidate =>
                                    {
                                        if (MayWrite(candidate))
                                            (effects ??= []).Add(candidate);
                                    });
                                if (effects is not null)
                                    foreach (var effect in effects)
                                        ApplyEffects(effect, true);
                            }
                            if (firstDivergence is { } different)
                                throw work.Error("binder", "E_AMBIG", "Distinct typed arguments match.", different);
                            flowState = savedFlow;
                            flow = savedVersion;
                            built = BindCall(ordered, signature);
                        }

                        if (best is not null && Divergence(best, built) is { } ambiguity)
                            throw work.Error("binder", "E_AMBIG", "Distinct static signatures match.", ambiguity);
                        best ??= built;
                    }
                    catch (V6BindFailure failure) when (failure.Diagnostic.Code is not ("E_AMBIG" or "E_RESOURCE" or "E_BINDER_UNSUPPORTED"))
                    {
                        if (rejected is null || Compare(failure, rejected) < 0)
                            rejected = failure;
                    }
                    finally { flowState = savedFlow; flow = savedVersion; }
                }
                if (best is not null)
                    return best;
                var finalError = rejected ?? work.Error("binder", "E_ARITY", "No signature accepts the arguments.",
                    target.Surface?.RoleSpan ?? target.Span);
                if (deferUncertainCallDiagnostics && target.Category != "BARE" &&
                    finalError.Diagnostic.Code is "E_ARITY" or "E_TYPE" &&
                    IsUncertainCallable(callableRef))
                {
                    V6BoundNode[]? boundArgs = null;
                    try
                    {
                        boundArgs = BindOrdered(operands, operand =>
                        {
                            var boundOperand = Node(operand, scope, frame, depth);
                            return node.Category == "grouped" && argumentRole is not null
                                ? ApplyRole(boundOperand, argumentRole) : boundOperand;
                        });
                    }
                    catch (V6BindFailure error) when (error.Diagnostic.Code is not ("E_RESOURCE" or "E_BINDER_UNSUPPORTED"))
                    {
                        boundArgs = null;
                    }
                    if (boundArgs is not null)
                        return DeferredCall(target, target.Surface?.RoleSpan ?? target.Span, callableRef.Route!,
                            convention, receiver, destination, boundArgs, callableRef, signatures[0], node.Span, finalError);
                }
                throw finalError;
            }

            V6BoundNode SolveOperand(V6SyntaxCandidate source, Func<V6BoundNode,V6BoundNode> constrain,
                Action<SourceSpan>? recordDivergence = null, Action<V6BoundNode>? accept = null)
            {
                V6BoundNode? unique;
                try { unique = Node(source, scope, frame, depth); }
                catch (V6BindFailure failure) when (failure.Diagnostic.Code == "E_AMBIG") { unique = null; }
                if (unique is not null)
                {
                    var candidate = constrain(unique);
                    accept?.Invoke(candidate);
                    return candidate;
                }
                V6BoundNode? best = null;
                V6BindFailure? rejected = null;
                SourceSpan? first = null;
                foreach (var possibility in OperandAlternatives(source, scope, frame, depth))
                {
                    V6BoundNode candidate;
                    try { candidate = constrain(possibility); }
                    catch (V6BindFailure failure) when (failure.Diagnostic.Code is not ("E_AMBIG" or "E_RESOURCE" or "E_BINDER_UNSUPPORTED"))
                    {
                        if (rejected is null || Compare(failure, rejected) < 0)
                            rejected = failure;
                        continue;
                    }
                    accept?.Invoke(candidate);
                    if (best is not null && Divergence(best, candidate) is { } difference &&
                        (first is null || difference.Start.ByteOffset < first.Value.Start.ByteOffset))
                        first = difference;
                    best ??= candidate;
                }
                if (first is { } different)
                {
                    if (recordDivergence is null)
                        throw work.Error("binder", "E_AMBIG", "Distinct complete operands match.", different);
                    recordDivergence(different);
                }
                return best ?? throw rejected ?? work.Error("binder", "E_TYPE", "No operand satisfies the callable slot.", source.Span);
            }

            V6BoundNode BindCall(V6BoundNode[] ordered, V6ManifestSignature? signature = null) =>
                CallWithTarget(target, scope, convention, receiver, destination, ordered, exactOwner, node.Span,
                    node.Category == "grouped", signature);
        }

        private static bool IsUncertainCallable(V6BoundNode reference) =>
            reference.OperationBinding is not { PayloadValid: true } binding ||
            binding.Value.Kind == V6ValueKind.Unknown;

        private static V6BoundNode DeferredCall(V6SyntaxCandidate target, SourceSpan callSpan, V6Route route,
            V6CallConvention convention, V6BoundNode? receiver, V6BoundNode? destination, V6BoundNode[] args,
            V6BoundNode reference, V6ManifestSignature fallbackSignature, SourceSpan? fullSpan, V6BindFailure failure)
        {
            reference = reference with
            {
                Request = new(route, V6Rights.Call, V6Rights.Call, callSpan, Borrowed: reference.Borrowed)
                    { SourceCeilings = reference.AliasCeilings, AuthorityMask = reference.AuthorityMask },
                OperatorSpan = callSpan, Requested = V6Rights.Call
            };
            var parts = new List<V6BoundNode>();
            if (receiver is not null)
                parts.Add(receiver);
            if (destination is not null)
                parts.Add(destination);
            parts.AddRange(args);
            parts.Add(reference);
            return new(V6BoundKind.Call, fullSpan ?? target.Span, new(V6ValueKind.Result), parts.ToArray(),
                OperatorSpan: callSpan, Route: route,
                Call: new V6BoundCall(fallbackSignature.Id, convention, route, receiver, destination, args, fallbackSignature, false),
                RequiresEscapeValidation: true)
            {
                DeferredCallFailure = failure,
                FirstDeferredFailure = failure,
            };
        }

        private (V6BoundNode Reference, IReadOnlyList<V6ManifestSignature> Signatures) Callable(
            V6SyntaxCandidate target, Scope scope, Scope? owner)
        {
            var reference = NamedSurface(target, scope, owner);
            var route = reference.Route!;
            var callSpan = target.Surface?.RoleSpan ?? target.Span;
            work.ChargeLength(callSpan, route.SymbolId.Length);
            var symbol = symbolById[route.SymbolId];
            if (symbol.Kind != V6DeclarationKind.Callable)
                throw work.Error("binder", "E_NOT_CALLABLE", "Selected entity is not callable.", callSpan);
            if (target.Category != "BARE" &&
                reference.OperationBinding is { PayloadValid: true } binding &&
                binding.Value.Kind is not (V6ValueKind.Command or V6ValueKind.Unknown))
                throw work.Error("binder", "E_NOT_CALLABLE", "Selected target is not callable.", callSpan);
            var signatures = hostBySymbol.TryGetValue(route.SymbolId, out var host) ? host.Signatures : [];
            if (signatures.Count == 0 && symbol.Signatures.Count != 0)
                signatures = SourceSignatures(symbol);
            if (signatures.Count == 0)
                throw work.Error("binder", "E_BINDER_UNSUPPORTED", "Callable has no supported static signature.", callSpan);
            return (reference, signatures);
        }

        private V6BoundNode CallWithTarget(V6SyntaxCandidate target, Scope scope, V6CallConvention convention,
            V6BoundNode? receiver, V6BoundNode? destination, V6BoundNode[] args, Scope? owner, SourceSpan? fullSpan = null,
            bool grouped = false, V6ManifestSignature? selectedSignature = null)
        {
            var (reference, signatures) = Callable(target, scope, owner);
            var route = reference.Route!;
            var callSpan = target.Surface?.RoleSpan ?? target.Span;
            if (selectedSignature is not null)
                signatures = [selectedSignature];

            V6ManifestSignature? accepted = null;
            V6BoundNode[]? acceptedArgs = null;
            V6BoundNode? acceptedReceiver = null;
            SourceSpan? typeFailure = null;
            V6BoundNode[]? splitGroup = null;
            var canSplit = grouped && args is [{ Kind: V6BoundKind.Group }] &&
                args[0].Children[0].Kind == V6BoundKind.GroupedResult;
            foreach (var signature in signatures)
            {
                work.Charge(callSpan);
                var actualArgs = args;
                var actualReceiver = receiver;
                if (canSplit && signature.Convention == V6CallConvention.External)
                {
                    splitGroup ??= SplitGrouped(args[0], callSpan);
                    actualReceiver = splitGroup[0];
                    work.Charge(callSpan, splitGroup.Length);
                    actualArgs = splitGroup[1..];
                }
                else
                {
                    if (signature.Convention != convention)
                        continue;
                    if (canSplit && signature.Explicit.Count > 1)
                        actualArgs = splitGroup ??= SplitGrouped(args[0], callSpan);
                }
                if (signature.Explicit.Count != actualArgs.Length ||
                    (signature.Receiver is null) != (actualReceiver is null) ||
                    (signature.Destination is null) != (destination is null))
                    continue;

                SourceSpan? bad = null;
                if (!Fits(signature.Receiver, actualReceiver))
                    bad = actualReceiver!.Span;
                else if (!Fits(signature.Destination, destination))
                    bad = destination!.Span;
                else
                    for (var i = 0; i < actualArgs.Length; i++)
                        if (!Fits(signature.Explicit[i], actualArgs[i]))
                        {
                            bad = actualArgs[i].Span;
                            break;
                        }
                if (bad is { } mismatch)
                {
                    if (typeFailure is null || mismatch.Start.ByteOffset < typeFailure.Value.Start.ByteOffset)
                        typeFailure = mismatch;
                    continue;
                }

                if (accepted is not null)
                    throw work.Error("binder", "E_AMBIG", "Distinct static signatures match.",
                        canSplit && acceptedArgs!.Length != actualArgs.Length
                            ? args[0].Children[0].OperatorSpan ?? callSpan : callSpan);
                accepted = signature;
                acceptedArgs = actualArgs;
                acceptedReceiver = actualReceiver;
            }
            if (accepted is null)
            {
                var err = work.Error("binder", typeFailure is not null ? "E_TYPE" : "E_ARITY",
                    "No signature accepts the arguments.", typeFailure ?? callSpan);
                if (selectedSignature is null && deferUncertainCallDiagnostics &&
                    target.Category != "BARE" && IsUncertainCallable(reference))
                    return DeferredCall(target, callSpan, route, convention, receiver, destination, args,
                        reference, signatures[0], fullSpan, err);
                throw err;
            }
            args = acceptedArgs!;
            receiver = acceptedReceiver;
            convention = accepted.Convention;
            if (receiver is not null)
            {
                if (convention == V6CallConvention.Inner && receiver.Route is { } receiverRoute)
                {
                    var ownerGate = receiver;
                    var needed = accepted.Receiver!.Required;
                    receiver = receiver with
                    {
                        Children = [ownerGate], Requested = needed, EvaluatedReferenceInput = true,
                        Request = new(receiverRoute, needed, needed, receiver.OperatorSpan ?? receiver.Span,
                            Borrowed: receiver.Borrowed) { SourceCeilings = receiver.AliasCeilings, AuthorityMask = receiver.AuthorityMask },
                    };
                }
                else
                    receiver = Require(receiver, accepted.Receiver!);
            }
            if (destination is not null)
                destination = Require(destination, accepted.Destination!);
            args = args.Select((arg, index) => Require(arg, accepted.Explicit[index])).ToArray();
            reference = reference with
            {
                Request = new(route, V6Rights.Call, V6Rights.Call, callSpan, Borrowed: reference.Borrowed)
                    { SourceCeilings = reference.AliasCeilings, AuthorityMask = reference.AuthorityMask },
                OperatorSpan = callSpan, Requested = V6Rights.Call
            };
            var parts = new List<V6BoundNode>();
            if (receiver is not null)
                parts.Add(receiver);
            if (destination is not null)
                parts.Add(destination);
            parts.AddRange(args);
            parts.Add(reference);
            int? resultLength = null;
            if (reference.OperationBinding is { PayloadValid: true } current)
            {
                if (current.Storage.Version == 0 && resultLengths.TryGetValue(current.Storage.Entity, out var liveLength))
                    resultLength = liveLength;
            }
            else if (!flowState.Rebound.Contains(route.SymbolId) && resultLengths.TryGetValue(route.SymbolId, out var declaredLength))
                resultLength = declaredLength;
            return new(V6BoundKind.Call, fullSpan ?? target.Span, new(V6ValueKind.Result), parts.ToArray(),
                OperatorSpan: callSpan, Route: route, Call: new V6BoundCall(accepted.Id, convention, route, receiver, destination, args, accepted, target.Category == "BARE"),
                RequiresEscapeValidation:true,
                ListCount: resultLength);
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
                    work.Charge(span, next.Children.Count);
                    for (var i = next.Children.Count - 1; i >= 0; i--)
                        pending.Push(next.Children[i]);
                }
                else
                {
                    var at = group.OperatorSpan ?? span;
                    parts.Add(next with
                    {
                        Requested = group.Requested, OperatorSpan = at,
                        Request = next.Route is { } route ? new(route, group.Requested, group.Requested, at,
                            Borrowed: next.Borrowed) { SourceCeilings = next.AliasCeilings, AuthorityMask = next.AuthorityMask } : null,
                    });
                }
            }
            return parts.ToArray();
        }

        private V6BoundNode Require(V6BoundNode operand, V6ManifestParameter parameter)
        {
            var requested = operand.Request?.Requested ?? operand.Requested;
            if (operand.Request is { } request)
            {
                if (parameter.Mode == V6ArgumentMode.Row)
                    requested |= V6Rights.Row | (parameter.Required & V6Rights.Destroy);
                else if (parameter.Mode == V6ArgumentMode.Ref && (requested & V6Rights.Configure) != 0)
                    requested |= parameter.Required & V6Rights.Destroy;
                return operand with { Requested = requested, Request = request with
                    { Route = parameter.Mode == V6ArgumentMode.Row ? operand.SelectionOwnerRoute ?? request.Route : request.Route,
                        Requested = requested, Required = parameter.Required | request.Required,
                        AuthorityMask = parameter.Mode == V6ArgumentMode.Row ? operand.OwnerAuthorityMask : request.AuthorityMask,
                        Tuple = parameter.Mode == V6ArgumentMode.Row ? KnownTuple(operand) : request.Tuple } };
            }
            if (parameter.Mode == V6ArgumentMode.Value && operand.Route is { } route)
            {
                var at = operand.OperatorSpan ?? operand.Span;
                var combined = requested | V6Rights.Read;
                return operand with { Requested = combined, Request = new(route, combined,
                    parameter.Required | V6Rights.Read, at, Borrowed: operand.Borrowed)
                    { SourceCeilings = operand.AliasCeilings, AuthorityMask = operand.AuthorityMask } };
            }
            return operand with { Requested = requested, Required = parameter.Required };
        }

        private bool Fits(V6ManifestParameter? slot, V6BoundNode? value)
        {
            if (slot is null || value is null)
                return slot is null && value is null;
            work.Charge(value.Span);
            if (slot.Mode == V6ArgumentMode.Row)
                return value.Kind == V6BoundKind.Selection && value.SelectionOwnerRoute is not null &&
                    (value.Value.Kind == V6ValueKind.Unknown || slot.Type == value.Value.Kind);
            if (slot.Mode == V6ArgumentMode.Ref)
            {
                if (value.Route is not null)
                    return FitsReference(slot, value);
                if (value.SelectionAlternatives is not { } alternatives || alternatives.Count == 0)
                    return false;
                work.Charge(value.Span, alternatives.Count);
                // Every successful alternative supplies its own reference
                // identity. The common signature must fit without choosing
                // a more privileged alternative.
                return alternatives.All(option => ReferenceCarrier(option) is { } reference &&
                    FitsReference(slot, reference));
            }
            var actual = value.Value.Kind;
            if (actual == V6ValueKind.Reference && value.Route is { } valueRoute)
            {
                work.ChargeLength(value.Span, valueRoute.SymbolId.Length);
                actual = value.OperationBinding?.Value.Kind ??
                    ReadValue(valueRoute, V6ValueKind.Unknown, value.Span).Kind;
            }
            return actual == slot.Type || actual == V6ValueKind.Unknown;
        }

        private bool FitsReference(V6ManifestParameter slot, V6BoundNode value)
        {
            // READ is a value snapshot, even when the source route happens to
            // name a callable. A REF parameter consumes a selected live
            // binding identity, never its READ payload.
            if (value.Kind == V6BoundKind.Read || value.Requested == V6Rights.Read)
                return false;
            if (value.Route is not { } route)
                return false;
            if (slot.ExactOwnerSymbolId is { } owner)
            {
                work.ChargeLength(value.Span, owner.Length);
                return route.SymbolId == owner;
            }
            work.ChargeLength(value.Span, route.SymbolId.Length);
            if (slot.NominalName is not { } nominal)
                return slot.Type == V6ValueKind.Command && (value.Value.Kind == V6ValueKind.Command ||
                    value.OperationBinding?.Value.Kind == V6ValueKind.Command);
            work.ChargeLength(value.Span, nominal.Length);
            work.ChargeLength(value.Span, slot.NominalModule?.Length ?? 0);
            var expectedNominal = V6SyntaxContext.CanonicalSpelling(nominal);
            if (value.NominalType is { } sourceType)
            {
                work.ChargeLength(value.Span, sourceType.Length);
                var sourceKey = V6SyntaxContext.CanonicalSpelling(sourceType);
                if (scopes.TryGetValue(0, out var rootScope) &&
                    rootScope.Symbols.TryGetValue(sourceKey, out var nomSym) &&
                    nomSym.Kind == V6DeclarationKind.NominalType &&
                    nomSym.EntityId is { } eid && eid.StartsWith("type:", StringComparison.Ordinal))
                {
                    var parts = eid.Split(':');
                    if (parts.Length == 3)
                        return MatchesNominal(parts[2], parts[1]);
                }
                return MatchesNominal(sourceType, null);
            }
            if (hostBySymbol.TryGetValue(route.SymbolId, out var host) &&
                IsOriginalHostBinding(route, host, value.OperationBinding))
                return MatchesNominal(host.NominalName, host.NominalModule);
            for (var ceiling = value.AliasCeilings; ceiling is not null; ceiling = ceiling.Previous)
            {
                work.ChargeLength(value.Span, ceiling.Route.SymbolId.Length);
                if (hostBySymbol.TryGetValue(ceiling.Route.SymbolId, out host) &&
                    value.OperationBinding?.Storage == new V6StorageIdentity(host.EntityId, 0))
                    return MatchesNominal(host.NominalName, host.NominalModule);
            }
            return false;

            bool MatchesNominal(string? actualName, string? actualModule) =>
                actualName is not null &&
                V6SyntaxContext.CanonicalSpelling(actualName) == expectedNominal &&
                (actualModule == slot.NominalModule ||
                 slot.NominalModule is null && actualModule == moduleId ||
                 actualModule is null && slot.NominalModule == moduleId);
        }
    }
}
