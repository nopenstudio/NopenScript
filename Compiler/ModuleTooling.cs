using Nopen.Compiler.Binding;
using Nopen.Compiler.Declarations;
using Nopen.Compiler.Syntax;

namespace Nopen.Compiler;

// Projection only: these records never participate in binding or grants.
internal static class ModuleTooling
{
    private static V6DeclarationLocation Locate(ModuleAssembly assembly, SourceSpan span) =>
        assembly.Location(V6DeclarationLocation.Source(assembly.Source.Name, span));

    private static object? Span(V6DeclarationLocation? loc) => loc?.Span is { } s
        ? new { sourceId = loc?.SourceId, start = new[] { s.Start.ByteOffset, s.Start.Line, s.Start.Column },
            end = new[] { s.End.ByteOffset, s.End.Line, s.End.Column } }
        : null;

    private static object? Location(V6DeclarationLocation? loc, ModuleAssembly assembly)
    {
        if (loc is null) return null;
        var original = assembly.Location(loc);
        return new { original.SourceId, span = Span(original), original.PackageRef, original.ProviderRef };
    }

    internal static IEnumerable<object> Symbols(V6DeclarationResult declarations, ModuleAssembly assembly) =>
        declarations.Scopes.Select(scope => (object)new
        {
            scope.ModuleId, scope.ScopeId, scope.ParentScopeId, scope.OwnerSymbolId,
            span = scope.Span is { } s ? Span(Locate(assembly, s)) : null,
            symbols = scope.Symbols.Select(symbol => new
            {
                symbol.SymbolId, symbol.CanonicalName, symbol.RawName, symbol.Path, symbol.Kind,
                symbol.EntityId, symbol.Visibility, symbol.SignatureId,
                declaration = Location(symbol.Declaration, assembly),
                insertion = Location(symbol.Insertion, assembly),
                declarationSpan = Span(assembly.Location(symbol.Declaration)),
                signatures = symbol.Signatures.Select(sig => new
                {
                    sig.Id, span = Span(Locate(assembly, sig.Span)),
                    bodySpan = Span(Locate(assembly, sig.BodySpan)),
                    parameters = sig.Parameters.Select(p => new
                    {
                        p.TypeText, span = Span(Locate(assembly, p.Span)), p.DeclaredNominalType
                    })
                })
            })
        });

    internal static IEnumerable<object> Signatures(V6BindingResult result,
        IReadOnlyList<V6HostBinding> hosts, ModuleAssembly assembly)
    {
        foreach (var callable in result.Callables)
            yield return new
            {
                callable.SymbolId, callable.Signatures, callable.Effects,
                declarationSpan = Span(Locate(assembly, result.Operations[callable.DeclarationId].Value.Span))
            };
        foreach (var host in hosts)
            yield return new
            {
                SymbolId = host.EntityId, host.Signatures, Effects = V6CallableEffects.External,
                declarationSpan = (object?)null
            };
    }

    internal static object GrantRequest(V6PermissionFact fact, ModuleAssembly assembly)
    {
        var request = fact.Request;
        var location = Locate(assembly, request.Span);
        return new
        {
            fact.OperationId, fact.TemplateOperationId, fact.CaptureInvocationOperationId,
            request.Route, request.Requested, request.Required, request.Tuple,
            span = location.Span, sourceRoleSpan = Span(location),
            fact.RequiresRuntimeValidation, fact.RuntimeChecks
        };
    }

    internal static object? Permission(V6PermissionFailure? failure, ModuleAssembly assembly)
    {
        if (failure is null) return null;
        return new
        {
            failure.Missing,
            Checked = failure.Checked.Select(fact =>
            {
                var req = fact.Request;
                var location = Locate(assembly, req.Span);
                return new
                {
                    Request = new
                    {
                        req.Route, req.Requested, req.Required, span = location.Span,
                        sourceRoleSpan = Span(location), req.Tuple, req.Borrowed,
                        req.ReceiverRebind, req.SourceCeilings
                    },
                    fact.Effective, fact.RequiresRuntimeValidation, fact.OperationId,
                    fact.TemplateOperationId, fact.CaptureInvocationOperationId, fact.RuntimeChecks
                };
            })
        };
    }
}
