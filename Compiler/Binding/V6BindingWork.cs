using Nopen.Compiler.Declarations;
using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.Binding;

internal sealed class V6BindingWork(int tokens, SourceText source)
{
    internal int Limit { get; } = (int)Math.Clamp(4096L * tokens, 4096, 16_000_000);
    internal int Used { get; private set; }

    internal void Charge(SourceSpan span, int count = 1)
    {
        if (count < 0 || count > Limit - Used)
            throw Error("binder", "E_RESOURCE", "Static binding work limit exceeded.", span);
        Used += count;
    }

    internal void ChargeLength(SourceSpan span, int length) => Charge(span, 1 + length / 32);

    internal void ChargeProduct(SourceSpan span, int count, int factor)
    {
        var total = (long)count * factor;
        if (count < 0 || factor < 0 || total > Limit - Used)
            throw Error("binder", "E_RESOURCE", "Static binding work limit exceeded.", span);
        Charge(span, (int)total);
    }

    // Independent cumulative bound for retained capture/shape materialization.
    // A unit represents a conservative reference/object cell, not measured RSS.
    // It is intentionally separate from the existing token-scaled work limit.
    private const long MaterializationLimit = 2_000_000;
    private long materialized;

    internal void Reserve(SourceSpan span, long cells)
    {
        if (cells < 0 || cells > MaterializationLimit - materialized)
            throw Error("binder", "E_RESOURCE", "Static binding materialization limit exceeded.", span);
        materialized += cells;
    }

    internal void ReserveMap(SourceSpan span, int current, int updates = 1)
    {
        // Persistent balanced-map updates copy a bounded search path.
        // Count path nodes (with slack for balancing), not the whole map.
        var height = 4 * (System.Numerics.BitOperations.Log2((uint)Math.Max(1, current)) + 2);
        Reserve(span, (long)height * updates);
    }

    internal V6BindFailure Error(string stage, string code, string message, SourceSpan span) =>
        new(new(stage, code, message, V6DeclarationLocation.Source(source.Name, span), []));
}

internal sealed class V6BindFailure(V6BindingDiagnostic diagnostic) : Exception(diagnostic.Message)
{
    internal V6BindingDiagnostic Diagnostic { get; } = diagnostic;
}
