using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Nopen.Compiler.Emission;
using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.V07;

internal sealed record V07CompileResult(
    AppIr? Program,
    IReadOnlyList<V07Diagnostic> Errors,
    IReadOnlyList<V07Diagnostic> Warnings,
    int TokenCount);

internal sealed class V07CompileException(V07Diagnostic diagnostic) : Exception(diagnostic.Message)
{
    internal V07Diagnostic Diagnostic { get; } = diagnostic;
}

/// <summary>
/// Semantic binder and ABI 1.1 IR lowerer for NopenScript.
/// Produces verified AppIr consumed directly by AppEmitter.Write.
/// </summary>
internal static class V07Compiler
{
    private const uint None = AppIr.None;
    private const int MaxRecords = 16_777_216;
    private const int MaxLocals = 65_535;
    internal const string PureDataWarningMessage = "Saf veride güvenlik operatörü gerekmez.";

    internal static V07CompileResult Compile(
        SourceText source,
        string module,
        CompilationProviders providers,
        IReadOnlySet<string>? exports,
        bool optimize,
        IReadOnlyList<IrPrimitiveExport>? primitives = null,
        bool trustedLibrary = false,
        NstTable? table = null,
        bool strict = false)
    {
        var warnings = new List<V07Diagnostic>();
        var sources = new List<SourceText> { source };
        int tokenCount = 0;
        V07CompileResult Failure(V07Diagnostic error) => strict
            ? new(null, [.. warnings.Select(w => w with { Severity = V07DiagnosticSeverity.Error }), error], [], tokenCount)
            : new(null, [error], warnings, tokenCount);
        try
        {
            var tokens = V07Lexer.Lex(source, table);
            tokenCount = tokens.Length - 1;
            var operators = table ?? NstTable.Empty;
            var libraryDeclarations = new List<V07Stmt>();
            if (providers.SourceLibraries is { } libraries)
                foreach (var library in libraries.Catalogs.OrderBy(catalog => catalog.Module, StringComparer.Ordinal))
                    if (libraries.Opened.Contains(library.Module) && library.TemplateSource is { } metadata)
                    {
                        int index = sources.Count;
                        sources.Add(metadata.Source);
                        libraryDeclarations.AddRange(metadata.Parse(index).Statements.Where(IsLibraryDeclaration));
                    }

            var importedTemplates = libraryDeclarations.OfType<V07ObjectDeclStmt>().ToArray();
            var program = V07Parser.Parse(source, tokens, importedTemplates.Select(item => item.CanonicalName));
            if (providers.SourceLibraries is { } selected)
                program = program with { Statements = program.Statements.Where(s => !selected.Directives.Contains(s.Span)).ToImmutableArray() };
            byte[]? libraryMetadata = null;
            if (exports is not null && program.Statements.Any(IsLibraryDeclaration))
            {
                libraryMetadata = LibraryTemplateSource.Encode(source, operators, program.Span);
                var declarations = program.Statements.Where(IsLibraryDeclaration).ToArray();
                var metadataNames = declarations.Select(item => Unicode15.Canonicalize(item switch
                {
                    V07ObjectDeclStmt obj => obj.CanonicalName,
                    V07BindStmt bind => bind.Target.CanonicalName,
                    _ => throw new InvalidOperationException("Invalid library declaration.")
                })).ToHashSet(StringComparer.Ordinal);
                exports = exports.Where(name => !metadataNames.Contains(name)).ToHashSet(StringComparer.Ordinal);
                var validation = program with { Statements = program.Statements.Where(s => !LibraryTemplateSource.IsConstant(s)).ToImmutableArray() };
                var checking = new Builder(sources, module, providers, null, optimize, [], false, warnings, operators);
                checking.AddLibraryDeclarations(libraryDeclarations.Concat(declarations.OfType<V07BindStmt>()));
                checking.CheckImportedNames(validation.Statements);
                checking.Build(new V2Templates(sources).Expand(validation, importedTemplates), strict);
                if (strict && warnings.Count != 0)
                    return new(null, warnings.Select(w => w with { Severity = V07DiagnosticSeverity.Error }).ToArray(), [], tokenCount);
                libraryDeclarations.AddRange(declarations);
                program = program with { Statements = program.Statements.Where(s => !IsLibraryDeclaration(s)).ToImmutableArray() };
            }

            var builder = new Builder(sources, module, providers, exports, optimize, primitives ?? [], trustedLibrary,
                warnings, operators, libraryMetadata);
            builder.AddLibraryDeclarations(libraryDeclarations, reportWarnings: libraryMetadata is null);
            builder.CheckImportedNames(program.Statements);
            program = new V2Templates(sources).Expand(program, libraryDeclarations.OfType<V07ObjectDeclStmt>().ToArray());
            var ir = builder.Build(program, strict);
            if (strict && warnings.Count != 0)
                return new(null, warnings.Select(w => w with { Severity = V07DiagnosticSeverity.Error }).ToArray(), [], tokenCount);
            return new(ir, [], warnings, tokenCount);
        }
        catch (SourceException e)
        {
            var d = e.Diagnostic;
            return Failure(new("source", d.Code, d.Message, d.Span, d.SourceName));
        }
        catch (V07CompileException e)
        {
            return Failure(e.Diagnostic);
        }
        catch (EmissionException e)
        {
            return Failure(new(e.Code == "E_LINK" ? "link" : "emit", e.Code, e.Message, e.Span, sources[e.Span.Start.SourceIndex].Name));
        }
    }

    private static bool IsLibraryDeclaration(V07Stmt item) => item is V07ObjectDeclStmt || LibraryTemplateSource.IsConstant(item);

    private enum SymKind { PureData, LiveObject, Callable, InnerVerb, Parameter, Import, Global, HostRef, NativeModule, Template, Constant }

    private sealed class Symbol
    {
        internal string Name { get; }
        internal string CanonicalName { get; }
        internal string WireName { get; set; }
        internal SymKind Kind { get; }
        internal Scope DeclScope { get; }
        internal int LocalSlot { get; set; } = -1;
        internal IrType? InferredType { get; set; }
        internal bool IsChildSlot { get; set; }
        internal Symbol? OwnerObject { get; set; }
        internal bool HasInnerVerbs { get; set; }
        internal Dictionary<string, Symbol> Children { get; } = new(StringComparer.Ordinal);
        internal IrSignature? Signature { get; set; }
        internal IrSignature? FiilValueSignature { get; set; }
        internal int FunctionIndex { get; set; } = -1;
        internal int ImportIndex { get; set; } = -1;
        internal int GlobalIndex { get; set; } = -1;
        internal int PolicyIndex { get; set; } = -1;
        internal int ParamOrdinal { get; set; }
        internal bool ParamIsDestination { get; set; }
        internal AbiArgumentMode ParamMode { get; set; } = AbiArgumentMode.Value;
        internal V07CallableDeclStmt? CallableAst { get; set; }
        internal V07Expr? Constant { get; set; }
        internal bool Rebound { get; set; }
        internal bool IsStaticEligible { get; set; }
        /// <summary>Static data type of an `oluştur |X|: value.` symbol (auto-inferred or explicit).</summary>
        internal IrType? DataType { get; set; }
        /// <summary>`oluştur |X|: value.` data cell (Tam Sayı, Yazı, ...) as opposed to a Nesne.</summary>
        internal bool IsData { get; set; }
        /// <summary>Created through `oluştur`: bare assignments of another type are rejected (E_TYPE).</summary>
        internal bool TypeLocked { get; set; }
        internal SourceSpan Span { get; }
        internal string? DefinitionSource { get; set; }
        internal SourceSpan? DefinitionSpan { get; set; }

        internal Symbol(string name, string canonicalName, SymKind kind, Scope declScope, SourceSpan span)
        {
            Name = name;
            CanonicalName = canonicalName;
            WireName = Unicode15.Canonicalize(canonicalName);
            Kind = kind;
            DeclScope = declScope;
            Span = span;
        }
    }

    private sealed class Scope
    {
        internal int Id { get; }
        internal Scope? Parent { get; }
        internal Symbol? OwnerObject { get; }
        internal bool IsObjectInit { get; }
        internal bool IsCallableBody { get; }
        internal Dictionary<string, Symbol> Symbols { get; } = new(StringComparer.Ordinal);
        internal Dictionary<string, Symbol> SimilarNames { get; } = new(StringComparer.Ordinal);
        internal List<Symbol> LocalSlots { get; } = [];
        internal List<Symbol> ChildPureSlots { get; } = [];
        internal List<Symbol> ParametersByOrdinal { get; } = [];
        internal List<V07UseBaseStmt> BaseDirectives { get; } = [];
        internal Scope? EnclosingCallableScope => IsCallableBody ? this : Parent?.EnclosingCallableScope;
        internal Symbol? ReceiverOwner => OwnerObject ?? Parent?.ReceiverOwner;

        internal Scope(int id, Scope? parent, Symbol? ownerObject = null, bool isObjectInit = false, bool isCallableBody = false)
        {
            Id = id;
            Parent = parent;
            OwnerObject = ownerObject;
            IsObjectInit = isObjectInit;
            IsCallableBody = isCallableBody;
        }
    }

    private sealed record LowerContext(
        int FunctionIndex,
        ImmutableArray<Scope> EnvScopes,
        Symbol? SelfOwner,
        Scope? CallableScope);

    private sealed class Builder
    {
        private readonly SourceText source;
        private readonly IReadOnlyList<SourceText> sources;
        private readonly byte[]? libraryMetadata;
        private readonly string module;
        private readonly IReadOnlySet<string>? exports;
        private readonly bool optimize;
        private readonly IReadOnlyList<IrPrimitiveExport> primitives;
        private readonly bool trustedLibrary;
        private readonly List<V07Diagnostic> warnings;
        private readonly NstTable table;
        private readonly HashSet<(string, SourceSpan)> reportedWarnings = [];

        private readonly List<IrFunction> functions = [];
        private readonly List<IrImport> imports = [];
        private readonly List<IrGlobal> globals = [];
        private readonly List<IrPolicyRequest> policies = [];
        private readonly Dictionary<string, IrType> nominalTypes = new(StringComparer.Ordinal);

        private readonly List<Scope> allScopes = [];
        private readonly Dictionary<object, Scope> nodeScopes = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<V07ObjectDeclStmt, Symbol> objectSymbols = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<V07CallableDeclStmt, Symbol> callableSymbols = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<V07Stmt, bool> isRepeatingBlock = new(ReferenceEqualityComparer.Instance);
        private int instructions;
        private Scope rootScope = null!;

        internal Builder(
            IReadOnlyList<SourceText> sources,
            string module,
            CompilationProviders providers,
            IReadOnlySet<string>? exports,
            bool optimize,
            IReadOnlyList<IrPrimitiveExport> primitives,
            bool trustedLibrary,
            List<V07Diagnostic> warnings, NstTable table, byte[]? libraryMetadata = null)
        {
            this.source = sources[0];
            this.sources = sources;
            this.libraryMetadata = libraryMetadata;
            this.module = module;
            this.exports = exports;
            this.optimize = optimize;
            this.primitives = primitives;
            this.trustedLibrary = trustedLibrary;
            this.warnings = warnings;
            this.table = table;

            rootScope = NewScope(null);

            // Register nominal types from providers
            foreach (var (localName, nomType) in providers.NominalTypes)
                nominalTypes[localName] = nomType;

            // Register imports, globals, policies in canonical sorted order
            var importIndexByEntity = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var pair in providers.Imports.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                importIndexByEntity[pair.Key] = imports.Count;
                imports.Add(pair.Value);
            }
            var globalIndexByEntity = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var pair in providers.Globals.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                globalIndexByEntity[pair.Key] = globals.Count;
                globals.Add(pair.Value);
            }
            var policyIndexByEntity = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var pair in providers.Policies.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                policyIndexByEntity[pair.Key] = policies.Count;
                policies.Add(pair.Value);
            }

            var zeroSpan = new SourceSpan(new(0, 1, 1), new(0, 1, 1));
            foreach (var binding in providers.LocalBindings)
            {
                var localKey = binding.LocalName;
                if (importIndexByEntity.TryGetValue(binding.EntityId, out int impIdx))
                {
                    if (binding.FromKat && table.TryGetLocation(Fold(localKey), out var alias))
                        throw new V07CompileException(new("binder", "E_ÇAKIŞMA",
                            $"'{localKey}' adı çakışıyor. İlk tanım {Location(table.SourceName, alias)}.",
                            binding.DefinitionSpan, binding.DefinitionSource ?? source.Name));
                    var sym = new Symbol(localKey, localKey, SymKind.Import, rootScope, zeroSpan)
                    {
                        ImportIndex = impIdx,
                        Signature = imports[impIdx].Signature,
                        DefinitionSource = binding.DefinitionSource,
                        DefinitionSpan = binding.DefinitionSpan
                    };
                    var parts = localKey.Split('.');
                    var symbols = rootScope.Symbols;
                    foreach (var part in parts[..^1])
                    {
                        if (!symbols.TryGetValue(part, out var ns))
                            symbols[part] = ns = new Symbol(part, part, SymKind.NativeModule, rootScope, zeroSpan);
                        symbols = ns.Children;
                    }
                    symbols.Add(parts[^1], sym);
                }
                else if (globalIndexByEntity.TryGetValue(binding.EntityId, out int globIdx))
                {
                    var g = globals[globIdx];
                    var sym = new Symbol(localKey, localKey, SymKind.Global, rootScope, zeroSpan)
                    {
                        GlobalIndex = globIdx,
                        InferredType = g.Type,
                        DataType = g.Type,
                        TypeLocked = true
                    };
                    rootScope.Symbols[localKey] = sym;
                }
                else if (policyIndexByEntity.TryGetValue(binding.EntityId, out int polIdx))
                {
                    var p = policies[polIdx];
                    var sym = new Symbol(localKey, localKey, SymKind.HostRef, rootScope, zeroSpan)
                    {
                        PolicyIndex = polIdx,
                        InferredType = p.NominalType
                    };
                    rootScope.Symbols[localKey] = sym;
                }
            }
        }

        internal void AddLibraryDeclarations(IEnumerable<V07Stmt> declarations, bool reportWarnings = true)
        {
            foreach (var declaration in declarations)
            {
                var symbol = declaration switch
                {
                    V07ObjectDeclStmt obj => new Symbol(obj.RawName, obj.CanonicalName, SymKind.Template, rootScope, obj.NameSpan),
                    V07BindStmt bind => new Symbol(bind.Target.TargetName, bind.Target.CanonicalName, SymKind.Constant,
                        rootScope, bind.Target.Span) { Constant = bind.Value, InferredType = QuickInferExprType(bind.Value, rootScope) },
                    _ => throw new InvalidOperationException("Invalid library declaration.")
                };
                ValidateDeclaration(rootScope, symbol, reportWarnings: reportWarnings);
                rootScope.Symbols.Add(symbol.CanonicalName, symbol);
            }
        }

        internal void CheckImportedNames(ImmutableArray<V07Stmt> statements)
        {
            foreach (var statement in statements)
            {
                var declaration = statement switch
                {
                    V07ObjectDeclStmt obj => (obj.RawName, obj.CanonicalName, obj.NameSpan),
                    V07CallableDeclStmt verb => (verb.RawName, verb.CanonicalName, verb.NameSpan),
                    _ => default
                };
                if (declaration.CanonicalName is { } name && rootScope.Symbols.TryGetValue(name, out var first))
                    throw Collision(declaration.RawName!, declaration.NameSpan, Location(first));
            }
        }

        private Scope NewScope(Scope? parent, Symbol? ownerObject = null, bool isObjectInit = false, bool isCallableBody = false)
        {
            var s = new Scope(allScopes.Count, parent, ownerObject, isObjectInit, isCallableBody);
            allScopes.Add(s);
            return s;
        }

        private V07CompileException Fail(string code, string message, SourceSpan span, string stage = "binder") =>
            new(new(stage, code, message, span, SourceAt(span).Name, V07DiagnosticSeverity.Error));

        private SourceText SourceAt(SourceSpan span) => sources[span.Start.SourceIndex];

        private void Warn(string code, string message, SourceSpan span)
        {
            if (reportedWarnings.Add((code, span)))
                warnings.Add(new("binder", code, message, span, SourceAt(span).Name, V07DiagnosticSeverity.Warning));
        }

        private static string Location(string file, SourceSpan span) => $"{file}:{span.Start.Line}:{span.Start.Column}";
        private string Location(Symbol symbol) => Location(symbol.DefinitionSource ?? SourceAt(symbol.Span).Name, symbol.DefinitionSpan ?? symbol.Span);
        private static string Fold(string name) => Unicode15.Canonicalize(name);

        private V07CompileException Collision(string name, SourceSpan at, string first) =>
            Fail("E_ÇAKIŞMA", $"'{name}' adı çakışıyor. İlk tanım {first}.", at);

        private void ValidateDeclaration(Scope scope, Symbol sym, bool reportCase = true, bool reportWarnings = true)
        {
            var key = sym.CanonicalName;
            var folded = Fold(key);
            if (V07Lexer.IsCoreKeyword(folded))
                throw Collision(sym.Name, sym.Span, "<yerleşik>:1:1");
            if (table.TryGetLocation(folded, out var alias))
                throw Collision(sym.Name, sym.Span, Location(table.SourceName, alias));

            for (var candidate = scope; candidate is not null; candidate = candidate.Parent)
            {
                // Fields on distinct receivers can share a name without shadowing each other.
                if (scope.IsObjectInit && candidate != scope && candidate.IsObjectInit)
                    continue;
                if (candidate.Symbols.TryGetValue(key, out var first))
                    throw Collision(sym.Name, sym.Span, Location(first));
            }
            if (reportWarnings && scope.SimilarNames.TryGetValue(folded, out var similar) && similar.CanonicalName != key)
                Warn("U_BENZER_AD", $"'{sym.Name}' ve '{similar.Name}' yalnızca harf büyüklüğüyle ayrılıyor.", sym.Span);
            if (reportWarnings && reportCase && sym.Kind is SymKind.Callable or SymKind.InnerVerb && V2Naming.StartsUpper(sym.Name))
                Warn("U_FİİL_AD", $"Fiil adı küçük harfle başlamalıdır: '{sym.Name}'.", sym.Span);
            else if (reportWarnings && reportCase && sym.Kind is SymKind.PureData or SymKind.LiveObject or SymKind.Template or SymKind.Constant && !V2Naming.StartsUpper(sym.Name))
                Warn("U_NESNE_AD", $"Nesne adı büyük harfle başlamalıdır: '{sym.Name}'.", sym.Span);
            scope.SimilarNames.TryAdd(folded, sym);
            if (reportWarnings && !V2Naming.IsShortSpelling(sym.Name))
                Warn("U_KISA_AD", $"Kısa ve Türkçe bir ad kullanın: '{sym.Name}'.", sym.Span);
        }

        internal AppIr? Build(V07Program program, bool strict)
        {
            CollectStatements(program.Statements, rootScope, inObjectBody: false);
            ValidateOuterScopes();
            ValidateBaseScopes();
            AssignChildWireNames();
            if (strict && warnings.Count != 0)
                return null;

            var exportRecords = new List<IrExport>();
            int? entry = 0;

            if (exports is null)
            {
                if (primitives.Count != 0 || trustedLibrary)
                    throw Fail("E_EMIT_UNSUPPORTED", "Trusted primitives are restricted to .nbl libraries.", program.Span, "emit");

                var mainFn = new IrFunction("main", IrSignature.Empty, rootScope.LocalSlots.Count, 1, null, null);
                functions.Add(mainFn);
                var ctx = new LowerContext(0, [rootScope], null, null);
                LowerStatements(program.Statements, rootScope, ctx);
                var eofPos = source.ByteLength == 0 ? new SourcePosition(0, 1, 1) : program.Span.End;
                Emit(ctx, new(IrOp.End, new(eofPos, eofPos)));
            }
            else
            {
                entry = null;
                var declared = new HashSet<string>(StringComparer.Ordinal);
                foreach (var stmt in program.Statements)
                {
                    if (stmt is V07UseBaseStmt useBase)
                    {
                        ValidateUseBaseTarget(useBase, rootScope);
                        continue;
                    }
                    if (stmt is not V07CallableDeclStmt decl)
                        throw Fail("E_EMIT_UNSUPPORTED", "Kütüphane (.nbl) yalnızca üst düzey fonksiyon bildirimleri içerebilir.", stmt.Span, "emit");
                    var sym = callableSymbols[decl];
                    var exportName = Fold(sym.CanonicalName);
                    if (!exports.Contains(exportName))
                        throw Fail("E_EMIT_UNSUPPORTED", $"Üst düzey bildirim '{decl.RawName}' --export ile dışa aktarılmalıdır.", decl.Span, "emit");
                    var fnIdx = LowerCallableFunction(decl, sym, parentCtx: null, capturePc: null);
                    exportRecords.Add(new(exportName, fnIdx));
                    declared.Add(exportName);
                }
                foreach (var prim in primitives)
                {
                    var zeroSpan = new SourceSpan(new(0, 1, 1), new(0, 1, 1));
                    if (!exports.Contains(prim.ExportName))
                        throw Fail("E_EMIT_UNSUPPORTED", "Every library primitive must be explicitly exported.", zeroSpan, "emit");
                    if (!declared.Add(prim.ExportName))
                        throw Fail("E_EMIT_UNSUPPORTED", "Duplicate library primitive export: " + prim.ExportName, zeroSpan, "emit");
                    var fnIdx = EmitPrimitive(prim, zeroSpan);
                    exportRecords.Add(new(prim.ExportName, fnIdx));
                }
                if ((declared.Count == 0 && libraryMetadata is null) || !declared.SetEquals(exports))
                    throw Fail("E_EMIT_UNSUPPORTED", "Library exports do not match rootless declarations.", program.Span, "emit");
            }

            var ir = new AppIr(functions, sources.Select(s => new IrSource(s.Name, s.ByteLength)).ToArray(), entry, imports, exportRecords)
            {
                Globals = globals,
                Policies = policies,
                IsTrustedLibrary = trustedLibrary,
                LibraryMetadata = libraryMetadata
            };
            IrVerifier.Verify(ir);
            return ir;
        }

        // ==================== PHASE 1: DECLARATION & SCOPE COLLECTION ====================

        private void CollectStatements(ImmutableArray<V07Stmt> stmts, Scope scope, bool inObjectBody)
        {
            foreach (var stmt in stmts)
            {
                switch (stmt)
                {
                    case V07ObjectDeclStmt obj:
                    {
                        var sym = new Symbol(obj.RawName, obj.CanonicalName, SymKind.LiveObject, scope, obj.NameSpan);
                        RegisterSlotOrChild(scope, sym, inObjectBody);
                        objectSymbols[obj] = sym;
                        ApplyDeclaredType(sym, obj, scope);
                        if (obj.Body is { } body)
                        {
                            var objScope = NewScope(scope, ownerObject: sym, isObjectInit: true);
                            nodeScopes[obj] = objScope;
                            CollectStatements(body, objScope, inObjectBody: true);
                            if (sym.HasInnerVerbs)
                                sym.InferredType = new IrType(9, Fold(sym.CanonicalName), module);
                            else
                                sym.InferredType = IrType.List;
                        }
                        else
                        {
                            sym.InferredType = IrType.List;
                        }
                        break;
                    }

                    case V07CallableDeclStmt fn:
                    {
                        CollectCallable(fn, scope, inObjectBody, register: true);
                        break;
                    }

                    case V07BindStmt bind:
                    {
                        if (bind.Value is V07FiilLiteralExpr fiilLit)
                        {
                            if (inObjectBody)
                                throw Fail("E_CONTEXT", "Nesne gövdesinde 'Ad: Fiil { ... }' yerine 'Fiil oluştur |Ad|: { ... }' kullanın.", bind.Span);
                            // New Fiil symbol with its own slot; becomes visible in this scope when the bind executes.
                            CollectCallable(fiilLit.Decl, scope, inObjectBody: false, register: false);
                            break;
                        }
                        if (bind.Target.Owner is null && !bind.Target.StartsFromSelf)
                        {
                            var existing = LookupExact(scope, bind.Target.CanonicalName, inObjectBody);
                            if (existing is not null)
                                CheckBareAssignment(existing, bind.Value, scope, bind.Span);
                            if (existing is null)
                            {
                                var sym = new Symbol(bind.Target.TargetName, bind.Target.CanonicalName, SymKind.PureData, scope, bind.Target.Span);
                                RegisterSlotOrChild(scope, sym, inObjectBody);
                                sym.InferredType = QuickInferExprType(bind.Value, scope);
                                sym.DataType = sym.InferredType;
                                sym.TypeLocked = true;
                            }
                            else
                            {
                                if (existing.Kind is SymKind.Callable or SymKind.InnerVerb)
                                    existing.Rebound = true;
                                if (existing.Kind == SymKind.PureData && existing.InferredType is null)
                                    existing.DataType = existing.InferredType = QuickInferExprType(bind.Value, scope);
                            }
                        }
                        break;
                    }

                    case V07UseBaseStmt useBase:
                        scope.BaseDirectives.Add(useBase);
                        break;

                    case V07ConditionalStmt cond:
                        CollectStatements([cond.ThenBranch], scope, inObjectBody);
                        break;

                    case V07BlockStmt block:
                    {
                        bool repeats = ContainsOwnRepeat(block.Statements);
                        isRepeatingBlock[block] = repeats;
                        var bScope = NewScope(scope);
                        nodeScopes[block] = bScope;
                        CollectStatements(block.Statements, bScope, inObjectBody: false);
                        break;
                    }
                }
            }
        }

        /// <summary>Declares a Fiil (top-level, nested, or object-inner). Unregistered symbols only get a slot.</summary>
        private Symbol CollectCallable(V07CallableDeclStmt fn, Scope scope, bool inObjectBody, bool register)
        {
            bool inner = inObjectBody;
            var sym = new Symbol(fn.RawName, fn.CanonicalName, inner ? SymKind.InnerVerb : SymKind.Callable, scope, fn.NameSpan)
            {
                CallableAst = fn,
                InferredType = IrType.Command
            };
            if (register)
                RegisterSlotOrChild(scope, sym, inObjectBody);
            else
                AllocateLocalSlot(scope, sym);
            if (inner && scope.OwnerObject is { } owner)
                owner.HasInnerVerbs = true;

            var bodyScope = NewScope(scope, ownerObject: inner ? scope.OwnerObject : null, isObjectInit: false, isCallableBody: true);
            nodeScopes[fn] = bodyScope;
            sym.Signature = BuildSignature(fn, inner ? scope.OwnerObject : null, bodyScope);
            callableSymbols[fn] = sym;

            CollectStatements(fn.Body, bodyScope, inObjectBody: false);
            return sym;
        }

        private void AllocateLocalSlot(Scope scope, Symbol sym)
        {
            if (scope.LocalSlots.Count >= MaxLocals)
                throw Fail("E_RESOURCE", "Yerel değişken sınırı aşıldı.", sym.Span);
            sym.LocalSlot = scope.LocalSlots.Count;
            scope.LocalSlots.Add(sym);
        }

        // ---- Type contract: automatic inference, explicit lock, bare re-assignment rejection ----

        private static string TypeDisplay(IrType t) => t.Kind switch
        {
            1 => "Tam Sayı",
            2 => "Ondalıklı Sayı",
            3 => "Byte",
            4 => "Karakter",
            5 => "Yazı",
            7 => "Liste",
            _ => "Tür"
        };

        /// <summary>Maps a built-in data type word to its IR type; null for Nesne/Fiil. Throws E_TYPE for unknown names.</summary>
        private IrType? ResolveDataType(V07TypeRef typeRef) => typeRef.CanonicalName switch
        {
            "tam" or "sayı" or "tam sayı" => new IrType(1),
            "ondalıklı sayı" => new IrType(2),
            "byte" => new IrType(3),
            "karakter" => new IrType(4),
            "yazı" => new IrType(5),
            "liste" => IrType.List,
            "nesne" => null,
            _ => throw Fail("E_TYPE", $"Tanımsız tür adı: '{typeRef.RawName}'.", typeRef.Span)
        };

        private void ApplyDeclaredType(Symbol sym, V07ObjectDeclStmt obj, Scope scope)
        {
            IrType? declared = null;
            if (obj.DeclaredType is { } dt)
            {
                declared = ResolveDataType(dt);
                if (declared is null && obj.InitialValue is not null)
                    throw Fail("E_TYPE", "Nesne bir blok ile oluşturulur; değer atanamaz.", obj.Span);
                if (declared is not null && obj.Body is not null)
                    throw Fail("E_TYPE", $"'{dt.RawName}' türüne blok atanamaz.", obj.Span);
            }

            if (obj.InitialValue is not { } initial)
                return;

            sym.IsData = true;
            sym.TypeLocked = true;
            var inferred = QuickInferExprType(initial, scope);
            if (declared is null && obj.PrototypeDefault is { } defaultValue)
                declared = QuickInferExprType(defaultValue, scope);
            if (obj.DeclaredType?.CanonicalName == "sayı" && inferred is { Kind: 1 or 2 })
                declared = inferred;
            if (declared is not null)
            {
                if (inferred is not null && inferred.Kind != declared.Kind)
                    throw Fail("E_TYPE",
                        $"Tür uyuşmazlığı: '{(obj.DeclaredType?.RawName ?? TypeDisplay(declared))}' türüne {TypeDisplay(inferred)} değeri atanamaz.",
                        initial.Span);
                sym.DataType = declared;
            }
            else
            {
                sym.DataType = inferred;
            }
        }

        private void CheckBareAssignment(Symbol existing, V07Expr value, Scope scope, SourceSpan at)
        {
            if (value is V07FiilLiteralExpr)
                return;
            if (value is V07TypedValueExpr typed)
            {
                var want = ResolveDataType(typed.Type)
                    ?? throw Fail("E_TYPE", "Nesne türüne değer atanamaz.", typed.Span);
                var innerType = QuickInferExprType(typed.Inner, scope);
                if (innerType is not null && innerType.Kind != want.Kind)
                    throw Fail("E_TYPE",
                        $"Tür uyuşmazlığı: '{typed.Type.RawName}' türü {TypeDisplay(innerType)} değeriyle oluşturulamaz.",
                        typed.Inner.Span);
                existing.DataType = want;
                if (existing.Kind == SymKind.PureData)
                    existing.InferredType = want;
                return;
            }
            if (!existing.TypeLocked || existing.DataType is not { } current)
                return;
            var rhs = QuickInferExprType(value, scope);
            if (rhs is not null && rhs.Kind != current.Kind)
                throw Fail("E_TYPE",
                    $"Tür uyuşmazlığı: '{existing.Name}' {TypeDisplay(current)} türünde; {TypeDisplay(rhs)} değeri atanamaz. " +
                    $"Türü değiştirmek için '{existing.Name}: {TypeDisplay(rhs)} <değer>.' yazın.",
                    value.Span);
        }

        private void RegisterSlotOrChild(Scope scope, Symbol sym, bool inObjectBody)
        {
            ValidateDeclaration(scope, sym);
            scope.Symbols.Add(sym.CanonicalName, sym);
            if (inObjectBody && scope.OwnerObject is { } owner)
            {
                sym.IsChildSlot = true;
                sym.OwnerObject = owner;
                owner.Children[sym.CanonicalName] = sym;
                if (sym.Kind == SymKind.PureData)
                    scope.ChildPureSlots.Add(sym);
            }
            else
            {
                if (scope.LocalSlots.Count >= MaxLocals)
                    throw Fail("E_RESOURCE", "Yerel değişken sınırı aşıldı.", sym.Span);
                sym.LocalSlot = scope.LocalSlots.Count;
                scope.LocalSlots.Add(sym);
            }
        }

        private static bool ContainsOwnRepeat(ImmutableArray<V07Stmt> stmts)
        {
            foreach (var s in stmts)
            {
                if (s is V07RepeatStmt) return true;
                if (s is V07ConditionalStmt c && ContainsOwnRepeat([c.ThenBranch])) return true;
            }
            return false;
        }

        private IrSignature BuildSignature(V07CallableDeclStmt fn, Symbol? innerOwner, Scope bodyScope)
        {
            IrParameter? receiver = innerOwner is null
                ? null
                : new IrParameter(new IrType(9, Fold(innerOwner.CanonicalName), module), AbiRights.Inner, AbiArgumentMode.Ref);
            IrParameter? destination = null;
            var explicitParams = new List<IrParameter>();
            var convention = innerOwner is null ? AbiCallConvention.Ordinary : AbiCallConvention.Inner;

            for (int i = 0; i < fn.Parameters.Length; i++)
            {
                var p = fn.Parameters[i];
                var irType = ResolveTypeRef(p.Type);
                bool isNominal = irType.Kind == 9;
                var mode = isNominal ? AbiArgumentMode.Ref : AbiArgumentMode.Value;
                var roles = isNominal ? AbiRights.Transfer : AbiRights.Read;
                int ordinal = i + 1;

                bool isDest = innerOwner is not null && i == 0 && isNominal;
                if (isDest)
                    destination = new IrParameter(irType, AbiRights.Transfer, AbiArgumentMode.Ref);
                else
                    explicitParams.Add(new IrParameter(irType, roles, mode));

                var paramName = p.CanonicalName ?? $"__param_{ordinal}";
                var paramSym = new Symbol(p.Name ?? paramName, paramName, SymKind.Parameter, bodyScope, p.Span)
                {
                    ParamOrdinal = ordinal,
                    ParamIsDestination = isDest,
                    ParamMode = mode,
                    InferredType = irType
                };
                bodyScope.ParametersByOrdinal.Add(paramSym);
                if (p.CanonicalName is not null)
                {
                    ValidateDeclaration(bodyScope, paramSym, reportCase: false);
                    bodyScope.Symbols.Add(p.CanonicalName, paramSym);
                }
            }

            return new IrSignature(convention, receiver, destination, explicitParams);
        }

        private IrType ResolveTypeRef(V07TypeRef typeRef) => typeRef.CanonicalName switch
        {
            "tam" or "sayı" or "tam sayı" => new IrType(1),
            "ondalıklı sayı" => new IrType(2),
            "byte" => new IrType(3),
            "karakter" => new IrType(4),
            "yazı" => new IrType(5),
            "komut" => IrType.Command,
            "liste" => IrType.List,
            _ when nominalTypes.TryGetValue(Fold(typeRef.CanonicalName), out var nom) => nom,
            _ => Lookup(rootScope, typeRef.CanonicalName) is { Kind: SymKind.LiveObject } obj
                ? new IrType(9, Fold(obj.CanonicalName), module)
                : throw Fail("E_TYPE", $"Tanımsız tür adı: '{typeRef.RawName}'.", typeRef.Span)
        };

        private static Symbol? LookupExact(Scope scope, string key, bool memberDeclaration = false)
        {
            for (var s = scope; s is not null; s = s.Parent)
                if ((!memberDeclaration || s == scope || !s.IsObjectInit) &&
                    s.Symbols.TryGetValue(key, out var sym))
                    return sym;
            return null;
        }

        private static bool FindSymbol(Dictionary<string, Symbol> members, string key, out Symbol symbol)
        {
            if (members.TryGetValue(key, out symbol!))
                return true;
            var folded = Fold(key);
            Symbol? match = null;
            foreach (var pair in members)
            {
                if (Fold(pair.Key) != folded)
                    continue;
                if (match is not null)
                    return false;
                match = pair.Value;
            }
            symbol = match!;
            return match is not null;
        }

        private Symbol? Lookup(Scope scope, string key)
        {
            if (LookupExact(scope, key) is { } exact)
                return exact;
            for (var s = scope; s is not null; s = s.Parent)
                if (FindSymbol(s.Symbols, key, out var sym))
                    return sym;
            return null;
        }

        private void AssignChildWireNames()
        {
            foreach (var scope in allScopes.Where(s => s.IsObjectInit))
            {
                var children = scope.OwnerObject!.Children.Values;
                var taken = children.Select(s => s.WireName).ToHashSet(StringComparer.Ordinal);
                var emitted = new HashSet<string>(StringComparer.Ordinal);
                int serial = 0;
                foreach (var child in children)
                {
                    if (emitted.Add(child.WireName))
                        continue;
                    string key;
                    do key = $"yerel n{serial++}"; while (!taken.Add(key));
                    child.WireName = key;
                }
            }
        }

        private void ValidateOuterScopes()
        {
            foreach (var scope in allScopes)
                foreach (var sym in scope.Symbols.Values)
                    for (var outer = scope.Parent; outer is not null; outer = outer.Parent)
                    {
                        if (scope.IsObjectInit && outer.IsObjectInit)
                            continue;
                        if (outer.Symbols.TryGetValue(sym.CanonicalName, out var prior))
                        {
                            var first = prior.Span.Start.ByteOffset <= sym.Span.Start.ByteOffset ? prior : sym;
                            var second = ReferenceEquals(first, prior) ? sym : prior;
                            throw Collision(second.Name, second.Span, Location(first));
                        }
                    }
        }

        private void ValidateBaseScopes()
        {
            foreach (var scope in allScopes)
            {
                if (scope.BaseDirectives.Count == 0)
                    continue;
                var visible = new Dictionary<string, Symbol>(StringComparer.Ordinal);
                for (var s = scope; s is not null; s = s.Parent)
                    foreach (var pair in s.Symbols)
                        visible.TryAdd(pair.Key, pair.Value);
                foreach (var directive in scope.BaseDirectives)
                {
                    var target = ValidateUseBaseTarget(directive, scope);
                    foreach (var child in target.Children.Values)
                    {
                        var key = child.Kind == SymKind.Import ? child.CanonicalName.Split('.')[^1] : child.CanonicalName;
                        if (visible.TryGetValue(key, out var first) && !ReferenceEquals(first, child))
                            throw Collision(key, directive.Target.Span, Location(first) + $"; ikinci tanım {Location(child)}");
                        visible[key] = child;
                    }
                }
            }
        }

        private Symbol? ResolveBaseTargetSymbol(V07Expr target, Scope scope) => target switch
        {
            V07NameExpr nm => Lookup(scope, nm.CanonicalName),
            V07EnterExpr enter => ResolveEnterChildSymbol(enter, scope),
            _ => null
        };

        private Symbol ValidateUseBaseTarget(V07UseBaseStmt useBase, Scope scope)
        {
            var rawTarget = SourceAt(useBase.Target.Span).GetText(useBase.Target.Span);
            var sym = ResolveBaseTargetSymbol(useBase.Target, scope)
                ?? throw Fail("E_UNRESOLVED", $"Eklenecek modül veya nesne bulunamadı: '{rawTarget}'.", useBase.Target.Span);
            if (sym.Kind is not (SymKind.NativeModule or SymKind.LiveObject) || sym.IsData)
                throw Fail("E_TYPE", $"'{rawTarget}' üzerinde 'kat' kullanılamaz; yalnızca modül, kütüphane veya canlı NESNE eklenebilir.", useBase.Target.Span);
            return sym;
        }

        private Symbol? LookupWithBase(Scope scope, string canonical, SourceSpan at, out V07Expr? baseOwnerExpr)
        {
            for (var s = scope; s is not null; s = s.Parent)
            {
                if (FindSymbol(s.Symbols, canonical, out var direct))
                {
                    baseOwnerExpr = null;
                    return direct;
                }
                if (s.BaseDirectives.Count == 0)
                    continue;

                List<(Symbol TargetSym, Symbol Child, V07Expr TargetExpr)>? matches = null;
                foreach (var directive in s.BaseDirectives)
                {
                    var targetSym = ResolveBaseTargetSymbol(directive.Target, s);
                    if (targetSym is null || targetSym.Kind is not (SymKind.NativeModule or SymKind.LiveObject) || targetSym.IsData)
                        continue;
                    if (!FindSymbol(targetSym.Children, canonical, out var child))
                        continue;
                    matches ??= [];
                    if (!matches.Any(m => ReferenceEquals(m.Child, child)))
                        matches.Add((targetSym, child, directive.Target));
                }
                if (matches is { Count: 1 })
                {
                    baseOwnerExpr = matches[0].TargetExpr;
                    return matches[0].Child;
                }
                if (matches is { Count: > 1 })
                {
                    var owners = string.Join(", ", matches.Select(m => $"'{m.TargetSym.Name}'"));
                    throw Fail("E_AMBIG",
                        $"Belirsiz ad: '{canonical}' birden fazla temel alınan modülde/nesnede bulunuyor ({owners}). '<Modül>'deki <Ad>' biçiminde açıkça belirtin.",
                        at);
                }
            }
            baseOwnerExpr = null;
            return null;
        }

        private Symbol? TryLookupWithBase(Scope scope, string canonical, out V07Expr? baseOwnerExpr)
        {
            for (var s = scope; s is not null; s = s.Parent)
            {
                if (FindSymbol(s.Symbols, canonical, out var direct))
                {
                    baseOwnerExpr = null;
                    return direct;
                }
                if (s.BaseDirectives.Count == 0)
                    continue;

                (Symbol Child, V07Expr TargetExpr)? found = null;
                bool ambiguous = false;
                foreach (var directive in s.BaseDirectives)
                {
                    var targetSym = ResolveBaseTargetSymbol(directive.Target, s);
                    if (targetSym is null || targetSym.Kind is not (SymKind.NativeModule or SymKind.LiveObject) || targetSym.IsData)
                        continue;
                    if (!FindSymbol(targetSym.Children, canonical, out var child))
                        continue;
                    if (found is { } prev && !ReferenceEquals(prev.Child, child))
                    {
                        ambiguous = true;
                        break;
                    }
                    found = (child, directive.Target);
                }
                if (ambiguous)
                {
                    baseOwnerExpr = null;
                    return null;
                }
                if (found is { } single)
                {
                    baseOwnerExpr = single.TargetExpr;
                    return single.Child;
                }
            }
            baseOwnerExpr = null;
            return null;
        }

        private IrType? QuickInferExprType(V07Expr expr, Scope scope) => expr switch
        {
            V07LiteralExpr l => l.Kind switch
            {
                LiteralKind.Integer => new IrType(1),
                LiteralKind.Decimal => new IrType(2),
                LiteralKind.Byte => new IrType(3),
                LiteralKind.Character => new IrType(4),
                LiteralKind.Text => new IrType(5),
                _ => null
            },
            V07BoolExpr => new IrType(1),
            V07ListExpr => IrType.List,
            V07GroupExpr g => QuickInferExprType(g.Inner, scope),
            V07NameExpr n => TryLookupWithBase(scope, n.CanonicalName, out _) is { Kind: not (SymKind.Callable or SymKind.InnerVerb or SymKind.Import) } ns
                ? ns.DataType ?? ns.InferredType : null,
            V07FiilRefExpr => IrType.Command,
            V07TypedValueExpr tv => ResolveDataType(tv.Type),
            V07UnaryExpr u => u.Operator == "NOT" ? new IrType(1) : QuickInferExprType(u.Operand, scope),
            V07BinaryExpr b => b.Operator == "EQ"
                ? new IrType(1)
                : InferBinaryType(b.Operator, QuickInferExprType(b.Left, scope), QuickInferExprType(b.Right, scope)),
            _ => null
        };

        private static IrType? InferBinaryType(string op, IrType? left, IrType? right)
        {
            if (op == "PLUS")
            {
                if (left?.Kind == 7 || right?.Kind == 7) return IrType.List;
                if (left?.Kind == 5 || right?.Kind == 5) return new IrType(5);
            }
            if (left?.Kind == 2 || right?.Kind == 2) return new IrType(2);
            if (left?.Kind == 1 && right?.Kind == 1) return new IrType(1);
            return null;
        }

        // ==================== PHASE 2: LOWERING TO ABI 1.1 IR ====================

        private List<IrInstruction> Code(LowerContext c) => functions[c.FunctionIndex].Code;

        private int Emit(LowerContext c, IrInstruction ins)
        {
            if (++instructions > MaxRecords)
                throw Fail("E_RESOURCE", "ABI komut sınırı aşıldı.", ins.Span, "emit");
            int pc = Code(c).Count;
            Code(c).Add(ins with { Source = ins.Span.Start.SourceIndex });
            return pc;
        }

        private void Patch(LowerContext c, int branchPc)
        {
            var code = Code(c);
            code[branchPc] = code[branchPc] with { X = (uint)code.Count };
        }

        private int DepthOf(LowerContext c, Scope targetScope, SourceSpan at)
        {
            for (int i = 0; i < c.EnvScopes.Length; i++)
                if (ReferenceEquals(c.EnvScopes[i], targetScope))
                    return i;
            throw Fail("E_CONTEXT", "Kapsam dışındaki değişkene erişilemiyor.", at);
        }

        private void EmitOwnerRef(Symbol ownerObj, LowerContext c, SourceSpan at)
        {
            if (c.SelfOwner is not null && ReferenceEquals(c.SelfOwner, ownerObj))
            {
                Emit(c, new(IrOp.Self, at));
                return;
            }
            EmitSymbolPlace(ownerObj, c, at);
            Emit(c, new(IrOp.SlotRef, at));
        }

        private void EmitSymbolPlace(Symbol sym, LowerContext c, SourceSpan at)
        {
            switch (sym.Kind)
            {
                case SymKind.Global:
                    Emit(c, new(IrOp.Global, at, (uint)sym.GlobalIndex));
                    return;
                default:
                    if (sym.IsChildSlot && sym.OwnerObject is { } owner)
                    {
                        EmitOwnerRef(owner, c, at);
                        Emit(c, new(IrOp.Child, at, Symbol: sym.WireName));
                        return;
                    }
                    int depth = DepthOf(c, sym.DeclScope, at);
                    Emit(c, new(IrOp.Local, at, (uint)sym.LocalSlot, (uint)depth));
                    return;
            }
        }

        /// <summary>Parameters are frame-local: a nested Fiil cannot read its enclosing Fiil's parameters.</summary>
        private void RequireOwnParameter(Symbol sym, LowerContext c, SourceSpan at)
        {
            if (c.CallableScope is { } cs && !ReferenceEquals(sym.DeclScope, cs))
                throw Fail("E_CONTEXT", $"İç fiil, dış fiilin '{sym.Name}' parametresini yakalayamaz; değeri argüman olarak geçirin.", at);
        }

        private void EmitSymbolRef(Symbol sym, LowerContext c, SourceSpan at)
        {
            if (sym.Kind == SymKind.HostRef)
            {
                Emit(c, new(IrOp.HostRef, at, (uint)sym.PolicyIndex));
                return;
            }
            if (sym.Kind == SymKind.Parameter)
            {
                RequireOwnParameter(sym, c, at);
                if (sym.ParamIsDestination)
                    Emit(c, new(IrOp.Destination, at));
                else
                    Emit(c, new(IrOp.ParameterRef, at, (uint)sym.ParamOrdinal));
                return;
            }
            EmitSymbolPlace(sym, c, at);
            Emit(c, new(IrOp.SlotRef, at));
        }

        private void LowerStatements(ImmutableArray<V07Stmt> stmts, Scope scope, LowerContext c)
        {
            foreach (var stmt in stmts)
                LowerStatement(stmt, scope, c);
        }

        private void LowerStatement(V07Stmt stmt, Scope scope, LowerContext c)
        {
            switch (stmt)
            {
                case V07ObjectDeclStmt obj:
                    LowerObjectDecl(obj, scope, c);
                    return;

                case V07CallableDeclStmt fn:
                    LowerCallableDecl(fn, scope, c);
                    return;

                case V07BindStmt { Value: V07FiilLiteralExpr fiilLit }:
                {
                    // `Ekran: Fiil { ... }`: the name becomes a (parameterless/parametered) Fiil from here on.
                    var fsym = callableSymbols[fiilLit.Decl];
                    scope.Symbols[fsym.CanonicalName] = fsym;
                    LowerCallableDecl(fiilLit.Decl, scope, c);
                    return;
                }

                case V07BindStmt bind:
                    LowerBindStmt(bind, scope, c);
                    return;

                case V07ConditionalStmt cond:
                    LowerConditionalStmt(cond, scope, c);
                    return;

                case V07RepeatStmt rep:
                    Emit(c, new(IrOp.Repeat, rep.Span));
                    return;

                case V07BlockStmt block:
                    LowerBlockStmt(block, c);
                    return;

                case V07EmitStmt emit:
                    LowerEmitStmt(emit, scope, c);
                    return;

                case V07DestroyStmt destroy:
                    LowerDestroyStmt(destroy, scope, c);
                    return;

                case V07UseBaseStmt useBase:
                    ValidateUseBaseTarget(useBase, scope);
                    return;

                case V07RoleCommandStmt cmd:
                    LowerRoleCall(cmd.Target, cmd.TargetRole, cmd.TargetRoleSpan, cmd.Destination, cmd.DestinationRoleSpan,
                        cmd.ExplicitArgs, cmd.TailWords, cmd.Span, scope, c, expectValue: false);
                    Emit(c, new(IrOp.Drop, cmd.Span));
                    return;

                case V07ExprStmt exprStmt:
                    LowerExprStatement(exprStmt, scope, c);
                    return;
            }
        }

        private void LowerObjectDecl(V07ObjectDeclStmt obj, Scope scope, LowerContext c)
        {
            var sym = objectSymbols[obj];
            var at = obj.NameSpan;
            bool isChild = sym.IsChildSlot && sym.OwnerObject is not null;

            // Guard with IS_INIT / HAS_CHILD so live NESNE persists across tekrarla. iterations!
            if (isChild)
            {
                EmitOwnerRef(sym.OwnerObject!, c, at);
                Emit(c, new(IrOp.HasChild, at, Symbol: sym.WireName));
            }
            else
            {
                EmitSymbolPlace(sym, c, at);
                Emit(c, new(IrOp.IsInit, at));
            }
            int brCreate = Emit(c, new(IrOp.BranchFalse, at));
            int jmpDone = Emit(c, new(IrOp.Jump, at));
            Patch(c, brCreate);

            var objType = sym.HasInnerVerbs ? new IrType(9, Fold(sym.CanonicalName), module) : IrType.List;
            if (isChild)
            {
                EmitOwnerRef(sym.OwnerObject!, c, at);
                Emit(c, new(IrOp.NewChild, at, Z: None, Type: objType, Symbol: sym.WireName));
            }
            else
            {
                EmitSymbolPlace(sym, c, at);
                Emit(c, new(IrOp.New, at, Y: None, Type: objType));
            }
            Emit(c, new(IrOp.Drop, at));

            if (obj.Body is { } body)
            {
                var objScope = nodeScopes[obj];
                Emit(c, new(IrOp.EnvEnter, obj.Span, (uint)objScope.LocalSlots.Count));
                var innerCtx = c with { EnvScopes = c.EnvScopes.Insert(0, objScope) };
                // Create child slots for implicit pure-data children before executing initializer body
                foreach (var childPure in objScope.ChildPureSlots)
                {
                    EmitOwnerRef(sym, innerCtx, childPure.Span);
                    Emit(innerCtx, new(IrOp.NewChild, childPure.Span, Z: None, Type: IrType.List, Symbol: childPure.WireName));
                    Emit(innerCtx, new(IrOp.Drop, childPure.Span));
                }
                LowerStatements(body, objScope, innerCtx);
                Emit(c, new(IrOp.EnvExit, obj.Span));
            }
            else if (obj.InitialValue is { } initExpr)
            {
                EmitSymbolPlace(sym, c, at);
                LowerValue(initExpr, scope, c, unwrapSingletonResult: true);
                Emit(c, new(IrOp.Bind, at));
            }

            Patch(c, jmpDone);
        }

        private void LowerCallableDecl(V07CallableDeclStmt fn, Scope scope, LowerContext c)
        {
            var sym = callableSymbols[fn];
            var at = fn.NameSpan;
            bool isChild = sym.IsChildSlot && sym.OwnerObject is not null;

            if (isChild)
            {
                EmitOwnerRef(sym.OwnerObject!, c, at);
                Emit(c, new(IrOp.HasChild, at, Symbol: sym.WireName));
            }
            else
            {
                EmitSymbolPlace(sym, c, at);
                Emit(c, new(IrOp.IsInit, at));
            }
            int brCreate = Emit(c, new(IrOp.BranchFalse, at));
            int jmpDone = Emit(c, new(IrOp.Jump, at));
            Patch(c, brCreate);

            if (isChild)
                EmitOwnerRef(sym.OwnerObject!, c, at);
            else
                EmitSymbolPlace(sym, c, at);

            int newPc = Code(c).Count;
            bool captureFree = !isChild && c.FunctionIndex == 0 && c.EnvScopes.Length == 1 &&
                IsCaptureFree(fn, nodeScopes[fn]);
            bool useStatic = captureFree && !sym.Rebound;

            sym.IsStaticEligible = useStatic;
            int fnIdx = LowerCallableFunction(fn, sym, useStatic ? null : c, useStatic ? null : newPc);
            sym.FunctionIndex = fnIdx;

            if (isChild)
                Emit(c, new(IrOp.NewChild, at, Z: (uint)fnIdx, Type: IrType.Command, Symbol: sym.WireName));
            else
                Emit(c, new(IrOp.New, at, Y: (uint)fnIdx, Type: IrType.Command));
            Emit(c, new(IrOp.Drop, at));

            Patch(c, jmpDone);
        }

        private int LowerCallableFunction(V07CallableDeclStmt fn, Symbol sym, LowerContext? parentCtx, int? capturePc)
        {
            if (functions.Count >= MaxRecords)
                throw Fail("E_RESOURCE", "Fonksiyon sayısı ABI sınırını aşıyor.", fn.Span, "emit");
            var bodyScope = nodeScopes[fn];
            int fnIdx = functions.Count;
            var irFn = new IrFunction(
                Fold(sym.CanonicalName),
                sym.Signature!,
                bodyScope.LocalSlots.Count,
                0,
                parentCtx?.FunctionIndex,
                capturePc);
            functions.Add(irFn);
            sym.FunctionIndex = fnIdx;

            var envScopes = parentCtx is null
                ? ImmutableArray.Create(bodyScope)
                : parentCtx.EnvScopes.Insert(0, bodyScope);
            var bodyCtx = new LowerContext(fnIdx, envScopes, sym.Kind == SymKind.InnerVerb ? sym.OwnerObject : null, bodyScope);
            LowerStatements(fn.Body, bodyScope, bodyCtx);
            Emit(bodyCtx, new(IrOp.End, fn.NameSpan));
            return fnIdx;
        }

        private bool IsCaptureFree(V07CallableDeclStmt fn, Scope bodyScope)
        {
            if (callableSymbols.TryGetValue(fn, out var fnSym) && fnSym.Kind == SymKind.InnerVerb) return false;
            return !UsesOuterLocal(fn.Body, bodyScope);
        }

        private bool UsesOuterLocal(ImmutableArray<V07Stmt> stmts, Scope callableScope)
        {
            foreach (var s in stmts)
            {
                switch (s)
                {
                    case V07BindStmt b:
                        if (b.Target.Owner is not null && ExprUsesOuterLocal(b.Target.Owner, callableScope)) return true;
                        if (b.Target.Owner is null && !b.Target.StartsFromSelf)
                        {
                            var target = Lookup(callableScope, b.Target.CanonicalName);
                            if (IsOuterLocalSymbol(target, callableScope)) return true;
                        }
                        if (ExprUsesOuterLocal(b.Value, callableScope)) return true;
                        break;
                    case V07ConditionalStmt c:
                        if (ExprUsesOuterLocal(c.Condition, callableScope) || UsesOuterLocal([c.ThenBranch], callableScope)) return true;
                        break;
                    case V07BlockStmt blk:
                        if (UsesOuterLocal(blk.Statements, nodeScopes[blk])) return true;
                        break;
                    case V07EmitStmt e:
                        if (ExprUsesOuterLocal(e.Value, callableScope)) return true;
                        break;
                    case V07DestroyStmt d:
                        if (ExprUsesOuterLocal(d.Target, callableScope)) return true;
                        break;
                    case V07RoleCommandStmt rc:
                        if (ExprUsesOuterLocal(rc.Target, callableScope)) return true;
                        if (rc.Destination is not null && ExprUsesOuterLocal(rc.Destination, callableScope)) return true;
                        if (rc.ExplicitArgs.Any(a => ExprUsesOuterLocal(a, callableScope))) return true;
                        break;
                    case V07ExprStmt es:
                        if (ExprUsesOuterLocal(es.Expression, callableScope)) return true;
                        break;
                    case V07ObjectDeclStmt obj:
                        if (obj.InitialValue is not null && ExprUsesOuterLocal(obj.InitialValue, callableScope)) return true;
                        if (obj.Body is { } ob && UsesOuterLocal(ob, nodeScopes[obj])) return true;
                        break;
                    case V07CallableDeclStmt nested:
                        if (UsesOuterLocal(nested.Body, nodeScopes[nested])) return true;
                        break;
                }
            }
            return false;
        }

        private bool ExprUsesOuterLocal(V07Expr expr, Scope scope) => expr switch
        {
            V07NameExpr n => NameUsesOuterLocal(n, scope),
            V07FiilRefExpr r => ExprUsesOuterLocal(r.Target, scope),
            V07PipeExpr p => ExprUsesOuterLocal(p.Callee, scope) || p.Args.Any(a => ExprUsesOuterLocal(a, scope)),
            V07TypedValueExpr tv => ExprUsesOuterLocal(tv.Inner, scope),
            V07FiilLiteralExpr fl => UsesOuterLocal(fl.Decl.Body, nodeScopes[fl.Decl]),
            V07GroupExpr g => ExprUsesOuterLocal(g.Inner, scope),
            V07GroupedResultExpr gr => gr.Items.Any(i => ExprUsesOuterLocal(i, scope)),
            V07ListExpr l => l.Items.Any(i => ExprUsesOuterLocal(i, scope)),
            V07UnaryExpr u => ExprUsesOuterLocal(u.Operand, scope),
            V07BinaryExpr b => ExprUsesOuterLocal(b.Left, scope) || ExprUsesOuterLocal(b.Right, scope),
            V07EnterExpr e => ExprUsesOuterLocal(e.Owner, scope),
            V07RoleExpr r => ExprUsesOuterLocal(r.Operand, scope),
            V07SelectExpr s => ExprUsesOuterLocal(s.Target, scope) || s.Coordinates.Any(x => ExprUsesOuterLocal(x, scope)),
            V07RoleCallExpr rc => ExprUsesOuterLocal(rc.Target, scope) ||
                (rc.Destination is not null && ExprUsesOuterLocal(rc.Destination, scope)) ||
                rc.ExplicitArgs.Any(a => ExprUsesOuterLocal(a, scope)),
            _ => false
        };

        private bool NameUsesOuterLocal(V07NameExpr name, Scope scope)
        {
            var symbol = TryLookupWithBase(scope, name.CanonicalName, out var owner);
            if (symbol is null && SplitReference(name) is (V07NameExpr target, not null))
                symbol = TryLookupWithBase(scope, target.CanonicalName, out owner);
            return owner is not null ? ExprUsesOuterLocal(owner, scope) : IsOuterLocalSymbol(symbol, scope);
        }

        private static bool IsOuterLocalSymbol(Symbol? sym, Scope currentScope)
        {
            if (sym is null) return false;
            if (sym.Kind is SymKind.Import or SymKind.Global or SymKind.HostRef or SymKind.Parameter or SymKind.Constant)
                return false;
            // Check whether sym.DeclScope is inside or equal to the enclosing callable body
            var callable = currentScope.EnclosingCallableScope;
            if (callable is null) return false;
            for (var s = sym.DeclScope; s is not null; s = s.Parent)
                if (ReferenceEquals(s, callable))
                    return false;
            return true;
        }

        private void LowerBindStmt(V07BindStmt bind, Scope scope, LowerContext c)
        {
            var t = bind.Target;
            if (t.StartsFromSelf)
            {
                if (c.SelfOwner is null)
                    throw Fail("E_CONTEXT", "'bu' yalnızca bir iç fiil gövdesi içinde kullanılabilir.", t.Span);
                var curObj = c.SelfOwner;
                Emit(c, new(IrOp.Self, t.Span));
                foreach (var step in t.EnterPath)
                {
                    if (!FindSymbol(curObj.Children, step, out var nextChild) || nextChild.Kind != SymKind.LiveObject)
                        throw Fail("E_UNRESOLVED", $"'{curObj.Name}' içinde '{step}' canlı alt nesnesi bulunamadı.", t.Span);
                    Emit(c, new(IrOp.Child, t.Span, Symbol: nextChild.WireName));
                    Emit(c, new(IrOp.SlotRef, t.Span));
                    curObj = nextChild;
                }
                if (!FindSymbol(curObj.Children, t.CanonicalName, out var field))
                    throw Fail("E_UNRESOLVED", $"'{curObj.Name}' içinde '{t.TargetName}' alanı bulunamadı.", t.Span);
                CheckBareAssignment(field, bind.Value, scope, bind.Span);
                Emit(c, new(IrOp.Child, t.Span, Symbol: field.WireName));
                LowerValue(bind.Value, scope, c, unwrapSingletonResult: true);
                Emit(c, new(IrOp.Bind, bind.OperatorSpan));
                return;
            }

            if (t.Owner is V07NameExpr ownerName)
            {
                var curObj = ResolveEnterRoot(ownerName, scope, c, out bool _);
                foreach (var step in t.EnterPath)
                {
                    if (!FindSymbol(curObj.Children, step, out var nextChild) || nextChild.Kind != SymKind.LiveObject)
                        throw Fail("E_UNRESOLVED", $"'{curObj.Name}' içinde '{step}' canlı alt nesnesi bulunamadı.", t.Span);
                    Emit(c, new(IrOp.Child, t.Span, Symbol: nextChild.WireName));
                    Emit(c, new(IrOp.SlotRef, t.Span));
                    curObj = nextChild;
                }
                if (!FindSymbol(curObj.Children, t.CanonicalName, out var field))
                    throw Fail("E_UNRESOLVED", $"'{curObj.Name}' içinde '{t.TargetName}' alanı bulunamadı.", t.Span);
                CheckBareAssignment(field, bind.Value, scope, bind.Span);
                Emit(c, new(IrOp.Child, t.Span, Symbol: field.WireName));
                LowerValue(bind.Value, scope, c, unwrapSingletonResult: true);
                Emit(c, new(IrOp.Bind, bind.OperatorSpan));
                return;
            }

            var targetSym = Lookup(scope, t.CanonicalName)
                ?? throw Fail("E_UNRESOLVED", $"Tanımsız değişken: '{t.TargetName}'.", t.Span);
            if (targetSym.Kind is SymKind.Import or SymKind.HostRef or SymKind.Parameter or SymKind.Constant or SymKind.Template)
                throw Fail("E_PERMISSION", $"'{t.TargetName}' yeniden bağlanamaz.", t.Span);

            if (targetSym.Kind == SymKind.PureData)
                TrackFiilValue(targetSym, bind.Value, scope, c);
            EmitSymbolPlace(targetSym, c, t.Span);
            LowerValue(bind.Value, scope, c, unwrapSingletonResult: true);
            Emit(c, new(IrOp.Bind, bind.OperatorSpan));
        }

        private void LowerConditionalStmt(V07ConditionalStmt cond, Scope scope, LowerContext c)
        {
            LowerValue(cond.Condition, scope, c, unwrapSingletonResult: true);
            int brFalse = Emit(c, new(IrOp.BranchFalse, cond.KeywordSpan));
            LowerStatement(cond.ThenBranch, scope, c);
            Patch(c, brFalse);
        }

        private void LowerBlockStmt(V07BlockStmt block, LowerContext c)
        {
            var bScope = nodeScopes[block];
            if (isRepeatingBlock.TryGetValue(block, out bool repeats) && repeats)
            {
                // Standalone repeating loop block -> EXEC_BLOCK (flags = 2)
                if (functions.Count >= MaxRecords)
                    throw Fail("E_RESOURCE", "Blok fonksiyon sayısı ABI sınırını aşıyor.", block.Span, "emit");
                int blkFnIdx = functions.Count;
                int capPc = Code(c).Count;
                functions.Add(new("block", IrSignature.Empty, bScope.LocalSlots.Count, 2, c.FunctionIndex, capPc));
                var blkCtx = c with
                {
                    FunctionIndex = blkFnIdx,
                    EnvScopes = c.EnvScopes.Insert(0, bScope)
                };
                LowerStatements(block.Statements, bScope, blkCtx);
                Emit(blkCtx, new(IrOp.End, new(block.Span.End, block.Span.End)));
                Emit(c, new(IrOp.ExecBlock, block.Span, (uint)blkFnIdx));
                Emit(c, new(IrOp.Drop, block.Span));
                return;
            }

            // Inline block (same frame so `tut.` emits directly to enclosing function!)
            if (bScope.LocalSlots.Count > 0)
            {
                Emit(c, new(IrOp.EnvEnter, block.Span, (uint)bScope.LocalSlots.Count));
                var innerCtx = c with { EnvScopes = c.EnvScopes.Insert(0, bScope) };
                LowerStatements(block.Statements, bScope, innerCtx);
                Emit(c, new(IrOp.EnvExit, block.Span));
            }
            else
            {
                LowerStatements(block.Statements, bScope, c);
            }
        }

        private void LowerEmitStmt(V07EmitStmt emit, Scope scope, LowerContext c)
        {
            if (emit.HadConfigureSuffix && emit.RoleSpan is { } rSpan)
            {
                // Flexible `tut`: `(a + b)'yi tut.` is explicitly allowed without warning.
                // On a bare pure-data variable (`Sayac'ı tut.`), emit the pure-data warning and still compile.
                if (emit.Value is not V07GroupExpr && IsPureDataExpr(emit.Value, scope))
                    Warn("W_PURE_DATA_ROLE", PureDataWarningMessage, rSpan);
            }
            LowerValue(emit.Value, scope, c, unwrapSingletonResult: true);
            Emit(c, new(IrOp.Emit, emit.KeepSpan));
        }

        private void LowerDestroyStmt(V07DestroyStmt destroy, Scope scope, LowerContext c)
        {
            var sym = ResolveRefOperand(destroy.Target, scope, c, out _);
            if (sym.Kind == SymKind.PureData || sym.Kind == SymKind.Parameter && sym.ParamMode == AbiArgumentMode.Value)
                throw Fail("E_TYPE", $"Saf veri ('{sym.Name}') üzerinde 'sil' kullanılamaz; yalnızca canlı NESNE yok edilebilir.", destroy.Span);
            Emit(c, new(IrOp.Destroy, destroy.Span));
        }

        private void LowerExprStatement(V07ExprStmt stmt, Scope scope, LowerContext c)
        {
            if (stmt.Expression is V07NameExpr or V07EnterExpr)
            {
                var symbol = FindFiilTarget(stmt.Expression, scope, c, out _);
                if (symbol is { Kind: SymKind.LiveObject or SymKind.NativeModule })
                    throw NotCallable(symbol.Name, symbol, stmt.Expression.Span);
            }
            if (stmt.Expression is V07PipeExpr pipeStmt)
            {
                LowerPipeValue(pipeStmt, scope, c, expectValue: false);
                Emit(c, new(IrOp.Drop, stmt.Span));
                return;
            }
            if (stmt.Expression is V07RoleCallExpr rc)
            {
                LowerRoleCall(rc.Target, rc.TargetRole, rc.TargetRoleSpan, rc.Destination, rc.DestinationRoleSpan,
                    rc.ExplicitArgs, rc.TailWords, rc.Span, scope, c, expectValue: false);
                Emit(c, new(IrOp.Drop, stmt.Span));
                return;
            }

            LowerValue(stmt.Expression, scope, c, unwrapSingletonResult: false);
            Emit(c, new(IrOp.Drop, stmt.Span));
        }

        // ==================== EXPRESSION LOWERING ====================

        private bool IsPureDataExpr(V07Expr expr, Scope scope) => expr switch
        {
            V07LiteralExpr or V07BoolExpr or V07ListExpr or V07BinaryExpr or V07UnaryExpr or V07PipeExpr or V07GroupedResultExpr => true,
            V07GroupExpr g => IsPureDataExpr(g.Inner, scope),
            V07ParamExpr p => scope.EnclosingCallableScope is { } cs &&
                p.Ordinal >= 1 && p.Ordinal <= cs.ParametersByOrdinal.Count &&
                cs.ParametersByOrdinal[p.Ordinal - 1].ParamMode == AbiArgumentMode.Value,
            V07NameExpr n => Lookup(scope, n.CanonicalName) is { } sym &&
                (sym.Kind == SymKind.PureData ||
                 (sym.Kind == SymKind.Parameter && sym.ParamMode == AbiArgumentMode.Value) ||
                 (sym.Kind == SymKind.Global && sym.InferredType?.Kind != 9)),
            V07EnterExpr e => ResolveEnterChildSymbol(e, scope) is { Kind: SymKind.PureData },
            _ => false
        };

        private Symbol? ResolveEnterChildSymbol(V07EnterExpr enter, Scope scope)
        {
            Symbol? cur;
            var chain = new List<string>();
            V07Expr node = enter;
            while (node is V07EnterExpr e)
            {
                chain.Add(e.ChildCanonicalName);
                node = e.Owner;
            }
            chain.Reverse();
            if (node is V07SelfExpr)
                cur = scope.ReceiverOwner;
            else if (node is V07NameExpr nm)
                cur = Lookup(scope, nm.CanonicalName);
            else
                return null;

            foreach (var step in chain)
            {
                if (cur is null || !FindSymbol(cur.Children, step, out cur))
                    return null;
            }
            return cur;
        }

        private IrType? LowerValue(V07Expr expr, Scope scope, LowerContext c, bool unwrapSingletonResult)
        {
            switch (expr)
            {
                case V07LiteralExpr lit:
                    return LowerLiteral(lit, c);

                case V07BoolExpr b:
                    Emit(c, new(IrOp.Constant, b.Span, Constant: new(ConstantKind.Integer, b.Value ? 1L : 0L)));
                    return new IrType(1);

                case V07ListExpr list:
                    foreach (var item in list.Items)
                        LowerValue(item, scope, c, unwrapSingletonResult: true);
                    Emit(c, new(IrOp.List, list.Span, (uint)list.Items.Length));
                    return IrType.List;

                case V07GroupedResultExpr grp:
                    foreach (var item in grp.Items)
                        LowerValue(item, scope, c, unwrapSingletonResult: true);
                    Emit(c, new(IrOp.Group, grp.Span, (uint)grp.Items.Length));
                    return IrType.Result;

                case V07GroupExpr g:
                    return LowerValue(g.Inner, scope, c, unwrapSingletonResult);

                case V07SelfExpr s:
                    throw Fail("E_TYPE", "'bu' canlı nesnesi doğrudan değer olarak kullanılamaz; 'bu'daki <Alan>' veya 'bu'nun değeri' kullanın.", s.Span);

                case V07NameExpr name:
                    return LowerNameValue(name, scope, c, unwrapSingletonResult);

                case V07ParamExpr param:
                    return LowerParamValue(param, scope, c);

                case V07EnterExpr enter:
                    return LowerEnterValue(enter, scope, c, unwrapSingletonResult);

                case V07FiilRefExpr reference:
                    return LowerFiilReference(BindFiilReference(reference, scope, c)!, scope, c);

                case V07RoleExpr role:
                    return LowerRoleValue(role, scope, c);

                case V07UnaryExpr unary:
                    return LowerUnary(unary, scope, c, unwrapSingletonResult);

                case V07BinaryExpr binary:
                    return LowerBinary(binary, scope, c, unwrapSingletonResult);

                case V07PipeExpr pipe:
                    LowerPipeValue(pipe, scope, c, unwrapSingletonResult);
                    return null;

                case V07TypedValueExpr typed:
                {
                    var want = ResolveDataType(typed.Type)
                        ?? throw Fail("E_TYPE", "Nesne türüne değer atanamaz.", typed.Span);
                    var got = LowerValue(typed.Inner, scope, c, unwrapSingletonResult: true);
                    if (got is not null && got.Kind != want.Kind)
                        throw Fail("E_TYPE", $"Tür uyuşmazlığı: '{typed.Type.RawName}' türü {TypeDisplay(got)} değeriyle oluşturulamaz.", typed.Inner.Span);
                    return want;
                }

                case V07FiilLiteralExpr fl:
                    throw Fail("E_CONTEXT", "'Fiil { ... }' yalnızca 'Ad: Fiil { ... }' atamasında kullanılabilir.", fl.Span);

                case V07RoleCallExpr rc:
                    LowerRoleCall(rc.Target, rc.TargetRole, rc.TargetRoleSpan, rc.Destination, rc.DestinationRoleSpan,
                        rc.ExplicitArgs, rc.TailWords, rc.Span, scope, c, expectValue: unwrapSingletonResult);
                    return null;

                case V07SelectExpr sel:
                    return LowerSelect(sel, scope, c);

                default:
                    throw Fail("E_EMIT_UNSUPPORTED", $"Desteklenmeyen ifade: {expr.GetType().Name}.", expr.Span);
            }
        }

        private IrType LowerLiteral(V07LiteralExpr lit, LowerContext c)
        {
            switch (lit.Kind)
            {
                case LiteralKind.Integer:
                    if (!long.TryParse(lit.RawText, NumberStyles.None, CultureInfo.InvariantCulture, out long iv))
                        throw Fail("E_RANGE", "Tam sayı sabiti aralık dışında.", lit.Span);
                    Emit(c, new(IrOp.Constant, lit.Span, Constant: new(ConstantKind.Integer, iv)));
                    return new IrType(1);
                case LiteralKind.Decimal:
                    if (!double.TryParse(lit.RawText, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double dv) || !double.IsFinite(dv))
                        throw Fail("E_RANGE", "Ondalıklı sayı sabiti aralık dışında.", lit.Span);
                    Emit(c, new(IrOp.Constant, lit.Span, Constant: new(ConstantKind.Decimal, BitConverter.DoubleToInt64Bits(dv))));
                    return new IrType(2);
                case LiteralKind.Byte:
                    if (!byte.TryParse(lit.RawText.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte bv))
                        throw Fail("E_RANGE", "Byte sabiti aralık dışında.", lit.Span);
                    Emit(c, new(IrOp.Constant, lit.Span, Constant: new(ConstantKind.Byte, bv)));
                    return new IrType(3);
                case LiteralKind.Character:
                    var rune = Rune.GetRuneAt(lit.DecodedText!, 0);
                    Emit(c, new(IrOp.Constant, lit.Span, Constant: new(ConstantKind.Character, rune.Value)));
                    return new IrType(4);
                case LiteralKind.Text:
                    Emit(c, new(IrOp.Constant, lit.Span, Constant: new(ConstantKind.Text, Text: lit.DecodedText!)));
                    return new IrType(5);
                default:
                    throw Fail("E_LITERAL", "Geçersiz sabit.", lit.Span);
            }
        }

        private IrType? LowerNameValue(V07NameExpr name, Scope scope, LowerContext c, bool expectValue = true)
        {
            var sym = FindFiilTarget(name, scope, c, out var baseOwner);
            if (sym is null)
            {
                if (BindFiilReference(name, scope, c) is { } reference)
                    return LowerFiilReference(reference, scope, c);
                throw Fail("E_UNRESOLVED", $"Tanımsız ad: '{name.RawName}'.", name.Span);
            }
            if (IsDeclaredFiil(sym))
                return LowerBareCall(name, sym, scope, c, expectValue);
            if (sym.FiilValueSignature is not null)
            {
                ResolveRefOperand(name, scope, c, out _);
                return IrType.Command;
            }

            if (baseOwner is not null)
            {
                if (sym.Kind == SymKind.PureData || (sym.Kind == SymKind.LiveObject && sym.IsData))
                {
                    var synthEnter = new V07EnterExpr(baseOwner, name.RawName, name.CanonicalName, name.Span, name.Span, name.Span);
                    EmitEnterChain(synthEnter, scope, c, out _);
                    Emit(c, new(IrOp.SlotRef, name.Span));
                    Emit(c, new(IrOp.Read, name.Span, (uint)AbiRights.Read));
                    return sym.Kind == SymKind.PureData ? sym.InferredType : sym.DataType;
                }
            }

            switch (sym.Kind)
            {
                case SymKind.Constant:
                    return LowerValue(sym.Constant!, scope, c, expectValue);

                case SymKind.PureData:
                    EmitSymbolPlace(sym, c, name.Span);
                    Emit(c, new(IrOp.SlotRef, name.Span));
                    Emit(c, new(IrOp.Read, name.Span, (uint)AbiRights.Read));
                    return sym.InferredType;

                case SymKind.Global:
                    if (sym.InferredType?.Kind == 9)
                        throw Fail("E_TYPE", $"Canlı nesne ('{name.RawName}') doğrudan değer/matematik işleminde kullanılamaz; '{name.RawName}'in değeri' rolü gereklidir.", name.Span);
                    EmitSymbolPlace(sym, c, name.Span);
                    Emit(c, new(IrOp.SlotRef, name.Span));
                    Emit(c, new(IrOp.Read, name.Span, (uint)AbiRights.Read));
                    return sym.InferredType;

                case SymKind.Parameter:
                    RequireOwnParameter(sym, c, name.Span);
                    if (sym.ParamMode != AbiArgumentMode.Value)
                        throw Fail("E_TYPE", $"Canlı nesne parametresi ('{name.RawName}') doğrudan değer işleminde kullanılamaz; ''in değeri' rolü gereklidir.", name.Span);
                    Emit(c, new(IrOp.Parameter, name.Span, (uint)sym.ParamOrdinal, (uint)AbiRights.Read));
                    return sym.InferredType;

                case SymKind.LiveObject when sym.IsData:
                    // `oluştur |Sayac|: 0.` is typed data: readable like any value.
                    EmitSymbolPlace(sym, c, name.Span);
                    Emit(c, new(IrOp.SlotRef, name.Span));
                    Emit(c, new(IrOp.Read, name.Span, (uint)AbiRights.Read));
                    return sym.DataType;

                case SymKind.LiveObject:
                case SymKind.NativeModule:
                case SymKind.HostRef:
                    throw Fail("E_TYPE",
                        $"Canlı nesne ('{name.RawName}') doğrudan değer veya matematik işleminde kullanılamaz; '{name.RawName}'in değeri' rolü gereklidir.",
                        name.Span);

                default:
                    throw Fail("E_TYPE", $"'{name.RawName}' değer olarak okunamaz.", name.Span);
            }
        }

        private IrType? LowerParamValue(V07ParamExpr param, Scope scope, LowerContext c)
        {
            var cs = c.CallableScope ?? scope.EnclosingCallableScope
                ?? throw Fail("E_CONTEXT", "'Parametre' yalnızca bir fonksiyon gövdesi içinde kullanılabilir.", param.Span);
            if (param.Ordinal < 1 || param.Ordinal > cs.ParametersByOrdinal.Count)
                throw Fail("E_ARITY", $"{param.Ordinal}. Parametre bu fonksiyonun imzasında tanımlı değil.", param.Span);

            var psym = cs.ParametersByOrdinal[param.Ordinal - 1];
            if (psym.ParamMode == AbiArgumentMode.Ref)
            {
                if (param.Role == V07RoleKind.Read)
                {
                    EmitSymbolRef(psym, c, param.Span);
                    Emit(c, new(IrOp.Read, param.Span, (uint)AbiRights.Read));
                    return null;
                }
                if (param.Role is V07RoleKind.Transfer or V07RoleKind.Configure)
                {
                    EmitSymbolRef(psym, c, param.Span);
                    return psym.InferredType;
                }
                throw Fail("E_TYPE", $"Canlı nesne parametresi ({param.Ordinal}. Parametre) için rol eki gereklidir.", param.Span);
            }

            Emit(c, new(IrOp.Parameter, param.Span, (uint)psym.ParamOrdinal, (uint)AbiRights.Read));
            return psym.InferredType;
        }

        private IrType? LowerEnterValue(V07EnterExpr enter, Scope scope, LowerContext c, bool expectValue)
        {
            var symbol = ResolveEnterChildSymbol(enter, scope);
            if (IsDeclaredFiil(symbol))
                return LowerBareCall(enter, symbol!, scope, c, expectValue);
            if (symbol is null && BindFiilReference(enter, scope, c) is { } reference)
                return LowerFiilReference(reference, scope, c);
            if (symbol?.FiilValueSignature is not null)
            {
                ResolveRefOperand(enter, scope, c, out _);
                return IrType.Command;
            }
            var childSym = EmitEnterChain(enter, scope, c, out _);
            if (childSym.Kind == SymKind.PureData)
            {
                Emit(c, new(IrOp.SlotRef, enter.ChildSpan));
                Emit(c, new(IrOp.Read, enter.ChildSpan, (uint)AbiRights.Read));
                return childSym.InferredType;
            }
            if (childSym.Kind == SymKind.LiveObject)
                throw Fail("E_TYPE",
                    $"Canlı alt nesne ('{enter.ChildRawName}') doğrudan değer/matematik işleminde kullanılamaz; ''in değeri' rolü gereklidir.",
                    enter.Span);
            throw Fail("E_TYPE", $"'{enter.ChildRawName}' alanına bu bağlamda değer olarak erişilemiyor.", enter.Span);
        }

        private Symbol EmitEnterChain(V07EnterExpr enter, Scope scope, LowerContext c, out bool pushedPlace)
        {
            var chain = new List<(string Raw, string Canon, SourceSpan Span)>();
            V07Expr cur = enter;
            while (cur is V07EnterExpr e)
            {
                chain.Add((e.ChildRawName, e.ChildCanonicalName, e.ChildSpan));
                cur = e.Owner;
            }
            chain.Reverse();

            Symbol ownerObj;
            if (cur is V07SelfExpr selfExpr)
            {
                if (c.SelfOwner is null)
                    throw Fail("E_CONTEXT", "'bu' yalnızca bir iç fiil gövdesi içinde kullanılabilir.", selfExpr.Span);
                Emit(c, new(IrOp.Self, selfExpr.Span));
                ownerObj = c.SelfOwner;
            }
            else if (cur is V07NameExpr rootName)
            {
                ownerObj = ResolveEnterRoot(rootName, scope, c, out _);
            }
            else
            {
                throw Fail("E_TYPE", "'daki/'taki (Enter) rolü yalnızca canlı NESNE veya 'bu' üzerinde kullanılabilir.", cur.Span);
            }

            Symbol currentSym = ownerObj;
            for (int i = 0; i < chain.Count; i++)
            {
                var step = chain[i];
                if (!FindSymbol(currentSym.Children, step.Canon, out var next))
                    throw Fail("E_UNRESOLVED", $"'{currentSym.Name}' nesnesinde '{step.Raw}' alanı bulunamadı.", step.Span);
                Emit(c, new(IrOp.Child, step.Span, Symbol: next.WireName));
                if (i < chain.Count - 1)
                {
                    if (next.Kind != SymKind.LiveObject)
                        throw Fail("E_TYPE", $"Saf veri alanı ('{step.Raw}') içine 'daki/'taki ile girilemez.", step.Span);
                    Emit(c, new(IrOp.SlotRef, step.Span));
                }
                currentSym = next;
            }
            pushedPlace = true;
            return currentSym;
        }

        private Symbol ResolveEnterRoot(V07NameExpr rootName, Scope scope, LowerContext c, out bool isHost)
        {
            var sym = Lookup(scope, rootName.CanonicalName)
                ?? throw Fail("E_UNRESOLVED", $"Tanımsız nesne: '{rootName.RawName}'.", rootName.Span);
            if (sym.Kind == SymKind.PureData || (sym.Kind == SymKind.Parameter && sym.ParamMode == AbiArgumentMode.Value))
                throw Fail("E_TYPE", $"Saf veri ('{rootName.RawName}') üzerinde 'daki/'taki (Enter) kullanılamaz.", rootName.Span);
            if (sym.Kind is not (SymKind.LiveObject or SymKind.HostRef or SymKind.Parameter))
                throw Fail("E_TYPE", $"'{rootName.RawName}' canlı nesne değildir.", rootName.Span);
            isHost = sym.Kind == SymKind.HostRef;
            EmitSymbolRef(sym, c, rootName.Span);
            return sym;
        }

        private IrType? LowerRoleValue(V07RoleExpr role, Scope scope, LowerContext c)
        {
            // Pure data with unnecessary security operator -> WARNING, do not abort compilation!
            if (IsPureDataExpr(role.Operand, scope))
            {
                Warn("W_PURE_DATA_ROLE", PureDataWarningMessage, role.RoleSpan);
                return LowerValue(role.Operand, scope, c, unwrapSingletonResult: true);
            }

            if (role.Role == V07RoleKind.Read)
            {
                // Live object read: EkBakiye'nin değeri / Ekran'daki AltPanel'in değeri / bu'nun değeri
                ResolveRefOperand(role.Operand, scope, c, out _);
                Emit(c, new(IrOp.Read, role.RoleSpan, (uint)AbiRights.Read));
                return null;
            }

            throw Fail("E_TYPE", $"'{role.Role}' rolü tek başına değer ifadesi olarak kullanılamaz.", role.RoleSpan);
        }

        private Symbol ResolveRefOperand(V07Expr operand, Scope scope, LowerContext c, out bool isHost)
        {
            isHost = false;
            if (operand is V07GroupExpr g)
                return ResolveRefOperand(g.Inner, scope, c, out isHost);
            if (operand is V07SelfExpr selfExpr)
            {
                if (c.SelfOwner is null)
                    throw Fail("E_CONTEXT", "'bu' yalnızca bir iç fiil gövdesi içinde kullanılabilir.", selfExpr.Span);
                Emit(c, new(IrOp.Self, selfExpr.Span));
                return c.SelfOwner;
            }
            if (operand is V07EnterExpr enter)
            {
                var child = EmitEnterChain(enter, scope, c, out _);
                Emit(c, new(IrOp.SlotRef, enter.ChildSpan));
                return child;
            }
            if (operand is V07NameExpr name)
            {
                var sym = LookupWithBase(scope, name.CanonicalName, name.Span, out var baseOwner)
                    ?? throw Fail("E_UNRESOLVED", $"Tanımsız ad: '{name.RawName}'.", name.Span);
                if (baseOwner is not null && sym.IsChildSlot)
                {
                    var synthEnter = new V07EnterExpr(baseOwner, name.RawName, name.CanonicalName, name.Span, name.Span, name.Span);
                    var child = EmitEnterChain(synthEnter, scope, c, out _);
                    Emit(c, new(IrOp.SlotRef, name.Span));
                    return child;
                }
                isHost = sym.Kind == SymKind.HostRef;
                EmitSymbolRef(sym, c, name.Span);
                return sym;
            }
            if (operand is V07ParamExpr p)
            {
                var cs = c.CallableScope ?? scope.EnclosingCallableScope
                    ?? throw Fail("E_CONTEXT", "'Parametre' yalnızca bir fonksiyon gövdesi içinde kullanılabilir.", p.Span);
                if (p.Ordinal < 1 || p.Ordinal > cs.ParametersByOrdinal.Count)
                    throw Fail("E_ARITY", $"{p.Ordinal}. Parametre tanımlı değil.", p.Span);
                var psym = cs.ParametersByOrdinal[p.Ordinal - 1];
                EmitSymbolRef(psym, c, p.Span);
                return psym;
            }
            throw Fail("E_TYPE", "Canlı nesne referansı bekleniyor.", operand.Span);
        }

        private IrType? LowerUnary(V07UnaryExpr unary, Scope scope, LowerContext c, bool unwrap)
        {
            if (unary.Operator == "MINUS" && unary.Operand is V07LiteralExpr { Kind: LiteralKind.Integer, RawText: "9223372036854775808" })
            {
                Emit(c, new(IrOp.Constant, unary.Span, Constant: new(ConstantKind.Integer, long.MinValue)));
                return new IrType(1);
            }
            var innerType = LowerValue(unary.Operand, scope, c, unwrapSingletonResult: true);
            Emit(c, new(unary.Operator == "MINUS" ? IrOp.Negate : IrOp.Not, unary.OperatorSpan));
            if (unwrap)
                EmitUnwrapSingleton(c, unary.OperatorSpan);
            return unary.Operator == "NOT" ? new IrType(1) : innerType;
        }

        private IrType? LowerBinary(V07BinaryExpr binary, Scope scope, LowerContext c, bool unwrap)
        {
            var lt = LowerValue(binary.Left, scope, c, unwrapSingletonResult: true);
            var rt = LowerValue(binary.Right, scope, c, unwrapSingletonResult: true);
            var op = binary.Operator switch
            {
                "PLUS" => IrOp.Add,
                "MINUS" => IrOp.Subtract,
                "STAR" => IrOp.Multiply,
                "SLASH" => IrOp.Divide,
                "EQ" => IrOp.Equal,
                _ => throw Fail("E_EMIT_UNSUPPORTED", $"Bilinmeyen ikili operatör: {binary.Operator}.", binary.OperatorSpan)
            };
            Emit(c, new(op, binary.OperatorSpan));
            bool isListConcat = op == IrOp.Add && (lt?.Kind == 7 || rt?.Kind == 7);
            if (unwrap && !isListConcat)
                EmitUnwrapSingleton(c, binary.OperatorSpan);
            return op == IrOp.Equal ? new IrType(1) : InferBinaryType(binary.Operator, lt, rt);
        }

        private IrType? LowerSelect(V07SelectExpr sel, Scope scope, LowerContext c)
        {
            // Explicit subscript on a call (e.g. `F(1)_2_`) must NOT auto-select _1_ first!
            if (sel.Target is V07PipeExpr call)
                LowerPipeValue(call, scope, c, expectValue: false);
            else if (sel.Target is V07RoleCallExpr rc)
                LowerRoleCall(rc.Target, rc.TargetRole, rc.TargetRoleSpan, rc.Destination, rc.DestinationRoleSpan,
                    rc.ExplicitArgs, rc.TailWords, rc.Span, scope, c, expectValue: false);
            else
                LowerValue(sel.Target, scope, c, unwrapSingletonResult: false);

            foreach (var coord in sel.Coordinates)
            {
                LowerValue(coord, scope, c, unwrapSingletonResult: true);
                Emit(c, new(IrOp.MarkSpan, coord.Span));
            }
            Emit(c, new(IrOp.Select, sel.SelectorSpan, (uint)sel.Coordinates.Length));
            return null;
        }

        private void EmitUnwrapSingleton(LowerContext c, SourceSpan at)
        {
            Emit(c, new(IrOp.Constant, at, Constant: new(ConstantKind.Integer, 1L)));
            Emit(c, new(IrOp.Select, at, 1));
        }

        // ==================== CALL & INNER VERB LOWERING ====================

        private static bool IsDeclaredFiil(Symbol? sym) => sym?.Kind is SymKind.Callable or SymKind.InnerVerb or SymKind.Import;

        private Symbol? FindFiilTarget(V07Expr expression, Scope scope, LowerContext c, out V07Expr? baseOwner)
        {
            baseOwner = null;
            if (expression is V07EnterExpr enter)
                return ResolveEnterChildSymbol(enter, scope);
            if (expression is not V07NameExpr name)
                return null;
            var symbol = LookupWithBase(scope, name.CanonicalName, name.Span, out baseOwner);
            if (symbol is null && c.SelfOwner is not null)
                FindSymbol(c.SelfOwner.Children, name.CanonicalName, out symbol);
            return symbol;
        }

        private static string? ReferenceSuffix(string name)
        {
            var folded = Fold(name);
            return folded.EndsWith("mak", StringComparison.Ordinal) ? "mak" :
                folded.EndsWith("mek", StringComparison.Ordinal) ? "mek" : null;
        }

        private static (V07Expr Target, string? Suffix) SplitReference(V07Expr expression)
        {
            if (expression is V07FiilRefExpr explicitRef)
                return (explicitRef.Target, explicitRef.Suffix);
            if (expression is V07NameExpr name && ReferenceSuffix(name.RawName) is { } nameSuffix && name.RawName.Length > 3)
            {
                var raw = name.RawName[..^3];
                return (name with { RawName = raw, CanonicalName = V07Parser.NameKey(raw) }, nameSuffix);
            }
            if (expression is V07EnterExpr enter && ReferenceSuffix(enter.ChildRawName) is { } childSuffix && enter.ChildRawName.Length > 3)
            {
                var raw = enter.ChildRawName[..^3];
                return (enter with { ChildRawName = raw, ChildCanonicalName = V07Parser.NameKey(raw) }, childSuffix);
            }
            return (expression, null);
        }

        private sealed record BoundFiilRef(V07Expr Target, Symbol Symbol, SourceSpan Span);

        private BoundFiilRef? BindFiilReference(V07Expr expression, Scope scope, LowerContext c)
        {
            if (expression is not V07FiilRefExpr && FindFiilTarget(expression, scope, c, out _) is not null)
                return null;
            var (target, suffix) = SplitReference(expression);
            if (suffix is null)
                return null;
            var symbol = FindFiilTarget(target, scope, c, out _);
            if (symbol is null && expression is not V07FiilRefExpr)
                return null;
            if (!IsDeclaredFiil(symbol))
                throw Fail("E_FIIL_REF", "Mastar eki tanımlı bir fiil adına eklenmelidir.", expression.Span);
            var rawName = target is V07NameExpr name ? name.RawName : ((V07EnterExpr)target).ChildRawName;
            char vowel = Fold(rawName).LastOrDefault(ch => "aıoueiöü".Contains(ch));
            var expected = "aıou".Contains(vowel) ? "mak" : "mek";
            if (vowel == default || suffix != expected)
                throw Fail("E_FIIL_REF", $"'{rawName}' için ünlü uyumuna uygun mastar eki '-{expected}'.", expression.Span);
            return new(target, symbol!, expression.Span);
        }

        private IrType LowerFiilReference(BoundFiilRef reference, Scope scope, LowerContext c)
        {
            if (reference.Symbol.Kind != SymKind.Callable || reference.Symbol.Signature is not { Receiver: null, Destination: null })
                throw Fail("E_FIIL_REF",
                    "ABI 1.1 bu fiilin referansını değişkende saklayamaz. Mastarı doğrudan '>>' veya 'ile' ile çağırın.",
                    reference.Span);
            ResolveRefOperand(reference.Target, scope, c, out _);
            return IrType.Command;
        }

        private void TrackFiilValue(Symbol destination, V07Expr value, Scope scope, LowerContext c)
        {
            while (value is V07GroupExpr group)
                value = group.Inner;
            var signature = BindFiilReference(value, scope, c)?.Symbol.Signature ??
                FindFiilTarget(value, scope, c, out _)?.FiilValueSignature;
            if (destination.FiilValueSignature is { } current && signature?.Key != current.Key)
                throw Fail("E_FIIL_REF", $"'{destination.Name}' için aynı imzaya sahip bir fiil referansı gerekli.", value.Span);
            destination.FiilValueSignature = signature;
        }

        private IrType? LowerBareCall(V07Expr target, Symbol symbol, Scope scope, LowerContext c, bool expectValue)
        {
            var signature = symbol.Signature;
            if (signature is null || signature.Explicit.Count != 0 || signature.Destination is not null ||
                (signature.Receiver is not null && symbol.Kind != SymKind.InnerVerb))
                throw Fail("E_ARITY",
                    $"'{symbol.Name}' argüman gerektirir. Çağrı için '>>' veya 'ile', fiil referansı için '-mak' veya '-mek' kullanın.",
                    target.Span);
            LowerPipeCall(new V07PipeExpr([], target, false, null, target.Span, target.Span), scope, c, expectValue);
            return null;
        }

        private const string NesneNotCallableMessage = "Nesne doğrudan çalıştırılamaz; bir fiil çağırın.";

        /// <summary>`args >> Fiil` / `args ile Fiil`. A plain `a ile b` grouping falls back when the name is not a Fiil.</summary>
        private void LowerPipeValue(V07PipeExpr pipe, Scope scope, LowerContext c, bool expectValue)
        {
            if (pipe.Fallback is not null && pipe.Callee is V07NameExpr n &&
                FindFiilTarget(n, scope, c, out _) is not ({ Kind: SymKind.Callable or SymKind.Import or SymKind.InnerVerb } or
                    { Kind: SymKind.LiveObject, IsData: false } or { FiilValueSignature: not null }) &&
                BindFiilReference(n, scope, c) is null)
            {
                LowerValue(pipe.Fallback, scope, c, expectValue);
                return;
            }
            LowerPipeCall(pipe, scope, c, expectValue);
        }

        private Exception NotCallable(string name, Symbol? sym, SourceSpan at) =>
            sym is { Kind: SymKind.LiveObject, IsData: false } or { Kind: SymKind.NativeModule }
                ? Fail("E_NOT_CALLABLE", NesneNotCallableMessage, at)
                : Fail("E_NOT_CALLABLE", $"'{name}' bir fiil değildir; yalnızca Fiil çalıştırılabilir.", at);

        private void LowerPipeCall(V07PipeExpr pipe, Scope scope, LowerContext c, bool expectValue)
        {
            if (BindFiilReference(pipe.Callee, scope, c) is { } reference)
                pipe = pipe with { Callee = reference.Target };
            if (FindFiilTarget(pipe.Callee, scope, c, out _)?.FiilValueSignature is { } signature)
            {
                if (signature.Explicit.Count != pipe.Args.Length)
                    throw Fail("E_ARITY", $"Fiil referansı {signature.Explicit.Count} argüman bekliyor, {pipe.Args.Length} verildi.", pipe.Span);
                ResolveRefOperand(pipe.Callee, scope, c, out _);
                Emit(c, new(IrOp.MarkSpan, pipe.Span));
                for (int i = 0; i < signature.Explicit.Count; i++)
                    LowerCallArgument(pipe.Args[i], signature.Explicit[i], scope, c);
                Emit(c, new(IrOp.CallRef, pipe.Span, Signature: signature));
                if (expectValue) EmitUnwrapSingleton(c, pipe.Span);
                return;
            }
            switch (pipe.Callee)
            {
                case V07NameExpr name:
                {
                    var sym = FindFiilTarget(name, scope, c, out var baseOwner)
                        ?? throw Fail("E_UNRESOLVED", $"Tanımsız fiil: '{name.RawName}'.", name.Span);
                    if (sym.Kind == SymKind.InnerVerb && (baseOwner is not null || sym.OwnerObject is not null))
                    {
                        V07Expr receiver = baseOwner ?? (c.SelfOwner is not null && ReferenceEquals(c.SelfOwner, sym.OwnerObject)
                            ? new V07SelfExpr(name.Span)
                            : new V07NameExpr(sym.OwnerObject!.Name, sym.OwnerObject.CanonicalName, name.Span));
                        var synthEnter = new V07EnterExpr(receiver, name.RawName, name.CanonicalName, name.Span, name.Span, name.Span);
                        LowerInnerPipeCall(synthEnter, sym, pipe.Args, pipe.Span, scope, c, expectValue);
                        return;
                    }
                    if (sym.Kind is not (SymKind.Callable or SymKind.Import))
                        throw NotCallable(name.RawName, sym, name.Span);
                    LowerDirectCall(sym, pipe.Args, pipe.Span, scope, c, expectValue);
                    return;
                }
                case V07EnterExpr enter:
                {
                    var child = ResolveEnterChildSymbol(enter, scope)
                        ?? throw Fail("E_UNRESOLVED", $"'{enter.ChildRawName}' fiili bulunamadı.", enter.ChildSpan);
                    if (child.Kind == SymKind.Import)
                        LowerDirectCall(child, pipe.Args, pipe.Span, scope, c, expectValue);
                    else if (child.Kind == SymKind.InnerVerb)
                        LowerInnerPipeCall(enter, child, pipe.Args, pipe.Span, scope, c, expectValue);
                    else
                        throw NotCallable(enter.ChildRawName, child, enter.ChildSpan);
                    return;
                }
                default:
                    throw Fail("E_NOT_CALLABLE", "Çağrı hedefi bir fiil adı olmalıdır.", pipe.Callee.Span);
            }
        }

        private void LowerInnerPipeCall(V07EnterExpr enter, Symbol verb, IReadOnlyList<V07Expr> args, SourceSpan at,
            Scope scope, LowerContext c, bool expectValue)
        {
            var sig = verb.Signature ?? throw Fail("E_NOT_CALLABLE", $"'{verb.Name}' imzası eksik.", at);
            int needed = sig.Explicit.Count + (sig.Destination is null ? 0 : 1);
            if (args.Count != needed)
                throw Fail("E_ARITY", $"'{verb.Name}' iç fiili {needed} argüman bekliyor, {args.Count} verildi.", at);

            ResolveRefOperand(enter.Owner, scope, c, out _);
            Emit(c, new(IrOp.PrepInner, at, Signature: sig, Symbol: verb.WireName));
            int next = 0;
            if (sig.Destination is { } destParam)
                LowerCallArgument(args[next++], destParam, scope, c, forceRefRole: AbiRights.Transfer);
            for (int i = 0; i < sig.Explicit.Count; i++)
                LowerCallArgument(args[next++], sig.Explicit[i], scope, c);
            Emit(c, new(IrOp.CallInner, at, Signature: sig, Symbol: verb.WireName));
            if (expectValue)
                EmitUnwrapSingleton(c, at);
        }

        private void LowerDirectCall(Symbol sym, IReadOnlyList<V07Expr> args, SourceSpan at, Scope scope, LowerContext c, bool expectValue)
        {
            var sig = sym.Signature ?? throw Fail("E_NOT_CALLABLE", $"'{sym.Name}' imzası eksik.", at);
            if (sig.Receiver is not null || sig.Destination is not null)
                throw Fail("E_ARITY", $"'{sym.Name}' alıcı/hedef gerektirir.", at);
            if (sig.Explicit.Count != args.Count)
                throw Fail("E_ARITY", $"'{sym.Name}' {sig.Explicit.Count} parametre bekliyor, ancak {args.Count} argüman verildi.", at);

            bool imported = sym.Kind == SymKind.Import;
            if (!imported)
            {
                EmitSymbolRef(sym, c, at);
                Emit(c, new(IrOp.MarkSpan, at));
            }

            for (int i = 0; i < sig.Explicit.Count; i++)
                LowerCallArgument(args[i], sig.Explicit[i], scope, c);

            if (imported)
                Emit(c, new(IrOp.CallImport, at, (uint)sym.ImportIndex, Signature: sig));
            else if (sym.IsStaticEligible && sym.FunctionIndex >= 0 && functions[sym.FunctionIndex].Parent is null)
                Emit(c, new(IrOp.CallStatic, at, (uint)sym.FunctionIndex, Signature: sig));
            else
                Emit(c, new(IrOp.CallRef, at, Signature: sig));

            if (expectValue)
                EmitUnwrapSingleton(c, at);
        }

        private void LowerRoleCall(
            V07Expr target,
            V07RoleKind targetRole,
            SourceSpan targetRoleSpan,
            V07Expr? destination,
            SourceSpan? destinationRoleSpan,
            ImmutableArray<V07Expr> explicitArgs,
            ImmutableArray<V07Token> tailWords,
            SourceSpan at,
            Scope scope,
            LowerContext c,
            bool expectValue)
        {
            // Inspect target symbol without emitting yet so we can resolve inner verbs vs external/ordinary verbs!
            var targetSym = PeekRefSymbol(target, scope, c);
            if (targetSym is not null &&
                (targetSym.Kind == SymKind.PureData || (targetSym.Kind == SymKind.Parameter && targetSym.ParamMode == AbiArgumentMode.Value)))
            {
                Warn("W_PURE_DATA_ROLE", PureDataWarningMessage, targetRoleSpan);
            }

            // Resolve TailWords into optional extra arg + verb name
            var (verbSym, resolvedArgs, isInnerVerb) = ResolveRoleVerbAndArgs(
                targetSym, targetRole, explicitArgs, tailWords, scope, at);

            var sig = verbSym.Signature ?? throw Fail("E_NOT_CALLABLE", $"'{verbSym.Name}' çağrılabilir değil.", at);

            if (isInnerVerb)
            {
                if (targetRole is not (V07RoleKind.Configure or V07RoleKind.Inner))
                    throw Fail("E_PERMISSION", $"İç fiil ('{verbSym.Name}') çağrısı için ''ı/'i/'u/'ü' veya ''dan/'den' rolü gereklidir.", targetRoleSpan);
                int expectedExp = sig.Explicit.Count;
                if (resolvedArgs.Count != expectedExp)
                    throw Fail("E_ARITY", $"'{verbSym.Name}' iç fiili {expectedExp} argüman bekliyor, {resolvedArgs.Count} verildi.", at);
                if ((sig.Destination is not null) != (destination is not null))
                    throw Fail("E_ARITY", $"'{verbSym.Name}' iç fiilinin hedef (Destination) parametresi uyuşmuyor.", at);

                ResolveRefOperand(target, scope, c, out _);
                Emit(c, new(IrOp.PrepInner, at, Signature: sig, Symbol: verbSym.WireName));
                if (sig.Destination is { } destParam)
                    LowerCallArgument(destination!, destParam, scope, c, forceRefRole: AbiRights.Transfer);
                for (int i = 0; i < sig.Explicit.Count; i++)
                    LowerCallArgument(resolvedArgs[i], sig.Explicit[i], scope, c);
                Emit(c, new(IrOp.CallInner, at, Signature: sig, Symbol: verbSym.WireName));
                if (expectValue)
                    EmitUnwrapSingleton(c, at);
                return;
            }

            // External convention (Receiver != null): e.g. Konsol'a (10) Ekle. -> Receiver=Konsol, Explicit=[10]
            if (sig.Receiver is { } recvParam)
            {
                if (resolvedArgs.Count != sig.Explicit.Count)
                    throw Fail("E_ARITY", $"'{verbSym.Name}' {sig.Explicit.Count} argüman bekliyor, {resolvedArgs.Count} verildi.", at);
                bool imported = verbSym.Kind == SymKind.Import;
                if (!imported)
                {
                    EmitSymbolRef(verbSym, c, at);
                    Emit(c, new(IrOp.MarkSpan, at));
                }
                LowerCallArgument(target, recvParam, scope, c, forceRefRole: RoleToRight(targetRole));
                for (int i = 0; i < sig.Explicit.Count; i++)
                    LowerCallArgument(resolvedArgs[i], sig.Explicit[i], scope, c);
                if (imported)
                    Emit(c, new(IrOp.CallImport, at, (uint)verbSym.ImportIndex, Signature: sig));
                else
                    Emit(c, new(IrOp.CallRef, at, Signature: sig));
                if (expectValue)
                    EmitUnwrapSingleton(c, at);
                return;
            }

            // Ordinary callable with Transfer destination bridge:
            // e.g. `Konsol'a "Merhaba" yazdır.` or `Konsol'a (Hesap'taki Sonuc) yazdır.` bound to `demo.yazdır(TEXT Read)`!
            if (targetRole == V07RoleKind.Transfer && resolvedArgs.Count == sig.Explicit.Count &&
                targetSym is { Kind: SymKind.LiveObject or SymKind.HostRef or SymKind.Parameter })
            {
                // Evaluate target Ref (enforces HOST_REF policy grant / live entity check at runtime!)
                ResolveRefOperand(target, scope, c, out _);
                Emit(c, new(IrOp.Drop, targetRoleSpan));
                LowerDirectCall(verbSym, resolvedArgs, at, scope, c, expectValue);
                return;
            }

            // Ordinary callable where target itself is explicit arg 0 (e.g. `Panel'i Sil.` or `(10)'un Katla.`)
            var combined = new List<V07Expr>(1 + resolvedArgs.Count) { target };
            combined.AddRange(resolvedArgs);
            if (combined.Count == sig.Explicit.Count)
            {
                bool imported = verbSym.Kind == SymKind.Import;
                if (!imported)
                {
                    EmitSymbolRef(verbSym, c, at);
                    Emit(c, new(IrOp.MarkSpan, at));
                }
                for (int i = 0; i < sig.Explicit.Count; i++)
                    LowerCallArgument(combined[i], sig.Explicit[i], scope, c,
                        forceRefRole: i == 0 ? RoleToRight(targetRole) : null);
                if (imported)
                    Emit(c, new(IrOp.CallImport, at, (uint)verbSym.ImportIndex, Signature: sig));
                else if (verbSym.IsStaticEligible && verbSym.FunctionIndex >= 0 && functions[verbSym.FunctionIndex].Parent is null)
                    Emit(c, new(IrOp.CallStatic, at, (uint)verbSym.FunctionIndex, Signature: sig));
                else
                    Emit(c, new(IrOp.CallRef, at, Signature: sig));
                if (expectValue)
                    EmitUnwrapSingleton(c, at);
                return;
            }

            throw Fail("E_ARITY", $"'{verbSym.Name}' imzası verilen argüman sayısıyla uyuşmuyor.", at);
        }

        private (Symbol Verb, List<V07Expr> Args, bool IsInnerVerb) ResolveRoleVerbAndArgs(
            Symbol? targetSym,
            V07RoleKind targetRole,
            ImmutableArray<V07Expr> explicitArgs,
            ImmutableArray<V07Token> tailWords,
            Scope scope,
            SourceSpan at)
        {
            string JoinCanonical(int start, int count) =>
                V07Parser.NameKey(string.Join(' ', tailWords.Skip(start).Take(count).Select(t => SourceAt(t.Span).GetText(t.Span))));
            string JoinRaw(int start, int count) =>
                string.Join(' ', tailWords.Skip(start).Take(count).Select(t => SourceAt(t.Span).GetText(t.Span)));

            var fullVerbCanon = JoinCanonical(0, tailWords.Length);

            // 1. Check inner verb on target object first (exact full tail match)
            if (targetSym is not null && FindSymbol(targetSym.Children, fullVerbCanon, out var innerSym) &&
                innerSym.Kind == SymKind.InnerVerb)
                return (innerSym, explicitArgs.ToList(), true);

            // 2. Check free / imported callable (exact full tail match, including kat bases)
            var freeSym = LookupWithBase(scope, fullVerbCanon, tailWords[0].Span, out _);
            if (freeSym is not null && freeSym.Kind is SymKind.Callable or SymKind.Import)
                return (freeSym, explicitArgs.ToList(), false);

            // 3. If no explicit args yet and tail has >= 2 words, resolve `<multi-word-var> <verb>`
            // e.g. `Konsol'a Kullanıcı Adı yazdır.` -> arg = `Kullanıcı Adı`, verb = `yazdır`!
            if (explicitArgs.Length == 0 && tailWords.Length >= 2)
            {
                (Symbol Verb, V07Expr Arg, bool IsInner)? match = null;
                for (int split = 1; split < tailWords.Length; split++)
                {
                    var argCanon = JoinCanonical(0, split);
                    var verbCanon = JoinCanonical(split, tailWords.Length - split);
                    var argSym = TryLookupWithBase(scope, argCanon, out _);
                    if (argSym is null) continue;

                    Symbol? candVerb = null;
                    bool candInner = false;
                    if (targetSym is not null && FindSymbol(targetSym.Children, verbCanon, out var iv) && iv.Kind == SymKind.InnerVerb)
                    {
                        candVerb = iv;
                        candInner = true;
                    }
                    else if (TryLookupWithBase(scope, verbCanon, out _) is { Kind: SymKind.Callable or SymKind.Import } fv)
                    {
                        candVerb = fv;
                    }
                    if (candVerb is null) continue;
                    if (match is not null)
                        throw Fail("E_AMBIG", $"Rol komutunda belirsiz argüman/fiil ayrımı: '{JoinRaw(0, tailWords.Length)}'. Parantez kullanın.", at);
                    var argSpan = new SourceSpan(tailWords[0].Span.Start, tailWords[split - 1].Span.End);
                    match = (candVerb, new V07NameExpr(JoinRaw(0, split), argCanon, argSpan), candInner);
                }
                if (match is { } found)
                    return (found.Verb, [found.Arg], found.IsInner);
            }

            throw Fail("E_UNRESOLVED", $"Tanımsız fiil veya iç fiil: '{JoinRaw(0, tailWords.Length)}'.", tailWords[0].Span);
        }

        private Symbol? PeekRefSymbol(V07Expr expr, Scope scope, LowerContext c) => expr switch
        {
            V07GroupExpr g => PeekRefSymbol(g.Inner, scope, c),
            V07SelfExpr => c.SelfOwner,
            V07NameExpr n => TryLookupWithBase(scope, n.CanonicalName, out _),
            V07EnterExpr e => ResolveEnterChildSymbol(e, scope),
            V07ParamExpr p when (c.CallableScope ?? scope.EnclosingCallableScope) is { } cs &&
                p.Ordinal >= 1 && p.Ordinal <= cs.ParametersByOrdinal.Count => cs.ParametersByOrdinal[p.Ordinal - 1],
            _ => null
        };

        private void LowerCallArgument(V07Expr arg, IrParameter param, Scope scope, LowerContext c, AbiRights? forceRefRole = null)
        {
            var at = arg.Span;
            if (param.Mode == AbiArgumentMode.Ref)
            {
                ResolveRefOperand(arg, scope, c, out _);
                Emit(c, new(IrOp.MarkSpan, at));
                var roles = forceRefRole ?? param.Roles;
                if ((roles & param.Roles) != param.Roles)
                    roles |= param.Roles;
                Emit(c, new(IrOp.MakeArg, at, (uint)roles));
                return;
            }
            if (param.Mode == AbiArgumentMode.Row)
            {
                if (arg is not V07SelectExpr sel)
                    throw Fail("E_TYPE", "ROW parametresi için alt indis seçimi gereklidir.", at);
                ResolveRefOperand(sel.Target, scope, c, out _);
                foreach (var coord in sel.Coordinates)
                {
                    LowerValue(coord, scope, c, unwrapSingletonResult: true);
                    Emit(c, new(IrOp.MarkSpan, coord.Span));
                }
                Emit(c, new(IrOp.RowTarget, sel.SelectorSpan, (uint)sel.Coordinates.Length));
                Emit(c, new(IrOp.MarkSpan, at));
                Emit(c, new(IrOp.MakeRowArg, at, (uint)param.Roles));
                return;
            }

            // VALUE mode: unwrap singleton Result so raw scalar/TEXT/INT/DEC tag matches ABI signature!
            var unwrappedArg = arg;
            if (arg is V07RoleExpr roleArg && IsPureDataExpr(roleArg.Operand, scope))
            {
                Warn("W_PURE_DATA_ROLE", PureDataWarningMessage, roleArg.RoleSpan);
                unwrappedArg = roleArg.Operand;
            }
            LowerValue(unwrappedArg, scope, c, unwrapSingletonResult: true);
            Emit(c, new(IrOp.MarkSpan, at));
            Emit(c, new(IrOp.MakeArg, at, (uint)param.Roles));
        }

        private static AbiRights RoleToRight(V07RoleKind role) => role switch
        {
            V07RoleKind.Read => AbiRights.Read,
            V07RoleKind.Enter => AbiRights.Enter,
            V07RoleKind.Transfer => AbiRights.Transfer,
            V07RoleKind.Configure => AbiRights.Configure,
            V07RoleKind.Inner => AbiRights.Inner,
            _ => AbiRights.None
        };

        private int EmitPrimitive(IrPrimitiveExport prim, SourceSpan at)
        {
            if (functions.Count >= MaxRecords)
                throw Fail("E_RESOURCE", "Function count exceeds ABI limits.", at, "emit");
            IrSignature sig;
            List<IrInstruction> code;
            switch (prim.Kind)
            {
                case "read_row" when prim.Types.Count == 1:
                    sig = new(AbiCallConvention.Ordinary, null, null, [new(prim.Types[0], AbiRights.Read | AbiRights.Row, AbiArgumentMode.Row)]);
                    code = [new(IrOp.ParameterRow, at, 1), new(IrOp.ReadRow, at, (uint)AbiRights.Read), new(IrOp.Emit, at), new(IrOp.End, at)];
                    break;
                case "replace_row" when prim.Types.Count is 1 or 2:
                    sig = new(AbiCallConvention.Ordinary, null, null,
                        [new(prim.Types[0], AbiRights.Configure | AbiRights.Row, AbiArgumentMode.Row),
                         new(prim.Types.Count == 2 ? prim.Types[1] : prim.Types[0], AbiRights.Configure, AbiArgumentMode.Value)]);
                    code = [new(IrOp.ParameterRow, at, 1), new(IrOp.Parameter, at, 2, (uint)AbiRights.Configure), new(IrOp.Replace, at), new(IrOp.End, at)];
                    break;
                case "clear_row" when prim.Types.Count == 1:
                    sig = new(AbiCallConvention.Ordinary, null, null, [new(prim.Types[0], AbiRights.Configure | AbiRights.Row | AbiRights.Destroy, AbiArgumentMode.Row)]);
                    code = [new(IrOp.ParameterRow, at, 1), new(IrOp.ClearRow, at), new(IrOp.End, at)];
                    break;
                case "destroy" when prim.Types.Count == 1:
                    sig = new(AbiCallConvention.Ordinary, null, null, [new(prim.Types[0], AbiRights.Configure | AbiRights.Destroy, AbiArgumentMode.Ref)]);
                    code = [new(IrOp.ParameterRef, at, 1), new(IrOp.Destroy, at), new(IrOp.End, at)];
                    break;
                case "append" when prim.Types.Count == 2:
                    if (!trustedLibrary)
                        throw Fail("E_EMIT_UNSUPPORTED", "APPEND primitive requires --trusted-library on .nbl output.", at, "emit");
                    sig = new(AbiCallConvention.External, new(prim.Types[0], AbiRights.Transfer, AbiArgumentMode.Ref), null, [new(prim.Types[1], AbiRights.Read, AbiArgumentMode.Value)]);
                    code = [new(IrOp.ParameterRef, at, 1), new(IrOp.Parameter, at, 2, (uint)AbiRights.Read), new(IrOp.Append, at), new(IrOp.End, at)];
                    break;
                case "set_payload" when prim.Types.Count == 2:
                    if (!trustedLibrary)
                        throw Fail("E_EMIT_UNSUPPORTED", "SET_PAYLOAD primitive requires --trusted-library on .nbl output.", at, "emit");
                    sig = new(AbiCallConvention.External, new(prim.Types[0], AbiRights.Configure, AbiArgumentMode.Ref), null, [new(prim.Types[1], AbiRights.Read, AbiArgumentMode.Value)]);
                    code = [new(IrOp.ParameterRef, at, 1), new(IrOp.Parameter, at, 2, (uint)AbiRights.Read), new(IrOp.SetPayload, at), new(IrOp.End, at)];
                    break;
                default:
                    throw Fail("E_EMIT_UNSUPPORTED", $"Unsupported library primitive '{prim.Kind}'.", at, "emit");
            }
            int idx = functions.Count;
            var fn = new IrFunction(prim.ExportName, sig, 0, 0, null, null);
            foreach (var ins in code) fn.Code.Add(ins);
            functions.Add(fn);
            return idx;
        }
    }
}
