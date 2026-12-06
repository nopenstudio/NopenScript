using System.Diagnostics;
using System.Text;
using Nopen.Compiler.Binding;
using Nopen.Compiler.Declarations;
using Nopen.Compiler.Syntax;

internal static class BinderR2Measurements
{
    internal static void Run()
    {
        var project = new V6DeclarationInput("scale",false,[],[]);
        var input = new V6BindingInput(project,[],[]);
        foreach (var count in new[]{125,250,500,1000,2000})
            Probe("flat",count,string.Concat(Enumerable.Repeat("1+2 tut. ",count)),input);
        foreach (var count in new[]{256,512,1024})
            Probe("text",count,string.Join('+',Enumerable.Repeat("\"" + new string('x',64) + "\"",count))+" tut.",input);
        foreach (var count in new[]{16,32,64})
            Probe("selectors",count,"A"+string.Concat(Enumerable.Repeat("_1_",count))+" tut.",
                new(project with {Imports=[new("A", V6DeclarationKind.Object,"array",[],
                    V6DeclarationLocation.Package("scale/array"))]},[],[]));
        foreach (var count in new[]{64,128,256})
        {
            var signatures = Enumerable.Range(0,count).Select(index => new V6ManifestSignature(
                "signature-"+index,V6CallConvention.Ordinary,null,null,
                [new(V6ArgumentMode.Ref,V6ValueKind.Reference,V6Rights.Access,"Nominal"+index,"scale")])).ToArray();
            Probe("manifest",count,string.Concat(Enumerable.Repeat("1 tut. ",32)),new(project with {Imports=[new("F",V6DeclarationKind.Callable,"function",[],
                V6DeclarationLocation.Package("scale/function"))]},[],[])
            {
                Hosts=[new(["F"],"function",new(V6ValueKind.Command),null,signatures)],
            });
        }
    }

    private static void Probe(string family,int size,string text,V6BindingInput input)
    {
        var source=SourceText.FromUtf8(Encoding.UTF8.GetBytes(text),"scale.ns");
        for(var i=0;i<3;i++) _=V6Binder.Bind(source,input);
        var elapsed = new double[7];
        var bytes = new long[7];
        int units=0;
        for(var i=0;i<elapsed.Length;i++)
        {
            var start = Stopwatch.GetTimestamp();
            var before=GC.GetAllocatedBytesForCurrentThread();
            var result=V6Binder.Bind(source,input);
            bytes[i]=GC.GetAllocatedBytesForCurrentThread()-before;
            elapsed[i]=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (result.Root is null)
                throw new InvalidOperationException($"{family}/{size}: {result.Diagnostics.FirstOrDefault()}");
            units=result.WorkUnits;
        }
        Array.Sort(elapsed);
        Array.Sort(bytes);
        Console.WriteLine(FormattableString.Invariant(
            $"{family}\t{size}\t{units}\t{elapsed[3]:F2}\t{elapsed[0]:F2}\t{elapsed[^1]:F2}\t{bytes[3]}"));
    }
}
