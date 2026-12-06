using Nopen.Compiler.Declarations;
using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.Binding;

internal sealed class V6BindingWork(int tokens, SourceText source)
{
    internal int Limit { get; } = (int)Math.Clamp(4096L * tokens, 4096, 16_000_000);
    internal int Used { get; private set; }

    internal void Charge(SourceSpan span, int count = 1)
    {
        if (count > Limit - Used)
            throw Error("binder", "E_RESOURCE", "Static binding work limit exceeded.", span);
        Used += count;
    }

    internal void ChargeLength(SourceSpan span, int length) => Charge(span, 1 + length / 32);

    internal V6BindFailure Error(string stage, string code, string message, SourceSpan span) =>
        new(new(stage, code, message, V6DeclarationLocation.Source(source.Name, span), []));
}

internal sealed class V6BindFailure(V6BindingDiagnostic diagnostic) : Exception(diagnostic.Message)
{
    internal V6BindingDiagnostic Diagnostic { get; } = diagnostic;
}
