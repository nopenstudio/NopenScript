using System.Globalization;
using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.Binding;

internal static partial class V6StaticBinder
{
    private sealed partial class Analysis
    {
        private V6BoundNode Literal(SyntaxToken token)
        {
            var span = token.Span;
            var raw = Raw(span);
            var value = token.Kind switch
            {
                TokenKind.IntegerLiteral when long.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var integer)
                    => new V6BoundValue(V6ValueKind.Int, integer),
                TokenKind.DecimalLiteral when double.TryParse(raw, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var dec) && double.IsFinite(dec)
                    => new V6BoundValue(V6ValueKind.Decimal, dec),
                TokenKind.ByteLiteral when byte.TryParse(raw.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var octet)
                    => new V6BoundValue(V6ValueKind.Byte, octet),
                TokenKind.CharacterLiteral => new V6BoundValue(V6ValueKind.Character, token.Literal!.Value.DecodedText),
                TokenKind.TextLiteral => new V6BoundValue(V6ValueKind.Text, token.Literal!.Value.DecodedText),
                _ => throw work.Error("binder", "E_RANGE", "Literal is outside its static type range.", span)
            };
            return new(V6BoundKind.Literal, span, value, []);
        }

        private V6BoundNode Negate(V6SyntaxCandidate whole, V6SyntaxCandidate op, V6SyntaxCandidate operand,
            Scope scope, Frame? frame, int depth)
        {
            // The exceptional magnitude is admitted only down the single-child
            // unary -> postfix -> primary -> literal chain of a direct operand.
            var direct = operand;
            foreach (var expected in new[] { "unary", "postfix", "primary", "literal" })
            {
                if (direct.Category != expected)
                    break;
                using var families = packed.Of(direct).GetEnumerator();
                if (!families.MoveNext() || families.Current.Length != 1)
                    break;
                var only = families.Current[0];
                if (families.MoveNext())
                    break;
                direct = only;
            }
            if (direct.Category == "INT" && Raw(direct.Span) == "9223372036854775808")
                return new(V6BoundKind.Unary, whole.Span, new(V6ValueKind.Int, long.MinValue), [],
                    "MINUS", op.Span);

            var input = BindConstrained(operand, scope, frame, depth, candidate =>
            {
                if (candidate.Value.Kind != V6ValueKind.Unknown && !Numeric(candidate.Value.Kind))
                    throw work.Error("binder", "E_TYPE", "Negation requires a numeric singleton.", op.Span);
            });
            return Negated(whole.Span, op.Span, input);
        }

        private V6BoundNode Negated(SourceSpan whole, SourceSpan op, V6BoundNode input)
        {
            var value = input.Value;
            if (value.Constant is long v)
            {
                if (v == long.MinValue)
                    throw work.Error("binder", "E_RANGE", "Integer negation overflows.", op);
                value = new(V6ValueKind.Int, -v);
            }
            else if (value.Constant is byte b)
                value = new(V6ValueKind.Int, -(long)b);
            else if (value.Constant is double d)
                value = new(V6ValueKind.Decimal, -d);
            else if (value.Kind is not (V6ValueKind.Int or V6ValueKind.Decimal or V6ValueKind.Unknown))
                throw work.Error("binder", "E_TYPE", "Negation requires a numeric singleton.", op);
            return new(V6BoundKind.Unary, whole, value, [input], "MINUS", op);
        }

        private V6BoundNode FoldChain(V6SyntaxCandidate[] children, Scope scope, Frame? frame, int depth)
        {
            try { return FoldUniqueChain(children,scope,frame,depth); }
            catch (V6BindFailure error) when (children.Length > 1 && error.Diagnostic.Code == "E_AMBIG")
            {
                return ConstrainBinary(children,scope,frame,depth);
            }
        }

        private V6BoundNode ConstrainBinary(V6SyntaxCandidate[] parts, Scope scope, Frame? frame, int depth)
        {
            V6BoundNode? chosen = null;
            foreach (var candidate in ChainAlternatives(parts,scope,frame,depth))
            {
                if (chosen is not null && Divergence(chosen,candidate) is { } difference)
                    throw work.Error("binder","E_AMBIG","Distinct statically viable operands.",difference);
                chosen ??= candidate;
            }
            return chosen ?? throw work.Error("binder","E_TYPE","No typed operand pair.",parts[1].Span);
        }

        private IReadOnlyList<V6BoundNode> ChainAlternatives(V6SyntaxCandidate[] parts,Scope scope,Frame? frame,int depth)
        {
            IReadOnlyList<V6BoundNode> preceding = OperandAlternatives(parts[0],scope,frame,depth).ToArray();
            for (var i=1;i<parts.Length;i+=2)
            {
                var op = parts[i];
                var rightSyntax = parts[i+1];
                V6BoundNode[]? pure = null;
                var next = new List<V6BoundNode>();
                V6BindFailure? error = null;
                foreach (var left in preceding)
                {
                    var right = MayWrite(left)
                        ? Following(left, () => OperandAlternatives(rightSyntax,scope,frame,depth).Select(Consume).ToArray())
                        : pure ??= OperandAlternatives(rightSyntax,scope,frame,depth).ToArray();
                    foreach (var operand in right)
                    {
                        work.Charge(op.Span);
                        try { next.Add(Binary(left,op,operand)); }
                        catch (V6BindFailure failure) when (failure.Diagnostic.Code != "E_RESOURCE")
                        {
                            if (error is null || Compare(failure,error)<0)
                                error=failure;
                        }
                    }
                }
                if (next.Count==0)
                    throw error ?? work.Error("binder","E_TYPE","No typed operand pair.",op.Span);
                preceding=next;
            }
            return preceding;
        }

        private IEnumerable<V6BoundNode> OperandAlternatives(V6SyntaxCandidate node, Scope scope, Frame? frame, int depth)
        {
            work.Charge(node.Span);
            if (depth >= 192)
                throw work.Error("binder","E_RESOURCE","Static operand nesting limit exceeded.",node.Span);
            if (node.Surface is not null)
            {
                var terminal = TryBind(() => Node(node,scope,frame,depth));
                if (terminal is not null)
                    yield return terminal;
                yield break;
            }
            foreach (var family in packed.Of(node))
            {
                if (node.Category == "group")
                {
                    foreach (var value in OperandAlternatives(family[1],scope,frame,depth+1))
                        yield return Group(node.Span, value);
                }
                else if (node.Category == "unary" && family.Length == 2)
                {
                    foreach (var operand in OperandAlternatives(family[1], scope, frame, depth + 1))
                    {
                        var candidate = TryBind(() => Negated(node.Span, family[0].Span, Consume(operand)));
                        if (candidate is not null)
                            yield return candidate;
                    }
                }
                else if (family.Length>1 && node.Category is "sum" or "product")
                {
                    foreach (var candidate in ChainAlternatives(family,scope,frame,depth+1))
                        yield return candidate;
                }
                else if (family.Length == 1 && node.Category is "expression" or "equality" or "grouping" or "sum" or "product" or "unary" or "postfix" or "primary" or "operand")
                {
                    foreach (var alternative in OperandAlternatives(family[0],scope,frame,depth+1))
                        yield return alternative;
                }
                else
                {
                    var selected = TryBind(() => Production(node,family,scope,frame,depth+1));
                    if (selected is not null)
                        yield return selected;
                }
            }
        }

        private V6BoundNode BindConstrained(V6SyntaxCandidate node,Scope scope,Frame? frame,int depth,
            Action<V6BoundNode> require)
        {
            try
            {
                var result = Consume(Node(node,scope,frame,depth));
                require(result);
                return result;
            }
            catch (V6BindFailure error) when (error.Diagnostic.Code == "E_AMBIG")
            {
                V6BoundNode? selected = null;
                V6BindFailure? rejected = null;
                foreach (var possibility in OperandAlternatives(node,scope,frame,depth))
                {
                    var candidate = Consume(possibility);
                    try { require(candidate); }
                    catch (V6BindFailure failure) when (failure.Diagnostic.Code != "E_RESOURCE")
                    {
                        rejected ??= failure;
                        continue;
                    }
                    if (selected is not null && Divergence(selected,candidate) is { } span)
                        throw work.Error("binder","E_AMBIG","Distinct operands satisfy the static constraint.",span);
                    selected ??= candidate;
                }
                return selected ?? throw rejected ?? error;
            }
        }

        private static V6BoundNode? TryBind(Func<V6BoundNode> bind)
        {
            try { return bind(); }
            catch (V6BindFailure failure) when (failure.Diagnostic.Code is not ("E_RESOURCE" or "E_AMBIG" or "E_BINDER_UNSUPPORTED"))
            { return null; }
        }

        private V6BoundNode FoldUniqueChain(V6SyntaxCandidate[] children, Scope scope, Frame? frame, int depth)
        {
            var result = Node(children[0], scope, frame, depth);
            List<string>? text = null;
            int length = 0;
            for (var index = 1; index < children.Length; index += 2)
            {
                var op = children[index];
                var right = MayWrite(result)
                    ? Following(result, () => Consume(Node(children[index + 1], scope, frame, depth)))
                    : Node(children[index + 1], scope, frame, depth);
                if (op.Category == "PLUS" && right.Value is { Kind:V6ValueKind.Text, Constant:string suffix } &&
                    (text is not null || result.Value is { Kind:V6ValueKind.Text, Constant:string }))
                {
                    if (text is null)
                    {
                        var prefix = (string)result.Value.Constant!;
                        text = [prefix];
                        length = prefix.Length;
                    }
                    work.ChargeLength(op.Span,suffix.Length);
                    if (suffix.Length > int.MaxValue - length)
                        throw work.Error("binder","E_RESOURCE","Text constant exceeds supported length.",op.Span);
                    length += suffix.Length;
                    text.Add(suffix);
                    result = new(V6BoundKind.Binary,new(result.Span.Start,right.Span.End),
                        new(V6ValueKind.Text),[result,right],op.Category,op.Span)
                    { HasFlowEffects = result.HasFlowEffects || right.HasFlowEffects };
                    continue;
                }
                Finish();
                result = Binary(result,op,right);
            }
            Finish();
            return result;

            void Finish()
            {
                if (text is null)
                    return;
                work.ChargeLength(result.Span,length);
                result = result with { Value = new(V6ValueKind.Text,string.Concat(text)) };
                text = null;
                length = 0;
            }
        }

        private static V6BoundNode Group(SourceSpan span, V6BoundNode child) =>
            new(V6BoundKind.Group, span, child.Value, [child], Route: child.Route,
                Borrowed: child.Borrowed, ListCount: child.ListCount, BorrowFrameId: child.BorrowFrameId)
            { Provenance = child.CarrierProof, AliasCeilings = child.AliasCeilings, HasFlowEffects = child.HasFlowEffects,
                PayloadShape = child.PayloadShape, SelectionAlternatives = child.SelectionAlternatives,
                SelectedCarrier = child.SelectedCarrier, OperationBinding = child.OperationBinding };

        private V6BoundNode Binary(V6BoundNode left, V6SyntaxCandidate op, V6BoundNode right)
        {
            var span = new SourceSpan(left.Span.Start, right.Span.End);
            var kind = op.Category;
            if (kind != "WITH")
            {
                left = Consume(left);
                right = Consume(right);
            }
            var children = new[] { left, right };
            V6BoundNode Make(V6BoundValue value) => new(V6BoundKind.Binary, span, value, children, kind, op.Span)
            { HasFlowEffects = left.HasFlowEffects || right.HasFlowEffects };
            if (kind == "WITH")
                return new V6BoundNode(V6BoundKind.GroupedResult, span, new(V6ValueKind.List), children, kind, op.Span,
                    ListCount: children.Length)
                { Provenance = V6CarrierProof.Aggregate(children, span, work), HasFlowEffects = left.HasFlowEffects || right.HasFlowEffects };
            var a = left.Value;
            var b = right.Value;
            if (a.Kind == V6ValueKind.Unknown || b.Kind == V6ValueKind.Unknown)
                return Make(new(kind == "EQ" ? V6ValueKind.Int : V6ValueKind.Unknown));
            if (a.Kind == V6ValueKind.Null || b.Kind == V6ValueKind.Null)
                throw work.Error("binder", "E_NULL", "Cannot consume a null value.", op.Span);
            if (kind == "EQ")
            {
                if (a.Kind == V6ValueKind.Command || b.Kind == V6ValueKind.Command)
                    throw work.Error("binder", "E_TYPE", "Commands cannot be compared.", op.Span);
                if (a.Constant is string text)
                    work.ChargeLength(op.Span, text.Length);
                return Make(new(V6ValueKind.Int, a.Constant is not null && b.Constant is not null
                    ? a == b ? 1L : 0L : null));
            }
            if (kind == "PLUS" && (a.Kind == V6ValueKind.List || b.Kind == V6ValueKind.List))
            {
                if (a.Kind == V6ValueKind.List && ListLength(left) == 0 ||
                    b.Kind == V6ValueKind.List && ListLength(right) == 0)
                    throw work.Error("binder", "E_EMPTY", "Cannot add an empty list.", op.Span);
                var leftLength = ListLength(left);
                var rightLength = ListLength(right);
                if (leftLength is > 1 || rightLength is > 1)
                {
                    if (leftLength is int l && rightLength is int r && r > int.MaxValue - l)
                        throw work.Error("binder","E_RESOURCE","List shape exceeds supported length.",op.Span);
                    return Make(new(V6ValueKind.List)) with { ListCount = leftLength + rightLength, Provenance = V6CarrierProof.Aggregate(children, span, work) };
                }
                if (a.Kind == V6ValueKind.List)
                    a = SelectedElement(left,1)?.Value ?? a.Items?.FirstOrDefault() ?? new(V6ValueKind.Unknown);
                if (b.Kind == V6ValueKind.List)
                    b = SelectedElement(right,1)?.Value ?? b.Items?.FirstOrDefault() ?? new(V6ValueKind.Unknown);
                if (a.Kind == V6ValueKind.Unknown || b.Kind == V6ValueKind.Unknown)
                    return Make(new(V6ValueKind.Unknown));
            }
            if (kind == "PLUS" && a.Constant is string s && b.Constant is string t &&
                a.Kind == V6ValueKind.Text && b.Kind == V6ValueKind.Text)
            {
                work.ChargeLength(op.Span, s.Length);
                work.ChargeLength(op.Span, t.Length);
                return Make(new(V6ValueKind.Text, s + t));
            }
            if (!Numeric(a.Kind) || !Numeric(b.Kind))
                throw work.Error("binder", "E_TYPE", "Arithmetic requires compatible operands.", op.Span);
            if (kind == "SLASH" && b.Constant is 0L or (byte)0 or 0d)
                throw work.Error("binder", "E_DIV_ZERO", "Division by zero.", op.Span);

            bool real = a.Kind == V6ValueKind.Decimal || b.Kind == V6ValueKind.Decimal;
            if (a.Constant is null || b.Constant is null)
                return Make(new(real ? V6ValueKind.Decimal : V6ValueKind.Int));
            try
            {
                if (real)
                {
                    var x = Convert.ToDouble(a.Constant, CultureInfo.InvariantCulture);
                    var y = Convert.ToDouble(b.Constant, CultureInfo.InvariantCulture);
                    var realResult = kind switch { "PLUS" => x + y, "MINUS" => x - y, "STAR" => x * y, _ => x / y };
                    if (!double.IsFinite(realResult))
                        throw new OverflowException();
                    return Make(new(V6ValueKind.Decimal, realResult));
                }
                var m = Convert.ToInt64(a.Constant, CultureInfo.InvariantCulture);
                var n = Convert.ToInt64(b.Constant, CultureInfo.InvariantCulture);
                var result = kind switch { "PLUS" => checked(m + n), "MINUS" => checked(m - n), "STAR" => checked(m * n), _ => m / n };
                return Make(new(V6ValueKind.Int, result));
            }
            catch (OverflowException)
            {
                throw work.Error("binder", "E_RANGE", "Arithmetic result is outside its type range.", op.Span);
            }
        }

        private V6BoundNode Consume(V6BoundNode reference)
        {
            var carrier = ReferenceCarrier(reference);
            if (carrier?.Kind != V6BoundKind.Reference || carrier.Route is not { } route)
                return reference;
            var fallback = reference.Value.Kind == V6ValueKind.Command ? V6ValueKind.Command : V6ValueKind.Unknown;
            var value = ReadValue(route, fallback, reference.Span);
            return reference with
            {
                Kind = V6BoundKind.Read, Value = value, Borrowed = false,
                PayloadShape = ReadShape(route, reference.Span),
                Provenance = V6CarrierProof.ForSnapshot(value, reference.Span, route, work),
                Request = new V6PermissionRequest(route,V6Rights.Read,V6Rights.Read,reference.Span,Borrowed:carrier.Borrowed)
                { SourceCeilings = carrier.AliasCeilings },
            };
        }

        private static bool Numeric(V6ValueKind kind) => kind is V6ValueKind.Int or V6ValueKind.Decimal or V6ValueKind.Byte;

        private void RequireBoolean(V6BoundNode value, SourceSpan span)
        {
            if (value.Value.Kind is not (V6ValueKind.Int or V6ValueKind.Unknown) ||
                value.Value.Constant is long flag && flag is not (0 or 1))
                throw work.Error("binder", "E_TYPE", "A condition requires integer zero or one.", span);
        }

        private V6BoundNode Parameter(V6SyntaxCandidate node, V6SyntaxCandidate[] children, Scope scope, Frame? frame)
        {
            if (frame is null)
                throw work.Error("binder", "E_CONTEXT", "Parameters require a callable frame.", children[0].Span);
            var raw = Raw(children[0].Span);
            if (!int.TryParse(raw.AsSpan(0, raw.Length - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var ordinal) ||
                ordinal < 1 || ordinal > frame.Signature.Parameters.Count)
                throw work.Error("binder", "E_INDEX", "Parameter ordinal is outside the signature.", children[0].Span);
            var role = children[1].Surface!;
            var parameter = frame.Signature.Parameters[ordinal - 1];
            var kind = V6SyntaxContext.CanonicalSpelling(parameter.TypeText) switch
            {
                "tam sayı" => V6ValueKind.Int, "ondalıklı sayı" => V6ValueKind.Decimal, "yazı" => V6ValueKind.Text,
                "byte" => V6ValueKind.Byte, "karakter" => V6ValueKind.Character, "liste" => V6ValueKind.List,
                "komut" => V6ValueKind.Command, _ => V6ValueKind.Unknown,
            };
            if (role.Role == SuffixRole.Transfer)
            {
                work.ChargeLength(node.Span, frame.Signature.Id.Length);
                var slot = FormattableString.Invariant($"{frame.Signature.Id}:parameter:{ordinal}");
                var route = new V6Route(scope.Id, slot, slot, ["parametre"]);
                return new V6BoundNode(V6BoundKind.Parameter, node.Span, new(V6ValueKind.Reference), [], role.Role.ToString(),
                    role.RoleSpan, Route:route, Requested:V6Rights.Transfer, Ordinal:ordinal, Borrowed:true,
                    NominalType:parameter.TypeText,
                    Request:new(route,V6Rights.Transfer,V6Rights.Transfer,role.RoleSpan ?? node.Span,Borrowed:true))
                { Provenance = V6CarrierProof.ForReference(role.RoleSpan ?? node.Span, route, true, frame.BorrowFrameId) };
            }
            return new(V6BoundKind.Parameter, node.Span, new(kind), [], role.Role?.ToString(), role.RoleSpan,
                Requested:role.Role == SuffixRole.Read ? V6Rights.Read : V6Rights.Configure, Ordinal:ordinal,
                NominalType:parameter.TypeText);
        }

        private V6BoundNode Select(V6BoundNode basis, V6SyntaxCandidate selector, Scope scope, Frame? frame, int depth)
        {
            V6BoundNode? selected = null;
            V6BindFailure? failure = null;
            foreach (var family in packed.Of(selector))
            {
                V6BoundNode candidate;
                try { candidate = SelectFamily(basis, selector, family, scope, frame, depth); }
                catch (V6BindFailure error) when (error.Diagnostic.Code is not ("E_RESOURCE" or "E_AMBIG" or "E_BINDER_UNSUPPORTED"))
                {
                    if (failure is null || Compare(error, failure) < 0)
                        failure = error;
                    continue;
                }
                if (selected is not null && Divergence(selected,candidate) is { } different)
                    throw work.Error("binder", "E_AMBIG", "Distinct complete selector alternatives.", different);
                selected ??= candidate;
            }
            return selected ?? throw failure ?? work.Error("binder", "E_INDEX", "Selector has no complete coordinate derivation.", selector.Span);
        }

        private V6BoundNode SelectFamily(V6BoundNode basis, V6SyntaxCandidate selector,
            V6SyntaxCandidate[] family, Scope scope, Frame? frame, int depth)
        {
            var axes = Following(basis, () => BindOrdered(
                family.Where(static child => child.Category is "SUBDIGITS" or "expression"), Coordinate));
            var coordinates = new List<V6BoundNode>(axes.Length + 1) { basis };
            coordinates.AddRange(axes);

            V6BoundNode Coordinate(V6SyntaxCandidate child)
            {
                if (child.Category != "SUBDIGITS")
                    return BindConstrained(child,scope,frame,depth,CheckCoordinate);
                var raw = Raw(child.Span);
                long index = 0;
                foreach (var digit in raw)
                {
                    if (index > (long.MaxValue - (digit - '₀')) / 10)
                        throw work.Error("binder", "E_INDEX", "Coordinate is outside the integer range.", child.Span);
                    index = index * 10 + (digit - '₀');
                }
                var coordinate = new V6BoundNode(V6BoundKind.Literal, child.Span, new(V6ValueKind.Int, index), []);
                CheckCoordinate(coordinate);
                return coordinate;
            }
            work.Charge(selector.Span, coordinates.Count);
            var span = new SourceSpan(basis.Span.Start, selector.Span.End);
            IReadOnlyList<V6BoundNode> alternatives = basis.SelectionAlternatives ??
                new[] { basis.SelectedCarrier ?? basis };
            var exact = basis.SelectionAlternatives is null || basis.SelectedCarrier is not null;
            if (basis.Kind is V6BoundKind.Reference or V6BoundKind.Group &&
                ReferenceCarrier(basis)?.Route is { } route)
            {
                var value = ReadValue(route, basis.Value.Kind, selector.Span);
                // A later coordinate may write the underlying entity.
                var effects = axes.Any(static axis => axis.HasFlowEffects);
                var shape = effects ? null : ReadShape(route, selector.Span);
                if (effects)
                    value = new(value.Kind);
                alternatives = new[] { shape ?? Snapshot(value, basis.Span, route) };
            }
            foreach (var coordinate in axes)
            {
                exact &= coordinate.Value.Constant is long;
                alternatives = ProjectAxis(alternatives, coordinate);
            }
            // A null leaf is a failed selection, not a successful safe alternative.
            work.Charge(span, alternatives.Count);
            if (alternatives.Any(static option => option.Value.Kind == V6ValueKind.Null))
            {
                work.Charge(span, alternatives.Count);
                alternatives = alternatives.Where(static option => option.Value.Kind != V6ValueKind.Null).ToArray();
                if (alternatives.Count == 0)
                    throw work.Error("binder", "E_NULL", "The selected value is null.", axes[^1].Span);
                exact = false;
            }
            work.Charge(span, alternatives.Count);
            var carrier = exact && alternatives.Count == 1 ? alternatives[0] : null;
            var resultValue = alternatives[0].Value;
            if (alternatives.Count > 1)
            {
                // Do not fold a value from a genuinely ambiguous successful selection.
                var kind = resultValue.Kind;
                foreach (var option in alternatives)
                    if (option.Value.Kind != kind)
                    {
                        kind = V6ValueKind.Unknown;
                        break;
                    }
                resultValue = new(kind);
            }
            var proof = carrier?.CarrierProof ?? V6CarrierProof.ForChoice(alternatives, span, basis.Route, work);
            return new V6BoundNode(V6BoundKind.Selection, span,
                resultValue, coordinates, Route: ReferenceCarrier(carrier)?.Route ?? basis.Route,
                Borrowed: carrier?.Borrowed == true,
                BorrowFrameId: carrier?.BorrowFrameId ?? basis.BorrowFrameId,
                SelectedCarrier: carrier, RequiresEscapeValidation: proof.Safety == V6CarrierSafety.Unknown,
                Coordinates: new V6Coordinates(basis.Coordinates,coordinates),
                OperandSpan: new(basis.OperandSpan?.Start ?? basis.Span.Start, selector.Span.End),
                SelectorSpan: new(basis.SelectorSpan?.Start ?? selector.Span.Start, selector.Span.End),
                TerminalNameSpan: basis.TerminalNameSpan,
                ListCount: carrier?.ListCount ?? resultValue.Items?.Count)
            {
                HasFlowEffects = coordinates.Any(static input => input.HasFlowEffects),
                LocatorRoute = basis.LocatorRoute ?? basis.Route,
                AliasCeilings = carrier?.AliasCeilings ?? basis.AliasCeilings,
                OperationBinding = carrier?.OperationBinding ?? basis.OperationBinding,
                SelectionAlternatives = alternatives,
                Provenance = proof
            };
        }

        private V6BoundNode Snapshot(V6BoundValue value, SourceSpan span, V6Route? route = null) =>
            new V6BoundNode(V6BoundKind.Literal, span, value, [])
            { Provenance = V6CarrierProof.ForSnapshot(value, span, route, work) };

        // Project the frontier of successful shapes, not the Cartesian product
        // of coordinate histories. Shared nodes are visited once per axis.
        private IReadOnlyList<V6BoundNode> ProjectAxis(IReadOnlyList<V6BoundNode> inputs, V6BoundNode coordinate)
        {
            var index = coordinate.Value.Constant as long?;
            var span = coordinate.Span;
            // Common single-witness projection: avoid frontier containers for
            // a known coordinate on a directly addressable aggregate.
            // The same rules apply at every axis, including chained selectors.
            if (index is long singleIndex && inputs.Count == 1)
            {
                var direct = inputs[0];
                while (true)
                {
                    work.Charge(span);
                    if (direct.SelectionAlternatives is { Count: 1 } one)
                        direct = one[0];
                    else if (direct.PayloadShape is { } shape)
                        direct = shape;
                    else if (direct.Kind == V6BoundKind.Group)
                        direct = direct.Children[0];
                    else
                        break;
                }
                var directChildren = direct.ResultContributions ??
                    (direct.Kind is V6BoundKind.List or V6BoundKind.GroupedResult ? direct.Children : null);
                if (directChildren is not null)
                {
                    if (singleIndex > directChildren.Count)
                        throw work.Error("binder", "E_INDEX", "Coordinate exceeds the verified list length.", span);
                    return new[] { directChildren[(int)singleIndex - 1] };
                }
            }
            var result = new List<V6BoundNode>();
            var seen = new HashSet<V6BoundNode>(ReferenceEqualityComparer.Instance);
            var expanded = new HashSet<V6BoundNode>(ReferenceEqualityComparer.Instance);
            V6BoundNode? unknown = null;
            V6BindFailure? rejected = null;
            work.Charge(span, inputs.Count);
            var pending = new Stack<V6BoundNode>();
            for (var i = inputs.Count - 1; i >= 0; i--)
                pending.Push(inputs[i]);
            while (pending.TryPop(out var node))
            {
                work.Charge(span);
                if (!expanded.Add(node))
                    continue;
                if (node.SelectionAlternatives is { } choices)
                {
                    Push(choices);
                    continue;
                }
                if (node.PayloadShape is { } payload)
                {
                    pending.Push(payload);
                    continue;
                }
                if (node.Kind == V6BoundKind.Group)
                {
                    pending.Push(node.Children[0]);
                    continue;
                }
                if (node.Value.Kind == V6ValueKind.Null)
                {
                    Reject("E_NULL", "The selected value is null.");
                    continue;
                }
                if (node.Value.Kind is not (V6ValueKind.Unknown or V6ValueKind.List or V6ValueKind.Result or V6ValueKind.Reference))
                {
                    Reject("E_TYPE", "Selection requires a list or result.");
                    continue;
                }
                var count = node.ListCount ?? node.Value.Items?.Count;
                if (count is int length && (length == 0 || index is long known && known > length))
                {
                    Reject("E_INDEX", "Coordinate exceeds the verified list length.");
                    continue;
                }
                if (node.ResultContributions is { } contributions)
                    AddChildren(contributions);
                else if (node.Kind is V6BoundKind.List or V6BoundKind.GroupedResult)
                    AddChildren(node.Children);
                else if (node.Kind == V6BoundKind.Binary && node.Value.Kind == V6ValueKind.List)
                {
                    if (index is long fixedIndex)
                    {
                        if (SelectedElement(node, fixedIndex) is { } selected)
                            Add(selected);
                        else
                            AddUnknown();
                    }
                    else
                    {
                        // Concat segments are a shared rope: visit list segments
                        // as shapes and non-list segments as singleton elements.
                        work.Charge(span, node.Children.Count);
                        for (var i = node.Children.Count - 1; i >= 0; i--)
                        {
                            var child = node.Children[i];
                            if (child.Value.Kind == V6ValueKind.List)
                                pending.Push(child);
                            else
                                Add(child);
                        }
                    }
                }
                else if (node.Value.Items is { } items)
                {
                    if (index is long itemIndex)
                        Add(Snapshot(items[(int)itemIndex - 1], node.Span, node.Route));
                    else
                    {
                        work.Charge(span, items.Count);
                        foreach (var item in items)
                            Add(Snapshot(item, node.Span, node.Route));
                    }
                }
                else
                    AddUnknown();
            }
            if (result.Count == 0)
                throw rejected ?? work.Error("binder", "E_INDEX", "No successful coordinate.", span);
            return result.ToArray();

            void Push(IReadOnlyList<V6BoundNode> children)
            {
                work.Charge(span, children.Count);
                for (var i = children.Count - 1; i >= 0; i--)
                    pending.Push(children[i]);
            }
            void Add(V6BoundNode value)
            {
                work.Charge(span);
                if (seen.Add(value))
                    result.Add(value);
            }
            void AddUnknown() => Add(unknown ??= Snapshot(new(V6ValueKind.Unknown), span));
            void AddChildren(IReadOnlyList<V6BoundNode> children)
            {
                if (index is long known)
                {
                    if (known <= children.Count)
                        Add(children[(int)known - 1]);
                    else
                        Reject("E_INDEX", "Coordinate exceeds the verified list length.");
                    return;
                }
                work.Charge(span, children.Count);
                foreach (var child in children)
                    Add(child);
                if (children.Count == 0)
                    Reject("E_INDEX", "Coordinate exceeds the verified list length.");
            }
            void Reject(string code, string message)
            {
                var failure = work.Error("binder", code, message, span);
                if (rejected is null || Compare(failure, rejected) < 0)
                    rejected = failure;
            }
        }

        private void CheckCoordinate(V6BoundNode coordinate)
        {
            if (coordinate.Value.Kind is not (V6ValueKind.Int or V6ValueKind.Unknown))
                throw work.Error("binder", "E_TYPE", "Coordinate must be an integer singleton.", coordinate.Span);
            if (coordinate.Value.Constant is long index && index <= 0)
                throw work.Error("binder", "E_INDEX", "Coordinates are one-based.", coordinate.Span);
        }

        private V6BoundNode? ReferenceCarrier(V6BoundNode? node)
        {
            while (node is not null)
            {
                work.Charge(node.Span);
                if (node.Kind is V6BoundKind.Reference ||
                    node.Kind == V6BoundKind.Parameter && node.Value.Kind == V6ValueKind.Reference)
                    return node;
                node = node.Kind == V6BoundKind.Group ? node.Children[0] : node.SelectedCarrier;
            }
            return null;
        }

        private static int? ListLength(V6BoundNode value) =>
            value.Value.Kind != V6ValueKind.List ? 1 : value.ListCount ?? value.Value.Items?.Count;

        private IReadOnlyList<V6BoundNode>? ChoiceComponents(V6BoundNode? carrier)
        {
            while (carrier?.Kind == V6BoundKind.Group)
            {
                work.Charge(carrier.Span);
                carrier = carrier.Children[0];
            }
            return carrier?.ResultContributions ??
                (carrier is { Kind: V6BoundKind.List or V6BoundKind.GroupedResult } ? carrier.Children : null);
        }

        private V6BoundNode? SelectedElement(V6BoundNode? carrier, long? oneBased)
        {
            if (oneBased is not long index)
                return null;
            while (carrier is not null)
            {
                work.Charge(carrier.Span);
                if (carrier.PayloadShape is { } payload)
                {
                    carrier = payload;
                    continue;
                }
                if (carrier.Kind == V6BoundKind.Group)
                {
                    carrier = carrier.Children[0];
                    continue;
                }
                if (carrier.Value.Items is { } items)
                    return index <= items.Count ? Snapshot(items[(int)index - 1], carrier.Span, carrier.Route) : null;
                if (carrier.ResultContributions is { } contributions)
                    return index <= contributions.Count ? contributions[(int)index - 1] : null;
                if (carrier.Kind is V6BoundKind.List or V6BoundKind.GroupedResult)
                    return index <= carrier.Children.Count ? carrier.Children[(int)index - 1] : null;
                if (carrier.Kind == V6BoundKind.Binary && carrier.Value.Kind == V6ValueKind.List)
                {
                    var left = carrier.Children[0];
                    if (ListLength(left) is not int length)
                        return null;
                    if (index<=length)
                        carrier=left;
                    else
                    {
                        index-=length;
                        carrier=carrier.Children[1];
                    }
                    if (carrier.Value.Kind != V6ValueKind.List)
                        return index == 1 ? carrier : null;
                    continue;
                }
                return null;
            }
            return null;
        }

    }
}
