using System.Buffers;
using System.Collections.Immutable;
using System.Numerics;
using System.Text;

namespace Nopen.Compiler.Syntax;

public readonly record struct SourcePosition(int ByteOffset, int Line, int Column)
{
    internal int SourceIndex { get; init; }
}

public readonly record struct SourceSpan(SourcePosition Start, SourcePosition End)
{
    public int ByteLength => End.ByteOffset - Start.ByteOffset;
}

public sealed record SourceDiagnostic(string Code, string Message, string SourceName, SourceSpan Span);

public sealed class SourceException(SourceDiagnostic diagnostic) : Exception(diagnostic.Message)
{
    public SourceDiagnostic Diagnostic { get; } = diagnostic;
}

/// <summary>Owns the original bytes. Positions use zero-based bytes and one-based scalar coordinates.</summary>
public sealed class SourceText
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private readonly byte[] bytes;
    private readonly Lazy<ImmutableArray<int>> lineStarts;

    internal ReadOnlySpan<byte> Utf8Bytes => bytes;
    internal string Text { get; }
    public string Name { get; }
    public int ByteLength => bytes.Length;
    internal int BomLength => Text.Length > 0 && Text[0] == '\uFEFF' ? 3 : 0;

    private SourceText(byte[] bytes, string text, string name)
    {
        this.bytes = bytes;
        Text = text;
        Name = name;
        lineStarts = new(FindLineStarts);
    }

    public static SourceText FromUtf8(ReadOnlySpan<byte> input, string name = "<source>")
    {
        var owned = input.ToArray();
        try
        {
            return new SourceText(owned, StrictUtf8.GetString(owned), name);
        }
        catch (DecoderFallbackException error)
        {
            var offset = error.Index;
            var prefix = StrictUtf8.GetString(owned.AsSpan(0, offset));
            var partial = new SourceText(owned[..offset], prefix, name);
            var column = partial.GetPosition(offset);
            throw new SourceException(new("E_UTF8", "Invalid UTF-8 sequence.", name,
                new(column, column with { ByteOffset = offset + (error.BytesUnknown?.Length ?? 1) })));
        }
    }

    public string GetText(SourceSpan span) =>
        StrictUtf8.GetString(bytes.AsSpan(span.Start.ByteOffset, span.ByteLength));

    internal bool IsHorizontalTrivia(int start, int end)
    {
        foreach (var value in bytes.AsSpan(start, end - start))
            if (value is not ((byte)' ' or (byte)'\t'))
                return false;
        return true;
    }

    /// <summary>Resolves a scalar boundary in the original input. A CRLF is a single newline.</summary>
    public SourcePosition GetPosition(int byteOffset) => GetPosition(byteOffset, null, false);

    internal SourcePosition GetVerifiedMetadataPosition(int byteOffset, Action<int> chargeLength, bool chargeIndex)
    {
        if (byteOffset > 0 && byteOffset < bytes.Length &&
            bytes[byteOffset - 1] == (byte)'\r' && bytes[byteOffset] == (byte)'\n')
            throw new ArgumentException("Offset is inside a CRLF newline.", nameof(byteOffset));
        return GetPosition(byteOffset, chargeLength, chargeIndex);
    }

    private SourcePosition GetPosition(int byteOffset, Action<int>? chargeLength, bool chargeIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(byteOffset);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(byteOffset, bytes.Length);
        if (chargeIndex)
            chargeLength!(bytes.Length);
        if (byteOffset < BomLength)
        {
            if (byteOffset != 0)
                throw new ArgumentException("Offset must be at a UTF-8 scalar boundary.", nameof(byteOffset));
            return new(byteOffset, 1, 1);
        }
        if (byteOffset < bytes.Length && (bytes[byteOffset] & 0xc0) == 0x80)
            throw new ArgumentException("Offset must be at a UTF-8 scalar boundary.", nameof(byteOffset));

        var starts = lineStarts.Value;
        chargeLength?.Invoke(1 + BitOperations.Log2((uint)starts.Length));
        var line = starts.BinarySearch(byteOffset);
        if (line < 0)
            line = ~line - 1;
        int offset = starts[line], column = 1;
        chargeLength?.Invoke(byteOffset - offset);
        while (offset < byteOffset && bytes[offset] != '\r' && bytes[offset] != '\n')
        {
            if (Rune.DecodeFromUtf8(bytes.AsSpan(offset), out _, out var consumed) != OperationStatus.Done)
                throw new InvalidOperationException("SourceText contains invalid UTF-8.");
            offset += consumed;
            column++;
        }
        return new(byteOffset, line + 1, column);
    }

    private ImmutableArray<int> FindLineStarts()
    {
        var starts = ImmutableArray.CreateBuilder<int>();
        starts.Add(BomLength);
        for (var i = BomLength; i < bytes.Length; i++)
        {
            if (bytes[i] == '\r' && i + 1 < bytes.Length && bytes[i + 1] == '\n')
                i++;
            if (bytes[i] is (byte)'\r' or (byte)'\n')
                starts.Add(i + 1);
        }
        return starts.ToImmutable();
    }
}
