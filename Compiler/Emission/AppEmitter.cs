using System.Text;
using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.Emission;

internal static class AppEmitter
{
    private const int HeaderSize = 48;
    private const int SectionCount = 13;
    private const int DirectoryEntrySize = 32;
    private const int MaxRecords = 16_777_216;
    private const int MaxStringBytes = 16 * 1024 * 1024;
    private const int MaxAppBytes = 256 * 1024 * 1024;
    private const uint None = uint.MaxValue;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    private sealed record Section(int Count, int Stride, long Length, Action<BinaryWriter>? Write = null);
    private sealed record SignatureRecord(uint First, uint Count, uint Destination, uint Receiver, uint Convention);

    internal static void Write(Stream output, AppIr program, SourceText source, string moduleName) =>
        Write(output, program, [source], moduleName);

    internal static void Write(Stream output, AppIr program, IReadOnlyList<SourceText> sources, string moduleName)
    {
        var functions = program.Functions;
        var eof = functions[^1].Code[^1].Span;
        if (sources.Count == 0 || sources.Count != program.Sources.Count ||
            sources.Where((s,i) => s.Name != program.Sources[i].Name ||
                s.ByteLength != program.Sources[i].ByteLength).Any() ||
            program.GlobalCount != 0 || program.PolicyCount != 0)
            throw new InvalidOperationException("Writer source or unsupported section differs from lowered source.");
        var starts = new int[functions.Count];
        long codeCount64 = 0;
        for (var i = 0; i < functions.Count; i++)
        {
            starts[i] = checked((int)codeCount64);
            codeCount64 += functions[i].Code.Count;
            if (codeCount64 > MaxRecords) throw Resource("Instruction count exceeds ABI limits.", eof);
        }
        int codeCount = (int)codeCount64;

        var constants = new List<IrConstant>();
        var indices = new Dictionary<IrConstant, int>();
        var strings = new HashSet<string>(StringComparer.Ordinal) { moduleName };
        var typeSet = new HashSet<IrType> { IrType.Result };
        var signatures = new List<IrSignature>();
        var signatureIds = new Dictionary<string, uint>(StringComparer.Ordinal);

        void RegisterType(IrType type)
        {
            typeSet.Add(type);
            if (type.Name is { } name) strings.Add(name);
            if (type.Module is { } owner) strings.Add(owner);
        }
        void RegisterSignature(IrSignature signature)
        {
            if (!signatureIds.TryAdd(signature.Key, (uint)signatures.Count)) return;
            signatures.Add(signature);
            foreach (var p in signature.Explicit) RegisterType(p.Type);
            if (signature.Receiver is { } receiver) RegisterType(receiver.Type);
            if (signature.Destination is { } destination) RegisterType(destination.Type);
        }
        foreach (var f in functions)
        {
            strings.Add(f.Name);
            RegisterSignature(f.Signature);
        }
        foreach (var s in program.Sources) strings.Add(s.Name);
        foreach (var import in program.Imports)
        {
            strings.Add(import.Provider); strings.Add(import.Symbol);
        }
        foreach (var export in program.Exports) strings.Add(export.Symbol);
        foreach (var f in functions)
            foreach (var instruction in f.Code)
            {
                if (instruction.Type is { } type) RegisterType(type);
                if (instruction.Symbol is { } symbol) strings.Add(symbol);
                if (instruction.Op != IrOp.Constant || !indices.TryAdd(instruction.Constant, constants.Count))
                    continue;
                constants.Add(instruction.Constant);
                if (instruction.Constant.Text is { } text) strings.Add(text);
            }
        // Provider signatures may introduce nominal strings, which must
        // participate in the same global canonical STR ordering.
        foreach (var import in program.Imports)
        {
            foreach (var p in import.Signature.Explicit) RegisterType(p.Type);
            if (import.Signature.Receiver is { } receiver) RegisterType(receiver.Type);
            if (import.Signature.Destination is { } destination) RegisterType(destination.Type);
        }
        foreach (var f in functions)
            foreach (var instruction in f.Code)
                if (instruction.Signature is { } signature)
                {
                    foreach (var p in signature.Explicit) RegisterType(p.Type);
                    if (signature.Receiver is { } receiver) RegisterType(receiver.Type);
                    if (signature.Destination is { } destination) RegisterType(destination.Type);
                }

        long stringBytes = 0;
        var encoded = strings.Select(value =>
        {
            int size = Utf8.GetByteCount(value);
            if (size > MaxStringBytes || (stringBytes += 4L + size) > MaxAppBytes)
                throw Resource("String section exceeds ABI limits.", eof);
            return (Value: value, Bytes: Utf8.GetBytes(value));
        }).ToArray();
        Array.Sort(encoded, (left, right) => left.Bytes.AsSpan().SequenceCompareTo(right.Bytes));
        var stringIndices = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < encoded.Length; i++) stringIndices.Add(encoded[i].Value, i);
        uint Str(string? value) => value is null ? None : (uint)stringIndices[value];

        var types = typeSet.OrderBy(t => t.Kind).ThenBy(t => Str(t.Module)).ThenBy(t => Str(t.Name)).ToArray();
        var typeIds = types.Select((t, i) => (Type: t, Id: (uint)i)).ToDictionary(x => x.Type, x => x.Id);
        var imports = program.Imports.Select((item, index) => (Item: item, OldIndex: index))
            .OrderBy(x => x.Item.ProviderKind).ThenBy(x => Str(x.Item.Provider)).ThenBy(x => Str(x.Item.Symbol)).ToArray();
        var importIds = new int[imports.Length];
        for (var i = 0; i < imports.Length; i++)
        {
            importIds[imports[i].OldIndex] = i;
            RegisterSignature(imports[i].Item.Signature);
            if (i > 0 && imports[i - 1].Item.ProviderKind == imports[i].Item.ProviderKind &&
                imports[i - 1].Item.Provider == imports[i].Item.Provider &&
                imports[i - 1].Item.Symbol == imports[i].Item.Symbol)
                throw new InvalidOperationException("Duplicate canonical import.");
        }
        // Each callable signature used by CODE must be present on a function
        // or a declared import. No synthetic ABI signature is inferred here.
        foreach (var f in functions)
            foreach (var instruction in f.Code)
                if (instruction.Signature is { } signature && !signatureIds.ContainsKey(signature.Key))
                    throw new EmissionException("E_EMIT_UNSUPPORTED", "Call signature has no function or import record.", instruction.Span);
        var exports = program.Exports.OrderBy(e => Str(e.Symbol)).ToArray();
        if (exports.Select(e => e.Symbol).Distinct(StringComparer.Ordinal).Count() != exports.Length)
            throw new InvalidOperationException("Duplicate canonical export.");
        var parameters = new List<IrParameter>();
        var signatureRecords = new List<SignatureRecord>();
        uint AppendParameter(IrParameter? p)
        {
            if (p is null) return None;
            uint id = (uint)parameters.Count;
            if (parameters.Count >= MaxRecords) throw Resource("Parameter count exceeds ABI limits.", eof);
            parameters.Add(p);
            return id;
        }
        foreach (var sig in signatures)
        {
            uint first = sig.Explicit.Count == 0 ? 0 : (uint)parameters.Count;
            foreach (var p in sig.Explicit) AppendParameter(p);
            uint receiver = AppendParameter(sig.Receiver);
            uint destination = AppendParameter(sig.Destination);
            signatureRecords.Add(new(first, (uint)sig.Explicit.Count, destination, receiver, (uint)sig.Convention));
        }

        var sections = new Section[]
        {
            new(encoded.Length, 0, stringBytes, writer =>
            {
                foreach (var item in encoded)
                {
                    writer.Write(item.Bytes.Length);
                    writer.Write(item.Bytes);
                }
            }),
            Fixed(types.Length, 16, writer =>
            {
                foreach (var type in types)
                    Fields(writer, type.Kind, Str(type.Name), Str(type.Module), 0);
            }),
            new(constants.Count, 0, constants.Sum(item => 8L + ConstantSize(item.Kind)), writer =>
            {
                foreach (var item in constants) WriteConstant(writer, item, stringIndices);
            }),
            Fixed(parameters.Count, 16, writer =>
            {
                foreach (var p in parameters) Fields(writer, typeIds[p.Type], (uint)p.Roles, (uint)p.Mode, 0);
            }),
            Fixed(signatureRecords.Count, 24, writer =>
            {
                foreach (var sig in signatureRecords)
                    Fields(writer, sig.First, sig.Count, sig.Destination, sig.Receiver, typeIds[IrType.Result], sig.Convention);
            }),
            Fixed(functions.Count, 40, writer =>
            {
                for (var i = 0; i < functions.Count; i++)
                {
                    var f = functions[i];
                    Fields(writer, Str(f.Name), signatureIds[f.Signature.Key], (uint)starts[i], (uint)f.Code.Count,
                        (uint)f.LocalCount, (uint)f.MaxStack, f.Flags, f.Parent is int parent ? (uint)parent : None,
                        f.CaptureSite is int site && f.Parent is int owner ? (uint)(starts[owner] + site) : None, 0);
                }
            }),
            Fixed(codeCount, 16, writer =>
            {
                for (var i = 0; i < functions.Count; i++)
                    foreach (var instruction in functions[i].Code)
                    {
                        writer.Write((byte)instruction.Op);
                        writer.Write((byte)0);
                        writer.Write((ushort)0);
                        uint x = instruction.X, y = instruction.Y, z = instruction.Z;
                        switch (instruction.Op)
                        {
                            case IrOp.Constant: x = (uint)indices[instruction.Constant]; break;
                            case IrOp.New: x = typeIds[instruction.Type!]; break;
                            case IrOp.NewChild: x = Str(instruction.Symbol); y = typeIds[instruction.Type!]; break;
                            case IrOp.Child: case IrOp.HasChild: x = Str(instruction.Symbol); break;
                            case IrOp.Jump: case IrOp.BranchFalse: x = checked((uint)starts[i] + x); break;
                            case IrOp.CallRef: x = signatureIds[instruction.Signature!.Key]; break;
                            case IrOp.CallStatic: y = signatureIds[instruction.Signature!.Key]; break;
                            case IrOp.CallImport: x = (uint)importIds[x]; y = signatureIds[instruction.Signature!.Key]; break;
                            case IrOp.PrepInner: case IrOp.CallInner:
                                x = Str(instruction.Symbol); y = signatureIds[instruction.Signature!.Key]; break;
                        }
                        Fields(writer, x, y, z);
                    }
            }),
            Fixed(program.Sources.Count, 8, writer =>
            {
                foreach (var item in program.Sources) Fields(writer, Str(item.Name), (uint)item.ByteLength);
            }),
            Fixed(codeCount, 32, writer =>
            {
                uint pc = 0;
                foreach (var f in functions)
                    foreach (var instruction in f.Code)
                    {
                        var span = instruction.Span;
                        Fields(writer, pc++, (uint)instruction.Source, (uint)span.Start.ByteOffset, (uint)span.End.ByteOffset,
                            (uint)span.Start.Line, (uint)span.Start.Column, (uint)span.End.Line, (uint)span.End.Column);
                    }
            }),
            Fixed(imports.Length, 24, writer =>
            {
                foreach (var (item, _) in imports)
                    Fields(writer, item.ProviderKind, Str(item.Provider), Str(item.Symbol), signatureIds[item.Signature.Key], 0, 0);
            }),
            Fixed(exports.Length, 8, writer =>
            {
                foreach (var export in exports) Fields(writer, Str(export.Symbol), (uint)export.Function);
            }),
            Fixed(0, 12), // GLOBAL: no globals are inferred from local lexical slots.
            Fixed(0, 16) // POLICY_REQUEST: no host policies are invented.
        };

        var offsets = new long[SectionCount];
        long fileSize = HeaderSize + SectionCount * DirectoryEntrySize;
        for (var i = 0; i < sections.Length; i++)
        {
            if (sections[i].Count > MaxRecords) throw Resource("Section count exceeds ABI limits.", eof);
            offsets[i] = (fileSize + 7) & ~7L;
            fileSize = offsets[i] + sections[i].Length;
        }
        if (fileSize > MaxAppBytes) throw Resource("Package exceeds ABI file size limit.", eof);

        using var binary = new BinaryWriter(output, Utf8, leaveOpen: true);
        if (program.Entry is null) binary.Write("NNBL"u8);
        else binary.Write("NAPP"u8);
        binary.Write((ushort)1);
        binary.Write((ushort)1);
        Fields(binary, HeaderSize, SectionCount);
        binary.Write(fileSize);
        Fields(binary, program.Entry is int entry ? (uint)entry : None, Str(moduleName));
        binary.Write((long)HeaderSize);
        Fields(binary, 0, 0);

        for (var i = 0; i < sections.Length; i++)
        {
            var section = sections[i];
            binary.Write((ushort)(i + 1));
            binary.Write((ushort)0);
            binary.Write(section.Count);
            binary.Write(offsets[i]);
            binary.Write(section.Length);
            Fields(binary, (uint)section.Stride, 0);
        }

        long position = HeaderSize + SectionCount * DirectoryEntrySize;
        for (var i = 0; i < sections.Length; i++)
        {
            while (position < offsets[i]) { binary.Write((byte)0); position++; }
            sections[i].Write?.Invoke(binary);
            position += sections[i].Length;
        }
    }

    private static Section Fixed(int count, int stride, Action<BinaryWriter>? write = null) =>
        new(count, stride, (long)count * stride, write);

    private static void Fields(BinaryWriter writer, params ReadOnlySpan<uint> values)
    {
        foreach (var value in values)
            writer.Write(value);
    }

    private static int ConstantSize(ConstantKind kind) => kind switch
    {
        ConstantKind.Integer or ConstantKind.Decimal => 8,
        ConstantKind.Byte => 1,
        _ => 4
    };

    private static void WriteConstant(BinaryWriter writer, IrConstant item, Dictionary<string, int> strings)
    {
        writer.Write(item.Kind switch
        {
            ConstantKind.Integer => (byte)1,
            ConstantKind.Decimal => (byte)2,
            ConstantKind.Byte => (byte)3,
            ConstantKind.Character => (byte)4,
            ConstantKind.Text => (byte)5,
            _ => throw new InvalidOperationException("Invalid IR constant kind.")
        });
        writer.Write((byte)0);
        writer.Write((ushort)0);
        writer.Write(ConstantSize(item.Kind));
        switch (item.Kind)
        {
            case ConstantKind.Integer or ConstantKind.Decimal:
                writer.Write(item.Bits);
                break;
            case ConstantKind.Byte:
                writer.Write((byte)item.Bits);
                break;
            case ConstantKind.Character:
                writer.Write((uint)item.Bits);
                break;
            case ConstantKind.Text:
                writer.Write(strings[item.Text!]);
                break;
        }
    }

    private static EmissionException Resource(string message, SourceSpan span) =>
        new("E_RESOURCE", message, span);
}
