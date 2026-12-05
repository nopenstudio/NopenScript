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

try
{
    var source = SourceText.FromUtf8(bytes, sourceId);
    var tokens = stage == "token"
        ? Lexer.Lex(source).Tokens
            .Where(token => token.Kind != TokenKind.EndOfFile)
            .Select(token => new string?[] {
                token.Kind.ToString(), source.GetText(token.Span),
                token.CanonicalName, token.Literal?.DecodedText
            }).ToArray()
        : Array.Empty<string?[]>();
    Console.WriteLine(JsonSerializer.Serialize(new { version = 1, id, stage, status = "ok", tokens }));
}
catch (SourceException ex)
{
    var diagnostic = ex.Diagnostic;
    var span = new
    {
        sourceId = diagnostic.SourceName,
        start = Position(diagnostic.Span.Start),
        end = Position(diagnostic.Span.End)
    };
    Console.WriteLine(JsonSerializer.Serialize(new
    {
        version = 1, id, stage, status = "diagnostic",
        diagnostic = new { code = diagnostic.Code, span }
    }));
}

static int[] Position(SourcePosition position) =>
    [position.ByteOffset, position.Line, position.Column];
