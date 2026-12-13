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
    private const string RootName = "main";
    private static readonly UTF8Encoding Utf8 = new(false, true);

    private sealed record Section(int Count, int Stride, long Length, Action<BinaryWriter>? Write = null);

    internal static void Write(Stream output, AppIr program, SourceText source, string moduleName)
    {
        var constants = new List<IrConstant>();
        var indices = new Dictionary<IrConstant, int>();
        var strings = new HashSet<string>(StringComparer.Ordinal) { moduleName, RootName, source.Name };
        foreach (var instruction in program.Code)
        {
            if (instruction.Op != IrOp.Constant || !indices.TryAdd(instruction.Constant, constants.Count))
                continue;
            constants.Add(instruction.Constant);
            if (instruction.Constant.Text is { } text)
                strings.Add(text);
        }

        var eof = program.Code[^1].Span;
        var encoded = strings.Select(value =>
        {
            if (Utf8.GetByteCount(value) > MaxStringBytes)
                throw Resource("A string exceeds the ABI 1.1 size limit.", eof);
            return (Value: value, Bytes: Utf8.GetBytes(value));
        }).ToArray();
        Array.Sort(encoded, (left, right) => left.Bytes.AsSpan().SequenceCompareTo(right.Bytes));
        var stringIndices = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < encoded.Length; i++)
            stringIndices.Add(encoded[i].Value, i);

        var sections = new Section[]
        {
            new(encoded.Length, 0, encoded.Sum(item => 4L + item.Bytes.Length), writer =>
            {
                foreach (var item in encoded)
                {
                    writer.Write(item.Bytes.Length);
                    writer.Write(item.Bytes);
                }
            }),
            Fixed(1, 16, writer => Fields(writer, 8, None, None, 0)), // TYPE: Result
            new(constants.Count, 0, constants.Sum(item => 8L + ConstantSize(item.Kind)), writer =>
            {
                foreach (var item in constants)
                    WriteConstant(writer, item, stringIndices);
            }),
            Fixed(0, 16), // PARAM
            Fixed(1, 24, writer => Fields(writer, 0, 0, None, None, 0, 0)), // SIG
            Fixed(1, 40, writer => Fields(writer, (uint)stringIndices[RootName], 0, 0, (uint)program.Code.Count,
                0, (uint)program.MaxStack, 1, None, None, 0)),
            Fixed(program.Code.Count, 16, writer =>
            {
                foreach (var instruction in program.Code)
                {
                    writer.Write(Opcode(instruction.Op));
                    writer.Write((byte)0);
                    writer.Write((ushort)0);
                    var operand = instruction.Op switch
                    {
                        IrOp.Constant => indices[instruction.Constant],
                        IrOp.List or IrOp.Group or IrOp.Select => instruction.Count,
                        _ => 0
                    };
                    Fields(writer, (uint)operand, 0, 0);
                }
            }),
            Fixed(1, 8, writer => Fields(writer, (uint)stringIndices[source.Name], (uint)source.ByteLength)),
            Fixed(program.Code.Count, 32, writer =>
            {
                for (var pc = 0; pc < program.Code.Count; pc++)
                {
                    var span = program.Code[pc].Span;
                    Fields(writer, (uint)pc, 0, (uint)span.Start.ByteOffset, (uint)span.End.ByteOffset,
                        (uint)span.Start.Line, (uint)span.Start.Column, (uint)span.End.Line, (uint)span.End.Column);
                }
            }),
            Fixed(0, 24), // IMPORT
            Fixed(0, 8), // EXPORT
            Fixed(0, 12), // GLOBAL
            Fixed(0, 16) // POLICY_REQUEST
        };

        var offsets = new long[SectionCount];
        long fileSize = HeaderSize + SectionCount * DirectoryEntrySize;
        for (var i = 0; i < sections.Length; i++)
        {
            if (sections[i].Count > MaxRecords)
                throw Resource("A section exceeds the ABI 1.1 record limit.", eof);
            offsets[i] = (fileSize + 7) & ~7L;
            fileSize = offsets[i] + sections[i].Length;
        }
        if (fileSize > MaxAppBytes)
            throw Resource("The application exceeds the ABI 1.1 file size limit.", eof);

        using var binary = new BinaryWriter(output, Utf8, leaveOpen: true);
        binary.Write("NAPP"u8);
        binary.Write((ushort)1);
        binary.Write((ushort)1);
        Fields(binary, HeaderSize, SectionCount);
        binary.Write(fileSize);
        Fields(binary, 0, (uint)stringIndices[moduleName]);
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
            while (position < offsets[i])
            {
                binary.Write((byte)0);
                position++;
            }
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

    private static byte Opcode(IrOp op) => op switch
    {
        IrOp.Constant => 0x01,
        IrOp.Drop => 0x02,
        IrOp.List => 0x10,
        IrOp.Group => 0x11,
        IrOp.Select => 0x12,
        IrOp.MarkSpan => 0x1f,
        IrOp.Add => 0x20,
        IrOp.Subtract => 0x21,
        IrOp.Multiply => 0x22,
        IrOp.Divide => 0x23,
        IrOp.Negate => 0x24,
        IrOp.Equal => 0x25,
        IrOp.Not => 0x26,
        IrOp.Emit => 0x33,
        IrOp.End => 0x34,
        _ => throw new InvalidOperationException("Invalid IR opcode.")
    };

    private static EmissionException Resource(string message, SourceSpan span) =>
        new("E_RESOURCE", message, span);
}
