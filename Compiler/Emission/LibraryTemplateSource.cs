using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text;
using Nopen.Compiler.Syntax;
using Nopen.Compiler.V07;

namespace Nopen.Compiler.Emission;

/// <summary>Versioned source form for compile-time library declarations. It is never executed by the Runtime.</summary>
internal sealed record LibraryTemplateSource(SourceText Source, NstTable Table)
{
    internal const int MaxBytes = 4 * 1024 * 1024;
    private const int HeaderBytes = 12;

    internal static byte[] Encode(SourceText source, NstTable table, SourceSpan span)
    {
        var operators = Encoding.UTF8.GetBytes(table.CanonicalText);
        if (source.ByteLength > MaxBytes - HeaderBytes - operators.Length)
            throw new EmissionException("E_RESOURCE", "Şablon kitaplığı açıklaması boyut sınırını aştı.", span);
        var output = new byte[HeaderBytes + source.ByteLength + operators.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(output, 1);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(4), source.ByteLength);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(8), operators.Length);
        source.Utf8Bytes.CopyTo(output.AsSpan(HeaderBytes));
        operators.CopyTo(output.AsSpan(HeaderBytes + source.ByteLength));
        return output;
    }

    internal static LibraryTemplateSource Decode(byte[] data, IrSource descriptor, string path, int offset)
    {
        if (data.Length <= HeaderBytes || data.Length > MaxBytes ||
            BinaryPrimitives.ReadUInt32LittleEndian(data) != 1)
            throw new PackageException("E_FORMAT", path, "Invalid template metadata header.", offset);
        int sourceLength = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4));
        int tableLength = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(8));
        if (sourceLength <= 0 || sourceLength != descriptor.ByteLength || tableLength < 0 ||
            (long)HeaderBytes + sourceLength + tableLength != data.Length)
            throw new PackageException("E_FORMAT", path, "Invalid template metadata lengths.", offset);
        try
        {
            var source = SourceText.FromUtf8(data.AsSpan(HeaderBytes, sourceLength), descriptor.Name);
            var operatorSource = SourceText.FromUtf8(data.AsSpan(HeaderBytes + sourceLength), path + " (.nst)");
            return new(source, NstTable.Parse(operatorSource));
        }
        catch (SourceException error)
        {
            throw new PackageException("E_FORMAT", path, error.Diagnostic.Message, offset);
        }
    }

    internal V07Program Parse(int index)
    {
        SourceSpan Mark(SourceSpan span) => new(span.Start with { SourceIndex = index }, span.End with { SourceIndex = index });
        var tokens = V07Lexer.Lex(Source, Table).Select(token => token with { Span = Mark(token.Span) }).ToImmutableArray();
        return V07Parser.Parse(Source, tokens);
    }

    internal static bool IsConstant(V07Stmt statement) => statement is V07BindStmt
        { Target: { Owner: null, StartsFromSelf: false, EnterPath.IsEmpty: true }, Value: var value } && IsLiteral(value);

    private static bool IsLiteral(V07Expr value) => value switch
    {
        V07LiteralExpr or V07BoolExpr => true,
        V07ListExpr list => list.Items.All(IsLiteral),
        V07UnaryExpr { Operator: "MINUS", Operand: V07LiteralExpr } => true,
        _ => false
    };
}
