using System.Text;
using Nopen.Compiler.Emission;
using Nopen.Compiler.Binding;
using Nopen.Compiler.Declarations;
using Nopen.Compiler.Syntax;

namespace Nopen.Compiler;

// Only rewrite role surfaces whose selected operations can be compared
// without losing exact binding/capture/selection evidence. All other source
// bytes (including literal contents, comments, BOM and line endings) survive.
internal static class SourceFormatter
{
    private readonly record struct Edit(int Start,int End,string Replacement);
    private static readonly UTF8Encoding Utf8 = new(false,true);

    internal static byte[] Format(byte[] original, SourceText source, V6BindingResult bound,
        V6DeclarationInput project, CompilationProviders providers, ModuleAssembly? assembly, bool canonicalRoles = false)
    {
        if (!Comparable(bound)) return original;
        int entry = assembly?.EntryStart ?? 0;
        int delta = (assembly?.EntryBom ?? 0) - entry;
        var edits = new HashSet<Edit>();
        foreach(var operation in bound.Operations)
        {
            var n=operation.Value;
            if(n.OperatorSpan is not { } role || n.IsSelfReference || n.WholePathRole) continue;
            SourceSpan name;
            if(n.Kind is (V6BoundKind.Reference or V6BoundKind.Read) && n.Placement is not null &&
                n.TerminalNameSpan is { } simple && n.Children.Count==0)
                name=simple;
            else if(canonicalRoles && n.Kind==V6BoundKind.Parameter && !n.Borrowed &&
                n.Requested is (V6Rights.Read or V6Rights.Configure) &&
                ParameterName(source,n,role) is { } parameter)
                name=parameter;
            else if(canonicalRoles && n.Placement is not null && n.TerminalNameSpan is { } terminal &&
                n.OperandSpan is { } selected && n.SelectorSpan is { } selector &&
                selected.Start==terminal.Start && selector.End==selected.End &&
                terminal.End.ByteOffset<=selector.Start.ByteOffset)
                name=selected;
            else continue;
            if(name.Start.Line!=role.Start.Line || name.End.Line!=role.End.Line)
                continue;
            var start=Math.Min(name.Start.ByteOffset,role.Start.ByteOffset);
            var end=Math.Max(name.End.ByteOffset,role.End.ByteOffset);
            if(start<entry)continue;
            var left=name.Start.ByteOffset<role.Start.ByteOffset?name:role;
            var right=name.Start.ByteOffset<role.Start.ByteOffset?role:name;
            if(left.End.ByteOffset>right.Start.ByteOffset)continue;
            if(left.End.ByteOffset!=right.Start.ByteOffset&&
                !source.IsHorizontalTrivia(left.End.ByteOffset,right.Start.ByteOffset))continue;
            string rawName=source.GetText(name),rawRole=source.GetText(role);
            if(rawName.Contains('.')||rawName.Contains('\r')||rawName.Contains('\n'))continue;
            string key;
            try{key=V6SyntaxContext.CanonicalSpelling(rawRole);}
            catch(ArgumentException){continue;}
            if(!SourceCategories.Operators.Any(group=>group.Words.Contains(key,StringComparer.Ordinal)))continue;
            string replacement=rawName+" "+rawRole;
            if(!original.AsSpan(start+delta,end-start).SequenceEqual(Utf8.GetBytes(replacement)))
                edits.Add(new(start+delta,end+delta,replacement));
        }
        if(edits.Count==0||edits.Count>1024)return original;
        var ordered=edits.OrderBy(e=>e.Start).ThenBy(e=>e.End).ToArray();
        using var output=new MemoryStream(original.Length);
        int position=0;
        foreach(var edit in ordered)
        {
            if(edit.Start<position)return original;
            output.Write(original.AsSpan(position,edit.Start-position));
            output.Write(Utf8.GetBytes(edit.Replacement));
            position=edit.End;
        }
        output.Write(original.AsSpan(position));
        var candidate=output.ToArray();
        // Only the explicitly named entry goes to stdout. Rebind in its
        // original module so part-local spellings and captures stay in scope.
        byte[] combined=candidate;
        if (assembly is not null)
        {
            int bom=assembly.EntryBom;
            combined=new byte[checked(entry+candidate.Length-bom)];
            source.Utf8Bytes[..entry].CopyTo(combined);
            candidate.AsSpan(bom).CopyTo(combined.AsSpan(entry));
        }
        var rewritten=SourceText.FromUtf8(combined,source.Name);
        var reparsed=V6Binder.BindCompilation(rewritten,project,providers.Hosts);
        if (!Comparable(reparsed) || !Equivalent(bound,reparsed)) return original;
        try
        {
            var left=AppLowering.Lower(bound,Lexer.Lex(source,SourceDialect.V60),providers.Imports);
            var right=AppLowering.Lower(reparsed,Lexer.Lex(rewritten,SourceDialect.V60),providers.Imports);
            return SameCode(left,right) ? candidate : original;
        }
        catch (EmissionException) { return original; }
    }

    // The selected parameter node already carries its exact role span.
    // Recover only the adjacent literal Parametre name; no name resolution or
    // role inference is performed here. Preserve the ordinal and its trivia.
    private static SourceSpan? ParameterName(SourceText source,V6BoundNode node,SourceSpan role)
    {
        if(node.Ordinal is null || node.Span.Start.Line!=node.Span.End.Line ||
            role.Start.ByteOffset<node.Span.Start.ByteOffset || role.End.ByteOffset>node.Span.End.ByteOffset)
            return null;
        var bytes=source.Utf8Bytes;
        int start=node.Span.Start.ByteOffset,end=node.Span.End.ByteOffset;
        int dot=bytes[start..role.Start.ByteOffset].IndexOf((byte)'.');
        if(dot<0) return null;
        int after=start+dot+1;
        while(after<role.Start.ByteOffset && bytes[after] is (byte)' ' or (byte)'\t')after++;
        int nameStart,nameEnd;
        if(after<role.Start.ByteOffset)
        {
            nameStart=after;nameEnd=role.Start.ByteOffset;
            while(nameEnd>nameStart && bytes[nameEnd-1] is (byte)' ' or (byte)'\t')nameEnd--;
            if(role.End.ByteOffset!=end)return null;
        }
        else
        {
            nameStart=role.End.ByteOffset;nameEnd=end;
            while(nameStart<nameEnd && bytes[nameStart] is (byte)' ' or (byte)'\t')nameStart++;
        }
        if(nameStart>=nameEnd)return null;
        var span=new SourceSpan(source.GetPosition(nameStart),source.GetPosition(nameEnd));
        try{return V6SyntaxContext.CanonicalSpelling(source.GetText(span))=="parametre"?span:null;}
        catch(ArgumentException){return null;}
    }

    // Formatting never publishes an unproven rewrite. Compare every executable
    // operand, including closure layout and linked signature keys. Only source
    // offsets and the source length may change as whitespace moves.
    private static bool SameCode(AppIr a, AppIr b)
    {
        if (a.Entry!=b.Entry || a.Functions.Count!=b.Functions.Count ||
            !a.Imports.SequenceEqual(b.Imports) || !a.Exports.SequenceEqual(b.Exports)) return false;
        for (int i=0;i<a.Functions.Count;i++)
        {
            var f=a.Functions[i]; var g=b.Functions[i];
            if (f.Name!=g.Name || f.Signature.Key!=g.Signature.Key || f.LocalCount!=g.LocalCount ||
                f.Flags!=g.Flags || f.Parent!=g.Parent || f.CaptureSite!=g.CaptureSite ||
                f.MaxStack!=g.MaxStack || f.Code.Count!=g.Code.Count) return false;
            for (int j=0;j<f.Code.Count;j++)
            {
                var x=f.Code[j]; var y=g.Code[j];
                if (x.Signature?.Key!=y.Signature?.Key ||
                    (x with {Span=y.Span,Signature=y.Signature})!=y) return false;
            }
        }
        return true;
    }

    private static bool Comparable(V6BindingResult result) =>
        result.Root is not null && result.Diagnostics.Count==0 &&
        result.Operations.All(o=>!o.Value.Borrowed && o.Value.Kind!=V6BoundKind.SelfBind &&
            o.EvaluatedBindings.All(b=>b.Source is null && b.SourceCeilings is null && b.BorrowFrame is null) &&
            o.Permission?.SourceCeilings is null);

    private static bool Equivalent(V6BindingResult a,V6BindingResult b)
    {
        if(a.Operations.Count!=b.Operations.Count||a.Obligations.Count!=b.Obligations.Count)return false;
        for(int i=0;i<a.Operations.Count;i++)
        {
            var x=a.Operations[i];var y=b.Operations[i];var n=x.Value;var m=y.Value;
            if (x.Selection is { } sx)
            {
                if (y.Selection is not { } sy || sx.BaseId!=sy.BaseId ||
                    sx.RevalidateLiveGeneration!=sy.RevalidateLiveGeneration ||
                    !sx.AxisIds.SequenceEqual(sy.AxisIds)) return false;
            }
            else if (y.Selection is not null) return false;
            if(n.Ordinal!=m.Ordinal || n.Call?.SignatureId!=m.Call?.SignatureId ||
                !Route(n.Call?.Callable,m.Call?.Callable) || x.Id!=y.Id||x.Execution!=y.Execution||x.PersistentOperandId!=y.PersistentOperandId||
                !x.Inputs.SequenceEqual(y.Inputs)||n.Kind!=m.Kind||n.Operator!=m.Operator||
                n.Value.Kind!=m.Value.Kind||!Equals(n.Value.Constant,m.Value.Constant)||
                n.Requested!=m.Requested||n.Required!=m.Required||n.AuthorityMask!=m.AuthorityMask||
                n.ListCount!=m.ListCount||n.ScalarOnly!=m.ScalarOnly||n.EvaluatedReferenceInput!=m.EvaluatedReferenceInput||
                !Route(n.Route,m.Route)||!Route(n.LocatorRoute,m.LocatorRoute)||
                n.Bind?.IsAlias!=m.Bind?.IsAlias||!Route(n.Bind?.Target,m.Bind?.Target)||
                !Route(n.Bind?.Source,m.Bind?.Source)||!Request(x.Permission,y.Permission)||
                n.CarrierProof.Safety!=m.CarrierProof.Safety||!Route(n.CarrierProof.Route,m.CarrierProof.Route)||
                x.EvaluatedBindings.Count!=y.EvaluatedBindings.Count)
                return false;
            for(int j=0;j<x.EvaluatedBindings.Count;j++)
            {
                var l=x.EvaluatedBindings[j];var r=y.EvaluatedBindings[j];
                if(l.RootInvocationOperationId!=r.RootInvocationOperationId||l.InvocationOperationId!=r.InvocationOperationId||
                    l.OperandId!=r.OperandId||l.StorageEntityId!=r.StorageEntityId||
                    (l.StorageVersion==0)!=(r.StorageVersion==0)||l.AuthorityMask!=r.AuthorityMask||
                    l.RequiresRuntimeBinding!=r.RequiresRuntimeBinding)return false;
            }
        }
        for(int i=0;i<a.Obligations.Count;i++)
        {
            var x=a.Obligations[i];var y=b.Obligations[i];
            if(x.OperationId!=y.OperationId||x.Effective!=y.Effective||x.RuntimeChecks!=y.RuntimeChecks||
                x.RequiresRuntimeValidation!=y.RequiresRuntimeValidation||!Request(x.Request,y.Request))return false;
        }
        var left=a.Declarations?.Scopes;var right=b.Declarations?.Scopes;
        if(left is null||right is null||left.Count!=right.Count)return false;
        for(int i=0;i<left.Count;i++)
        {
            var x=left[i];var y=right[i];
            if(x.ScopeId!=y.ScopeId||x.ParentScopeId!=y.ParentScopeId||x.OwnerSymbolId!=y.OwnerSymbolId||
                x.Symbols.Count!=y.Symbols.Count)return false;
            for(int j=0;j<x.Symbols.Count;j++)
            {
                var l=x.Symbols[j];var r=y.Symbols[j];
                if(l.SymbolId!=r.SymbolId||l.EntityId!=r.EntityId||l.Kind!=r.Kind||
                    l.CanonicalName!=r.CanonicalName||!l.Path.SequenceEqual(r.Path))return false;
            }
        }
        return true;
    }

    private static bool Route(V6Route? a,V6Route? b) =>
        a is null||b is null?a is null&&b is null:
        a.ScopeId==b.ScopeId&&a.SymbolId==b.SymbolId&&a.EntityId==b.EntityId&&a.Path.SequenceEqual(b.Path);

    private static bool Request(V6PermissionRequest? a,V6PermissionRequest? b) =>
        a is null||b is null?a is null&&b is null:
        Route(a.Route,b.Route)&&a.Requested==b.Requested&&a.Required==b.Required&&
        a.AuthorityMask==b.AuthorityMask&&a.Borrowed==b.Borrowed&&a.ReceiverRebind==b.ReceiverRebind&&
        a.Tuple is null&&b.Tuple is null&&a.SourceCeilings is null&&b.SourceCeilings is null;
}
