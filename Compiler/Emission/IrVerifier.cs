using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.Emission;

// Independent control-flow/stack pass over the lowered instructions. It does
// not execute a program, infer authority, or replace the Runtime verifier.
internal static class IrVerifier
{
    private const int MaxStack = 1_048_576;
    private const int MaxLocals = 65_535;
    private enum Kind { Value, Place, Row, Arg, RowArg, InnerOwner }
    private readonly record struct Cell(Kind Kind, string? Signature = null, string? Symbol = null);
    private readonly record struct StackEntry(int Parent, Cell Cell, int Height);
    private readonly record struct EnvEntry(int Parent, int Slots);
    private readonly record struct State(int Stack, int Env);
    internal static void Verify(AppIr program)
    {
        var hasMetadata = program.Entry is null && program.LibraryMetadata is not null;
        if ((program.Functions.Count == 0 && !hasMetadata) || program.Sources.Count == 0)
            throw new InvalidOperationException("IR has no function or source.");
        var rootCount = program.Functions.Count(f => f.Flags == 1);
        if (program.Entry is int root ? root != 0 || rootCount != 1 || program.Functions[root].Flags != 1 ||
            program.Exports.Count != 0 || program.LibraryMetadata is not null :
            rootCount != 0 || (program.Exports.Count == 0 && !hasMetadata))
            throw new InvalidOperationException("IR entry/export invariant.");
        var stacks = new List<StackEntry> { default };
        var stackIds = new Dictionary<(int, Cell), int>();
        var envs = new List<EnvEntry> { default };
        var envIds = new Dictionary<(int, int), int>();
        var captures = new Dictionary<(int Function, int Pc), int>();
        var children = new Dictionary<(int Function, int Pc), int>();

        int Push(int parent, Cell cell, SourceSpan at)
        {
            if (stacks[parent].Height >= MaxStack)
                throw new EmissionException("E_RESOURCE", "Operand stack exceeds ABI limits.", at);
            if (stackIds.TryGetValue((parent, cell), out var id)) return id;
            id = stacks.Count;
            stacks.Add(new(parent, cell, stacks[parent].Height + 1));
            stackIds.Add((parent, cell), id);
            return id;
        }
        int Env(int parent, int slots)
        {
            if (slots < 0 || slots > MaxLocals)
                throw new InvalidOperationException("IR environment size exceeds ABI limits.");
            if (envIds.TryGetValue((parent, slots), out var id)) return id;
            id = envs.Count;
            envs.Add(new(parent, slots));
            envIds.Add((parent, slots), id);
            return id;
        }

        for (var i = 0; i < program.Functions.Count; i++)
        {
            var f = program.Functions[i];
            if (f.Code.Count == 0 || f.Flags > 2 ||
                (f.Parent is null) != (f.CaptureSite is null) ||
                f.Parent is int p && (p < 0 || p >= i) ||
                f.Flags == 1 && f.Parent is not null ||
                f.Flags != 0 && f.Signature.Key != IrSignature.Empty.Key)
                throw new InvalidOperationException("Invalid function or capture descriptor.");
            ValidateSignature(f.Signature);
            if (f.Parent is int parent && f.CaptureSite is int site &&
                !children.TryAdd((parent, site), i))
                throw new InvalidOperationException("Duplicate closure/block capture site.");
        }
        foreach (var e in program.Exports)
            if (e.Function < 0 || e.Function >= program.Functions.Count ||
                program.Functions[e.Function].Flags != 0 || program.Functions[e.Function].Parent is not null)
                throw new InvalidOperationException("Invalid export.");
        foreach (var import in program.Imports) ValidateSignature(import.Signature);
        if (program.Globals.Count != 0)
        {
            var seenGlobals = new HashSet<string>(StringComparer.Ordinal);
            foreach (var g in program.Globals)
            {
                if (!PackageCatalog.IsCanonicalName(g.Name) || !seenGlobals.Add(g.Name))
                    throw new InvalidOperationException("Invalid or duplicate global name.");
                ValidateType(g.Type);
                if (g.Initial is { } init)
                {
                    ValidateConstant(init);
                    if (g.Type.Kind != 9 && ConstantTag(init.Kind) != g.Type.Kind)
                        throw new InvalidOperationException("Global initial constant disagrees with global type.");
                }
            }
        }
        if (program.Policies.Count != 0)
        {
            var seenPolicies = new HashSet<(string, string)>();
            foreach (var p in program.Policies)
            {
                if (!PackageCatalog.IsCanonicalName(p.HostRoot) ||
                    (p.Path.Length != 0 && !PackageCatalog.IsCanonicalName(p.Path, qualified: true)) ||
                    ((uint)p.RequestedMask & ~1023u) != 0 ||
                    p.NominalType.Kind != 9 || p.NominalType.Name is null || p.NominalType.Module is null ||
                    !seenPolicies.Add((p.HostRoot, p.Path)))
                    throw new InvalidOperationException("Invalid or duplicate policy request.");
                ValidateType(p.NominalType);
            }
        }

        for (var fi = 0; fi < program.Functions.Count; fi++)
        {
            var f = program.Functions[fi];
            int captured = 0;
            if (f.Parent is int parent && f.CaptureSite is int site &&
                !captures.TryGetValue((parent, site), out captured))
                throw new InvalidOperationException("Capture site did not establish an environment.");
            var baseEnv = Env(captured, f.LocalCount);
            var states = new State?[f.Code.Count];
            var pending = new Queue<int>();
            var peak = 0;
            Send(0, new(0, baseEnv));
            while (pending.TryDequeue(out var pc))
            {
                var ins = f.Code[pc];
                var state = states[pc]!.Value;
                var stack = state.Stack;
                var env = state.Env;
                if (ins.Source < 0 || ins.Source >= program.Sources.Count ||
                    ins.Span.Start.ByteOffset < 0 || ins.Span.End.ByteOffset < ins.Span.Start.ByteOffset ||
                    ins.Span.End.ByteOffset > program.Sources[ins.Source].ByteLength ||
                    ins.Span.Start.Line < 1 || ins.Span.End.Line < ins.Span.Start.Line ||
                    ins.Span.Start.Column < 1 || ins.Span.End.Column < 1 ||
                    ins.Span.Start.Line == ins.Span.End.Line && ins.Span.End.Column < ins.Span.Start.Column)
                    throw Error("Invalid source map.");
                if (children.TryGetValue((fi, pc), out var child))
                {
                    bool correct = ins.Op switch
                    {
                        IrOp.New => ins.Y == (uint)child && program.Functions[child].Flags == 0,
                        IrOp.NewChild => ins.Z == (uint)child && program.Functions[child].Flags == 0,
                        IrOp.ExecBlock => ins.X == (uint)child && program.Functions[child].Flags == 2,
                        _ => false
                    };
                    if (!correct) throw Error("Capture site opcode disagrees with child function.");
                    captures.Add((fi, pc), env);
                }
                switch (ins.Op)
                {
                    case IrOp.Nop: break;
                    case IrOp.Constant: PushCell(Kind.Value); break;
                    case IrOp.Global:
                        if (ins.X >= program.GlobalCount) throw Error("Invalid global slot.");
                        PushCell(Kind.Place); break;
                    case IrOp.HostRef:
                        if (ins.X >= program.PolicyCount) throw Error("Invalid policy request.");
                        PushCell(Kind.Value); break;
                    case IrOp.Append: case IrOp.SetPayload:
                        if (program.Entry is not null)
                            throw Error("APPEND/SET_PAYLOAD are restricted to trusted .nbl libraries.");
                        Pop(Kind.Value); Pop(Kind.Value); break;
                    case IrOp.Drop: Pop(Kind.Value); break;
                    case IrOp.Dup: Pop(Kind.Value); PushCell(Kind.Value); PushCell(Kind.Value); break;
                    case IrOp.Local:
                        int ancestor = env;
                        for (uint depth = 0; depth < ins.Y; depth++)
                        {
                            if (ancestor == 0) throw Error("Invalid lexical depth.");
                            ancestor = envs[ancestor].Parent;
                        }
                        if (ancestor == 0 || ins.X >= envs[ancestor].Slots) throw Error("Invalid local slot.");
                        PushCell(Kind.Place); break;
                    case IrOp.SlotRef: Pop(Kind.Place); PushCell(Kind.Value); break;
                    case IrOp.New:
                        CheckNew(ins.Y);
                        Pop(Kind.Place); PushCell(Kind.Value); break;
                    case IrOp.Bind: Pop(Kind.Value); Pop(Kind.Place); break;
                    case IrOp.Child:
                        CheckSymbol();
                        Pop(Kind.Value); PushCell(Kind.Place); break;
                    case IrOp.NewChild:
                        CheckSymbol(); CheckNew(ins.Z);
                        Pop(Kind.Value); PushCell(Kind.Value); break;
                    case IrOp.IsInit: Pop(Kind.Place); PushCell(Kind.Value); break;
                    case IrOp.HasChild: CheckSymbol(); Pop(Kind.Value); PushCell(Kind.Value); break;
                    case IrOp.Read: CheckRead(ins.X); Pop(Kind.Value); PushCell(Kind.Value); break;
                    case IrOp.Self:
                        if (f.Signature.Receiver is null) throw Error("SELF outside receiver frame.");
                        PushCell(Kind.Value); break;
                    case IrOp.Destination:
                        if (f.Signature.Destination is null) throw Error("Destination outside destination frame.");
                        PushCell(Kind.Value); break;
                    case IrOp.Parameter:
                        CheckRead(ins.Y);
                        var parameter = f.Signature.Ordinal(ins.X);
                        if (parameter is null || (parameter.Roles & (AbiRights)ins.Y) != (AbiRights)ins.Y)
                            throw Error("Invalid parameter read.");
                        PushCell(Kind.Value); break;
                    case IrOp.ParameterRef:
                        if (f.Signature.Ordinal(ins.X)?.Mode != AbiArgumentMode.Ref) throw Error("Invalid REF ordinal.");
                        PushCell(Kind.Value); break;
                    case IrOp.ParameterRow:
                        if (f.Signature.Ordinal(ins.X)?.Mode != AbiArgumentMode.Row) throw Error("Invalid ROW ordinal.");
                        PushCell(Kind.Row); break;
                    case IrOp.List:
                    case IrOp.Group: PopValues(ins.X); PushCell(Kind.Value); break;
                    case IrOp.Select:
                    case IrOp.RowTarget:
                        if (ins.X == 0) throw Error("Selection requires axes.");
                        PopValues(ins.X); Pop(Kind.Value);
                        PushCell(ins.Op == IrOp.Select ? Kind.Value : Kind.Row); break;
                    case IrOp.Replace: Pop(Kind.Value); Pop(Kind.Row); break;
                    case IrOp.Destroy: Pop(Kind.Value); break;
                    case IrOp.ClearRow: Pop(Kind.Row); break;
                    case IrOp.ReadRow: CheckRead(ins.X); Pop(Kind.Row); PushCell(Kind.Value); break;
                    case IrOp.MakeArg:
                        if (ins.X > 1023) throw Error("Invalid argument roles.");
                        Pop(Kind.Value); PushCell(Kind.Arg); break;
                    case IrOp.MakeRowArg:
                        if (ins.X > 1023 || (ins.X & 512) == 0) throw Error("Invalid ROW argument roles.");
                        Pop(Kind.Row); PushCell(Kind.RowArg); break;
                    case IrOp.MarkSpan:
                        if (stack == 0 || stacks[stack].Cell.Kind is not (Kind.Value or Kind.Row))
                            throw Error("Invalid source marker operand.");
                        break;
                    case IrOp.EnvEnter:
                        if (ins.X > MaxLocals) throw Error("Environment size exceeds limit.");
                        env = Env(env, (int)ins.X); break;
                    case IrOp.EnvExit:
                        if (env == baseEnv) throw Error("Environment underflow.");
                        env = envs[env].Parent; break;
                    case IrOp.ExecBlock:
                        if (!children.TryGetValue((fi, pc), out var block) || ins.X != (uint)block)
                            throw Error("Invalid block capture.");
                        PushCell(Kind.Value); break;
                    case IrOp.Add: case IrOp.Subtract: case IrOp.Multiply: case IrOp.Divide: case IrOp.Equal:
                        Pop(Kind.Value); Pop(Kind.Value); PushCell(Kind.Value); break;
                    case IrOp.Negate: case IrOp.Not:
                        Pop(Kind.Value); PushCell(Kind.Value); break;
                    case IrOp.PrepInner:
                        CheckSymbol();
                        if (ins.Signature is not { Convention: AbiCallConvention.Inner } prep)
                            throw Error("Invalid inner preparation signature.");
                        Pop(Kind.Value);
                        stack = Push(stack, new(Kind.InnerOwner, prep.Key, ins.Symbol), ins.Span);
                        break;
                    case IrOp.CallRef: case IrOp.CallStatic: case IrOp.CallInner: case IrOp.CallImport:
                        var sig = ins.Signature ?? throw Error("Missing call signature.");
                        ValidateSignature(sig);
                        for (int a = sig.Explicit.Count - 1; a >= 0; a--)
                            PopArg(sig.Explicit[a]);
                        if (ins.Op == IrOp.CallInner)
                        {
                            if (sig.Convention != AbiCallConvention.Inner) throw Error("Inner call signature mismatch.");
                            if (sig.Destination is { } dest) PopArg(dest);
                            if (stack == 0 || stacks[stack].Cell != new Cell(Kind.InnerOwner, sig.Key, ins.Symbol))
                                throw Error("Inner call has no matching prepared owner.");
                            stack = stacks[stack].Parent;
                        }
                        else
                        {
                            if (sig.Convention == AbiCallConvention.Inner || sig.Destination is not null)
                                throw Error("Invalid ordinary/external call signature.");
                            if (sig.Receiver is { } receiver) PopArg(receiver);
                            if (ins.Op == IrOp.CallImport)
                            {
                                if (ins.X >= program.Imports.Count || program.Imports[(int)ins.X].Signature.Key != sig.Key)
                                    throw Error("Import signature mismatch.");
                            }
                            else Pop(Kind.Value);
                            if (ins.Op == IrOp.CallStatic &&
                                (ins.X >= program.Functions.Count || program.Functions[(int)ins.X].Flags != 0 ||
                                 program.Functions[(int)ins.X].Parent is not null ||
                                 program.Functions[(int)ins.X].Signature.Key != sig.Key))
                                throw Error("Static call target mismatch.");
                        }
                        PushCell(Kind.Value); break;
                    case IrOp.Jump:
                        SendTarget(); continue;
                    case IrOp.BranchFalse:
                        Pop(Kind.Value); SendTarget(); break;
                    case IrOp.Repeat: break;
                    case IrOp.Emit: Pop(Kind.Value); break;
                    case IrOp.End:
                        if (stack != 0 || env != baseEnv) throw Error("Unbalanced function exit.");
                        continue;
                    default: throw Error("Unsupported IR instruction.");
                }
                peak = Math.Max(peak, stacks[stack].Height);
                Send(pc + 1, new(stack, env));

                void SendTarget()
                {
                    if (ins.X >= f.Code.Count) throw Error("Branch leaves function.");
                    Send((int)ins.X, new(stack, env));
                }
                void PushCell(Kind kind) => stack = Push(stack, new(kind), ins.Span);
                void Pop(Kind expected)
                {
                    if (stack == 0 || stacks[stack].Cell.Kind != expected) throw Error("Invalid typed operand stack.");
                    stack = stacks[stack].Parent;
                }
                void PopValues(uint count)
                {
                    if (count > stacks[stack].Height) throw Error("Operand stack underflow.");
                    for (uint j = 0; j < count; j++) Pop(Kind.Value);
                }
                void PopArg(IrParameter p) => Pop(p.Mode == AbiArgumentMode.Row ? Kind.RowArg : Kind.Arg);
                void CheckRead(uint role)
                {
                    if (role is not (2 or 8)) throw Error("Invalid snapshot role.");
                }
                void CheckSymbol()
                {
                    if (string.IsNullOrEmpty(ins.Symbol)) throw Error("Missing child symbol.");
                }
                void CheckNew(uint target)
                {
                    if (ins.Type is null || target != uint.MaxValue &&
                        (target >= program.Functions.Count || program.Functions[(int)target].Flags != 0 ||
                         program.Functions[(int)target].Parent is not null &&
                         (!children.TryGetValue((fi, pc), out var linked) || linked != target)))
                        throw Error("Invalid declaration target.");
                }
                InvalidOperationException Error(string message) => new($"IR function {fi}, pc {pc}: {message}");
            }
            if (states.Any(s => s is null) || f.Code[^1].Op != IrOp.End)
                throw new InvalidOperationException("IR function contains unreachable instructions or no END.");
            f.MaxStack = peak;

            void Send(int pc, State state)
            {
                if (pc < 0 || pc >= states.Length) throw new InvalidOperationException("IR function falls through.");
                if (states[pc] is { } prior)
                {
                    if (prior != state) throw new InvalidOperationException("Incompatible IR control-flow join.");
                    return;
                }
                states[pc] = state;
                pending.Enqueue(pc);
            }
        }
    }

    internal static void ValidateSignature(IrSignature s)
    {
        if (s.Explicit.Count > MaxLocals || !Enum.IsDefined(s.Convention) ||
            (s.Convention == AbiCallConvention.Ordinary && (s.Receiver is not null || s.Destination is not null)) ||
            (s.Convention == AbiCallConvention.External && (s.Receiver?.Mode != AbiArgumentMode.Ref || s.Destination is not null)) ||
            (s.Convention == AbiCallConvention.Inner && s.Receiver?.Mode != AbiArgumentMode.Ref) ||
            s.Destination is { } d && (d.Mode != AbiArgumentMode.Ref || (d.Roles & AbiRights.Transfer) == 0))
            throw new InvalidOperationException("Invalid ABI signature convention.");
        foreach (var p in s.Explicit.Concat(new[] { s.Receiver, s.Destination }.OfType<IrParameter>()))
        {
            if (p.Type.Kind is < 1 or > 9 || !Enum.IsDefined(p.Mode) ||
                (p.Type.Kind == 9) != (p.Type.Name is not null && p.Type.Module is not null) ||
                ((uint)p.Roles & ~1023u) != 0 ||
                p.Mode == AbiArgumentMode.Value && (p.Type.Kind == 9 ||
                    (p.Roles & ~(AbiRights.Read | AbiRights.Configure)) != 0) ||
                p.Mode == AbiArgumentMode.Ref && (p.Type.Kind is not (6 or 9) || (p.Roles & AbiRights.Row) != 0) ||
                p.Mode == AbiArgumentMode.Row && ((p.Roles & AbiRights.Row) == 0 ||
                    (p.Roles & (AbiRights.Read | AbiRights.Configure)) == 0) ||
                (p.Roles & AbiRights.Destroy) != 0 && (p.Roles & AbiRights.Configure) == 0)
                throw new InvalidOperationException("Invalid ABI signature parameter.");
        }
    }

    internal static uint ConstantTag(ConstantKind kind) => kind switch
    {
        ConstantKind.Null => 0u,
        ConstantKind.Integer => 1u,
        ConstantKind.Decimal => 2u,
        ConstantKind.Byte => 3u,
        ConstantKind.Character => 4u,
        ConstantKind.Text => 5u,
        ConstantKind.List => 7u,
        _ => throw new InvalidOperationException("Invalid IR constant kind.")
    };

    private static void ValidateType(IrType type)
    {
        if (type.Kind is < 1 or > 9 ||
            (type.Kind == 9) != (type.Name is not null && type.Module is not null))
            throw new InvalidOperationException("Invalid ABI type record.");
        if (type.Kind == 9 &&
            (!PackageCatalog.IsCanonicalName(type.Name!) || !PackageCatalog.IsCanonicalName(type.Module!)))
            throw new InvalidOperationException("Nominal ABI type must have canonical module and name.");
    }

    private static void ValidateConstant(IrConstant item)
    {
        switch (item.Kind)
        {
            case ConstantKind.Null:
            case ConstantKind.Integer:
                break;
            case ConstantKind.Decimal:
                if (!double.IsFinite(BitConverter.Int64BitsToDouble(item.Bits)))
                    throw new InvalidOperationException("Nonfinite decimal constant.");
                break;
            case ConstantKind.Byte:
                if ((ulong)item.Bits > 255UL)
                    throw new InvalidOperationException("Byte constant out of range.");
                break;
            case ConstantKind.Character:
                if ((ulong)item.Bits > 0x10FFFFUL || item.Bits is >= 0xD800 and <= 0xDFFF)
                    throw new InvalidOperationException("Invalid Unicode scalar constant.");
                break;
            case ConstantKind.Text:
                if (item.Text is null)
                    throw new InvalidOperationException("Missing text constant payload.");
                break;
            case ConstantKind.List:
                if (item.Items is { } items)
                    foreach (var child in items) ValidateConstant(child);
                break;
            default:
                throw new InvalidOperationException("Invalid IR constant kind.");
        }
    }
}
