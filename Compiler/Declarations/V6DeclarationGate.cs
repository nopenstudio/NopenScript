using System.Numerics;
using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.Declarations;

/// <summary>Registers and checks v6 declaration surfaces before any name use is bound.</summary>
public static partial class V6DeclarationGate
{
    public static V6DeclarationResult Analyze(LexedSource input, V6DeclarationInput project)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentException.ThrowIfNullOrEmpty(project.ModuleId);
        ArgumentNullException.ThrowIfNull(project.Imports);
        ArgumentNullException.ThrowIfNull(project.Aliases);
        return new Analysis(V6Parser.Parse(input), input.Tokens.Length, project).Run();
    }

    private sealed class ResourceLimit : Exception
    {
        public ResourceLimit() : base("v6 declaration work budget exceeded.") { }
    }

    private sealed record Entry(V6DeclaredSymbol Symbol, V6DeclarationLocation TokenLocation);

    private sealed class Scope(int id, Scope? parent, Entry? owner, SourceSpan? span)
    {
        public int Id { get; } = id;
        public Scope? Parent { get; } = parent;
        public Entry? Owner { get; } = owner;
        public SourceSpan? Span { get; } = span;
        public Dictionary<string, Entry> Names { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, V6ProjectAlias> Aliases { get; } = new(StringComparer.Ordinal);
        public List<V6DeclaredSymbol> Symbols { get; } = [];
        public Dictionary<SourceSpan, V6SyntaxCandidate> BindSlots { get; } = [];
        public IReadOnlyList<string> OwnerPath { get; } = owner?.Symbol.Path ?? parent?.OwnerPath ?? [];
    }

    private sealed partial class Analysis(V6ProgramSyntax program, int tokens, V6DeclarationInput project)
    {
        private const int MinWork = 4096;
        private const int MaxWork = 16_000_000;
        private readonly int limit = (int)Math.Clamp(4096L * ((long)tokens + project.Imports.Count + project.Aliases.Count),
            MinWork, MaxWork);
        private readonly List<Scope> scopes = [];
        private readonly List<V6DeclarationDiagnostic> diagnostics = [];
        private int work;
        private int nextSymbol;
        private V6DeclarationLocation Location(SourceSpan span) => V6DeclarationLocation.Source(program.Source.Name, span);

        private void Charge(int units = 1)
        {
            if (units > limit - work)
                throw new ResourceLimit();
            work += units;
        }

        private void ChargeLength(int length) => Charge(1 + length / 32);

        private void ChargeOrdering(int count, int comparisonUnits = 1)
        {
            if (count < 2)
                return;
            var units = (long)count * (1 + BitOperations.Log2((uint)count)) * comparisonUnits;
            Charge((int)Math.Min(units, (long)limit + 1));
        }

        private void ChargeOutput()
        {
            Charge(scopes.Count);
            foreach (var scope in scopes)
                Charge(scope.Symbols.Count);
            Charge(diagnostics.Count);
            var largestSortKey = 0;
            foreach (var diagnostic in diagnostics)
            {
                Charge(diagnostic.Related.Count + 1);
                largestSortKey = Math.Max(largestSortKey,
                    Math.Max(diagnostic.Primary.SourceId?.Length ?? diagnostic.Primary.PackageRef?.Length ?? 0,
                        Math.Max(diagnostic.CanonicalKey.Length, diagnostic.Base?.Length ?? 0)));
            }
            ChargeOrdering(diagnostics.Count, 1 + largestSortKey / 32);
        }

        public V6DeclarationResult Run()
        {
            try
            {
                Collect();
                RegisterMetadata();
                foreach (var scope in scopes)
                    CollectBindSlots(scope);
                foreach (var scope in scopes)
                {
                    ValidateAliases(scope);
                    ValidateRoles(scope);
                }

                ChargeOutput();
                return new(scopes.Select(s => new V6Scope(project.ModuleId, s.Id, s.Parent?.Id,
                    s.Owner?.Symbol.SymbolId, s.Span, s.Symbols.ToArray())).ToArray(),
                    diagnostics.OrderBy(d => d.Primary.SourceId is null)
                        .ThenBy(d => d.Primary.SourceId ?? d.Primary.PackageRef, StringComparer.Ordinal)
                        .ThenBy(d => d.Primary.Span?.Start.ByteOffset)
                        .ThenBy(d => d.Code switch { "E_DUPLICATE" => 0, "E_ALIAS" => 1, _ => 2 })
                        .ThenBy(d => d.CanonicalKey, StringComparer.Ordinal)
                        .ThenBy(d => d.Base, StringComparer.Ordinal)
                        .ThenBy(d => d.Operator, StringComparer.Ordinal).ToArray(), work, limit);
            }
            catch (ResourceLimit e)
            {
                return new([], [new("E_RESOURCE", e.Message, "", Location(program.Root.Span), [])], work, limit);
            }
        }

        private void Add(Scope scope, Entry entry)
        {
            ChargeLength(entry.Symbol.CanonicalName.Length);
            scope.Symbols.Add(entry.Symbol);
            if (!scope.Names.TryAdd(entry.Symbol.CanonicalName, entry))
            {
                var old = scope.Names[entry.Symbol.CanonicalName];
                if (old.Symbol.Kind != V6DeclarationKind.BindSlot && entry.Symbol.Kind != V6DeclarationKind.BindSlot)
                    diagnostics.Add(new("E_DUPLICATE", "The declaration key already exists in this scope.",
                        entry.Symbol.CanonicalName, entry.TokenLocation, [Related("previous", old.Symbol)]));
            }
        }

        private Entry MakeEntry(Scope scope, string raw, string key, V6DeclarationKind kind,
            V6DeclarationLocation declaration, V6DeclarationLocation token, string? entityId = null,
            V6DeclarationLocation? insertion = null, IReadOnlyList<V6DeclarationSignature>? signatures = null)
        {
            var ownerPath = scope.OwnerPath;
            Charge(ownerPath.Count + 1);
            var path = ownerPath.Append(key).ToArray();
            ChargeLength(project.ModuleId.Length);
            var id = FormattableString.Invariant($"{project.ModuleId}:{scope.Id}:{nextSymbol++}");
            return new(new(id, key, raw, path, kind, entityId, declaration, insertion, signatures ?? []), token);
        }

        private static V6RelatedDeclaration Related(string label, V6DeclaredSymbol symbol) =>
            new(label, symbol.CanonicalName, symbol.Declaration);

        private Entry? Find(Scope? scope, ReadOnlySpan<char> key)
        {
            var cost = 1 + key.Length / 32;
            while (scope is not null)
            {
                Charge(cost);
                if (scope.Names.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(key, out var local))
                    return local;
                scope = scope.Parent;
            }
            return null;
        }
    }
}
