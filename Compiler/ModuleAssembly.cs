using Nopen.Compiler.Binding;
using Nopen.Compiler.Declarations;
using Nopen.Compiler.Emission;
using Nopen.Compiler.Syntax;

namespace Nopen.Compiler;

// An explicit compiler input assembly, NOT a manifest schema or a rule for
// combining independent executable root loops. Parts may contain declarations
// only; the named entry remains the only executable root.
internal sealed class ModuleAssembly
{
    private sealed record Piece(SourceText Original, int Start, int End, int Bom, int Line);
    private readonly Piece[] pieces;
    internal SourceText Source { get; }
    internal IReadOnlyList<SourceText> Originals { get; }

    internal int EntryStart => pieces[^1].Start;
    internal int EntryBom => pieces[^1].Bom;

    private ModuleAssembly(SourceText source, Piece[] pieces)
    {
        Source = source;
        this.pieces = pieces;
        Originals = pieces.Select(p => p.Original).ToArray();
    }

    internal static ModuleAssembly Create(IReadOnlyList<string> parts, string entry, SourceText entrySource,
        V6DeclarationInput project)
    {
        var paths = parts.Append(entry).ToArray();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var originals = new List<SourceText>();
        var ranges = new List<(int Start, int End, int Bom)>();
        var aliases = ProjectTerminalAliases.Context(project);
        using var buffer = new MemoryStream();
        for (int i = 0; i < paths.Length; i++)
        {
            string name = Path.GetFileName(paths[i]);
            if (!names.Add(name))
                throw new ModulePartUsageException("Source display names must be unique within a module: " + name);
            SourceText original;
            V6ProgramSyntax syntax;
            string stage = "source";
            try
            {
                original = i == parts.Count ? entrySource : SourceText.FromUtf8(File.ReadAllBytes(paths[i]), name);
                stage = "token";
                var tokens = Lexer.Lex(original, SourceDialect.V60);
                stage = "parser";
                syntax = V6Parser.Parse(tokens, aliases);
            }
            catch (SourceException e)
            {
                var d = e.Diagnostic;
                throw new ModulePartDiagnosticException(new(stage, d.Code, d.Message,
                    V6DeclarationLocation.Source(d.SourceName, d.Span), []));
            }
            if (i < parts.Count && HasRootStatement(syntax.Root))
                throw new ModulePartUsageException("A --part input must contain declarations only: " + name);
            int bom = original.BomLength;
            // Each input was independently decoded and parsed. A newline
            // separates adjacent files even if the first ends in a comment.
            // Strip only the BOM at the beginning of each original file.
            if (i != 0) buffer.WriteByte((byte)'\n');
            int start = checked((int)buffer.Position);
            if (buffer.Position + original.ByteLength - bom > int.MaxValue)
                throw new ModulePartUsageException("Combined module is too large.");
            buffer.Write(original.Utf8Bytes[bom..]);
            originals.Add(original);
            ranges.Add((start, checked((int)buffer.Position), bom));
        }
        var merged = SourceText.FromUtf8(buffer.ToArray(), "module:" + project.ModuleId);
        var pieces = ranges.Select((r,i) => new Piece(originals[i],r.Start,r.End,r.Bom,
            merged.GetPosition(r.Start).Line)).ToArray();
        return new(merged, pieces);
    }

    private static bool HasRootStatement(V6SyntaxCandidate root)
    {
        var pending = new Stack<V6SyntaxCandidate>();
        var seen = new HashSet<V6SyntaxCandidate>(ReferenceEqualityComparer.Instance);
        pending.Push(root);
        while (pending.TryPop(out var node))
        {
            if (!seen.Add(node)) continue;
            if (node.Category == "statement") return true;
            // Do not descend into declarations or their callable bodies.
            if (node != root && !node.Category.StartsWith('@')) continue;
            foreach (var family in node.Alternatives)
                foreach (var child in family) pending.Push(child);
        }
        return false;
    }

    private int Find(SourceSpan span)
    {
        int low = 0, high = pieces.Length - 1;
        while (low <= high)
        {
            int mid = low + (high - low) / 2;
            var p = pieces[mid];
            if (span.Start.ByteOffset < p.Start) high = mid - 1;
            else if (span.Start.ByteOffset > p.End) low = mid + 1;
            else return span.End.ByteOffset <= p.End ? mid : -1;
        }
        return -1;
    }
    private SourceSpan OriginalSpan(int index, SourceSpan span)
    {
        var p = pieces[index];
        SourcePosition Position(SourcePosition pos)
        {
            int offset = checked(pos.ByteOffset - p.Start + p.Bom);
            // Original EOF and CRLF boundaries must retain original coordinates.
            if (offset == p.Original.ByteLength) return p.Original.GetPosition(offset);
            return new(offset, pos.Line - p.Line + 1, pos.Column);
        }
        return new(Position(span.Start), Position(span.End));
    }

    internal V6DeclarationLocation Location(V6DeclarationLocation location)
    {
        if (location.SourceId != Source.Name || location.Span is not { } span) return location;
        int index = Find(span);
        // A whole-module aggregate has no single original source interval.
        // Do not fabricate a cross-file source span.
        return index < 0 ? V6DeclarationLocation.Package(Source.Name)
            : V6DeclarationLocation.Source(pieces[index].Original.Name, OriginalSpan(index, span));
    }

    internal V6BindingDiagnostic Diagnostic(V6BindingDiagnostic d) => d with
    {
        Location = Location(d.Location),
        Related = d.Related.Select(r => r with { Location = Location(r.Location) }).ToArray()
    };

    internal AppIr Relocate(AppIr program)
    {
        if (program.Sources.Count != 1 || program.Sources[0].Name != Source.Name ||
            program.Sources[0].ByteLength != Source.ByteLength)
            throw new InvalidOperationException("Module source inventory mismatch.");
        foreach (var function in program.Functions)
            for (int i = 0; i < function.Code.Count; i++)
            {
                var instruction = function.Code[i];
                int index = Find(instruction.Span);
                if (index < 0 || instruction.Source != 0)
                    throw new EmissionException("E_EMIT_UNSUPPORTED",
                        "Instruction has no single original source span.", instruction.Span);
                function.Code[i] = instruction with { Source = index, Span = OriginalSpan(index, instruction.Span) };
            }
        var result = program with { Sources = Originals.Select(s => new IrSource(s.Name,s.ByteLength)).ToArray() };
        IrVerifier.Verify(result);
        return result;
    }
}

internal sealed class ModulePartUsageException(string message) : Exception(message);
internal sealed class ModulePartDiagnosticException(V6BindingDiagnostic diagnostic) : Exception(diagnostic.Message)
{
    internal V6BindingDiagnostic Diagnostic { get; } = diagnostic;
}
