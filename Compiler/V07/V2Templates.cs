using System.Collections.Immutable;
using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.V07;

/// <summary>Expands the initializer of a single prototype into each instance's own receiver scope.</summary>
internal sealed class V2Templates(IReadOnlyList<SourceText> sources)
{
    private const int MaxExpansion = 65_535;
    private sealed record Layer(
        Layer? Parent, Dictionary<string, V07ObjectDeclStmt> Declarations);
    private readonly HashSet<V07ObjectDeclStmt> visiting = new(ReferenceEqualityComparer.Instance);
    private int statements;

    internal V07Program Expand(V07Program program, IReadOnlyList<V07ObjectDeclStmt> templates)
    {
        var external = new Layer(null, new(StringComparer.Ordinal));
        foreach (var template in templates)
            external.Declarations.TryAdd(template.CanonicalName, template);
        return program with { Statements = Block(program.Statements, external) };
    }

    private ImmutableArray<V07Stmt> Block(ImmutableArray<V07Stmt> nodes, Layer? parent)
    {
        var layer = new Layer(parent, new(StringComparer.Ordinal));
        foreach (var node in nodes.OfType<V07ObjectDeclStmt>())
            layer.Declarations.TryAdd(node.CanonicalName, node);
        return nodes.Select(node => ExpandStatement(node, layer)).ToImmutableArray();
    }

    private V07Stmt ExpandStatement(V07Stmt node, Layer layer)
    {
        if (++statements > MaxExpansion)
            throw Error("E_RESOURCE", "Şablon açılımı bildirim sınırını aştı.", node.Span);
        return node switch
        {
            V07ObjectDeclStmt obj => Object(obj, layer),
            V07CallableDeclStmt fn => fn with { Body = Block(fn.Body, layer) },
            V07BlockStmt block => block with { Statements = Block(block.Statements, layer) },
            V07ConditionalStmt branch => branch with { ThenBranch = ExpandStatement(branch.ThenBranch, layer) },
            V07BindStmt { Value: V07FiilLiteralExpr value } bind => bind with
            {
                Value = value with { Decl = value.Decl with { Body = Block(value.Decl.Body, layer) } }
            },
            _ => node with { }
        };
    }

    private V07ObjectDeclStmt Object(V07ObjectDeclStmt obj, Layer layer, bool inheriting = false)
    {
        if (visiting.Count >= 192)
            throw Error("E_RESOURCE", "Şablon mirası derinlik sınırını aştı.", obj.NameSpan);
        if (!visiting.Add(obj))
            throw Error("E_TYPE", "Şablon mirası döngü oluşturamaz.", obj.NameSpan);
        try
        {
            var type = obj.DeclaredType;
            var body = obj.Body;
            if (inheriting && body is { } members)
                body = members.Where(member => !member.IsLocal).ToImmutableArray();
            var initial = obj.InitialValue;
            var defaultValue = obj.PrototypeDefault;
            if (type is not null && type.CanonicalName is not
                ("nesne" or "tam" or "tam sayı" or "sayı" or "ondalıklı sayı" or "yazı" or "liste" or "byte" or "karakter"))
            {
                if (Find(layer, V07Parser.NameKey(type.RawName)) is { } parent)
                {
                    var inherited = Object(parent.Node, parent.Layer, inheriting: true);
                    type = inherited.DeclaredType;
                    if (inherited.Body is { } setup)
                    {
                        if (initial is not null)
                            throw Error("E_TYPE", "Blok şablonuna tek değer atanamaz.", initial.Span);
                        body = setup.AddRange(body ?? []);
                    }
                    else
                    {
                        if (body is not null)
                            throw Error("E_TYPE", "Değer şablonuna blok atanamaz.", obj.Span);
                        defaultValue = inherited.PrototypeDefault ?? inherited.InitialValue;
                        initial ??= inherited.InitialValue;
                    }
                }
                else if (type.CanonicalName is "tablo" or "düğme" or "pencere" or "konsol")
                {
                    if (initial is not null)
                        throw Error("E_TYPE", "Blok şablonuna tek değer atanamaz.", initial.Span);
                    body = Builtin(type.CanonicalName, type.Span).AddRange(body ?? []);
                    type = null;
                }
                else
                    throw Error("E_TYPE", $"Tanımsız şablon '{type.RawName}'.", type.Span);
            }

            return obj with
            {
                DeclaredType = type,
                Body = body is { } items ? Block(items, layer) : null,
                InitialValue = initial,
                PrototypeDefault = defaultValue
            };
        }
        finally
        {
            visiting.Remove(obj);
        }
    }

    private static (V07ObjectDeclStmt Node, Layer Layer)? Find(Layer? layer, string name)
    {
        for (var current = layer; current is not null; current = current.Parent)
            if (current.Declarations.TryGetValue(name, out var node))
                return (node, current);
        return null;
    }

    private static ImmutableArray<V07Stmt> Builtin(string name, SourceSpan span)
    {
        if (name != "tablo")
            return [];

        V07NameExpr Read(string field) => new(field, field, span);
        V07BindStmt Assign(string field, V07Expr value) =>
            new(new(null, [], field, field, span), value, span, span);
        V07LiteralExpr Number(string value) => new(LiteralKind.Integer, value, null, span);
        V07LiteralExpr Text(string value) => new(LiteralKind.Text, value, value, span);
        V07CallableDeclStmt Set(string verb, string field, string type, string canonical) =>
            new(verb, verb, span, [new(new(type, canonical, span), "Ölçü", "Ölçü", span)],
                [Assign(field, Read("Ölçü"))], true, span);

        return [
            Assign("Sağ Alt Köşe", Text("Sağ Alt Köşe")),
            Assign("Konum", Text("")),
            Assign("Yükseklik", Number("0")),
            Assign("Genişlik", Number("0")),
            Assign("İçerik", new V07ListExpr([], span)),
            Set("sabitle", "Konum", "Yazı", "yazı"),
            Set("yükselt", "Yükseklik", "Sayı", "sayı"),
            Set("genişlet", "Genişlik", "Sayı", "sayı")
        ];
    }

    private SourceException Error(string code, string message, SourceSpan span) =>
        new(new(code, message, sources[span.Start.SourceIndex].Name, span));
}
