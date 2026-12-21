using Nopen.Compiler.Declarations;
using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.Binding;

/// <summary>Compiles through the available v6 declaration, static and permission gates.</summary>
public static class V6Binder
{
    public static V6BindingResult Bind(SourceText source, V6BindingInput input) =>
        Run(source, input, verifyPermissions: true);

    public static V6BindingResult ProjectStatic(SourceText source, V6BindingInput input) =>
        Run(source, input, verifyPermissions: false);

    // The production standalone compiler has no external provider or host
    // capability input. Unresolved lexical operations remain runtime obligations;
    // they are not converted into grants. The public Binder APIs retain their
    // explicit DenyUnlistedCapabilities contract.
    internal static V6BindingResult BindStandalone(SourceText source, string moduleName) =>
        BindCompilation(source, new(moduleName, false, [], []), []);

    internal static V6BindingResult BindCompilation(SourceText source, V6DeclarationInput project,
        IReadOnlyList<V6HostBinding> hosts, Action<LexedSource>? retain = null, Action<string>? observe = null) =>
        Run(source, new(project, [], []) { Hosts = hosts }, verifyPermissions: true,
            syntaxContext: ProjectTerminalAliases.Context(project), retain: retain, observe: observe);

    private static V6BindingResult Run(SourceText source, V6BindingInput input, bool verifyPermissions,
        V6SyntaxContext? syntaxContext = null, Action<LexedSource>? retain = null, Action<string>? observe = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.Frames);
        ArgumentNullException.ThrowIfNull(input.Capabilities);
        ArgumentNullException.ThrowIfNull(input.Hosts);
        var phase = "token";
        V6BindingWork? work = null;
        try
        {
            var tokens = Lexer.Lex(source, SourceDialect.V60);
            observe?.Invoke("lex");
            work = new(tokens.Tokens.Length, source);
            phase = "parser";
            var syntax = V6Parser.Parse(tokens, syntaxContext);
            observe?.Invoke("parse");
            phase = "declaration";
            var declarations = V6DeclarationGate.Analyze(tokens, input.Project, syntax);
            if (declarations.Diagnostics.Count != 0)
                return new(phase, null, declarations.Diagnostics.Select(d =>
                    new V6BindingDiagnostic(phase, d.Code, d.Message, d.Primary, d.Related)).ToArray(), [],
                    work.Used, work.Limit);
            observe?.Invoke("declarations");
            var root = V6StaticBinder.Bind(syntax, declarations, input.Frames, input.Hosts, work,
                deferUncertainCallDiagnostics: verifyPermissions);
            observe?.Invoke("static-binding");
            if (!verifyPermissions)
                return new("binder", root, [], [], work.Used, work.Limit) { Declarations = declarations };
            var operations = V6SemanticProgram.FromSelected(root, work);
            var summaries = V6CallableAnalysis.Build(operations, declarations, work);
            var transfer = V6CaptureFlow.Build(operations, summaries, declarations, input.Hosts, work);
            V6CaptureSubstitution.RefineEscapes(operations, transfer.Escapes, work);
            foreach (var pair in transfer.Bindings)
            {
                work.Charge(operations[pair.Key].Value.Span, pair.Value.Count);
                operations[pair.Key] = operations[pair.Key] with { EvaluatedBindings = pair.Value };
            }
            var captures = transfer.Invocations;
            observe?.Invoke("semantic-program");
            var obligations = V6PermissionGate.Verify(root.Span, operations, captures, transfer.DirectPermissions,
                input.Capabilities, input.DenyUnlistedCapabilities, work);
            observe?.Invoke("permission");
            retain?.Invoke(tokens);
            return new("permission", root, [], obligations.Permissions, work.Used, work.Limit)
            { EscapeObligations = obligations.Escapes, Operations = operations, Callables = summaries, Invocations = captures,
                Declarations = declarations };
        }
        catch (SourceException error)
        {
            var diagnostic = error.Diagnostic;
            return Failed(new(phase, diagnostic.Code, diagnostic.Message,
                V6DeclarationLocation.Source(diagnostic.SourceName, diagnostic.Span), []));
        }
        catch (V6BindFailure error)
        {
            return Failed(error.Diagnostic);
        }

        V6BindingResult Failed(V6BindingDiagnostic diagnostic) =>
            new(diagnostic.Stage, null, [diagnostic], [], work?.Used ?? 0, work?.Limit ?? 0);
    }
}
