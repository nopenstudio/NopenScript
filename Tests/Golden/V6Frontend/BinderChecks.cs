using System.Diagnostics;
using System.Text;
using Nopen.Compiler.Binding;
using Nopen.Compiler.Declarations;
using Nopen.Compiler.Syntax;

internal static class BinderChecks
{
    internal static void Run()
    {
        CheckSeparateGates();
        CheckGroupedOverloads();
        CheckBareCallBoundaries();
        CheckSourceSignatureEffects();
        var project = new V6DeclarationInput("probe", false, [], []);
        var input = new V6BindingInput(project, [], []);
        Probe("warmup", "1+2 tut.", input);
        Probe("250 flat statements", string.Concat(Enumerable.Repeat("1+2 tut. ", 250)), input);
        Probe("500 flat statements", string.Concat(Enumerable.Repeat("1+2 tut. ", 500)), input);
        Probe("32 nested scopes", new string('{', 32) + "1 tut." + new string('}', 32), input);
        var route = new V6Route(0, new string('k', 1_000_000), "large", ["large"]);
        var oversize = input with { Capabilities = [new(route, V6Rights.None, V6Rights.None, V6Rights.None, V6Rights.None)] };
        var first = Probe("oversized policy identifier", "", oversize, "E_RESOURCE");
        var second = Probe("oversized policy identifier repeat", "", oversize, "E_RESOURCE");
        if (first.WorkUnits != second.WorkUnits || first.WorkLimit != second.WorkLimit ||
            first.Root is not null || second.Root is not null ||
            first.Diagnostics[0].Location != second.Diagnostics[0].Location)
            throw new InvalidOperationException("Resource exhaustion must be repeatable and publish no graph.");
    }

    private static void CheckSeparateGates()
    {
        var origin = V6DeclarationLocation.Package("probe/provider");
        var project = new V6DeclarationInput("probe", false,
            [
                new("Konsol", V6DeclarationKind.Object, "receiver", [], origin),
                new("Pano", V6DeclarationKind.Object, "receiver", [], origin),
                new("ekle", V6DeclarationKind.Callable, "append", [], origin),
            ], []);
        var source = Source("Konsola 20 ekle.");
        var declared = V6DeclarationGate.Analyze(Lexer.Lex(source, SourceDialect.V60), project);
        var root = declared.Scopes[0];
        V6Route Route(string name)
        {
            var symbol = root.Symbols.Single(s => s.RawName == name);
            return new(root.ScopeId, symbol.SymbolId, symbol.EntityId!, symbol.Path);
        }
        var console = Route("Konsol");
        var alias = Route("Pano");
        var callable = Route("ekle");
        var receiverSlot = new V6ManifestParameter(V6ArgumentMode.Ref, V6ValueKind.Reference,
            V6Rights.Transfer, "Console");
        var argument = new V6ManifestParameter(V6ArgumentMode.Value, V6ValueKind.Int, V6Rights.None);
        var signature = new V6ManifestSignature("append/int", V6CallConvention.External, receiverSlot, null, [argument]);
        var input = new V6BindingInput(project, [], [
            Policy(console, V6Rights.Access), Policy(alias, V6Rights.Transfer), Policy(callable, V6Rights.Call)
        ])
        {
            DenyUnlistedCapabilities = true,
            Hosts = [
                new(["Konsol"], "receiver", new(V6ValueKind.Reference), "Console", []),
                new(["Pano"], "receiver", new(V6ValueKind.Reference), "Console", []),
                new(["ekle"], "append", new(V6ValueKind.Command), null, [signature]),
            ],
        };
        var before = V6Binder.ProjectStatic(source, input);
        if (before.Root is null || before.Obligations.Count != 0)
            throw new InvalidOperationException("Static binding must be independent of policies.");
        var denied = V6Binder.Bind(source, input);
        RequireError(denied, "permission", "E_PERMISSION", 6);
        var allowed = V6Binder.Bind(source, input with
        {
            Capabilities = [Policy(console, V6Rights.Transfer), Policy(callable, V6Rights.Call)]
        });
        if (allowed.Root is null || allowed.Obligations.Count != 2 || allowed.Obligations.Any(o => o.Effective is null))
            throw new InvalidOperationException("Exact selected routes should authorize the static obligations.");
        var badType = V6Binder.Bind(Source("Konsola 0x14 ekle."), input);
        RequireError(badType, "binder", "E_TYPE", 8);
        Console.WriteLine("PASS static grant-independence, alias isolation, exact call policy and type-before-permission");

        static V6Capability Policy(V6Route route, V6Rights mask) => new(route, mask, mask, mask, mask);
        static SourceText Source(string text) => SourceText.FromUtf8(Encoding.UTF8.GetBytes(text), "probe.ns");
        static void RequireError(V6BindingResult result, string stage, string code, int byteOffset)
        {
            var diagnostic = result.Diagnostics.Single();
            if (result.Root is not null || diagnostic.Stage != stage || diagnostic.Code != code ||
                diagnostic.Location.Span?.Start.ByteOffset != byteOffset)
                throw new InvalidOperationException($"Expected {stage} {code} at byte {byteOffset}, got {diagnostic}.");
        }
    }

    private static void CheckGroupedOverloads()
    {
        const string sourceText = "(9 ile 10)u F.";
        var source = SourceText.FromUtf8(Encoding.UTF8.GetBytes(sourceText), "group.ns");
        var origin = V6DeclarationLocation.Package("probe/provider");
        var imported = new V6ImportSurface("F", V6DeclarationKind.Callable, "overload-group", [], origin);
        var project = new V6DeclarationInput("probe", false, [imported], []);
        var integer = new V6ManifestParameter(V6ArgumentMode.Value, V6ValueKind.Int, V6Rights.Configure);
        var list = new V6ManifestParameter(V6ArgumentMode.Value, V6ValueKind.List, V6Rights.Configure);
        var signatures = new V6ManifestSignature[]
        {
            new("list", V6CallConvention.Ordinary, null, null, [list]),
            new("pair", V6CallConvention.Ordinary, null, null, [integer, integer]),
        };
        var input = new V6BindingInput(project, [], [])
        {
            Hosts = [new(["F"], imported.EntityId, new(V6ValueKind.Command), null, signatures)],
        };
        var multiple = V6Binder.ProjectStatic(source, input);
        if (multiple.Root is not null || multiple.Diagnostics.Single().Code != "E_AMBIG" ||
            multiple.Diagnostics.Single().Stage != "binder")
            throw new InvalidOperationException("Distinct grouped signature alternatives must remain ambiguous.");
        var duplicate = V6Binder.ProjectStatic(source, input with
        {
            Project = project with { Imports = [imported, imported with { EntityId = "different" }] },
            Hosts = [],
        });
        if (duplicate.Root is not null || duplicate.Diagnostics.Single().Code != "E_DUPLICATE" ||
            duplicate.Diagnostics.Single().Stage != "declaration")
            throw new InvalidOperationException("Distinct imported entities cannot share a B1 spelling.");
        Console.WriteLine("PASS grouped manifest ambiguity and separate B1 duplicate-identity boundary");
    }

    private static void CheckBareCallBoundaries()
    {
        var input = new V6BindingInput(new("bare", false, [], []), [], []);
        V6BindingResult Check(string text) =>
            V6Binder.ProjectStatic(SourceText.FromUtf8(Encoding.UTF8.GetBytes(text), "bare.ns"), input);
        var call = Check("oluştur |F|: () { } F.");
        if (call.Root?.Children[^1].Call is not { Bare:true, Explicit.Count:0 })
            throw new InvalidOperationException("A bare zero-arity callable must use the ordinary call gate.");
        var data = Check("oluştur |N|. N.");
        if (data.Root?.Children[^1] is not { Kind:V6BoundKind.Evaluate, Children:[{ Kind:V6BoundKind.Reference }] })
            throw new InvalidOperationException("A bare object must remain ordinary access.");
        Console.WriteLine("PASS bare callable preference and ordinary object access");
    }

    private static void CheckSourceSignatureEffects()
    {
        const string declaration = "oluştur |F|: Tam Sayı { 1. Parametreyi tut. } ";
        var input = new V6BindingInput(new("source-signature",false,[],[]),[],[]);
        V6BindingResult Run(string statement) => V6Binder.Bind(
            SourceText.FromUtf8(Encoding.UTF8.GetBytes(declaration+statement),"source-signature.ns"),input);
        var accepted = Run("(9)u F.");
        var call = accepted.Root?.Children[^1].Call;
        if (call?.Signature.Explicit is not [{Type:V6ValueKind.Int, Mode:V6ArgumentMode.Value, Required:V6Rights.Configure}])
            throw new InvalidOperationException("Declared signature and Configure effect must bind from source.");
        var denied = Run("9 >> F.");
        if (denied.Root is not null || denied.Diagnostics.Single().Stage != "permission" ||
            denied.Diagnostics.Single().Code != "E_PERMISSION")
            throw new InvalidOperationException("A source signature must retain the body-derived role.");
        var bad = Run("('x')i F.");
        if (bad.Root is not null || bad.Diagnostics.Single().Stage != "binder" ||
            bad.Diagnostics.Single().Code != "E_TYPE")
            throw new InvalidOperationException("Source signature static type must precede permission.");
        Console.WriteLine("PASS source-declared parameter type and inferred Configure effect");
    }

    private static V6BindingResult Probe(string label, string text, V6BindingInput input, string? code = null)
    {
        var inputBytes = Encoding.UTF8.GetBytes(text);
        var before = GC.GetAllocatedBytesForCurrentThread();
        var watch = Stopwatch.StartNew();
        var result = V6Binder.Bind(SourceText.FromUtf8(inputBytes, "probe.ns"), input);
        var actual = result.Diagnostics.FirstOrDefault()?.Code;
        if (actual != code)
            throw new InvalidOperationException($"{label}: expected {code ?? "OK"}, got {actual ?? "OK"}.");
        Console.WriteLine($"{label}: {actual ?? "OK"}; {result.WorkUnits}/{result.WorkLimit} units; " +
            $"{watch.Elapsed.TotalMilliseconds:F2} ms; {GC.GetAllocatedBytesForCurrentThread() - before} allocated bytes");
        return result;
    }
}
