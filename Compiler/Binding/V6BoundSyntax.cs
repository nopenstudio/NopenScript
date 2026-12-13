using Nopen.Compiler.Declarations;
using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.Binding;

[Flags]
public enum V6Rights : ushort
{
    None = 0, Access = 1, Read = 2, Transfer = 4, Configure = 8, Enter = 16,
    Inner = 32, Call = 64, Bind = 128, Destroy = 256, Row = 512
}

public enum V6BoundKind
{
    Program, Body, Declaration, Bind, SelfBind, Emit, Evaluate, Conditional, Repeat,
    Literal, List, Group, GroupedResult, Unary, Binary, Reference, Read, Selection,
    Parameter, Call
}

public enum V6ValueKind { Unknown, Int, Decimal, Byte, Character, Text, List, Result, Reference, Command, Null }

public sealed record V6BoundValue(V6ValueKind Kind, object? Constant = null, IReadOnlyList<V6BoundValue>? Items = null);
public sealed record V6Route(int ScopeId, string SymbolId, string EntityId, IReadOnlyList<string> Path);
public sealed class V6RouteCeiling
{
    internal V6RouteCeiling(V6Route route, V6RouteCeiling? previous, V6StorageIdentity? entity = null,
        V6Rights mask = (V6Rights)1023)
    {
        Route = route;
        Previous = previous;
        Entity = entity ?? previous?.Entity ?? new(route.EntityId, 0);
        Mask = mask;
    }

    public V6Route Route { get; }
    internal V6StorageIdentity Entity { get; }
    internal V6Rights Mask { get; }
    internal V6RouteCeiling? Previous { get; }
}
public sealed record V6PermissionRequest(V6Route Route, V6Rights Requested, V6Rights Required, SourceSpan Span,
    IReadOnlyList<long>? Tuple = null, bool Borrowed = false, bool ReceiverRebind = false)
{
    public V6RouteCeiling? SourceCeilings { get; init; }
    // A known restriction is independent of whether a route is known.
    internal V6Rights AuthorityMask { get; init; } = (V6Rights)1023;
    // Exact known tuple alternatives when a selection converges to multiple
    // known coordinates (or known coordinates mixed with dynamic coordinates).
    internal IReadOnlyList<IReadOnlyList<long>>? TupleAlternatives { get; init; }
    internal bool HasUnknownTuple { get; init; }
}
public sealed record V6BoundNode(V6BoundKind Kind, SourceSpan Span, V6BoundValue Value,
    IReadOnlyList<V6BoundNode> Children, string? Operator = null, SourceSpan? OperatorSpan = null,
    V6Route? Route = null, V6PermissionRequest? Request = null, V6BoundCall? Call = null, V6Rights Requested = V6Rights.None, V6Rights Required = V6Rights.None,
    bool Borrowed = false, IReadOnlyList<V6BoundNode>? Coordinates = null, SourceSpan? OperandSpan = null, SourceSpan? SelectorSpan = null, RolePlacement? Placement = null,
    SourceSpan? TerminalNameSpan = null, int? Ordinal = null, string? BorrowFrameId = null, bool WholePathRole = false,
    string? NominalType = null, V6BindOperation? Bind = null,
    V6BoundNode? SelectedCarrier = null, bool RequiresEscapeValidation = false,
    IReadOnlyList<V6ManifestSignature>? DeclaredSignatures = null,int? ListCount = null)
{
    public V6CarrierProof CarrierProof => Provenance ?? V6CarrierProof.ForValue(Value, Span, Route);
    internal V6CarrierProof? Provenance { get; init; }
    // Non-executable witnesses: never add these to Children (the operation graph).
    internal V6BoundNode? PayloadShape { get; init; }
    internal IReadOnlyList<V6BoundNode>? SelectionAlternatives { get; init; }
    internal V6CaptureValue? OperationBinding { get; init; }
    internal bool IsBindingTarget { get; init; }
    internal bool IsSelfReference { get; init; }
    internal int? PersistenceOperand { get; init; }
    internal bool HasFlowEffects { get; init; }
    // An explicit read of a previously evaluated carrier, not a second lookup
    // of its lexical slot. The child is an executable operand with its own ID.
    internal bool EvaluatedReferenceInput { get; init; }
    // Successful arithmetic of uncertain scalar type is never a list value.
    internal bool ScalarOnly { get; init; }
    internal V6Rights AuthorityMask { get; init; } = (V6Rights)1023;
    internal V6Rights OwnerAuthorityMask { get; init; } = (V6Rights)1023;
    internal V6Route? SelectionOwnerRoute { get; init; }
    public V6Route? LocatorRoute { get; init; }
    internal V6RouteCeiling? AliasCeilings { get; init; }
    public IReadOnlyList<V6BoundNode>? ResultContributions { get; init; }
    internal V6BindFailure? DeferredCallFailure { get; init; }
    internal V6BindFailure? FirstDeferredFailure { get; init; }
}
public sealed record V6BindOperation(V6Route Target, V6Route? Source, bool IsAlias);
public sealed record V6BindingDiagnostic(string Stage, string Code, string Message, V6DeclarationLocation Location,
    IReadOnlyList<V6RelatedDeclaration> Related, V6PermissionFailure? Permission = null,
    IReadOnlyList<V6AmbiguousRoute>? Alternatives = null);
public sealed record V6PermissionFailure(V6Rights Missing, IReadOnlyList<V6PermissionFact> Checked);
public sealed record V6AmbiguousRoute(V6Route Route, RolePlacement? Placement, V6Rights Requested);

public enum V6CallConvention { Ordinary, External, Inner }
public sealed record V6CallableFrame(string CallableSymbolId, V6CallConvention Convention, string? ReceiverSymbolId = null, string? BorrowFrameId = null);
public sealed record V6Capability(
    V6Route Route, V6Rights Path, V6Rights Entity, V6Rights Host, V6Rights Inherited,
    IReadOnlyList<long>? Tuple = null, V6Rights? TupleMask = null, bool? BorrowActive = null);
[Flags]
public enum V6RuntimeChecks
{
    ExactBinding = 1, LiveGeneration = 2, CurrentGrant = 4, BorrowFrame = 8,
    TupleBoundsAndGrant = 16, CallableShape = 32, CaptureBinding = 64
}

public sealed record V6PermissionFact(V6PermissionRequest Request, V6Rights? Effective,
    bool RequiresRuntimeValidation)
{
    public int OperationId { get; init; }
    public int? TemplateOperationId { get; init; }
    public int? CaptureInvocationOperationId { get; init; }
    public V6RuntimeChecks RuntimeChecks { get; init; } =
        V6RuntimeChecks.ExactBinding | V6RuntimeChecks.LiveGeneration | V6RuntimeChecks.CurrentGrant;
}
public enum V6ArgumentMode { Value, Ref, Row }
public sealed record V6ManifestParameter(V6ArgumentMode Mode, V6ValueKind Type, V6Rights Required,
    string? NominalName = null, string? NominalModule = null, string? ExactOwnerSymbolId = null);
public sealed record V6ManifestSignature(string Id, V6CallConvention Convention, V6ManifestParameter? Receiver,
    V6ManifestParameter? Destination, IReadOnlyList<V6ManifestParameter> Explicit, V6ValueKind Result = V6ValueKind.Result);
public sealed record V6HostBinding(IReadOnlyList<string> Path, string EntityId, V6BoundValue Value,
    string? NominalName, IReadOnlyList<V6ManifestSignature> Signatures, bool Borrowed = false, string? NominalModule = null);
public sealed record V6BoundCall(string SignatureId, V6CallConvention Convention, V6Route Callable,
    V6BoundNode? Receiver, V6BoundNode? Destination, IReadOnlyList<V6BoundNode> Explicit, V6ManifestSignature Signature, bool Bare);
internal readonly record struct V6StorageIdentity(string Entity, int Version);
internal sealed record V6CaptureValue(V6Route Route, V6BoundValue Value, V6StorageIdentity Storage,
    V6RouteCeiling? Alias = null, int PayloadEpoch = 0, V6BoundNode? Shape = null, bool PayloadValid = true,
    V6Rights AuthorityMask = (V6Rights)1023);

public sealed record V6BindingInput(V6DeclarationInput Project, IReadOnlyList<V6CallableFrame> Frames,
    IReadOnlyList<V6Capability> Capabilities)
{
    public IReadOnlyList<V6HostBinding> Hosts { get; init; } = [];
    public bool DenyUnlistedCapabilities { get; init; }
}
public sealed record V6BindingResult(string Stage, V6BoundNode? Root,
    IReadOnlyList<V6BindingDiagnostic> Diagnostics, IReadOnlyList<V6PermissionFact> Obligations,
    int WorkUnits, int WorkLimit)
{
    // Keep the exact selected declaration inventory for production lowering.
    // Do not reconstruct lexical slots by scanning source spelling.
    internal V6DeclarationResult? Declarations { get; init; }
    public IReadOnlyList<V6SemanticOperation> Operations { get; init; } = [];
    public IReadOnlyList<V6CallableSummary> Callables { get; init; } = [];
    public IReadOnlyList<V6InvocationCaptures> Invocations { get; init; } = [];
    public IReadOnlyList<V6EscapeObligation> EscapeObligations { get; init; } = [];
}

public enum V6CheckPoint { BeforePersistence, BeforeSelection }

public sealed record V6EscapeObligation(SourceSpan PersistenceSpan,SourceSpan CarrierSpan,V6Route? Route)
{
    public int OperandId { get; init; }
    public int SinkId { get; init; }
    public int? InvocationOperationId { get; init; }
    public V6CheckPoint CheckPoint => V6CheckPoint.BeforePersistence;
}
