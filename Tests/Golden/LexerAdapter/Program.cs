using System.Text.Json;
using Nopen.Compiler.Syntax;

using var request = JsonDocument.Parse(Console.OpenStandardInput());
var input = request.RootElement;
if (input.GetProperty("version").GetInt32() != 1)
    throw new InvalidOperationException("Unsupported protocol version.");

var id = input.GetProperty("id").GetString();
var stage = input.GetProperty("stage").GetString();
if (stage is not ("source" or "token"))
{
    Console.WriteLine(JsonSerializer.Serialize(new { version = 1, id, stage, status = "unsupported" }));
    return;
}

var fixture = input.GetProperty("input");
var sourceId = fixture.GetProperty("sourceId").GetString()!;
var bytes = fixture.GetProperty("bytesBase64").GetBytesFromBase64();

var producingStage = "source";
try
{
    var source = SourceText.FromUtf8(bytes, sourceId);
    producingStage = stage;
    var lexed = stage == "token"
        ? Lexer.Lex(source).Tokens.Where(token => token.Kind != TokenKind.EndOfFile).ToArray()
        : Array.Empty<SyntaxToken>();
    var tokens = lexed.Select(token => new string?[] {
        token.Kind.ToString(), source.GetText(token.Span),
        token.CanonicalName, token.Literal?.DecodedText
    });
    var tokenSpans = lexed.Select(token => ProjectSpan(sourceId, token.Span));
    Console.WriteLine(JsonSerializer.Serialize(new { version = 1, id, stage, status = "ok", tokens, tokenSpans }));
}
catch (SourceException ex)
{
    var diagnostic = ex.Diagnostic;
    var span = ProjectSpan(diagnostic.SourceName, diagnostic.Span);
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        version = 1, id, stage, status = "diagnostic",
        diagnostic = new { code = diagnostic.Code, stage = producingStage, span }
    }));
}

static object ProjectSpan(string sourceId, SourceSpan span) =>
    new { sourceId, start = Position(span.Start), end = Position(span.End) };

static int[] Position(SourcePosition position) =>
    [position.ByteOffset, position.Line, position.Column];
