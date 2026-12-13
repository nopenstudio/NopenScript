using System.Text;
using Nopen.Compiler.Binding;
using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.Emission;

internal enum IrOp { Constant, Drop, List, Add, Subtract, Multiply, Divide, Negate, Equal, Not, Emit, End }
internal enum ConstantKind { Integer, Decimal, Byte, Character, Text }

internal readonly record struct IrConstant(ConstantKind Kind, long Bits = 0, string? Text = null);
internal readonly record struct IrInstruction(IrOp Op, SourceSpan Span, int Count = 0, IrConstant Constant = default);
internal sealed record AppIr(IReadOnlyList<IrInstruction> Code, int MaxStack);
internal sealed class EmissionException(string code, string message, SourceSpan span) : Exception(message)
{
    internal string Code { get; } = code;
    internal SourceSpan Span { get; } = span;
}

internal static class AppLowering
{
    private const int MaxStack = 1_048_576;

    internal static AppIr Lower(V6BindingResult bound, LexedSource lexed)
    {
        // Only the successful integrated Binder result is a lowering input.
        if (bound.Root is not { Kind: V6BoundKind.Program } root || bound.Diagnostics.Count != 0 ||
            bound.Stage != "permission" || bound.Operations.Count == 0 ||
            !ReferenceEquals(bound.Operations[^1].Value, root))
            throw new InvalidOperationException("Lowering requires a successful integrated Binder result.");

        var code = new List<IrInstruction>();
        var pending = new Stack<(int Id, bool Statement, bool Exit)>();
        var stack = 0;
        var peak = 0;

        var keepSpans = new Dictionary<int, SourceSpan>();
        for (var i = 1; i < lexed.Tokens.Length; i++)
        {
            var token = lexed.Tokens[i];
            var previous = lexed.Tokens[i - 1];
            if (token.Kind == TokenKind.Dot && previous.Kind == TokenKind.Keyword && previous.CanonicalName == "tut")
                keepSpans.Add(token.Span.End.ByteOffset, previous.Span);
        }

        foreach (var statement in bound.Operations[^1].Inputs)
        {
            pending.Push((statement, true, false));
            while (pending.TryPop(out var item))
            {
                var operation = bound.Operations[item.Id];
                var node = operation.Value;
                var instruction = LowerOperation(operation, item.Statement, keepSpans);
                if (!item.Exit && operation.Inputs.Count != 0)
                {
                    pending.Push((item.Id, item.Statement, true));
                    for (var i = operation.Inputs.Count - 1; i >= 0; i--)
                        pending.Push((operation.Inputs[i], false, false));
                    continue;
                }
                if (instruction is not { } step)
                    continue;

                var (pops, pushes) = step.Op switch
                {
                    IrOp.Constant => (0, 1),
                    IrOp.List => (step.Count, 1),
                    IrOp.Negate or IrOp.Not => (1, 1),
                    IrOp.Drop or IrOp.Emit => (1, 0),
                    _ => (2, 1)
                };
                if (stack < pops)
                    throw new InvalidOperationException("Invalid operand stack during lowering.");
                stack = stack - pops + pushes;
                if (stack > MaxStack)
                    throw new EmissionException("E_RESOURCE", "Operand stack exceeds ABI 1.1 limits.", step.Span);
                peak = Math.Max(peak, stack);
                code.Add(step);
            }
            if (stack != 0)
                throw new InvalidOperationException("A statement did not leave an empty operand stack.");
        }

        code.Add(new(IrOp.End, lexed.Tokens[^1].Span));
        return new(code, peak);
    }

    private static IrInstruction? LowerOperation(V6SemanticOperation operation, bool statement,
        IReadOnlyDictionary<int, SourceSpan> keepSpans)
    {
        var node = operation.Value;
        var count = operation.Inputs.Count;
        var span = node.OperatorSpan ?? node.Span;
        if (operation.Permission is not null || operation.Required != V6Rights.None ||
            operation.Place is not null || operation.Selection is not null)
            throw Unsupported(node);

        if (statement)
        {
            return (node.Kind, count) switch
            {
                (V6BoundKind.Emit, 1) => new(IrOp.Emit,
                    keepSpans.GetValueOrDefault(node.Span.End.ByteOffset, node.Span)),
                (V6BoundKind.Evaluate, 1) => new(IrOp.Drop, span),
                _ => throw Unsupported(node)
            };
        }

        return (node.Kind, count) switch
        {
            (V6BoundKind.Literal, 0) => new(IrOp.Constant, span, Constant: Scalar(node)),
            // The signed minimum has no separately representable positive operand.
            (V6BoundKind.Unary, 0) when node.Operator == "MINUS" && node.Value.Constant is long.MinValue
                => new(IrOp.Constant, node.Span, Constant: Scalar(node)),
            (V6BoundKind.Group, 1) => null,
            (V6BoundKind.List, _) => new(IrOp.List, span, count),
            (V6BoundKind.Unary, 1) when node.Operator == "MINUS" => new(IrOp.Negate, span),
            (V6BoundKind.Unary, 1) when node.Operator == "NOT" => new(IrOp.Not, span),
            (V6BoundKind.Binary, 2) => new(node.Operator switch
            {
                "PLUS" => IrOp.Add,
                "MINUS" => IrOp.Subtract,
                "STAR" => IrOp.Multiply,
                "SLASH" => IrOp.Divide,
                "EQ" => IrOp.Equal,
                _ => throw Unsupported(node)
            }, span),
            _ => throw Unsupported(node)
        };
    }

    private static IrConstant Scalar(V6BoundNode node) => (node.Value.Kind, node.Value.Constant) switch
    {
        (V6ValueKind.Int, long value) => new(ConstantKind.Integer, value),
        (V6ValueKind.Decimal, double value) when double.IsFinite(value)
            => new(ConstantKind.Decimal, BitConverter.DoubleToInt64Bits(value)),
        (V6ValueKind.Byte, byte value) => new(ConstantKind.Byte, value),
        (V6ValueKind.Character, string value) when Rune.TryGetRuneAt(value, 0, out var rune) &&
            rune.Utf16SequenceLength == value.Length => new(ConstantKind.Character, rune.Value),
        (V6ValueKind.Text, string value) => new(ConstantKind.Text, Text: value),
        _ => throw Unsupported(node)
    };

    private static EmissionException Unsupported(V6BoundNode node) =>
        new("E_EMIT_UNSUPPORTED", $"The S1 emitter does not support {node.Kind}.", node.OperatorSpan ?? node.Span);
}
