using System.Diagnostics;
using System.Text;
using Nopen.Compiler.Binding;
using Nopen.Compiler.Declarations;
using Nopen.Compiler.Syntax;

internal static class BinderR2Measurements
{
    internal static void Run(Func<V6BindingResult, object?>? projection = null)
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
        if (projection is not null)
        {
            foreach (var count in new[]{16,32,64})
                Probe("selector-projection",count,"A"+string.Concat(Enumerable.Repeat("_1_",count))+" tut.",
                    new(project with {Imports=[new("A",V6DeclarationKind.Object,"array",[],
                        V6DeclarationLocation.Package("scale/array"))]},[],[]),projection);
            foreach (var count in new[]{16,64})
            {
                Probe("alias-loop",count,
                    string.Concat(Enumerable.Repeat("X: 7. Y: X. X: 2. Y+1 tut. ",count))+"tekrarla.",input);
                Probe("capture-calls",count,
                    "oluştur |F|: Tam Sayı { X in tut. } "+
                    string.Concat(Enumerable.Repeat("X: 7. (1)u F. ",count)),input);
            }
            foreach (var count in new[]{4,8,16})
            {
                var imports = new V6ImportSurface[]
                {
                    new("Konsol",V6DeclarationKind.Object,"console",[],V6DeclarationLocation.Package("scale/console")),
                    new("F",V6DeclarationKind.Callable,"function",[],V6DeclarationLocation.Package("scale/function")),
                    new("Ekranın",V6DeclarationKind.Object,"number",[],V6DeclarationLocation.Package("scale/number")),
                    new("inEkran",V6DeclarationKind.Object,"text",[],V6DeclarationLocation.Package("scale/text")),
                };
                var slots = Enumerable.Repeat(new V6ManifestParameter(V6ArgumentMode.Value,V6ValueKind.Int,V6Rights.Read),count).ToArray();
                var signature = new V6ManifestSignature("f",V6CallConvention.External,
                    new(V6ArgumentMode.Ref,V6ValueKind.Reference,V6Rights.Transfer,"Konsol"),null,slots);
                var binding = new V6BindingInput(project with {Imports=imports},[],[])
                {
                    Hosts = [
                        new(["Konsol"],"console",new(V6ValueKind.List),"Konsol",[]),
                        new(["F"],"function",new(V6ValueKind.Command),null,[signature]),
                        new(["Ekranın"],"number",new(V6ValueKind.Int,4L),null,[]),
                        new(["inEkran"],"text",new(V6ValueKind.Text,"s"),null,[])
                    ]
                };
                Probe("slots",count,"Konsol a "+string.Join(", ",Enumerable.Repeat("inEkranın",count))+" F.",binding,
                    reportFailure:true);
            }
        }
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

    private static void Probe(string family,int size,string text,V6BindingInput input,
        Func<V6BindingResult,object?>? projection = null,bool reportFailure = false)
    {
        var source=SourceText.FromUtf8(Encoding.UTF8.GetBytes(text),"scale.ns");
        for(var i=0;i<3;i++)
        {
            var warmup=V6Binder.Bind(source,input);
            _=projection?.Invoke(warmup);
        }
        var elapsed = new double[7];
        var bytes = new long[7];
        int units=0;
        string status="OK";
        for(var i=0;i<elapsed.Length;i++)
        {
            var start = Stopwatch.GetTimestamp();
            var before=GC.GetAllocatedBytesForCurrentThread();
            var result=V6Binder.Bind(source,input);
            _=projection?.Invoke(result);
            bytes[i]=GC.GetAllocatedBytesForCurrentThread()-before;
            elapsed[i]=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (result.Root is null)
            {
                status=result.Diagnostics.FirstOrDefault()?.Code ?? "NO_GRAPH";
                if (!reportFailure)
                    throw new InvalidOperationException($"{family}/{size}: {result.Diagnostics.FirstOrDefault()}");
            }
            units=result.WorkUnits;
        }
        Array.Sort(elapsed);
        Array.Sort(bytes);
        Console.WriteLine(FormattableString.Invariant(
            $"{family}\t{size}\t{units}\t{elapsed[3]:F2}\t{elapsed[0]:F2}\t{elapsed[^1]:F2}\t{bytes[3]}\t{status}"));
    }
}
