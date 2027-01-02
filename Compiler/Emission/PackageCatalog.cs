using System.Buffers.Binary;
using System.Text;
using Nopen.Compiler.Syntax;
using Nopen.Compiler.V07;

namespace Nopen.Compiler.Emission;

internal sealed class PackageException(string code, string path, string message, long? offset = null) : Exception(message)
{
    internal string Code { get; } = code;
    internal string PackagePath { get; } = path;
    internal long? Offset { get; } = offset;
    internal string Stage => Code == "E_LINK" ? "link" : Code == "E_VERIFY" ? "verify" : "format";
}
internal sealed record ProviderDefinition(string SourceName, SourceSpan Span);

internal sealed record ProviderCatalog(uint Kind, string Module, string Path,
    IReadOnlyDictionary<string, IrSignature> Exports, IReadOnlyList<IrImport> Imports,
    IReadOnlyDictionary<string, ProviderDefinition>? Definitions = null,
    LibraryTemplateSource? TemplateSource = null);

// Offline, explicit package inputs only. This reader never loads a native
// library, executes CODE, discovers paths, or asserts a Runtime grant.
internal static class PackageCatalog
{
    private const int MaxFile = 256 * 1024 * 1024;
    private const int MaxRecords = 16_777_216;
    private const int MaxString = 16 * 1024 * 1024;
    private const uint None = uint.MaxValue;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private static readonly int[] Strides = [0,16,0,16,24,40,16,8,32,24,8,12,16,0];
    private readonly record struct Section(int Start, int Length, int Count, int Stride)
    {
        internal int End => Start + Length;
        internal int At(int index) => Start + index * Stride;
    }

    internal static ProviderCatalog ReadLibrary(string path) => new Wire(path).Read();

    internal static byte[] ReadFile(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length < 0 || stream.Length > MaxFile)
            throw new PackageException("E_FORMAT", path, "Package exceeds ABI file size limit.");
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1)
            throw new PackageException("E_FORMAT", path, "Package size changed while reading.");
        return bytes;
    }

    internal static bool IsCanonicalName(string name, bool qualified = false)
    {
        try
        {
            if (name.Length == 0 || name.Contains('\0') ||
                (!qualified && name.Contains('.')) ||
                CanonicalNames.CanonicalSpelling(name) != name)
                return false;
            // Canonical spelling already validates each pinned-Unicode word.
            // Keep compound identifiers written before the contextual keyword özel.
            foreach (var dotPart in qualified ? name.Split('.') : [name])
            {
                if (dotPart.Length == 0) return false;
                foreach (var word in dotPart.Split(' '))
                {
                    if (word.Length == 0 || (V07Lexer.IsCoreKeyword(word) &&
                        (word != "özel" || !dotPart.Contains(' '))))
                        return false;
                }
            }
            return true;
        }
        catch (ArgumentException) { return false; }
    }

    private sealed class Wire(string path)
    {
        private readonly byte[] bytes = ReadFile(path);
        private readonly Section[] sections = new Section[14];
        private int sectionCount;
        private string[] strings = [];
        private IrType[] types = [];
        private byte[] constantTags = [];
        private IrParameter[] parameters = [];
        private IrSignature[] signatures = [];
        private readonly Dictionary<uint, bool> nameCache = [];
        private PackageException Format(string message, int at = 0) => new("E_FORMAT", path, message, at);
        private PackageException VerifyError(string message, int at = 0) => new("E_VERIFY", path, message, at);
        private uint U(int at) => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at,4));
        private ulong U64(int at) => BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(at,8));
        private ushort U16(int at) => BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(at,2));
        private int Index(uint index, int count, int at)
        {
            if (index >= count) throw Format("Record index is out of range.", at);
            return (int)index;
        }
        private int Int(uint value, int at)
        {
            if (value > int.MaxValue) throw Format("Record integer exceeds supported ABI bounds.", at);
            return (int)value;
        }
        private string Str(uint id, int at) => strings[Index(id, strings.Length, at)];
        private string Name(uint id, int at)
        {
            string value = Str(id, at);
            if (!nameCache.TryGetValue(id, out var valid))
                nameCache.Add(id, valid = IsCanonicalName(value));
            if (!valid) throw Format("Noncanonical identifier record.", at);
            return value;
        }
        private IrType Type(uint id, int at) => types[Index(id, types.Length, at)];
        private IrParameter Param(uint id, int at) => parameters[Index(id, parameters.Length, at)];
        private IrSignature Sig(uint id, int at) => signatures[Index(id, signatures.Length, at)];
        private void Zero(int at)
        {
            if (U(at) != 0) throw Format("Reserved field must be zero.", at);
        }
        private void Need(int at, long count, int end)
        {
            if (count < 0 || at < 0 || at > end || count > end - at)
                throw Format("Truncated record.", at);
        }
        private void Header()
        {
            if (bytes.Length < 464 || !bytes.AsSpan(0,4).SequenceEqual("NNBL"u8) ||
                U16(4) != 1 || U16(6) is not (1 or 2) || U(8) != 48 ||
                U64(16) != (ulong)bytes.Length || U(24) != None || U64(32) != 48 ||
                U(40) != 0 || U(44) != 0)
                throw Format("Invalid library header.");
            sectionCount = U16(6) == 1 ? 13 : 14;
            int end = 48 + sectionCount * 32;
            if (U(12) != sectionCount || end > bytes.Length)
                throw Format("Invalid library section directory.", 12);
            for (var i = 0; i < sectionCount; i++)
            {
                int p = 48 + i * 32, stride = Strides[i];
                uint count = U(p + 4);
                ulong start = U64(p + 8), length = U64(p + 16);
                int aligned = (end + 7) & ~7;
                if (U16(p) != i + 1 || U16(p + 2) != 0 || count > MaxRecords ||
                    start != (ulong)aligned || start > (ulong)bytes.Length ||
                    length > (ulong)bytes.Length - start || U(p + 24) != stride ||
                    U(p + 28) != 0 || stride != 0 && length != (ulong)count * (uint)stride ||
                    count == 0 && length != 0 || count != 0 && length == 0)
                    throw Format("Invalid canonical section directory.", p);
                for (int pad = end; pad < aligned; pad++)
                    if (bytes[pad] != 0) throw Format("Nonzero alignment padding.", pad);
                sections[i] = new((int)start, (int)length, (int)count, stride);
                end = sections[i].End;
            }
            if (end != bytes.Length) throw Format("Unexpected trailing package bytes.", end);
        }
        private void ReadStrings()
        {
            var s = sections[0];
            if ((long)s.Count * 4 > s.Length) throw Format("Invalid STR count.", s.Start);
            strings = new string[s.Count];
            int at = s.Start, prior = 0, priorLength = 0;
            for (int i = 0; i < strings.Length; i++)
            {
                Need(at,4,s.End); int length = Int(U(at),at); at += 4;
                if (length > MaxString) throw Format("String exceeds ABI limit.", at);
                Need(at,length,s.End);
                if (i > 0 && bytes.AsSpan(prior,priorLength).SequenceCompareTo(bytes.AsSpan(at,length)) >= 0)
                    throw Format("STR must be bytewise unique and sorted.", at);
                try { strings[i] = Utf8.GetString(bytes,at,length); }
                catch (DecoderFallbackException) { throw Format("Invalid UTF-8 in STR.", at); }
                prior = at; priorLength = length; at += length;
            }
            if (at != s.End) throw Format("STR length mismatch.", at);
        }
        private void ReadTypes()
        {
            var s = sections[1]; types = new IrType[s.Count];
            (uint Kind,uint Owner,uint Name)? previous = null;
            for (int i=0;i<s.Count;i++)
            {
                int at=s.At(i); uint kind=U(at), name=U(at+4), owner=U(at+8);
                Zero(at+12);
                if (kind is <1 or >9 || kind != 9 && (name!=None || owner!=None) ||
                    kind == 9 && (name==None || owner==None))
                    throw Format("Invalid TYPE.",at);
                var key=(kind,owner,name);
                if(previous is { } p && p.CompareTo(key)>=0) throw Format("Noncanonical TYPE order.",at);
                previous=key;
                types[i]=kind==9?new(kind,Name(name,at+4),Name(owner,at+8)):new(kind);
            }
        }
        private void ReadConstants()
        {
            var s=sections[2];
            if((long)s.Count*8>s.Length)throw Format("Invalid CONST count.",s.Start);
            constantTags=new byte[s.Count];int at=s.Start;
            for(int i=0;i<s.Count;i++)
            {
                Need(at,8,s.End);byte tag=bytes[at];
                if(bytes[at+1]!=0||U16(at+2)!=0)throw Format("Invalid constant flags.",at);
                int length=Int(U(at+4),at+4),body=at+8;Need(body,length,s.End);
                int expected=tag switch{0=>0,1 or 2=>8,3=>1,4 or 5=>4,7=>-1,_=>-2};
                if(expected==-2||expected>=0&&length!=expected)throw Format("Invalid constant tag or length.",at);
                if(tag==2&&!double.IsFinite(BitConverter.Int64BitsToDouble((long)U64(body))))
                    throw Format("Nonfinite DEC constant.",body);
                if(tag==4&&(U(body)>0x10ffff||U(body) is >=0xd800 and <=0xdfff))
                    throw Format("Invalid Unicode scalar.",body);
                if(tag==5) _=Str(U(body),body);
                if(tag==7)
                {
                    if(length<4||4L+4L*U(body)!=length)throw Format("Invalid list constant length.",body);
                    for(int p=body+4;p<body+length;p+=4)
                        if(U(p)>=i)throw Format("List constant must reference an earlier constant.",p);
                }
                constantTags[i]=tag;at=body+length;
            }
            if(at!=s.End)throw Format("CONST length mismatch.",at);
        }
        private void ReadSignatures()
        {
            var p=sections[3];parameters=new IrParameter[p.Count];
            for(int i=0;i<p.Count;i++)
            {
                int at=p.At(i);uint role=U(at+4),mode=U(at+8);Zero(at+12);
                if(role>1023||mode>2)throw Format("Invalid PARAM mask or mode.",at);
                var parameter=new IrParameter(Type(U(at),at),(AbiRights)role,(AbiArgumentMode)mode);
                try{IrVerifier.ValidateSignature(new(AbiCallConvention.Ordinary,null,null,[parameter]));}
                catch(InvalidOperationException e){throw Format(e.Message,at);}
                parameters[i]=parameter;
            }
            var s=sections[4];signatures=new IrSignature[s.Count];
            var seen=new HashSet<string>(StringComparer.Ordinal);
            for(int i=0;i<s.Count;i++)
            {
                int at=s.At(i);uint first=U(at),count=U(at+4),dest=U(at+8),receiver=U(at+12),convention=U(at+20);
                if(count>65535||count==0&&first!=0||(ulong)first+count>(ulong)parameters.Length||
                    Type(U(at+16),at+16).Kind!=8||convention>2||
                    dest!=None&&receiver==dest||
                    dest!=None&&dest>=first&&(ulong)dest<(ulong)first+count||
                    receiver!=None&&receiver>=first&&(ulong)receiver<(ulong)first+count)
                    throw Format("Invalid SIG.",at);
                var sig=new IrSignature((AbiCallConvention)convention,
                    receiver==None?null:Param(receiver,at+12),dest==None?null:Param(dest,at+8),
                    parameters.AsSpan((int)first,(int)count).ToArray());
                try{IrVerifier.ValidateSignature(sig);}
                catch(InvalidOperationException e){throw Format(e.Message,at);}
                if(!seen.Add(sig.Key))throw Format("Duplicate structural signature.",at);
                signatures[i]=sig;
            }
        }

        internal ProviderCatalog Read()
        {
            Header();ReadStrings();ReadTypes();ReadConstants();ReadSignatures();
            string module=Name(U(28),28);
            var src=sections[7];var sources=new IrSource[src.Count];
            for(int i=0;i<src.Count;i++)
            {
                int at=src.At(i);sources[i]=new(Str(U(at),at),Int(U(at+4),at+4));
            }
            byte[]? metadata = null;
            LibraryTemplateSource? templateSource = null;
            if (sectionCount == 14)
            {
                var entry = sections[13];
                if (sources.Length == 0 || entry.Count != 1 || entry.Length > LibraryTemplateSource.MaxBytes)
                    throw Format("Invalid template metadata section.", entry.Start);
                metadata = bytes.AsSpan(entry.Start, entry.Length).ToArray();
                templateSource = LibraryTemplateSource.Decode(metadata, sources[0], path, entry.Start);
            }
            var imports=new List<IrImport>();var imp=sections[9];
            (uint Kind,uint Provider,uint Symbol)? priorImport=null;
            for(int i=0;i<imp.Count;i++)
            {
                int at=imp.At(i);uint kind=U(at),provider=U(at+4),symbol=U(at+8);
                Zero(at+16);Zero(at+20);
                var key=(kind,provider,symbol);
                if(kind is not(1 or 2)||priorImport is { } prior&&prior.CompareTo(key)>=0)
                    throw Format("Invalid canonical IMPORT.",at);
                string providerName = kind == 2 ? Str(provider, at + 4) : Name(provider, at + 4);
                if (kind == 2 && !IsCanonicalName(providerName, qualified: true))
                    throw Format("Noncanonical native provider identifier.", at + 4);
                priorImport=key;imports.Add(new(kind,providerName,Name(symbol,at+8),Sig(U(at+12),at+12)));
            }
            var global=sections[11];uint last=0;
            for(int i=0;i<global.Count;i++)
            {
                int at=global.At(i);uint name=U(at),initial=U(at+8);_ = Name(name,at);
                var type=Type(U(at+4),at+4);
                if(i>0&&name<=last)throw Format("Invalid GLOBAL order.",at);
                if(initial!=None)
                {
                    var tag=constantTags[Index(initial,constantTags.Length,at+8)];
                    if(type.Kind!=9&&tag!=type.Kind)throw Format("GLOBAL constant type mismatch.",at+8);
                }
                last=name;
            }
            var policy=sections[12];(uint Root,uint Path)? previousPolicy=null;
            for(int i=0;i<policy.Count;i++)
            {
                int at=policy.At(i);uint root=U(at),route=U(at+4);_ = Name(root,at);
                string routeName=Str(route,at+4);
                var key=(root,route);
                if(routeName.Length!=0&&!IsCanonicalName(routeName,qualified:true)||
                    U(at+8)>1023||Type(U(at+12),at+12).Kind!=9||
                    previousPolicy is { } prior&&prior.CompareTo(key)>=0)
                    throw Format("Invalid POLICY_REQUEST.",at);
                previousPolicy=key;
            }

            var fn=sections[5];var code=sections[6];var map=sections[8];
            if((fn.Count==0&&metadata is null)||map.Count!=code.Count||sources.Length==0)throw Format("Missing function/source/map.",fn.Start);
            var functions=new List<IrFunction>();var starts=new int[fn.Count];var counts=new int[fn.Count];
            var declaredPeaks=new uint[fn.Count];int next=0;
            for(int i=0;i<fn.Count;i++)
            {
                int at=fn.At(i);uint first=U(at+8),count=U(at+12),local=U(at+16),peak=U(at+20),
                    flags=U(at+24),parent=U(at+28),capture=U(at+32);Zero(at+36);
                if(first!=next||count==0||(ulong)first+count>(ulong)code.Count||local>65535||peak>1048576||
                    flags is not(0 or 2)||(parent==None)!=(capture==None)||parent!=None&&parent>=i||
                    flags==2&&parent==None)
                    throw Format("Invalid FUNC range or capture.",at);
                int? parentIndex=parent==None?null:(int)parent,captureLocal=null;
                if(parentIndex is int par)
                {
                    if(capture<starts[par]||(ulong)capture>=(ulong)starts[par]+(uint)counts[par])
                        throw Format("Capture site is outside parent.",at+32);
                    captureLocal=(int)capture-starts[par];
                }
                starts[i]=(int)first;counts[i]=(int)count;declaredPeaks[i]=peak;next+=counts[i];
                functions.Add(new(Name(U(at),at),Sig(U(at+4),at+4),(int)local,flags,parentIndex,captureLocal));
            }
            if(next!=code.Count)throw Format("FUNC does not partition CODE.",fn.Start);
            var exports=new List<IrExport>();var exportSigs=new Dictionary<string,IrSignature>(StringComparer.Ordinal);
            var exp=sections[10];last=0;
            if(exp.Count==0&&metadata is null)throw Format("NNBL requires an export.",exp.Start);
            for(int i=0;i<exp.Count;i++)
            {
                int at=exp.At(i);uint name=U(at);int f=Index(U(at+4),functions.Count,at+4);
                if(i>0&&name<=last||functions[f].Flags!=0||functions[f].Parent is not null)
                    throw Format("Invalid EXPORT.",at);
                last=name;string symbol=Name(name,at);exports.Add(new(symbol,f));exportSigs.Add(symbol,functions[f].Signature);
            }
            for(int fi=0;fi<functions.Count;fi++)
                for(int pc=starts[fi];pc<starts[fi]+counts[fi];pc++)
                {
                    int at=code.At(pc),m=map.At(pc);
                    if(U(m)!=pc)throw Format("MAP PC order mismatch.",m);
                    int source=Index(U(m+4),sources.Length,m+4);
                    int begin=Int(U(m+8),m+8),end=Int(U(m+12),m+12),line=Int(U(m+16),m+16),
                        col=Int(U(m+20),m+20),endLine=Int(U(m+24),m+24),endCol=Int(U(m+28),m+28);
                    if(begin>end||end>sources[source].ByteLength||line<1||col<1||endLine<line||endCol<1||
                        endLine==line&&endCol<col)throw Format("Invalid MAP span.",m);
                    var span=new SourceSpan(new(begin,line,col),new(end,endLine,endCol));
                    var op=(IrOp)bytes[at];uint x=U(at+4),y=U(at+8),z=U(at+12);
                    if(bytes[at+1]!=0||U16(at+2)!=0||!Enum.IsDefined(op))throw Format("Unknown opcode or flags.",at);
                    bool hasX=op is IrOp.Constant or IrOp.Local or IrOp.Global or IrOp.New or IrOp.Child or IrOp.NewChild or
                        IrOp.HostRef or IrOp.Read or IrOp.Parameter or IrOp.List or IrOp.Group or IrOp.Select or IrOp.RowTarget or
                        IrOp.MakeArg or IrOp.EnvEnter or IrOp.ExecBlock or IrOp.HasChild or IrOp.MakeRowArg or IrOp.ParameterRef or
                        IrOp.ParameterRow or IrOp.ReadRow or IrOp.PrepInner or IrOp.Jump or IrOp.BranchFalse or
                        IrOp.CallStatic or IrOp.CallImport or IrOp.CallRef or IrOp.CallInner;
                    bool hasY=op is IrOp.Local or IrOp.New or IrOp.NewChild or IrOp.Parameter or IrOp.PrepInner or
                        IrOp.CallStatic or IrOp.CallImport or IrOp.CallInner;
                    if(!hasX&&x!=0||!hasY&&y!=0||op!=IrOp.NewChild&&z!=0)
                        throw VerifyError("Unused instruction operand must be zero.",at);
                    IrType? type=null;IrSignature? signature=null;string? symbol=null;
                    switch(op)
                    {
                        case IrOp.Constant:
                            if(x>=constantTags.Length)throw VerifyError("Invalid constant index.",at+4);break;
                        case IrOp.New:type=Type(x,at+4);break;
                        case IrOp.NewChild:symbol=Name(x,at+4);type=Type(y,at+8);break;
                        case IrOp.Child:case IrOp.HasChild:symbol=Name(x,at+4);break;
                        case IrOp.CallStatic:case IrOp.CallImport:signature=Sig(y,at+8);break;
                        case IrOp.CallRef:signature=Sig(x,at+4);break;
                        case IrOp.PrepInner:case IrOp.CallInner:symbol=Name(x,at+4);signature=Sig(y,at+8);break;
                        case IrOp.Jump:case IrOp.BranchFalse:
                            if(x<starts[fi]||(ulong)x>=(ulong)starts[fi]+(uint)counts[fi])
                                throw VerifyError("Branch target leaves function.",at+4);
                            x-=(uint)starts[fi];break;
                    }
                    functions[fi].Code.Add(new(op,span,x,y,z,Type:type,Signature:signature,Symbol:symbol,Source:source));
                }
            var program=new AppIr(functions,sources,null,imports,exports)
                {GlobalCount=global.Count,PolicyCount=policy.Count,LibraryMetadata=metadata};
            try{IrVerifier.Verify(program);}
            catch(Exception e) when(e is InvalidOperationException or EmissionException)
            {throw VerifyError(e.Message,code.Start);}
            for(int i=0;i<functions.Count;i++)
                if(functions[i].MaxStack>declaredPeaks[i])throw VerifyError("Declared maximum stack is too small.",fn.At(i)+20);
            var definitions = new Dictionary<string, ProviderDefinition>(StringComparer.Ordinal);
            foreach (var export in exports)
            {
                var instruction = functions[export.Function].Code[^1];
                definitions.Add(export.Symbol, new(sources[instruction.Source].Name, instruction.Span));
            }
            return new(1,module,path,exportSigs,imports,definitions,templateSource);
        }
    }
}
