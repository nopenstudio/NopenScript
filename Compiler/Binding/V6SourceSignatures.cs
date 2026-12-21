using System.Globalization;
using Nopen.Compiler.Declarations;
using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.Binding;

internal static partial class V6StaticBinder
{
    private sealed partial class Analysis
    {
        private Dictionary<SourceSpan,V6SyntaxCandidate>? bodiesBySpan;
        private readonly Dictionary<string,V6ManifestSignature[]> sourceSignatures = new(StringComparer.Ordinal);

        private V6ManifestSignature[] SourceSignatures(V6DeclaredSymbol symbol)
        {
            var span = symbol.DeclarationSpan ?? syntax.Span;
            work.ChargeLength(span,symbol.SymbolId.Length);
            if (sourceSignatures.TryGetValue(symbol.SymbolId,out var cached))
                return cached;
            var built = new List<V6ManifestSignature>();
            var ownerScope = scopeBySymbol.GetValueOrDefault(symbol.SymbolId);
            var convention = conventions.GetValueOrDefault(symbol.SymbolId)?.Convention
                ?? (ownerScope?.OwnerSymbolId is not null ? V6CallConvention.Inner : V6CallConvention.Ordinary);
            foreach (var source in symbol.Signatures)
            {
                work.Charge(source.Span, source.Parameters.Count + 1);
                var effects = ParameterEffects(source);
                var slots = source.Parameters.Select((parameter,i)=>SourceParameter(ownerScope, parameter,effects[i])).ToArray();
                V6ManifestParameter? receiver = null;
                V6ManifestParameter? destination = null;
                if (convention == V6CallConvention.External)
                {
                    if (slots.Length == 0 || slots[0].Mode != V6ArgumentMode.Ref)
                        throw work.Error("binder","E_TYPE","External receiver requires a reference type.",source.Span);
                    receiver = slots[0] with {Required = V6Rights.Transfer | slots[0].Required};
                    slots = slots[1..];
                }
                else if (convention == V6CallConvention.Inner)
                {
                    work.ChargeLength(source.Span,symbol.SymbolId.Length);
                    if (ownerScope?.OwnerSymbolId is not { } ownerId)
                        throw work.Error("binder","E_CONTEXT","Inner source callable has no declared owner.",source.Span);
                    receiver = new(V6ArgumentMode.Ref,V6ValueKind.Reference,V6Rights.Access,ExactOwnerSymbolId:ownerId);
                    if (slots.Length > 0 && slots[0].Mode == V6ArgumentMode.Ref &&
                        (slots[0].Required & V6Rights.Transfer) != 0)
                    {
                        destination = slots[0];
                        slots = slots[1..];
                    }
                }
                built.Add(new(source.Id,convention,receiver,destination,slots));
            }
            return sourceSignatures[symbol.SymbolId] = built.ToArray();
        }

        private V6ManifestParameter SourceParameter(Scope? scope, V6SignatureParameter source,V6Rights required)
        {
            work.ChargeLength(source.Span,source.TypeText.Length);
            var canonical = V6SyntaxContext.CanonicalSpelling(source.TypeText);
            var kind = canonical switch
            {
                "tam sayı" => V6ValueKind.Int, "ondalıklı sayı" => V6ValueKind.Decimal,
                "byte" => V6ValueKind.Byte, "karakter" => V6ValueKind.Character,
                "yazı" => V6ValueKind.Text, "komut" => V6ValueKind.Command,
                "liste" => V6ValueKind.List, _ => V6ValueKind.Reference,
            };
            if (kind != V6ValueKind.Reference)
                return new(V6ArgumentMode.Value,kind,required);
            string nominalName = source.TypeText;
            string? nominalModule = null;
            for (var current = scope; current is not null; current = current.Parent)
                if (current.Symbols.TryGetValue(canonical, out var sym) &&
                    sym.Kind == V6DeclarationKind.NominalType &&
                    sym.EntityId is { } eid && eid.StartsWith("type:", StringComparison.Ordinal))
                {
                    var parts = eid.Split(':');
                    if (parts.Length == 3)
                    {
                        nominalModule = parts[1];
                        nominalName = parts[2];
                    }
                    break;
                }
            return new(V6ArgumentMode.Ref,kind,required,nominalName,nominalModule);
        }

        private V6Rights[] ParameterEffects(V6DeclarationSignature signature)
        {
            if (bodiesBySpan is null)
            {
                bodiesBySpan = [];
                foreach (var candidate in Descendants(syntax.Root, skipDeclarations:false))
                    if (candidate.Category == "body")
                        bodiesBySpan.TryAdd(candidate.Span,candidate);
            }
            var effects = new V6Rights[signature.Parameters.Count];
            var body = bodiesBySpan[signature.BodySpan];
            foreach (var candidate in Descendants(body,skipDeclarations:true))
            {
                if (candidate.Category is not ("parameter_value" or "parameter_transfer"))
                    continue;
                foreach (var family in packed.Of(candidate))
                {
                    if (family.Length != 2)
                        throw new InvalidOperationException("The parameter production must carry two terminals.");
                    var raw = Raw(family[0].Span);
                    if (!int.TryParse(raw.AsSpan(0,raw.Length-1),NumberStyles.None,CultureInfo.InvariantCulture,out var ordinal) ||
                        ordinal < 1 || ordinal > effects.Length)
                        throw work.Error("binder","E_INDEX","Parameter ordinal is outside the signature.",family[0].Span);
                    effects[ordinal-1] |= family[1].Surface?.Role switch
                    {
                        SuffixRole.Read => V6Rights.Read,
                        SuffixRole.Configure => V6Rights.Configure,
                        SuffixRole.Transfer => V6Rights.Transfer,
                        _ => V6Rights.None,
                    };
                }
            }
            return effects;
        }

        private IEnumerable<V6SyntaxCandidate> Descendants(V6SyntaxCandidate root,bool skipDeclarations)
        {
            var seen = new HashSet<V6SyntaxCandidate>(ReferenceEqualityComparer.Instance);
            var pending = new Stack<V6SyntaxCandidate>();
            pending.Push(root);
            while (pending.TryPop(out var node))
            {
                work.Charge(node.Span);
                if (!seen.Add(node) || skipDeclarations && node.Category == "declaration")
                    continue;
                yield return node;
                foreach (var family in node.Alternatives)
                {
                    work.Charge(node.Span,family.Length);
                    foreach (var child in family)
                        pending.Push(child);
                }
            }
        }
    }
}
