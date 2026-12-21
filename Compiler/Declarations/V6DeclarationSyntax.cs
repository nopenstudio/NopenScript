using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.Declarations;

public enum V6DeclarationKind { Object, Callable, NominalType, BindSlot, BuiltInType }

public sealed record V6DeclarationLocation(string? SourceId, SourceSpan? Span, string? PackageRef)
{
    public string? ProviderRef { get; init; }

    public static V6DeclarationLocation Source(string sourceId, SourceSpan span) => new(sourceId, span, null);
    /// <summary>A trusted host asserts the external source location and records its provenance.</summary>
    public static V6DeclarationLocation TrustedExternalSource(string sourceId, SourceSpan span, string providerRef) =>
        Source(sourceId, span) with { ProviderRef = providerRef };

    public static V6DeclarationLocation Package(string packageRef) => new(null, null, packageRef);
}

/// <summary>Invalid host input. No Nopen source diagnostic or scope result is produced.</summary>
public sealed class V6DeclarationMetadataException(string message, string field) : ArgumentException(message, field);

public sealed record V6ImportSurface(string LocalName, V6DeclarationKind Kind, string EntityId,
    IReadOnlyList<string> OwnerPath, V6DeclarationLocation Origin, V6DeclarationLocation? Insertion = null);

public sealed record V6ProjectAlias(string Name, string Terminal, IReadOnlyList<string> OwnerPath,
    V6DeclarationLocation Insertion);

public sealed record V6DeclarationInput(string ModuleId, bool NtMode,
    IReadOnlyList<V6ImportSurface> Imports, IReadOnlyList<V6ProjectAlias> Aliases);

public sealed record V6SignatureParameter(string TypeText, SourceSpan Span, string? DeclaredNominalType);
public sealed record V6DeclarationSignature(string Id, SourceSpan Span, SourceSpan BodySpan,
    IReadOnlyList<V6SignatureParameter> Parameters);

public sealed record V6DeclaredSymbol(string SymbolId, string CanonicalName, string RawName,
    IReadOnlyList<string> Path, V6DeclarationKind Kind, string? EntityId,
    V6DeclarationLocation Declaration, V6DeclarationLocation? Insertion,
    IReadOnlyList<V6DeclarationSignature> Signatures)
{
    public string Visibility => Kind == V6DeclarationKind.BuiltInType ? "builtin" : EntityId is null ? "lexical" : "import";
    public SourceSpan? DeclarationSpan => Declaration.Span;
    public string? SignatureId => Signatures.Count == 1 ? Signatures[0].Id : null;
}

public sealed record V6Scope(string ModuleId, int ScopeId, int? ParentScopeId, string? OwnerSymbolId,
    SourceSpan? Span, IReadOnlyList<V6DeclaredSymbol> Symbols);

public sealed record V6RelatedDeclaration(string Label, string CanonicalName, V6DeclarationLocation Location);

public sealed record V6DeclarationDiagnostic(string Code, string Message, string CanonicalKey,
    V6DeclarationLocation Primary, IReadOnlyList<V6RelatedDeclaration> Related,
    string? Base = null, string? Operator = null, IReadOnlyList<string>? OwnerPath = null);

public sealed record V6DeclarationResult(IReadOnlyList<V6Scope> Scopes,
    IReadOnlyList<V6DeclarationDiagnostic> Diagnostics, int WorkUnits, int WorkLimit);
