using System.Text.Json;
using System.Text.Json.Serialization;
using Nopen.Compiler.Binding;
using Nopen.Compiler.Declarations;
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

if (args is ["--declaration-probes"])
{
    DeclarationChecks.Run();
    return;
}

if (args is ["--declaration-metadata-probes"])
{
    MetadataChecks.Measure();
    return;
}

if (args is ["--binder-probes"])
{
    BinderChecks.Run();
    return;
}

if (args is ["--binder-consumer-checks"])
{
    BinderConsumerChecks.Run();
    return;
}

if (args is ["--binder-core-measurements"])
{
    BinderR2Measurements.Run(result => result.Root is null ? null : JsonSerializer.Serialize(BoundGraph(result.Root, result.Operations)));
    return;
}
if (args is ["--binder-r2-measurements"])
{
    BinderR2Measurements.Run();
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
void InvalidMetadata(string field, string message) => Reply(new
{
    version, language = "6.0", id, stage, targetStage = stage, status = "invalid-input",
    error = new { kind = "invalid-declaration-metadata", field, message },
});
if (stage == "declaration" && string.IsNullOrWhiteSpace(sourceId))
{
    InvalidMetadata("sourceId", "A nonblank source identifier is required.");
    return;
}

var phase = "source";
try
{
    var source = SourceText.FromUtf8(input.GetProperty("bytesBase64").GetBytesFromBase64(), sourceId);
    if (stage == "source")
    {
        Reply(new { version, language = "6.0", id, stage, status = "ok" });
        return;
    }
    if (stage == "binder")
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter());
        try
        {
            var bindingInput = root.GetProperty("bindingInput").Deserialize<V6BindingInput>(options)
                ?? throw new JsonException("Binding input is required.");
            if (bindingInput.Hosts is not null)
                bindingInput = bindingInput with
                {
                    Hosts = bindingInput.Hosts.Select(host => host?.Value is { } value
                        ? host with { Value = HostPayload(value) } : host!).ToArray()
                };
            var result = root.TryGetProperty("staticOnly", out var projection) && projection.GetBoolean()
                ? V6Binder.ProjectStatic(source, bindingInput) : V6Binder.Bind(source, bindingInput);
            var graph = result.Root is null ? null : BoundGraph(result.Root, result.Operations);
            if (result.Root is not null && graph is null)
            {
                Reply(new { version, language = "6.0", id, stage, status = "unsupported", reason = "bound-graph-projection-budget" });
                return;
            }
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                version, language = "6.0", id, stage,
                status = result.Diagnostics.Count != 0 ? "diagnostic" : "ok",
                producingStage = result.Stage, root = graph, result.Obligations, result.EscapeObligations, result.Callables, result.Invocations, result.WorkUnits, result.WorkLimit,
                diagnostics = result.Diagnostics.Select(d => new
                {
                    d.Stage, d.Code, d.Message, d.Permission, d.Alternatives,
                    primarySpan = DeclarationSpan(d.Location), locator = DeclarationLocator(d.Location),
                    related = d.Related.Select(r => new
                    {
                        r.Label, r.CanonicalName, span = DeclarationSpan(r.Location), locator = DeclarationLocator(r.Location)
                    }),
                }),
            }, options));
        }
        catch (V6DeclarationMetadataException error)
        {
            InvalidMetadata(error.ParamName!, error.Message);
        }
        catch (ArgumentException error)
        {
            InvalidMetadata(error.ParamName ?? "bindingInput", error.Message);
        }
        catch (JsonException error)
        {
            InvalidMetadata("bindingInput", error.Message);
        }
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
    if (stage == "declaration")
    {
        phase = "parser";
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter());
        V6DeclarationResult result;
        try
        {
            var project = root.TryGetProperty("project", out var metadata)
                ? metadata.Deserialize<V6DeclarationInput>(options)!
                : new V6DeclarationInput(sourceId, false, [], []);
            result = V6DeclarationGate.Analyze(lexed, project);
        }
        catch (V6DeclarationMetadataException error)
        {
            InvalidMetadata(error.ParamName!, error.Message);
            return;
        }
        catch (JsonException)
        {
            InvalidMetadata("project", "Declaration metadata must match the typed project protocol.");
            return;
        }

        var diagnostics = result.Diagnostics.Select(d => new
        {
            languageVersion = "6.0", stage = "declaration", code = d.Code, severity = "error",
            message = d.Message, canonicalKey = d.CanonicalKey, @base = d.Base, @operator = d.Operator, path = d.OwnerPath,
            primarySpan = DeclarationSpan(d.Primary), locator = DeclarationLocator(d.Primary),
            related = d.Related.Select(r => new
            {
                label = r.Label, canonicalKey = r.CanonicalName, span = DeclarationSpan(r.Location),
                locator = DeclarationLocator(r.Location),
            }),
        }).ToArray();
        var scopes = result.Scopes.Select(scope => new
        {
            scope.ModuleId, scope.ScopeId, scope.ParentScopeId, scope.OwnerSymbolId,
            span = scope.Span is { } scopeSpan ? Span(sourceId, scopeSpan) : null,
            symbols = scope.Symbols.Select(symbol => new
            {
                symbol.SymbolId, symbol.CanonicalName, symbol.RawName, symbol.Path, symbol.Kind,
                symbol.Visibility, symbol.EntityId, symbol.SignatureId,
                declarationSpan = DeclarationSpan(symbol.Declaration),
                declaration = ProjectLocation(symbol.Declaration),
                insertion = symbol.Insertion is { } insertion ? ProjectLocation(insertion) : null,
                signatures = symbol.Signatures.Select(signature => new
                {
                    signature.Id, span = Span(sourceId, signature.Span),
                    bodySpan = Span(sourceId, signature.BodySpan),
                    parameters = signature.Parameters.Select(parameter => new
                    {
                        parameter.TypeText, parameter.DeclaredNominalType, span = Span(sourceId, parameter.Span),
                    }),
                }),
            }),
        });
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            version, language = "6.0", id, stage, targetStage = stage, status = diagnostics.Length == 0 ? "ok" : "diagnostic",
            diagnostics, scopes, workUnits = result.WorkUnits, workLimit = result.WorkLimit,
        }, options));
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

static object? BoundGraph(V6BoundNode root, IReadOnlyList<V6SemanticOperation> operations)
{
    const int projectionLimit = 25_000;
    var remaining = projectionLimit;
    var nodes = new List<V6BoundNode> { root };
    var ids = new Dictionary<V6BoundNode, int>(ReferenceEqualityComparer.Instance) { [root] = 0 };
    var segments = new Dictionary<IReadOnlyList<V6BoundNode>, int>(ReferenceEqualityComparer.Instance);
    var operationIds = operations.ToDictionary(operation => operation.Value, operation => operation,
        (IEqualityComparer<V6BoundNode>)ReferenceEqualityComparer.Instance);
    for (var i = 0; i < nodes.Count; i++)
    {
        var node = nodes[i];
        var localCoordinates = node.Coordinates is V6Coordinates segment ? segment.Axes.Skip(1) :
            node.Coordinates ?? [];
        if (node.Coordinates is { } coordinates)
            segments.TryAdd(coordinates, i);
        remaining -= 1 + node.Children.Count +
            (node.Coordinates is V6Coordinates suffix ? suffix.Axes.Count : node.Coordinates?.Count ?? 0);
        if (remaining < 0)
            return null;
        foreach (var item in node.Children.Concat(localCoordinates))
            if (ids.TryAdd(item, nodes.Count))
                nodes.Add(item);
    }
    return nodes.Select(node => new
    {
        node.Kind, node.Span, node.Value, node.Operator, node.OperatorSpan,
        node.OperandSpan, node.SelectorSpan, node.TerminalNameSpan, node.Placement, node.Ordinal,
        node.Route, node.Request, node.Requested, node.Required, node.Borrowed, node.BorrowFrameId,
        node.WholePathRole, node.NominalType, node.Bind, node.RequiresEscapeValidation, node.DeclaredSignatures,
        semanticId = operationIds.TryGetValue(node, out var operation) ? operation.Id : (int?)null,
        selectionCheck = operation?.Selection,
        node.CarrierProof,
        coordinatePrefix = node.Coordinates is V6Coordinates { Prior: { } prefix } &&
            segments.TryGetValue(prefix, out var previous) ? previous : (int?)null,
        coordinates = (node.Coordinates is V6Coordinates segment ? segment.Axes.Skip(1) :
            node.Coordinates)?.Select(coordinate => ids[coordinate]),
        children = node.Children.Select(child => ids[child]),
        call = node.Call is { } call ? new
        {
            call.SignatureId, call.Signature, call.Convention, call.Callable, call.Bare,
            receiver = call.Receiver is { } receiver ? ids[receiver] : (int?)null,
            destination = call.Destination is { } destination ? ids[destination] : (int?)null,
            @explicit = call.Explicit.Select(arg => ids[arg])
        } : null,
    });
}

static V6BoundValue HostPayload(V6BoundValue value) => value with
{
    Constant = value.Constant is JsonElement element ? HostConstant(value.Kind, element) : value.Constant,
    Items = value.Items?.Select(HostPayload).ToArray(),
};

static object? HostConstant(V6ValueKind kind, JsonElement value) => kind switch
{
    V6ValueKind.Int when value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var n) => n,
    V6ValueKind.Decimal when value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var d) => d,
    V6ValueKind.Byte when value.ValueKind == JsonValueKind.Number && value.TryGetByte(out var b) => b,
    V6ValueKind.Character or V6ValueKind.Text when value.ValueKind == JsonValueKind.String => value.GetString(),
    _ => throw new JsonException("Host constant has the wrong JSON scalar kind or range."),
};

static object Span(string sourceId, SourceSpan span) => new
{
    sourceId, start = new[] { span.Start.ByteOffset, span.Start.Line, span.Start.Column },
    end = new[] { span.End.ByteOffset, span.End.Line, span.End.Column }
};
static object ProjectLocation(V6DeclarationLocation location) =>
    new { span = DeclarationSpan(location), locator = DeclarationLocator(location) };

static object? DeclarationSpan(V6DeclarationLocation location) =>
    location.Span is { } span ? Span(location.SourceId!, span) : null;

static object DeclarationLocator(V6DeclarationLocation location) =>
    location.SourceId is { } sourceId ? location.ProviderRef is { } providerRef ?
        new { kind = "source", sourceId, providerRef } : new { kind = "source", sourceId } :
        new { kind = "package", packageRef = location.PackageRef, stage = "declaration" };

static void Reply(object value) => Console.WriteLine(JsonSerializer.Serialize(value));
