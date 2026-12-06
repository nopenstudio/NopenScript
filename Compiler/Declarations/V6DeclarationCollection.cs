using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.Declarations;

public static partial class V6DeclarationGate
{
    private sealed partial class Analysis
    {
        private static readonly string[] BuiltInTypes =
            ["Tam Sayı", "Ondalıklı Sayı", "Byte", "Karakter", "Yazı", "Komut", "Liste", "Macro Name"];

        private void Collect()
        {
            var root = new Scope(0, null, null, program.Root.Span);
            scopes.Add(root);
            foreach (var name in BuiltInTypes)
            {
                var place = V6DeclarationLocation.Package("nopen:v6.0/builtins");
                Add(root, MakeEntry(root, name, V6SyntaxContext.CanonicalSpelling(name),
                    V6DeclarationKind.BuiltInType, place, place));
            }

            var queue = new Queue<(Scope Scope, V6SyntaxCandidate Node)>();
            queue.Enqueue((root, program.Root));
            while (queue.TryDequeue(out var pending))
            {
                var scope = pending.Scope;
                var bodyScopes = new Dictionary<SourceSpan, Scope>();
                var slots = new Dictionary<SourceSpan, V6SyntaxCandidate>();
                var declarations = new Dictionary<SourceSpan, List<V6SyntaxCandidate>>();
                foreach (var node in Walk([pending.Node], n =>
                    n != pending.Node && n.Category is "body" or "declaration" or "bind"))
                {
                    if (node == pending.Node)
                        continue;
                    if (node.Category == "body")
                        QueueBody(scope, null, node, bodyScopes, queue);
                    else if (node.Category == "declaration")
                    {
                        if (!declarations.TryGetValue(node.Span, out var variants))
                            declarations.Add(node.Span, variants = []);
                        variants.Add(node);
                    }
                    else if (node.Category == "bind")
                        slots.TryAdd(node.Span, node);
                }
                ChargeOrdering(declarations.Count);
                foreach (var variants in declarations.OrderBy(p => p.Key.Start.ByteOffset).Select(p => p.Value))
                    CollectDeclaration(scope, variants, bodyScopes, queue);
                ChargeOrdering(slots.Count);
                foreach (var bind in slots.OrderBy(p => p.Key.Start.ByteOffset).Select(p => p.Value))
                {
                    foreach (var target in Walk([bind], n => n.Category == "expression").Where(n => n.Category == "TARGET"))
                        scope.BindSlots.TryAdd(target.Span, target);
                    foreach (var body in Walk([bind], n => n.Category == "body").Where(n => n.Category == "body"))
                        QueueBody(scope, null, body, bodyScopes, queue);
                }
            }
        }

        private void CollectBindSlots(Scope scope)
        {
            ChargeOrdering(scope.BindSlots.Count);
            foreach (var target in scope.BindSlots.Values.OrderBy(n => n.Span.Start.ByteOffset))
            {
                var raw = GetText(target.Span);
                var key = V6SyntaxContext.CanonicalSpelling(raw);
                if (Find(scope, key) is null)
                {
                    var place = Location(target.Span);
                    Add(scope, MakeEntry(scope, raw, key, V6DeclarationKind.BindSlot, place, place));
                }
            }
        }

        private string GetText(SourceSpan span)
        {
            ChargeLength(span.ByteLength);
            return program.Source.GetText(span);
        }

        private (string Raw, string Key, SourceSpan Span) Macro(V6SyntaxCandidate node)
        {
            var span = new SourceSpan(node.Span.Start with
                { ByteOffset = node.Span.Start.ByteOffset + 1, Column = node.Span.Start.Column + 1 },
                node.Span.End with { ByteOffset = node.Span.End.ByteOffset - 1, Column = node.Span.End.Column - 1 });
            var raw = GetText(span);
            return (raw, V6SyntaxContext.CanonicalSpelling(raw), span);
        }

        private void CollectDeclaration(Scope scope, List<V6SyntaxCandidate> variants,
            Dictionary<SourceSpan, Scope> bodyScopes, Queue<(Scope, V6SyntaxCandidate)> queue)
        {
            // The declaration production has a single MACRO and either a DOT,
            // a body, or a signature followed by a body. Walk each packed
            // declaration separately. Never pair signatures and bodies from
            // different declaration nodes or descend into another declaration.
            var components = Walk(variants, n => n.Category is "body" or "signature").ToArray();
            var name = components.Single(n => n.Category == "MACRO");
            var (raw, key, span) = Macro(name);
            var bodies = components.Where(n => n.Category == "body").ToArray();
            var signatures = new List<V6DeclarationSignature>();
            foreach (var declaration in variants)
            {
                var parts = Walk([declaration], n => n.Category is "body" or "signature").ToArray();
                var body = parts.SingleOrDefault(n => n.Category == "body");
                foreach (var signature in parts.Where(n => n.Category == "signature"))
                {
                    if (body is null || signature.Span.End.ByteOffset > body.Span.Start.ByteOffset ||
                        body.Span.End != declaration.Span.End)
                        throw new InvalidOperationException("The packed declaration has incompatible signature and body spans.");
                    if (signatures.Any(s => s.Span == signature.Span))
                        continue;
                    signatures.Add(CollectSignature(scope, signature, body));
                }
            }

            var entry = MakeEntry(scope, raw, key,
                signatures.Count == 0 ? V6DeclarationKind.Object : V6DeclarationKind.Callable,
                Location(span), Location(name.Span), signatures: signatures.ToArray());
            Add(scope, entry);
            foreach (var body in bodies)
                QueueBody(scope, entry, body, bodyScopes, queue);
        }

        private V6DeclarationSignature CollectSignature(Scope scope, V6SyntaxCandidate signature, V6SyntaxCandidate body)
        {
            var parameters = new List<V6SignatureParameter>();
            // type_ref boundaries are comma-delimited and cannot contain comma
            // or braces. Each complete signature therefore fixes its ordered
            // parameter spans even when individual name words remain packed.
            var types = Walk([signature], n => n.Category == "type_ref")
                .Where(n => n.Category == "type_ref").DistinctBy(n => n.Span).ToArray();
            ChargeOrdering(types.Length);
            foreach (var type in types.OrderBy(n => n.Span.Start.ByteOffset))
            {
                var nominal = Walk([type], _ => false).SingleOrDefault(n => n.Category == "MACRO");
                if (nominal is null)
                {
                    parameters.Add(new(GetText(type.Span), type.Span, null));
                    continue;
                }

                var nominalName = Macro(nominal);
                var token = Location(nominal.Span);
                var entry = MakeEntry(scope, nominalName.Raw, nominalName.Key, V6DeclarationKind.NominalType,
                    Location(nominalName.Span), token);
                if (scope.Id != 0 && scopes[0].Names.TryGetValue(nominalName.Key, out var builtIn) &&
                    builtIn.Symbol.Kind == V6DeclarationKind.BuiltInType)
                    diagnostics.Add(new("E_DUPLICATE", "A built-in nominal type cannot be redeclared.",
                        nominalName.Key, token, [Related("built-in", builtIn.Symbol)]));
                else
                    Add(scope, entry);
                parameters.Add(new(nominalName.Raw, type.Span, nominalName.Key));
            }
            ChargeLength(project.ModuleId.Length);
            var id = FormattableString.Invariant(
                $"{project.ModuleId}:signature:{signature.Span.Start.ByteOffset}:{signature.Span.End.ByteOffset}");
            return new(id, signature.Span, body.Span, parameters.ToArray());
        }

        private void QueueBody(Scope parent, Entry? declaration, V6SyntaxCandidate body,
            Dictionary<SourceSpan, Scope> existing, Queue<(Scope, V6SyntaxCandidate)> queue)
        {
            Charge();
            if (existing.ContainsKey(body.Span))
                return;
            // A callable declaration and the lexical scope of its function body
            // have separate identities. Only object bodies are qualified owner scopes.
            var owner = declaration?.Symbol.Kind == V6DeclarationKind.Object ? declaration : null;
            var scope = new Scope(scopes.Count, parent, owner, body.Span);
            existing.Add(body.Span, scope);
            scopes.Add(scope);
            queue.Enqueue((scope, body));
        }

        private IEnumerable<V6SyntaxCandidate> Walk(IEnumerable<V6SyntaxCandidate> roots,
            Func<V6SyntaxCandidate, bool> stop)
        {
            var pending = new Stack<V6SyntaxCandidate>(roots);
            var visited = new HashSet<V6SyntaxCandidate>();
            while (pending.TryPop(out var node))
            {
                Charge();
                if (!visited.Add(node))
                    continue;
                yield return node;
                if (stop(node))
                    continue;
                foreach (var family in node.Alternatives)
                {
                    Charge(family.Length);
                    foreach (var child in family)
                        pending.Push(child);
                }
            }
        }
    }
}
