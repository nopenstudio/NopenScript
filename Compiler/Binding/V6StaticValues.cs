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

            var input = Consume(Node(operand, scope, frame, depth));
            var value = input.Value;
            if (value.Constant is long v)
            {
                if (v == long.MinValue)
                    throw work.Error("binder", "E_RANGE", "Integer negation overflows.", op.Span);
                value = new(V6ValueKind.Int, -v);
            }
            else if (value.Constant is byte b)
                value = new(V6ValueKind.Int, -(long)b);
            else if (value.Constant is double d)
                value = new(V6ValueKind.Decimal, -d);
            else if (value.Kind is not (V6ValueKind.Int or V6ValueKind.Decimal or V6ValueKind.Unknown))
                throw work.Error("binder", "E_TYPE", "Negation requires a numeric singleton.", op.Span);
            return new(V6BoundKind.Unary, whole.Span, value, [input], "MINUS", op.Span);
        }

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
            V6BoundNode Make(V6BoundValue value) => new(V6BoundKind.Binary, span, value, children, kind, op.Span);
            if (kind == "WITH")
                return new(V6BoundKind.GroupedResult, span, new(V6ValueKind.List), children, kind, op.Span);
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
                if (a.Kind == V6ValueKind.List && left.Children.Count == 0 ||
                    b.Kind == V6ValueKind.List && right.Children.Count == 0)
                    throw work.Error("binder", "E_EMPTY", "Cannot add an empty list.", op.Span);
                if (a.Kind == V6ValueKind.List && left.Children.Count > 1 ||
                    b.Kind == V6ValueKind.List && right.Children.Count > 1)
                    return Make(new(V6ValueKind.List));
                a = a.Kind == V6ValueKind.List ? left.Children[0].Value : a;
                b = b.Kind == V6ValueKind.List ? right.Children[0].Value : b;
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
            if (reference.Kind != V6BoundKind.Reference || reference.Route is not { } route)
                return reference;
            work.ChargeLength(reference.Span, route.SymbolId.Length);
            if (!hostBySymbol.TryGetValue(route.SymbolId, out var host))
                return reference;
            return reference with
            {
                Kind = V6BoundKind.Read, Value = host.Value, Borrowed = false,
                Request = new(route,V6Rights.Read,V6Rights.Read,reference.Span,Borrowed:reference.Borrowed),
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
                return new(V6BoundKind.Parameter, node.Span, new(V6ValueKind.Reference), [], role.Role.ToString(),
                    role.RoleSpan, Route:route, Requested:V6Rights.Transfer, Ordinal:ordinal, Borrowed:true,
                    NominalType:parameter.TypeText,
                    Request:new(route,V6Rights.Transfer,V6Rights.Transfer,role.RoleSpan ?? node.Span,Borrowed:true));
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
            var coordinates = new List<V6BoundNode> { basis };
            foreach (var child in family)
            {
                V6BoundNode coordinate;
                if (child.Category == "SUBDIGITS")
                {
                    var raw = Raw(child.Span);
                    long index = 0;
                    foreach (var digit in raw)
                    {
                        if (index > (long.MaxValue - (digit - '₀')) / 10)
                            throw work.Error("binder", "E_INDEX", "Coordinate is outside the integer range.", child.Span);
                        index = index * 10 + (digit - '₀');
                    }
                    coordinate = new(V6BoundKind.Literal, child.Span, new(V6ValueKind.Int, index), []);
                }
                else if (child.Category == "expression")
                    coordinate = Consume(Node(child, scope, frame, depth));
                else
                    continue;
                if (coordinate.Value.Kind is not (V6ValueKind.Int or V6ValueKind.Unknown))
                    throw work.Error("binder", "E_TYPE", "Coordinate must be an integer singleton.", coordinate.Span);
                if (coordinate.Value.Constant is long indexValue && indexValue <= 0)
                    throw work.Error("binder", "E_INDEX", "Coordinates are one-based.", coordinate.Span);
                coordinates.Add(coordinate);
            }
            work.Charge(selector.Span, (basis.Coordinates?.Count ?? 0) + coordinates.Count);
            var value = basis.Value;
            if (basis.Kind == V6BoundKind.List)
                value = value with { Items = basis.Children.Select(child => child.Value).ToArray() };
            if (basis.Kind == V6BoundKind.Reference && basis.Route is { } route)
            {
                work.ChargeLength(selector.Span, route.SymbolId.Length);
                if (hostBySymbol.TryGetValue(route.SymbolId, out var host))
                    value = host.Value;
            }
            foreach (var coordinate in coordinates.Skip(1))
            {
                if (value.Kind == V6ValueKind.Null)
                    throw work.Error("binder", "E_NULL", "The selected value is null.", coordinate.Span);
                if (value.Items is not { } items || coordinate.Value.Constant is not long index)
                {
                    value = new(V6ValueKind.Unknown);
                    continue;
                }
                if (index > items.Count)
                    throw work.Error("binder", "E_INDEX", "Coordinate exceeds the verified list length.", coordinate.Span);
                value = items[(int)index - 1];
            }
            if (value.Kind == V6ValueKind.Null)
                throw work.Error("binder", "E_NULL", "The selected value is null.", coordinates[^1].Span);
            return new(V6BoundKind.Selection, new(basis.Span.Start, selector.Span.End),
                value, coordinates, Route: basis.Route, Borrowed: basis.Borrowed,
                Coordinates: [.. basis.Coordinates ?? [], .. coordinates.Skip(1)],
                OperandSpan: new(basis.OperandSpan?.Start ?? basis.Span.Start, selector.Span.End),
                SelectorSpan: new(basis.SelectorSpan?.Start ?? selector.Span.Start, selector.Span.End),
                TerminalNameSpan: basis.TerminalNameSpan);
        }
    }
}
