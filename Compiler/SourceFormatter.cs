using System.Text;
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
        V6DeclarationInput project, IReadOnlyList<V6HostBinding> hosts)
    {
        if (!Simple(bound)) return original;
        var edits = new HashSet<Edit>();
        foreach(var operation in bound.Operations)
        {
            var n=operation.Value;
            if(n.Kind is not(V6BoundKind.Reference or V6BoundKind.Read) || n.Placement is null ||
                n.TerminalNameSpan is not { } name || n.OperatorSpan is not { } role ||
                n.IsSelfReference || n.WholePathRole || n.Children.Count!=0 ||
                name.Start.Line!=role.Start.Line || name.End.Line!=role.End.Line)
                continue;
            var start=Math.Min(name.Start.ByteOffset,role.Start.ByteOffset);
            var end=Math.Max(name.End.ByteOffset,role.End.ByteOffset);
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
            if(!original.AsSpan(start,end-start).SequenceEqual(Utf8.GetBytes(replacement)))
                edits.Add(new(start,end,replacement));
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
        var reparsed=V6Binder.BindCompilation(SourceText.FromUtf8(candidate,source.Name),project,hosts);
        return Simple(reparsed)&&Equivalent(bound,reparsed)?candidate:original;
    }

    private static bool Simple(V6BindingResult result) =>
        result.Root is not null && result.Diagnostics.Count==0 && result.Callables.Count==0 &&
        result.Invocations.Count==0 && result.EscapeObligations.Count==0 &&
        result.Operations.All(o=>o.Selection is null && !o.Value.Borrowed &&
            o.Value.Kind is not(V6BoundKind.Call or V6BoundKind.Body or
                V6BoundKind.Parameter or V6BoundKind.SelfBind) &&
            (o.Value.Kind != V6BoundKind.Declaration ||
                o.Value.DeclaredSignatures is null && o.Value.Children.Count == 0) &&
            o.Value.Value.Items is null &&
            (o.Value.Value.Constant is null or long or double or byte or string) &&
            o.EvaluatedBindings.All(b=>b.Source is null && b.SourceCeilings is null && b.BorrowFrame is null) &&
            o.Permission?.SourceCeilings is null);

    private static bool Equivalent(V6BindingResult a,V6BindingResult b)
    {
        if(a.Operations.Count!=b.Operations.Count||a.Obligations.Count!=b.Obligations.Count)return false;
        for(int i=0;i<a.Operations.Count;i++)
        {
            var x=a.Operations[i];var y=b.Operations[i];var n=x.Value;var m=y.Value;
            if(x.Id!=y.Id||x.Execution!=y.Execution||x.PersistentOperandId!=y.PersistentOperandId||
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
