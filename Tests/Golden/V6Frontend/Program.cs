using System.Text.Json;
using Nopen.Compiler.Syntax;

if (args is ["--self-test"])
{
    FrontendChecks.Run();
    return;
}

if (args is ["--r2-resource"])
{
    FrontendChecks.ResourceAndCatalogue();
    return;
}

using var request = JsonDocument.Parse(Console.OpenStandardInput());
var root = request.RootElement;
var version = root.GetProperty("version").GetInt32();
if (version != 1 || root.GetProperty("language").GetString() != "6.0")
    throw new InvalidOperationException("Expected protocol 1 and explicit language 6.0.");
var id = root.GetProperty("id").GetString();
var stage = root.GetProperty("stage").GetString();
var input = root.GetProperty("input");
var sourceId = input.GetProperty("sourceId").GetString()!;
var phase = "source";
try
{
    var source = SourceText.FromUtf8(input.GetProperty("bytesBase64").GetBytesFromBase64(), sourceId);
    if (stage == "source")
    {
        Reply(new { version, language = "6.0", id, stage, status = "ok" });
        return;
    }
    phase = "token";
    var lexed = Lexer.Lex(source, SourceDialect.V60);
    if (stage == "token")
    {
        var tokens = lexed.Tokens.Where(t => t.Kind != TokenKind.EndOfFile)
            .Select(t => new { kind = t.Kind.ToString(), raw = source.GetText(t.Span),
                canonical = t.CanonicalName, decoded = t.Literal?.DecodedText, span = Span(sourceId, t.Span) });
        Reply(new { version, language = "6.0", id, stage, status = "ok", tokens });
        return;
    }
    if (stage != "parser")
    {
        Reply(new { version, language = "6.0", id, stage, status = "unsupported", reason = "Semantic gate outside frontend." });
        return;
    }
    phase = "parser";
    V6SyntaxContext? context = null;
    if (root.TryGetProperty("context", out var catalog) && catalog.ValueKind != JsonValueKind.Null)
        context = new(catalog.GetProperty("names").EnumerateArray().Select(x => x.GetString()!),
            catalog.GetProperty("verbs").EnumerateArray().Select(x => x.GetString()!));
    var tree = V6Parser.Parse(lexed, context);
    var nodes = FrontendChecks.Nodes(tree.Root, 25_000);
    if (nodes is null)
    {
        Reply(new { version, language = "6.0", id, stage, status = "unsupported", reason = "ast-projection-budget" });
        return;
    }
    // Flat packed graph serialization avoids deep JSON stacks and Cartesian expansion.
    var items = nodes.Select((node, index) => (node, index)).ToDictionary(x => x.node, x => x.index);
    Reply(new
    {
        version, language = "6.0", id, stage, status = "ok",
        ast = nodes.Select(n => new
        {
            category = n.Category, span = Span(sourceId, n.Span),
            surface = n.Surface is { } s ? new
            {
                nameSpan = s.NameSpan is { } name ? Span(sourceId, name) : null,
                roleSpan = s.RoleSpan is { } role ? Span(sourceId, role) : null,
                role = s.Role?.ToString(), placement = s.Placement?.ToString(),
                raw = source.GetText(s.Span)
            } : null,
            alternatives = n.Alternatives.Select(a => a.Select(c => items[c]))
        })
    });
}
catch (SourceException ex)
{
    Reply(new
    {
        version, language = "6.0", id, stage, status = "diagnostic",
        diagnostic = new
        {
            languageVersion = "6.0", stage = phase, code = ex.Diagnostic.Code, severity = "error",
            message = ex.Diagnostic.Message, span = Span(sourceId, ex.Diagnostic.Span),
            primarySpan = Span(sourceId, ex.Diagnostic.Span),
            related = Array.Empty<object>(), locator = new { kind = "source", sourceId }
        }
    });
}

static object Span(string sourceId, SourceSpan span) => new
{
    sourceId, start = new[] { span.Start.ByteOffset, span.Start.Line, span.Start.Column },
    end = new[] { span.End.ByteOffset, span.End.Line, span.End.Column }
};
static void Reply(object value) => Console.WriteLine(JsonSerializer.Serialize(value));
