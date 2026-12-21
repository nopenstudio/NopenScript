using System.Globalization;
using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.Binding;

internal static class V6Arithmetic
{
    internal static bool IsOperator(string? op) => op is "PLUS" or "MINUS" or "STAR" or "SLASH" or "NOT";

    internal static bool Numeric(V6ValueKind kind) =>
        kind is V6ValueKind.Int or V6ValueKind.Decimal or V6ValueKind.Byte;

    internal static bool SameConstant(object? left, object? right) =>
        left is double a && right is double b
            ? BitConverter.DoubleToInt64Bits(a) == BitConverter.DoubleToInt64Bits(b)
            : left is string s && right is V6TextRope r
                ? r.Equals(s)
                : Equals(left, right);

    internal static bool IsDiagnostic(string code) =>
        code is "E_TYPE" or "E_EMPTY" or "E_NULL" or "E_DIV_ZERO" or "E_RANGE";

    internal static void ValidateCondition(V6BoundValue value, SourceSpan span, V6BindingWork work)
    {
        if (value.Kind == V6ValueKind.Null)
            throw work.Error("binder", "E_NULL", "Cannot consume a null value.", span);
        if (value.Kind is not (V6ValueKind.Int or V6ValueKind.Unknown) ||
            value.Constant is long flag && flag is not (0 or 1))
            throw work.Error("binder", "E_TYPE", "A condition requires integer zero or one.", span);
    }

    internal static V6BoundValue EvaluateEquality(V6BoundValue left, V6BoundValue right,
        SourceSpan span, V6BindingWork work)
    {
        if (left.Kind == V6ValueKind.Null || right.Kind == V6ValueKind.Null)
            throw work.Error("binder", "E_NULL", "Cannot consume a null value.", span);
        if (left.Kind == V6ValueKind.Command || right.Kind == V6ValueKind.Command)
            throw work.Error("binder", "E_TYPE", "Commands cannot be compared.", span);
        if (left.Kind == V6ValueKind.Unknown || right.Kind == V6ValueKind.Unknown ||
            !V6CarrierProof.IsScalar(left.Kind) || !V6CarrierProof.IsScalar(right.Kind) ||
            left.Constant is null || right.Constant is null)
            return new(V6ValueKind.Int);
        if (left.Kind != right.Kind)
            return new(V6ValueKind.Int, 0L);
        if (left.Constant is string text && right.Constant is string)
            work.ChargeLength(span, text.Length);
        return new(V6ValueKind.Int, SameConstant(left.Constant, right.Constant) ? 1L : 0L);
    }

    internal static V6BoundValue Evaluate(string op, V6BoundValue left, V6BoundValue? right,
        SourceSpan span, V6BindingWork work, V6TextTable? texts = null)
    {
        if (left.Kind == V6ValueKind.Null || right?.Kind == V6ValueKind.Null)
            throw work.Error("binder", "E_NULL", "Cannot consume a null value.", span);
        if (op == "NOT")
        {
            ValidateCondition(left, span, work);
            return new(V6ValueKind.Int, left.Constant is long n ? 1 - n : null);
        }
        if (op == "PLUS" && left.Kind == V6ValueKind.Text && right?.Kind == V6ValueKind.Text)
        {
            if (left.Constant is null || right.Constant is null)
                return new(V6ValueKind.Text);
            if (texts is not null)
                return new(V6ValueKind.Text, texts.Concat(left.Constant, right.Constant, span));
            if (left.Constant is not string a || right.Constant is not string b)
                return new(V6ValueKind.Text);
            work.ChargeLength(span, a.Length);
            work.ChargeLength(span, b.Length);
            if (b.Length > int.MaxValue - a.Length)
                throw work.Error("binder", "E_RESOURCE", "Text constant exceeds supported length.", span);
            return new(V6ValueKind.Text, a + b);
        }
        if (left.Kind == V6ValueKind.Unknown || right?.Kind == V6ValueKind.Unknown)
            return new(V6ValueKind.Unknown);
        if (!Numeric(left.Kind) || right is not null && !Numeric(right.Kind))
            throw work.Error("binder", "E_TYPE", right is null ? "Negation requires a numeric singleton." :
                "Arithmetic requires compatible operands.", span);
        if (op == "SLASH" && right?.Constant is 0L or (byte)0 or 0d)
            throw work.Error("binder", "E_DIV_ZERO", "Division by zero.", span);

        var real = left.Kind == V6ValueKind.Decimal || right?.Kind == V6ValueKind.Decimal;
        var kind = real ? V6ValueKind.Decimal : V6ValueKind.Int;
        if (left.Constant is null || right is { Constant: null })
            return new(kind);
        try
        {
            if (real)
            {
                var x = Convert.ToDouble(left.Constant, CultureInfo.InvariantCulture);
                var y = Convert.ToDouble(right?.Constant, CultureInfo.InvariantCulture);
                var result = right is null ? -x : op switch
                {
                    "PLUS" => x + y, "MINUS" => x - y, "STAR" => x * y, "SLASH" => x / y,
                    _ => throw new InvalidOperationException("Unknown arithmetic operator.")
                };
                if (!double.IsFinite(result))
                    throw new OverflowException();
                return new(kind, result);
            }
            var m = Convert.ToInt64(left.Constant, CultureInfo.InvariantCulture);
            var n = Convert.ToInt64(right?.Constant, CultureInfo.InvariantCulture);
            return new(kind, right is null ? checked(-m) : op switch
            {
                "PLUS" => checked(m + n), "MINUS" => checked(m - n), "STAR" => checked(m * n),
                "SLASH" => checked(m / n), _ => throw new InvalidOperationException("Unknown arithmetic operator.")
            });
        }
        catch (OverflowException)
        {
            throw work.Error("binder", "E_RANGE", "Arithmetic result is outside its type range.", span);
        }
    }
}
