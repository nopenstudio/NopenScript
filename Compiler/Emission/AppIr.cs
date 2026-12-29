using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.Emission;

[Flags]
public enum AbiRights : ushort
{
    None = 0, Access = 1, Read = 2, Transfer = 4, Configure = 8, Enter = 16,
    Inner = 32, Call = 64, Bind = 128, Destroy = 256, Row = 512
}

public enum AbiCallConvention { Ordinary, External, Inner }

public enum AbiArgumentMode { Value, Ref, Row }

internal sealed record IrPrimitiveExport(string ExportName, string Kind, IReadOnlyList<IrType> Types);

// The numeric values are ABI 1.1 R2 opcodes, not a second instruction set.
internal enum IrOp : byte
{
    Nop = 0x00, Constant = 0x01, Drop = 0x02, Dup = 0x03, Local = 0x04, Global = 0x05,
    SlotRef = 0x06, New = 0x07, Bind = 0x08, Child = 0x09, NewChild = 0x0a,
    HostRef = 0x0b, Read = 0x0c, Self = 0x0d, Parameter = 0x0e, Destination = 0x0f,
    List = 0x10, Group = 0x11, Select = 0x12, RowTarget = 0x13, Replace = 0x14,
    Destroy = 0x15, ClearRow = 0x16, MakeArg = 0x17, EnvEnter = 0x18, EnvExit = 0x19,
    ExecBlock = 0x1a, IsInit = 0x1b, HasChild = 0x1c, Append = 0x1d, SetPayload = 0x1e, MarkSpan = 0x1f,
    Add = 0x20, Subtract = 0x21, Multiply = 0x22, Divide = 0x23,
    Negate = 0x24, Equal = 0x25, Not = 0x26, MakeRowArg = 0x27,
    ParameterRef = 0x28, ParameterRow = 0x29, ReadRow = 0x2a, PrepInner = 0x2b,
    Jump = 0x30, BranchFalse = 0x31, Repeat = 0x32, Emit = 0x33, End = 0x34,
    CallStatic = 0x40, CallImport = 0x41, CallRef = 0x42, CallInner = 0x43
}
internal enum ConstantKind { Null, Integer, Decimal, Byte, Character, Text, List }
internal readonly record struct IrConstant(ConstantKind Kind, long Bits = 0, string? Text = null,
    IReadOnlyList<IrConstant>? Items = null)
{
    internal string Key => Kind switch
    {
        ConstantKind.Null => "0",
        ConstantKind.Integer => $"1:{Bits}",
        ConstantKind.Decimal => $"2:{Bits}",
        ConstantKind.Byte => $"3:{Bits & 0xff}",
        ConstantKind.Character => $"4:{Bits}",
        ConstantKind.Text => $"5:{Text?.Length ?? 0}:{Text}",
        ConstantKind.List => $"7:[{string.Join(',', (Items ?? []).Select(i => i.Key))}]",
        _ => throw new InvalidOperationException("Invalid IR constant kind.")
    };
}
internal sealed record IrType(uint Kind, string? Name = null, string? Module = null)
{
    internal static readonly IrType Result = new(8);
    internal static readonly IrType List = new(7);
    internal static readonly IrType Command = new(6);
}
internal sealed record IrParameter(IrType Type, AbiRights Roles, AbiArgumentMode Mode);
internal sealed record IrSignature(AbiCallConvention Convention, IrParameter? Receiver,
    IrParameter? Destination, IReadOnlyList<IrParameter> Explicit)
{
    internal static readonly IrSignature Empty = new(AbiCallConvention.Ordinary, null, null, []);
    // Signature identity on wire is structural, not a lexical declaration ID.
    internal string Key { get; } = System.Text.Json.JsonSerializer.Serialize(new
    {
        Convention, Receiver, Destination, Explicit
    });
    internal IrParameter? Ordinal(uint ordinal)
    {
        if (ordinal == 0) return null;
        if (Convention == AbiCallConvention.External)
        {
            if (ordinal == 1) return Receiver;
            ordinal--;
        }
        else if (Convention == AbiCallConvention.Inner && Destination is not null)
        {
            if (ordinal == 1) return Destination;
            ordinal--;
        }
        return ordinal <= Explicit.Count ? Explicit[(int)ordinal - 1] : null;
    }
}
// Branch targets and capture sites are function-local until the final layout.
// Type/signature/string operands are relocated by the canonical writer.
internal readonly record struct IrInstruction(IrOp Op, SourceSpan Span, uint X = 0,
    uint Y = 0, uint Z = 0, IrConstant Constant = default, IrType? Type = null,
    IrSignature? Signature = null, string? Symbol = null, int Source = 0);
internal sealed class IrFunction(string name, IrSignature signature, int localCount,
    uint flags, int? parent, int? captureSite)
{
    internal string Name { get; } = name;
    internal IrSignature Signature { get; } = signature;
    internal int LocalCount { get; } = localCount;
    internal uint Flags { get; } = flags;
    internal int? Parent { get; } = parent;
    internal int? CaptureSite { get; } = captureSite;
    internal List<IrInstruction> Code { get; } = [];
    internal int MaxStack { get; set; }
}
internal sealed record IrImport(uint ProviderKind, string Provider, string Symbol, IrSignature Signature);
internal sealed record IrExport(string Symbol, int Function);
internal sealed record IrSource(string Name, int ByteLength);
internal sealed record IrGlobal(string Name, IrType Type, IrConstant? Initial = null);
internal sealed record IrPolicyRequest(string HostRoot, string Path, AbiRights RequestedMask, IrType NominalType);
internal sealed record AppIr(IReadOnlyList<IrFunction> Functions, IReadOnlyList<IrSource> Sources,
    int? Entry, IReadOnlyList<IrImport> Imports, IReadOnlyList<IrExport> Exports)
{
    internal const uint None = uint.MaxValue;
    private readonly int? globalCount;
    private readonly int? policyCount;
    internal IReadOnlyList<IrGlobal> Globals { get; init; } = [];
    internal IReadOnlyList<IrPolicyRequest> Policies { get; init; } = [];
    internal bool IsTrustedLibrary { get; init; }
    internal byte[]? LibraryMetadata { get; init; }
    // Counts default to materialized lists; wire-only package catalog checks may set counts directly.
    internal int GlobalCount { get => globalCount ?? Globals.Count; init => globalCount = value; }
    internal int PolicyCount { get => policyCount ?? Policies.Count; init => policyCount = value; }
}
internal sealed class EmissionException(string code, string message, SourceSpan span) : Exception(message)
{
    internal string Code { get; } = code;
    internal SourceSpan Span { get; } = span;
}
