using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.Binding;

public sealed record V6CaptureBinding(int TemplateOperationId, V6Route Route, V6ValueKind ValueKind,
    V6RouteCeiling? SourceCeilings, bool RequiresRuntimeBinding, V6PermissionRequest? Permission)
{
    public int InvocationOperationId { get; init; }
    public string? StorageEntityId { get; init; }
    // Abstract allocation site; never a claim about the runtime generation.
    public int StorageVersion { get; init; }
    public V6RuntimeChecks RuntimeChecks => V6RuntimeChecks.ExactBinding | V6RuntimeChecks.LiveGeneration |
        V6RuntimeChecks.CurrentGrant | V6RuntimeChecks.CaptureBinding |
        (RequiresRuntimeBinding ? V6RuntimeChecks.BorrowFrame : default);
}

public sealed record V6InvocationContribution(int TemplateOperationId, V6CarrierProof Carrier);
public sealed record V6InvocationPersistence(int InvocationOperationId, int TemplateSinkId,
    int OperandId, V6CarrierProof Carrier);

public sealed record V6InvocationCaptures(int OperationId, int DeclarationId,
    IReadOnlyList<V6CaptureBinding> Captures, IReadOnlyList<V6InvocationContribution> Contributions,
    bool AllContributionsProvenSafe)
{
    public IReadOnlyList<V6InvocationPersistence> Persistence { get; init; } = [];
}

internal static class V6CaptureSubstitution
{
    // Only proofs evaluated in the root or in an independent symbolic
    // template may refine the shared plan. Concrete invocation-specific
    // proofs are kept on their own edges and never leak to another call.
    internal static void RefineEscapes(List<V6SemanticOperation> operations,
        IReadOnlyDictionary<int, V6CarrierProof> proofs, V6BindingWork work)
    {
        foreach (var entry in proofs)
        {
            var operation = operations[entry.Key];
            work.Charge(operation.Value.Span);
            if (operation.Escape is not { } original ||
                original.Safety == V6CarrierSafety.KnownBorrowed)
                continue;
            if (entry.Value.Safety == V6CarrierSafety.KnownBorrowed ||
                original.Safety == V6CarrierSafety.Unknown && entry.Value.Safety == V6CarrierSafety.KnownSafe)
                operations[entry.Key] = operation with { Escape = entry.Value };
        }
    }
}
