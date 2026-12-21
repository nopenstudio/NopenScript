using System.Globalization;
using System.Text.Json;
using Nopen.Compiler.Syntax;

if (args is ["--self-test"])
{
    ParserChecks.Run();
    return;
}

using var document = JsonDocument.Parse(Console.OpenStandardInput());
var request = document.RootElement;
var version = request.GetProperty("version").GetInt32();
if (version != 1)
    throw new InvalidOperationException("Unsupported Golden protocol.");
var id = request.GetProperty("id").GetString();
var stage = request.GetProperty("stage").GetString();
if (stage != "parser")
{
    Console.WriteLine(JsonSerializer.Serialize(new { version, id, stage, status = "unsupported" }));
    return;
}

var input = request.GetProperty("input");
var sourceId = input.GetProperty("sourceId").GetString()!;
var diagnosticStage = "source";
try
{
    var source = SourceText.FromUtf8(input.GetProperty("bytesBase64").GetBytesFromBase64(), sourceId);
    diagnosticStage = "token";
    var lexed = Lexer.Lex(source);
    diagnosticStage = "parser";
    var parsed = Parser.Parse(lexed);
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        version, id, stage, status = "ok", observation = Projection.Program(parsed)
    }));
}
catch (ProjectionLimitException)
{
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        version, id, stage, status = "unsupported", reason = "ast-projection-budget"
    }));
}
catch (SourceException error)
{
    var diagnostic = error.Diagnostic;
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        version, id, stage, status = "diagnostic",
        diagnostic = new
        {
            code = diagnostic.Code, stage = diagnosticStage,
            span = Projection.Span(diagnostic.SourceName, diagnostic.Span)
        }
    }));
}

internal sealed class ProjectionLimitException : Exception;

internal static class Projection
{
    public static object Program(ProgramSyntax program)
    {
        CheckProjection(program);
        var values = program.Statements.OfType<ExpressionStatementSyntax>().Select(s => s.Value).ToArray();
        var selectors = values.OfType<SelectorSyntax>().ToArray();
        var pipelines = values.OfType<PipelineSyntax>().ToArray();
        var parameter = program.Declarations.SelectMany(declaration =>
            declaration.Body?.Statements.OfType<EmitSyntax>() ?? [])
            .Select(emit => emit.Value).OfType<ParameterSyntax>().FirstOrDefault();
        var result = new Dictionary<string, object?>
        {
            ["node"] = "RootLoop",
            ["statements"] = program.Statements.Select(s =>
                s is ExpressionStatementSyntax expression ? Shape(program.Source, expression.Value) : s.GetType().Name),
            ["declarations"] = program.Declarations.Select(d => d.Signature is null ? "NESNE" : "Fiil"),
            ["arity"] = program.Declarations.FirstOrDefault(d => d.Signature is not null)?.Signature?.Types.Length,
            ["pipelineArguments"] = pipelines.Select(p => Shape(program.Source, p.Argument)),
            ["targets"] = pipelines.Select(p => Shape(program.Source, p.Target)),
            ["selectors"] = selectors.Select(s => Selector(program.Source, s)),
            ["selections"] = selectors.Where(s => s.Subscripts is not null ||
                (s.Coordinates.Length == 1 && s.Coordinates[0] is LiteralSyntax))
                .Select(s => s.Subscripts is { } token
                    ? new { coordinate = (object?)Number(program.Source.GetText(token.Span), subscript: true), span = Span(program.Source.Name, token.Span) }
                    : new { coordinate = Shape(program.Source, s.Coordinates[0]), span = Span(program.Source.Name, s.Coordinates[0].Span) })
        };
        if (parameter is not null)
            result["parameter"] = new
            {
                ordinal = Number(program.Source.GetText(parameter.Ordinal.Span)),
                role = parameter.Parameter.Candidates.Where(c => c.Base.ByteLength ==
                    "Parametre".Length).Select(c => c.Role.ToString()).FirstOrDefault()
            };
        if (values.Length == 1)
            result["shape"] = Shape(program.Source, values[0]);
        return result;
    }

    // A selector adds at most two nested JSON arrays per syntax level. The guard runs
    // before projecting any recursive Shape or Selector value and keeps JSON depth < 64.
    private static void CheckProjection(ProgramSyntax program)
    {
        var pending = new Stack<(SyntaxNode Node, int Depth)>();
        pending.Push((program, 0));
        while (pending.TryPop(out var item))
        {
            if (item.Depth > 20 || item.Node is SyntaxAlternatives)
                throw new ProjectionLimitException();
            void Add(SyntaxNode? child)
            {
                if (child is not null)
                    pending.Push((child, item.Depth + 1));
            }

            switch (item.Node)
            {
                case ProgramSyntax root:
                    foreach (var declaration in root.Declarations) Add(declaration);
                    foreach (var statement in root.Statements) Add(statement);
                    break;
                case BlockSyntax block:
                    foreach (var declaration in block.Declarations) Add(declaration);
                    foreach (var statement in block.Statements) Add(statement);
                    break;
                case DeclarationSyntax declaration: Add(declaration.Signature); Add(declaration.Body); break;
                case SignatureSyntax signature:
                    foreach (var type in signature.Types) Add(type);
                    break;
                case ExpressionStatementSyntax expression: Add(expression.Value); break;
                case BinarySyntax binary: Add(binary.Left); Add(binary.Right); break;
                case UnarySyntax unary: Add(unary.Operand); break;
                case SelectorSyntax selector:
                    Add(selector.Base);
                    foreach (var coordinate in selector.Coordinates) Add(coordinate);
                    break;
                case GroupSyntax group: Add(group.Value); break;
                case WithSyntax with:
                    foreach (var value in with.Operands) Add(value);
                    break;
                case ListSyntax list:
                    foreach (var value in list.Items) Add(value);
                    break;
                case RoleSyntax role: Add(role.Value); break;
                case InvocationSyntax invocation:
                    foreach (var part in invocation.Parts) Add(part);
                    break;
                case PipelineSyntax pipeline: Add(pipeline.Target); Add(pipeline.Argument); break;
                case EmitSyntax emit: Add(emit.Value); break;
                case BindSyntax bind: Add(bind.Value); break;
                case ConditionalSyntax condition: Add(condition.Condition); Add(condition.Body); break;
            }
        }
    }

    public static object Span(string sourceId, SourceSpan span) => new
    {
        sourceId, start = new[] { span.Start.ByteOffset, span.Start.Line, span.Start.Column },
        end = new[] { span.End.ByteOffset, span.End.Line, span.End.Column }
    };

    private static object? Shape(SourceText source, SyntaxNode syntax) => syntax switch
    {
        LiteralSyntax { Literal.Kind: LiteralKind.Integer } literal => Number(literal.RawText),
        LiteralSyntax literal => literal.Literal.DecodedText ?? literal.RawText,
        NameSyntax or QualifiedNameSyntax => source.GetText(syntax.Span),
        BinarySyntax binary => new[] { Operator(source, binary.Operator), Shape(source, binary.Left), Shape(source, binary.Right) },
        UnarySyntax unary => new[] { Operator(source, unary.Operator, unary: true), Shape(source, unary.Operand) },
        SelectorSyntax selector => new object?[] {
            "Select", Shape(source, selector.Base), Coordinates(source, selector)
        },
        GroupSyntax group => Shape(source, group.Value),
        ListSyntax list => list.Items.Select(item => Shape(source, item)),
        WithSyntax with => with.Operands.Select(item => Shape(source, item)),
        _ => syntax.GetType().Name
    };

    private static object?[] Selector(SourceText source, SelectorSyntax syntax)
    {
        var target = syntax.Base is SelectorSyntax inner ? Selector(source, inner) : Shape(source, syntax.Base);
        var coordinates = syntax.Coordinates.Select(c =>
            c is SelectorSyntax nested ? Selector(source, nested) : Shape(source, c));
        return syntax.Subscripts is null
            ? [target, .. coordinates]
            : [target, Number(source.GetText(syntax.Subscripts.Value.Span), subscript: true)];
    }

    private static object?[] Coordinates(SourceText source, SelectorSyntax syntax) =>
        syntax.Subscripts is { } token
            ? [Number(source.GetText(token.Span), subscript: true)]
            : [.. syntax.Coordinates.Select(c => Shape(source, c))];

    private static string Operator(SourceText source, SyntaxToken token, bool unary = false) => token.Kind switch
    {
        TokenKind.Plus => "Add",
        TokenKind.Minus => unary ? "Negate" : "Subtract",
        TokenKind.Star => "Multiply",
        TokenKind.Slash => "Divide",
        TokenKind.Equals => "Equal",
        _ => source.GetText(token.Span)
    };

    private static object Number(string raw, bool subscript = false)
    {
        var ascii = subscript ? new string(raw.Select(c => (char)('0' + c - '₀')).ToArray()) : raw;
        return long.TryParse(ascii, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            ? number : ascii;
    }
}
