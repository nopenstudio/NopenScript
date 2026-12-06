using System.Buffers;
using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.Declarations;

public static partial class V6DeclarationGate
{
    private sealed partial class Analysis
    {
        private static readonly HashSet<string> AliasTerminals = new(StringComparer.Ordinal)
        {
            "+", "-", "*", "/", "=", ">>", "<<", "(", ")", "{", "}", "[", "]", "_", ":", ",", ".",
            "oluştur", "ise", "değil", "tekrarla", "tut", "ile", "bu",
        };

        private void RegisterMetadata(Metadata metadata)
        {
            var ownerScopes = new Dictionary<int, Scope>();
            foreach (var scope in scopes)
            {
                Charge();
                if (scope.Owner is { } owner)
                    ownerScopes.TryAdd(owner.Index, scope);
            }

            Scope? ResolveOwner(IReadOnlyList<string> owner, V6DeclarationLocation location)
            {
                var current = scopes[0];
                foreach (var key in owner)
                {
                    ChargeLength(key.Length);
                    if (current.Names.TryGetValue(key, out var named) && named.Symbol.Kind == V6DeclarationKind.Object)
                    {
                        if (!ownerScopes.TryGetValue(named.Index, out var child))
                        {
                            if (named.Symbol.EntityId is null)
                            {
                                diagnostics.Add(new("E_ALIAS", "Project metadata owner has no child scope.", key, location, []));
                                return null;
                            }
                            // The qualified owner of an imported entity is
                            // explicit metadata. It has no local lexical parent
                            // and no original body span.
                            child = new Scope(scopes.Count, null, named, null);
                            scopes.Add(child);
                            ownerScopes.Add(named.Index, child);
                        }
                        current = child;
                        continue;
                    }
                    diagnostics.Add(new("E_ALIAS", "Project metadata owner does not resolve in its qualified scope.",
                        key, location, []));
                    return null;
                }
                return current;
            }

            ChargeOrdering(metadata.Imports.Length);
            foreach (var (import, owner) in metadata.Imports.OrderBy(i => i.OwnerPath.Length))
            {
                var scope = ResolveOwner(owner, import.Insertion ?? import.Origin);
                if (scope is null)
                    continue;
                var key = TryNameKey(import.LocalName, import.Insertion ?? import.Origin);
                if (key is null)
                    continue;
                Add(scope, MakeEntry(scope, import.LocalName, key, import.Kind, import.Origin,
                    import.Insertion ?? import.Origin, import.EntityId, import.Insertion));
            }
            foreach (var (alias, owner) in metadata.Aliases)
            {
                var scope = ResolveOwner(owner, alias.Insertion);
                if (scope is null)
                    continue;
                var key = TryNameKey(alias.Name, alias.Insertion);
                if (key is null)
                    continue;
                ChargeLength(key.Length);
                if (!scope.Aliases.TryAdd(key, alias))
                {
                    ChargeLength(key.Length);
                    var previous = scope.Aliases[key];
                    diagnostics.Add(new("E_ALIAS", "Duplicate .nt alias.", key, alias.Insertion,
                        [new("previous alias", key, previous.Insertion)]));
                }
            }
        }

        private string? TryNameKey(string spelling, V6DeclarationLocation location)
        {
            try
            {
                return NameKey(spelling);
            }
            catch (ArgumentException)
            {
                diagnostics.Add(new("E_ALIAS", "Invalid project surface spelling.", spelling, location, []));
                return null;
            }
        }

        private string NameKey(string spelling)
        {
            ChargeLength(spelling.Length);
            var key = V6SyntaxContext.CanonicalSpelling(spelling);
            if (key.Contains('.'))
                throw new ArgumentException("Project name must have one segment. Supply owner paths separately.");
            return key;
        }

        private void ValidateAliases(Scope scope)
        {
            foreach (var (key, alias) in scope.Aliases)
                CheckAlias(scope, key, alias);
            // An inherited alias and a newly visible bare key cannot silently
            // coexist. Only keys newly visible in this scope need this probe.
            foreach (var (key, entry) in scope.Names)
            {
                for (var outer = scope.Parent; outer is not null; outer = outer.Parent)
                {
                    ChargeLength(key.Length);
                    if (outer.Aliases.TryGetValue(key, out var alias))
                    {
                        AddAliasDiagnostic(key, alias, entry);
                        break;
                    }
                    ChargeLength(key.Length);
                    if (outer.Names.ContainsKey(key))
                        break;
                }
            }
        }

        private void CheckAlias(Scope scope, string key, V6ProjectAlias alias)
        {
            var named = Find(scope, key);
            ChargeLength(alias.Terminal.Length);
            ChargeLength(key.Length);
            if (!project.NtMode || !AliasTerminals.Contains(alias.Terminal) || AliasTerminals.Contains(key) ||
                SourceCategories.Operators.Any(group => Array.IndexOf(group.Words, key) >= 0) || named is not null)
            {
                AddAliasDiagnostic(key, alias, named);
                return;
            }
            for (var outer = scope.Parent; outer is not null; outer = outer.Parent)
            {
                ChargeLength(key.Length);
                if (outer.Aliases.TryGetValue(key, out var inherited))
                {
                    diagnostics.Add(new("E_ALIAS", ".nt alias overlaps a visible alias.", key, alias.Insertion,
                        [new("previous alias", key, inherited.Insertion)]));
                    break;
                }
            }
        }

        private void AddAliasDiagnostic(string key, V6ProjectAlias alias, Entry? named) =>
            diagnostics.Add(new("E_ALIAS", "Invalid .nt alias key or terminal.", key, alias.Insertion,
                named is not null ? [Related("visible name", named.Symbol)] : []));

        private void ValidateRoleEdges(Scope scope, Entry symbol,
            Action<Entry?, Entry?, SuffixRole, string> probe)
        {
            var key = symbol.Symbol.CanonicalName;
            ChargeLength(key.Length);
            var bufferLength = key.Length + SourceCategories.MaximumRoleSpelling + 1;
            char[]? rented = null;
            Span<char> buffer = bufferLength <= 256 ? stackalloc char[bufferLength]
                : (rented = ArrayPool<char>.Shared.Rent(bufferLength));
            try
            {
                foreach (var (family, spellings) in SourceCategories.Operators)
                    foreach (var spelling in spellings)
                    {
                        probe(symbol, Find(scope, Compose(buffer, key, spelling, spaced: false)), family, spelling);
                        probe(symbol, Find(scope, Compose(buffer, key, spelling, spaced: true)), family, spelling);
                        probe(symbol, Find(scope, Compose(buffer, spelling, key, spaced: false)), family, spelling);
                        probe(symbol, Find(scope, Compose(buffer, spelling, key, spaced: true)), family, spelling);

                        if (key.Length > spelling.Length && key.EndsWith(spelling, StringComparison.Ordinal))
                        {
                            var basis = key.AsSpan(0, key.Length - spelling.Length);
                            if (basis[^1] == ' ') basis = basis[..^1];
                            probe(Find(scope, basis), symbol, family, spelling);
                        }
                        if (key.Length > spelling.Length && key.StartsWith(spelling, StringComparison.Ordinal))
                        {
                            var basis = key.AsSpan(spelling.Length);
                            if (basis[0] == ' ') basis = basis[1..];
                            probe(Find(scope, basis), symbol, family, spelling);
                        }
                    }
            }
            finally
            {
                if (rented is not null)
                    ArrayPool<char>.Shared.Return(rented);
            }
        }

        private ReadOnlySpan<char> Compose(Span<char> buffer, ReadOnlySpan<char> left, ReadOnlySpan<char> right, bool spaced)
        {
            ChargeLength(left.Length + right.Length);
            left.CopyTo(buffer);
            var end = left.Length;
            if (spaced) buffer[end++] = ' ';
            right.CopyTo(buffer[end..]);
            return buffer[..(end + right.Length)];
        }

        private void ValidateRoles(Scope scope)
        {
            var seen = new HashSet<(int Expanded, int Base, string Role)>();
            foreach (var symbol in scope.Names.Values)
            {
                if (symbol.Symbol.Kind is V6DeclarationKind.BuiltInType or V6DeclarationKind.NominalType)
                    continue;
                ValidateRoleEdges(scope, symbol, Probe);
            }

            void Probe(Entry? basis, Entry? expanded, SuffixRole role, string spelling)
            {
                if (basis is null || expanded is null || basis.Symbol.Kind is V6DeclarationKind.NominalType or V6DeclarationKind.BuiltInType ||
                    expanded.Symbol.Kind is V6DeclarationKind.NominalType or V6DeclarationKind.BuiltInType ||
                    role == SuffixRole.Explicit && basis.Symbol.Kind != V6DeclarationKind.Callable ||
                    !seen.Add((expanded.Index, basis.Index, spelling)))
                    return;
                var related = new List<V6RelatedDeclaration> { Related("base", basis.Symbol) };
                if (basis.Symbol.Insertion is { } baseInsertion)
                    related.Add(new("base insertion", basis.Symbol.CanonicalName, baseInsertion));
                if (expanded.Symbol.Insertion is { } expandedInsertion)
                    related.Add(new("expanded insertion", expanded.Symbol.CanonicalName, expandedInsertion));
                diagnostics.Add(new("E_OPERATOR_CONFLICT", "Two visible names share a registered role surface.",
                    expanded.Symbol.CanonicalName, expanded.Symbol.Declaration, related,
                    basis.Symbol.CanonicalName, spelling, scope.OwnerPath));
            }
        }
    }
}
