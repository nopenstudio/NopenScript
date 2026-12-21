using Nopen.Compiler.Declarations;
using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.Binding;

internal static partial class V6StaticBinder
{
    private sealed partial class Analysis
    {
        private (V6DeclaredSymbol Symbol, Scope Scope, IReadOnlyList<V6BoundNode> Traversed)
            FindPath(Scope lexical, Scope? qualified, string key, SourceSpan span)
        {
            work.ChargeLength(span, key.Length);
            var segments = key.Split('.');
            var scope = qualified;
            var steps = new List<V6BoundNode>();
            for (var i = 0; i < segments.Length; i++)
            {
                var segment = segments[i];
                work.ChargeLength(span, segment.Length);
                var symbol = scope is null ? Lookup(lexical, segment, span) :
                    scope.Symbols.GetValueOrDefault(segment) ??
                    throw work.Error("binder", "E_NOT_FOUND", "Owner has no member with this name.", span);
                if (i + 1 == segments.Length)
                    return (symbol, scope ?? lexical, steps);
                var route = Route(scope ?? lexical, symbol, span);
                var binding = OperationFact(route, span);
                hostBySymbol.TryGetValue(route.SymbolId, out var host);
                var borrowedHost = IsOriginalHostBinding(route, host, binding) && host!.Borrowed;
                steps.Add(new(V6BoundKind.Reference, span, new(V6ValueKind.Reference), [], Route: route,
                    Request: new(route, V6Rights.Enter, V6Rights.Enter, span, Borrowed: borrowedHost)
                        { SourceCeilings = binding?.Alias, AuthorityMask = binding?.AuthorityMask ?? (V6Rights)1023 }, Borrowed: borrowedHost)
                {
                    AliasCeilings = binding?.Alias, OperationBinding = binding,
                    AuthorityMask = binding?.AuthorityMask ?? (V6Rights)1023,
                    Provenance = ReferenceProof(route, span, host, binding)
                });
                scope = Owner(route, span);
            }
            throw new InvalidOperationException("A canonical name has at least one segment.");
        }

        private Scope Owner(V6Route route, SourceSpan span)
        {
            work.ChargeLength(span, route.SymbolId.Length);
            return ownerBySymbol.TryGetValue(route.SymbolId, out var owner) ? owner :
                throw work.Error("binder", "E_NOT_FOUND", "This route has no child scope.", span);
        }

        private V6BoundNode Scoped(V6SyntaxCandidate node, V6SyntaxCandidate[] parts,
            Scope lexical, Frame? frame, int depth)
        {
            var steps = new List<V6BoundNode>();
            Scope? owner = null;
            V6BoundNode? basis = null;
            V6SyntaxCandidate? role = null;
            foreach (var child in parts)
            {
                if (child.Category == "ENTER")
                {
                    var entry = child.Surface!.NameSpan is { } name && V6SyntaxContext.CanonicalSpelling(Raw(name)) == "bu"
                        ? SelfEnter(child, frame)
                        : NamedSurface(child, lexical, owner);
                    steps.Add(entry);
                    owner = Owner(entry.Route!, child.Span);
                }
                else if (child.Category is "NAME" or "READ")
                    basis = NamedSurface(child, lexical, owner);
                else if (child.Category == "SELF")
                    basis = Node(child, lexical, frame, depth);
                else if (child.Category == "selector" && basis is not null)
                    basis = Select(basis, child, lexical, frame, depth);
                else if (RoleTerminal(child) is not null)
                    role = child;
                else if (child.Category is "named_postfix" or "qualified_selection" && owner is null)
                    basis = Node(child, lexical, frame, depth);
                else if (child.Category == "qualified_selection")
                {
                    var alternatives = packed.Of(child).Take(2).ToArray();
                    if (alternatives.Length != 1)
                        throw work.Error("binder", "E_BINDER_UNSUPPORTED", "Qualified selection has multiple packed alternatives.", child.Span);
                    basis = NamedSurface(alternatives[0][0], lexical, owner);
                    foreach (var selector in alternatives[0].Skip(1))
                        basis = Select(basis, selector, lexical, frame, depth);
                }
                else
                    throw work.Error("binder", "E_BINDER_UNSUPPORTED", "Cannot project the scoped operand.", child.Span);
            }
            if (basis is null)
                throw work.Error("binder", "E_BINDER_UNSUPPORTED", "Scoped operand is missing its base.", node.Span);
            if (role is not null)
                basis = ApplyRole(basis, role);
            if (steps.Count == 0)
                return basis;
            work.Charge(node.Span, basis.Children.Count);
            var borrow = steps.FirstOrDefault(step => step.Borrowed);
            var isBorrowedReference = basis.Kind == V6BoundKind.Reference && borrow is not null;
            var request = basis.Request;
            if (node.Category == "reference" && basis.Route is { } route)
                request ??= new(route, V6Rights.Access, V6Rights.Access, basis.OperandSpan ?? basis.Span,
                    Borrowed: basis.Borrowed) { SourceCeilings = basis.AliasCeilings, AuthorityMask = basis.AuthorityMask };
            if (request is not null && borrow is not null)
                request = request with { Borrowed = true };
            return basis with
            {
                Children = [.. steps, .. basis.Children], Request = request,
                Borrowed = isBorrowedReference || basis.Borrowed, BorrowFrameId = borrow?.BorrowFrameId,
                Provenance = isBorrowedReference && basis.Route is { } borrowedRoute
                    ? V6CarrierProof.ForReference(basis.OperatorSpan ?? basis.Span, borrowedRoute, true, borrow?.BorrowFrameId)
                    : basis.CarrierProof,
                WholePathRole = role is not null && role.Span.End.ByteOffset <= steps[0].Span.Start.ByteOffset,
            };
        }

        private V6BoundNode SelfEnter(V6SyntaxCandidate node, Frame? frame)
        {
            var surface = node.Surface!;
            var route = frame?.Receiver ?? throw work.Error("binder", "E_CONTEXT", "SELF requires a receiver.",
                surface.NameSpan ?? node.Span);
            var roleSpan = surface.RoleSpan ?? node.Span;
            return new V6BoundNode(V6BoundKind.Reference, node.Span, new(V6ValueKind.Reference), [], Route: route,
                Request: new(route, V6Rights.Enter, V6Rights.Enter, roleSpan, Borrowed: true), Borrowed: true,
                BorrowFrameId: frame?.BorrowFrameId, OperandSpan: surface.NameSpan, Placement: surface.Placement)
            { IsSelfReference = true, Provenance = V6CarrierProof.ForReference(roleSpan, route, true, frame?.BorrowFrameId) };
        }

        private long[]? KnownTuple(V6BoundNode operand)
        {
            if (operand.Coordinates is not { Count: > 0 } coordinates)
                return null;
            work.Charge(operand.Span, coordinates.Count);
            var tuple = new long[coordinates.Count];
            var index = 0;
            foreach (var coordinate in coordinates)
            {
                if (coordinate.Value.Constant is not long known)
                    return null;
                tuple[index++] = known;
            }
            return tuple;
        }
    }
}
