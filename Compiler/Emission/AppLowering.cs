using System.Text;
using Nopen.Compiler.Binding;
using Nopen.Compiler.Declarations;
using Nopen.Compiler.Syntax;

namespace Nopen.Compiler.Emission;

internal sealed record IrPrimitiveExport(string ExportName, string Kind, IReadOnlyList<IrType> Types);

internal static class AppLowering
{
    internal const uint None = uint.MaxValue;
    private const int MaxRecords = 16_777_216;
    private const int MaxLocals = 65_535;

    internal static AppIr Lower(V6BindingResult bound, LexedSource lexed,
        IReadOnlyDictionary<string, IrImport>? imports = null, IReadOnlySet<string>? exports = null,
        bool optimize = false,
        IReadOnlyDictionary<string, IrGlobal>? globals = null,
        IReadOnlyDictionary<string, IrPolicyRequest>? policies = null,
        IReadOnlyList<IrPrimitiveExport>? primitives = null,
        bool trustedLibrary = false)
    {
        if (bound.Root is not { Kind: V6BoundKind.Program } root || bound.Diagnostics.Count != 0 ||
            bound.Stage != "permission" || bound.Operations.Count == 0 ||
            !ReferenceEquals(bound.Operations[^1].Value, root) || bound.Declarations is not { } declarations)
            throw new InvalidOperationException("Lowering requires a successful integrated Binder result.");
        return new Lowerer(bound, lexed, declarations, imports, exports, optimize, globals, policies, primitives, trustedLibrary).Run();
    }

    private sealed class Layout(V6Scope scope)
    {
        internal V6Scope Scope { get; } = scope;
        internal Dictionary<string, int> Slots { get; } = new(StringComparer.Ordinal);
    }

    private sealed record Context(int Function, IReadOnlyList<int> Scopes, int ActiveScopes = 1,
        int? ParameterOwner = null, IReadOnlyList<int>? StableInitializerScopes = null);
    private sealed record ValueCapture(int Ordinal, int Slot, SourceSpan Span);
    private sealed record CapturePlan(int Scope, IReadOnlyDictionary<int, ValueCapture> Slots,
        IReadOnlyDictionary<int, IReadOnlyList<ValueCapture>> Blocks);
    private sealed class Lowerer
    {
        private readonly V6BindingResult bound;
        private readonly LexedSource lexed;
        private readonly string module;
        private readonly Dictionary<int, Layout> layouts = [];
        private readonly Dictionary<int, int?> scopeParents = [];
        private readonly Dictionary<string, V6DeclaredSymbol> symbols = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> symbolScopes = new(StringComparer.Ordinal);
        private readonly Dictionary<SourceSpan, int> bodyScopes = [];
        private readonly Dictionary<int, SourceSpan> keepSpans = [];
        private readonly List<IrFunction> functions = [];
        private readonly Dictionary<int, CapturePlan> parameterCaptures = [];
        private readonly List<IrImport> imports = [];
        private readonly Dictionary<string, int> importIndices = new(StringComparer.Ordinal);
        private readonly List<IrGlobal> globals = [];
        private readonly Dictionary<string, int> globalIndices = new(StringComparer.Ordinal);
        private readonly List<IrPolicyRequest> policies = [];
        private readonly Dictionary<string, int> policyIndices = new(StringComparer.Ordinal);
        private readonly IReadOnlyList<IrPrimitiveExport> primitives;
        private readonly bool trustedLibrary;
        private readonly HashSet<string> innerOwnerSymbols = new(StringComparer.Ordinal);
        private readonly HashSet<string> reboundSymbols = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> staticCallableFunctions = new(StringComparer.Ordinal);
        private readonly IReadOnlySet<string>? exports;
        private readonly bool optimize;
        private readonly bool optimizeFreshDeclarations;
        private int instructions;

        internal Lowerer(V6BindingResult bound, LexedSource lexed, V6DeclarationResult declarations,
            IReadOnlyDictionary<string, IrImport>? imported, IReadOnlySet<string>? exports, bool optimize,
            IReadOnlyDictionary<string, IrGlobal>? declaredGlobals,
            IReadOnlyDictionary<string, IrPolicyRequest>? declaredPolicies,
            IReadOnlyList<IrPrimitiveExport>? declaredPrimitives,
            bool trustedLibrary)
        {
            this.bound = bound;
            this.lexed = lexed;
            module = declarations.Scopes[0].ModuleId;
            this.exports = exports;
            this.optimize = optimize;
            primitives = declaredPrimitives ?? [];
            this.trustedLibrary = trustedLibrary;
            // Conservative global proof: no frame may repeat in this bound program.
            // The optimization only applies to a fresh function-local prologue,
            // before any initializer capable of touching another slot.
            optimizeFreshDeclarations = optimize && !bound.Operations.Any(o => o.Value.Kind == V6BoundKind.Repeat);
            if (imported is not null)
                foreach (var pair in imported.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    importIndices.Add(pair.Key, imports.Count);
                    imports.Add(pair.Value);
                }
            if (declaredGlobals is not null)
                foreach (var pair in declaredGlobals.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    globalIndices.Add(pair.Key, globals.Count);
                    globals.Add(pair.Value);
                }
            if (declaredPolicies is not null)
                foreach (var pair in declaredPolicies.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    policyIndices.Add(pair.Key, policies.Count);
                    policies.Add(pair.Value);
                }
            foreach (var op in bound.Operations)
                if (op.Value.Bind is { } bindOp)
                    reboundSymbols.Add(bindOp.Target.SymbolId);
            foreach (var scope in declarations.Scopes)
            {
                var layout = new Layout(scope);
                layouts.Add(scope.ScopeId, layout);
                scopeParents.Add(scope.ScopeId, scope.ParentScopeId);
                if (scope.ParentScopeId is not null && scope.Span is { } span)
                    bodyScopes.TryAdd(span, scope.ScopeId);
                foreach (var symbol in scope.Symbols)
                {
                    symbols.Add(symbol.SymbolId, symbol);
                    symbolScopes.Add(symbol.SymbolId, scope.ScopeId);
                    if (scope.OwnerSymbolId is { } ownerId && symbol.EntityId is null &&
                        symbol.Kind == V6DeclarationKind.Callable)
                        innerOwnerSymbols.Add(ownerId);
                    if (scope.OwnerSymbolId is null && symbol.EntityId is null &&
                        symbol.Kind is V6DeclarationKind.Object or V6DeclarationKind.Callable or V6DeclarationKind.BindSlot)
                        layout.Slots.Add(symbol.SymbolId, layout.Slots.Count);
                }
                if (layout.Slots.Count > MaxLocals)
                    throw new EmissionException("E_RESOURCE", "Lexical local count exceeds ABI limits.", scope.Span ?? bound.Root!.Span);
            }
            for (var i = 1; i < lexed.Tokens.Length; i++)
            {
                var token = lexed.Tokens[i];
                var previous = lexed.Tokens[i - 1];
                if (token.Kind == TokenKind.Dot && previous.Kind == TokenKind.Keyword && previous.CanonicalName == "tut")
                    keepSpans.Add(token.Span.End.ByteOffset, previous.Span);
            }
        }

        internal AppIr Run()
        {
            var exportRecords = new List<IrExport>();
            int? entry = 0;
            if (exports is null)
            {
                if (primitives.Count != 0 || trustedLibrary)
                    throw new EmissionException("E_EMIT_UNSUPPORTED", "Trusted primitives are restricted to .nbl libraries.", bound.Root!.Span);
                functions.Add(new("main", IrSignature.Empty, layouts[0].Slots.Count, 1, null, null));
                var context = new Context(0, [0]);
                Program(bound.Operations.Count - 1, context);
                Add(context, new(IrOp.End, lexed.Tokens[^1].Span));
            }
            else
            {
                entry = null;
                var declared = new HashSet<string>(StringComparer.Ordinal);
                // NNBL has no root initializer. Only top-level callable
                // declarations (and explicit library primitives) can be published.
                foreach (var id in Op(bound.Operations.Count - 1).Inputs)
                {
                    var n = Node(id);
                    if (n.Kind != V6BoundKind.Declaration || n.Route is null ||
                        n.DeclaredSignatures is not { Count: 1 } sig || Op(id).Inputs.Count != 1)
                        throw new EmissionException("E_EMIT_UNSUPPORTED", "Library requires rootless callable declarations.", n.Span);
                    var name = symbols[n.Route.SymbolId].CanonicalName;
                    if (!exports.Contains(name))
                        throw new EmissionException("E_EMIT_UNSUPPORTED", "Every rootless declaration must be explicitly exported.", n.Span);
                    var function = Function(Op(id).Inputs[0], null, name, Signature(sig[0], n.Span), 0, null);
                    exportRecords.Add(new(name, function));
                    declared.Add(name);
                }
                foreach (var prim in primitives)
                {
                    var name = prim.ExportName;
                    var zeroSpan = new SourceSpan(new(0, 1, 1), new(0, 1, 1));
                    if (!exports.Contains(name))
                        throw new EmissionException("E_EMIT_UNSUPPORTED", "Every library primitive must be explicitly exported.", zeroSpan);
                    if (!declared.Add(name))
                        throw new EmissionException("E_EMIT_UNSUPPORTED", "Duplicate library primitive export: " + name, zeroSpan);
                    var function = EmitPrimitive(prim, zeroSpan);
                    exportRecords.Add(new(name, function));
                }
                if (declared.Count == 0 || !declared.SetEquals(exports))
                    throw new EmissionException("E_EMIT_UNSUPPORTED", "Library exports do not match rootless declarations.", bound.Root!.Span);
            }
            var result = new AppIr(functions, [new(lexed.Source.Name, lexed.Source.ByteLength)], entry, imports, exportRecords)
            {
                Globals = globals,
                Policies = policies,
                IsTrustedLibrary = trustedLibrary
            };
            IrVerifier.Verify(result);
            return result;
        }

        private int EmitPrimitive(IrPrimitiveExport prim, SourceSpan at)
        {
            if (functions.Count >= MaxRecords)
                throw new EmissionException("E_RESOURCE", "Function count exceeds ABI limits.", at);
            IrSignature sig;
            List<IrInstruction> code;
            switch (prim.Kind)
            {
                case "read_row" when prim.Types.Count == 1:
                    sig = new(V6CallConvention.Ordinary, null, null,
                        [new(prim.Types[0], V6Rights.Read | V6Rights.Row, V6ArgumentMode.Row)]);
                    code = [new(IrOp.ParameterRow, at, 1), new(IrOp.ReadRow, at, (uint)V6Rights.Read), new(IrOp.Emit, at), new(IrOp.End, at)];
                    break;
                case "read_row_cfg" when prim.Types.Count == 1:
                    sig = new(V6CallConvention.Ordinary, null, null,
                        [new(prim.Types[0], V6Rights.Configure | V6Rights.Row, V6ArgumentMode.Row)]);
                    code = [new(IrOp.ParameterRow, at, 1), new(IrOp.ReadRow, at, (uint)V6Rights.Configure), new(IrOp.Emit, at), new(IrOp.End, at)];
                    break;
                case "replace_row" when prim.Types.Count is 1 or 2:
                {
                    var rowType = prim.Types[0];
                    var valType = prim.Types.Count == 2 ? prim.Types[1] : rowType;
                    sig = new(V6CallConvention.Ordinary, null, null,
                        [new(rowType, V6Rights.Configure | V6Rights.Row, V6ArgumentMode.Row),
                         new(valType, V6Rights.Configure, V6ArgumentMode.Value)]);
                    code = [new(IrOp.ParameterRow, at, 1), new(IrOp.Parameter, at, 2, (uint)V6Rights.Configure), new(IrOp.Replace, at), new(IrOp.End, at)];
                    break;
                }
                case "clear_row" when prim.Types.Count == 1:
                    sig = new(V6CallConvention.Ordinary, null, null,
                        [new(prim.Types[0], V6Rights.Configure | V6Rights.Row | V6Rights.Destroy, V6ArgumentMode.Row)]);
                    code = [new(IrOp.ParameterRow, at, 1), new(IrOp.ClearRow, at), new(IrOp.End, at)];
                    break;
                case "destroy" when prim.Types.Count == 1:
                    sig = new(V6CallConvention.Ordinary, null, null,
                        [new(prim.Types[0], V6Rights.Configure | V6Rights.Destroy, V6ArgumentMode.Ref)]);
                    code = [new(IrOp.ParameterRef, at, 1), new(IrOp.Destroy, at), new(IrOp.End, at)];
                    break;
                case "append" when prim.Types.Count == 2:
                    if (!trustedLibrary)
                        throw new EmissionException("E_EMIT_UNSUPPORTED", "APPEND primitive requires --trusted-library on .nbl output.", at);
                    sig = new(V6CallConvention.External,
                        new(prim.Types[0], V6Rights.Transfer, V6ArgumentMode.Ref),
                        null,
                        [new(prim.Types[1], V6Rights.Read, V6ArgumentMode.Value)]);
                    code = [new(IrOp.ParameterRef, at, 1), new(IrOp.Parameter, at, 2, (uint)V6Rights.Read), new(IrOp.Append, at), new(IrOp.End, at)];
                    break;
                case "set_payload" when prim.Types.Count == 2:
                    if (!trustedLibrary)
                        throw new EmissionException("E_EMIT_UNSUPPORTED", "SET_PAYLOAD primitive requires --trusted-library on .nbl output.", at);
                    sig = new(V6CallConvention.External,
                        new(prim.Types[0], V6Rights.Configure, V6ArgumentMode.Ref),
                        null,
                        [new(prim.Types[1], V6Rights.Read, V6ArgumentMode.Value)]);
                    code = [new(IrOp.ParameterRef, at, 1), new(IrOp.Parameter, at, 2, (uint)V6Rights.Read), new(IrOp.SetPayload, at), new(IrOp.End, at)];
                    break;
                default:
                    throw new EmissionException("E_EMIT_UNSUPPORTED", $"Unsupported library primitive '{prim.Kind}'.", at);
            }
            var index = functions.Count;
            var fn = new IrFunction(prim.ExportName, sig, 0, 0, null, null);
            foreach (var ins in code)
            {
                if (++instructions > MaxRecords)
                    throw new EmissionException("E_RESOURCE", "Instruction count exceeds ABI limits.", at);
                fn.Code.Add(ins);
            }
            functions.Add(fn);
            return index;
        }

        private V6SemanticOperation Op(int id) => bound.Operations[id];
        private V6BoundNode Node(int id) => Op(id).Value;
        private List<IrInstruction> Code(Context c) => functions[c.Function].Code;
        private int Add(Context c, IrInstruction instruction)
        {
            if (++instructions > MaxRecords)
                throw new EmissionException("E_RESOURCE", "Instruction count exceeds ABI limits.", instruction.Span);
            var pc = Code(c).Count;
            Code(c).Add(instruction);
            return pc;
        }
        private void Patch(Context c, int branch)
        {
            var code = Code(c);
            code[branch] = code[branch] with { X = (uint)code.Count };
        }
        private void Program(int id, Context c, bool freshBase = true)
        {
            if (Node(id).Kind != V6BoundKind.Program) throw Unsupported(Node(id));
            bool fresh = freshBase && optimizeFreshDeclarations;
            foreach (var child in Op(id).Inputs)
            {
                var node = Node(child);
                bool simpleDeclaration = node.Kind == V6BoundKind.Declaration &&
                    (Op(child).Inputs.Count == 0 || node.DeclaredSignatures is { Count: 1 });
                Statement(child, c, fresh && simpleDeclaration);
                // A callable body does not execute when its closure is made.
                // Every other statement may write a previously virgin slot.
                if (!simpleDeclaration) fresh = false;
            }
        }

        private void Statement(int id, Context c, bool freshDeclaration = false)
        {
            var op = Op(id);
            var n = op.Value;
            var at = n.OperatorSpan ?? n.Span;
            switch (n.Kind)
            {
                case V6BoundKind.Declaration:
                    Declaration(id, c, freshDeclaration);
                    return;
                case V6BoundKind.Bind when op.Inputs.Count == 2 && n.Bind is { } bind:
                    Place(bind.Target, c, Node(op.Inputs[0]).Span);
                    Value(op.Inputs[1], c);
                    Add(c, new(IrOp.Bind, at));
                    return;
                case V6BoundKind.Emit when op.Inputs.Count == 1:
                    Value(op.Inputs[0], c);
                    Add(c, new(IrOp.Emit, n.OperatorSpan ?? keepSpans.GetValueOrDefault(n.Span.End.ByteOffset, n.Span)));
                    return;
                case V6BoundKind.Evaluate when op.Inputs.Count == 1:
                    Value(op.Inputs[0], c);
                    Add(c, new(IrOp.Drop, at));
                    return;
                case V6BoundKind.Conditional when op.Inputs.Count == 2:
                    // Nested single-statement conditions have a common continuation.
                    // Keep their own branch spans and left-to-right evaluation.
                    var exits = new List<int>();
                    do
                    {
                        Value(op.Inputs[0], c);
                        exits.Add(Add(c, new(IrOp.BranchFalse, op.Value.OperatorSpan ?? op.Value.Span)));
                        id = op.Inputs[1];
                        op = Op(id);
                    } while (op.Value.Kind == V6BoundKind.Conditional && op.Inputs.Count == 2);
                    Statement(id, c);
                    foreach (int exit in exits) Patch(c, exit);
                    return;
                case V6BoundKind.Repeat when op.Inputs.Count == 0:
                    Add(c, new(IrOp.Repeat, at));
                    return;
                case V6BoundKind.Body:
                case V6BoundKind.Call:
                    Value(id, c);
                    Add(c, new(IrOp.Drop, at));
                    return;
                case V6BoundKind.SelfBind:
                    // The integrated permission gate must reject this.
                    throw Unsupported(n);
                default:
                    // Some single-child statement productions directly carry
                    // a value node rather than an Evaluate wrapper.
                    Value(id, c);
                    Add(c, new(IrOp.Drop, at));
                    return;
            }
        }

        private void Declaration(int id, Context c, bool freshDeclaration)
        {
            var op = Op(id);
            var n = op.Value;
            var route = n.Route ?? throw Unsupported(n);
            if (!symbols.TryGetValue(route.SymbolId, out var symbol) || symbol.EntityId is not null ||
                symbol.Kind is not (V6DeclarationKind.Object or V6DeclarationKind.Callable))
                throw Unsupported(n);
            var at = symbol.DeclarationSpan ?? n.Span;
            bool child = layouts[route.ScopeId].Scope.OwnerSymbolId is not null;
            int? done = null;
            // Never elide a HAS_CHILD/Enter check, or any guard in a repeatable
            // program. Only the uninitialized base local has the static proof.
            if (!freshDeclaration || child || c.Scopes[0] != route.ScopeId)
            {
                if (child) Owner(route.ScopeId, c, at);
                else Place(route, c, at);
                Add(c, child ? new(IrOp.HasChild, at, Symbol: symbol.CanonicalName) : new(IrOp.IsInit, at));
                var create = Add(c, new(IrOp.BranchFalse, at));
                done = Add(c, new(IrOp.Jump, at));
                Patch(c, create);
            }
            if (child) Owner(route.ScopeId, c, at);
            else Place(route, c, at);

            int? function = null;
            int capture = Code(c).Count;
            if (n.DeclaredSignatures is { Count: 1 } declared && op.Inputs.Count == 1)
            {
                bool captureFree = optimize && !child && c.Function == 0 && c.ActiveScopes == 1 &&
                    IsCaptureFreeCallable(op.Inputs[0]);
                function = Function(op.Inputs[0], captureFree ? null : c, symbol.CanonicalName,
                    Signature(declared[0], at), 0, captureFree ? null : capture);
                if (captureFree && !reboundSymbols.Contains(route.SymbolId))
                    staticCallableFunctions[route.SymbolId] = function.Value;
            }
            else if (n.DeclaredSignatures is not null)
                throw Unsupported(n);
            var type = function is not null
                ? IrType.Command
                : innerOwnerSymbols.Contains(route.SymbolId)
                    ? new IrType(9, symbol.CanonicalName, module)
                    : IrType.List;
            Add(c, child
                ? new(IrOp.NewChild, at, Z: function is int cf ? (uint)cf : None, Type: type, Symbol: symbol.CanonicalName)
                : new(IrOp.New, at, Y: function is int lf ? (uint)lf : None, Type: type));
            Add(c, new(IrOp.Drop, at));
            if (function is null && op.Inputs.Count == 1)
            {
                var body = Op(op.Inputs[0]);
                if (body.Value.Kind != V6BoundKind.Body || body.Inputs.Count != 1 ||
                    !bodyScopes.TryGetValue(body.Value.Span, out var scope))
                    throw Unsupported(n);
                // An object initializer is a lexical scope in the SAME dynamic
                // frame, not an EXEC_BLOCK. Child slots are actual CHILD places.
                Add(c, new(IrOp.EnvEnter, body.Value.Span, (uint)layouts[scope].Slots.Count));
                var inner = new Context(c.Function, [scope, .. c.Scopes], c.ActiveScopes + 1,
                    c.ParameterOwner, c.StableInitializerScopes);
                CheckStableInitializer(body.Inputs[0], route, inner);
                // The entire executing initializer, including its synchronous
                // blocks, cannot call or rebind any protected owner. Publish
                // that proof only within this initializer's lowering context.
                inner = inner with
                {
                    StableInitializerScopes = [scope, .. (inner.StableInitializerScopes ?? Array.Empty<int>())]
                };
                // Only declared child slots can be addressed by CHILD. An
                // implicit child BindSlot must be created explicitly first.
                foreach (var slot in layouts[scope].Scope.Symbols)
                    if (slot.EntityId is null && slot.Kind == V6DeclarationKind.BindSlot)
                    {
                        Owner(scope, inner, slot.DeclarationSpan ?? at);
                        Add(inner, new(IrOp.NewChild, slot.DeclarationSpan ?? at, Z: None,
                            Type: IrType.List, Symbol: slot.CanonicalName));
                        Add(inner, new(IrOp.Drop, slot.DeclarationSpan ?? at));
                    }
                Program(body.Inputs[0], inner, freshBase: false);
                Add(c, new(IrOp.EnvExit, body.Value.Span));
            }
            else if (function is null && op.Inputs.Count != 0)
                throw Unsupported(n);
            if (done is int skip) Patch(c, skip);
        }

        private int Function(int bodyId, Context? parent, string name, IrSignature signature, uint flags, int? capture)
        {
            var body = Op(bodyId);
            if (body.Value.Kind != V6BoundKind.Body || body.Inputs.Count != 1 ||
                !bodyScopes.TryGetValue(body.Value.Span, out var scope))
                throw Unsupported(body.Value);
            if (functions.Count >= MaxRecords)
                throw new EmissionException("E_RESOURCE", "Function count exceeds ABI limits.", body.Value.Span);
            var index = functions.Count;
            int locals = layouts[scope].Slots.Count;
            if (flags == 0)
            {
                var plan = PlanValueCaptures(body.Inputs[0], scope, signature, locals);
                if (plan.Slots.Count > MaxLocals - locals)
                    throw new EmissionException("E_RESOURCE", "Parameter capture slots exceed ABI limits.", body.Value.Span);
                locals += plan.Slots.Count;
                parameterCaptures.Add(index, plan);
            }
            functions.Add(new(name, signature, locals, flags, parent?.Function, capture));
            var context = new Context(index, parent is null ? [scope] : [scope, .. parent.Scopes],
                ParameterOwner: flags == 0 ? index : parent?.ParameterOwner,
                // EXEC_BLOCK runs synchronously at its capture site. A
                // callable closure may run after an owner has been rebound,
                // so it must never inherit the initializer proof.
                StableInitializerScopes: flags == 2 ? parent?.StableInitializerScopes : null);
            Program(body.Inputs[0], context);
            var end = body.Value.Span.End;
            Add(context, new(IrOp.End, new(end, end)));
            return index;
        }

        // ABI §8.3 VALUE snapshots retain their tag through BIND and READ.
        // In particular an explicit list must not be rebuilt as a GROUP.
        // No REF, ROW, command, borrowed or Configure capture.
        // The enclosing call already requires the READ role; its PARAM
        // instruction still performs the ordinary sidecar check before EXEC_BLOCK.
        private CapturePlan PlanValueCaptures(int program, int scope, IrSignature signature, int firstSlot)
        {
            var byOrdinal = new Dictionary<int, ValueCapture>();
            var blocks = new Dictionary<int, IReadOnlyList<ValueCapture>>();
            var pending = new Stack<int>();
            var seen = new HashSet<int>();
            pending.Push(program);
            while (pending.TryPop(out int id))
            {
                if (!seen.Add(id)) continue;
                var node = Node(id);
                // A declaration body is not the current callable's executing
                // block: callable ordinals belong to that declaration's frame,
                // while object initializer binding has no callable frame.
                if (node.Kind == V6BoundKind.Declaration) continue;
                if (node.Kind == V6BoundKind.Body)
                {
                    var uses = new Dictionary<int, SourceSpan>();
                    var children = new Stack<int>();
                    var visited = new HashSet<int>();
                    children.Push(id);
                    while (children.TryPop(out int child))
                    {
                        if (!visited.Add(child)) continue;
                        var n = Node(child);
                        if (n.Kind == V6BoundKind.Declaration) continue;
                        if (n.Kind == V6BoundKind.Parameter && n.Ordinal is int ordinal &&
                            n.Requested == V6Rights.Read && !n.Borrowed &&
                            signature.Ordinal((uint)ordinal) is { Mode: V6ArgumentMode.Value } param &&
                            param.Type.Kind is (>= 1 and <= 5) or 7 or 8 && (param.Roles & V6Rights.Read) != 0)
                        {
                            var at = n.OperatorSpan ?? n.Span;
                            if (!uses.TryGetValue(ordinal, out var prior) ||
                                at.Start.ByteOffset < prior.Start.ByteOffset)
                                uses[ordinal] = at;
                        }
                        foreach (int input in Op(child).Inputs) children.Push(input);
                    }
                    var captures = new List<ValueCapture>();
                    foreach (var use in uses.OrderBy(p => p.Key))
                    {
                        if (!byOrdinal.TryGetValue(use.Key, out var slot))
                        {
                            slot = new(use.Key, firstSlot + byOrdinal.Count, use.Value);
                            byOrdinal.Add(use.Key, slot);
                        }
                        captures.Add(slot with { Span = use.Value });
                    }
                    blocks.Add(id, captures);
                    continue;
                }
                for (int i = Op(id).Inputs.Count - 1; i >= 0; i--) pending.Push(Op(id).Inputs[i]);
            }
            return new(scope, byOrdinal, blocks);
        }

        private void CaptureLocal(Context c, int scope, int slot, SourceSpan at)
        {
            for (int depth = 0; depth < c.Scopes.Count; depth++)
                if (c.Scopes[depth] == scope)
                {
                    Add(c, new(IrOp.Local, at, (uint)slot, (uint)depth));
                    return;
                }
            throw new InvalidOperationException("Value parameter capture scope is absent.");
        }

        private void CaptureForBlock(int body, Context c)
        {
            // The outermost executing block receives lexical storage through
            // the ABI capture site. Descendant blocks capture the same storage.
            if (c.ParameterOwner != c.Function ||
                !parameterCaptures.TryGetValue(c.Function, out var plan) ||
                !plan.Blocks.TryGetValue(body, out var captures)) return;
            foreach (var slot in captures)
            {
                CaptureLocal(c, plan.Scope, slot.Slot, slot.Span);
                Add(c, new(IrOp.Parameter, slot.Span, (uint)slot.Ordinal, (uint)V6Rights.Read));
                Add(c, new(IrOp.Bind, slot.Span));
            }
        }

        private V6Route Route(string symbolId)
        {
            var s = symbols[symbolId];
            return new(symbolScopes[symbolId], symbolId, s.EntityId ?? symbolId, s.Path);
        }
        // Ordinary closures still require an exact captured owner carrier.
        // An executing block inside a checked initializer is different: the
        // owner binding cannot change during that region, and EXEC_BLOCK
        // captures its lexical environment at the source execution site.
        // Direct qualified paths continue to use their live evaluated owner.
        private void Owner(int scope, Context c, SourceSpan at)
        {
            var id = layouts[scope].Scope.OwnerSymbolId ??
                throw new EmissionException("E_EMIT_UNSUPPORTED", "Missing lexical object owner.", at);
            bool active = false;
            for (int i = 0; i < c.ActiveScopes; i++)
                if (c.Scopes[i] == scope) { active = true; break; }
            bool stableInitializer = c.StableInitializerScopes?.Contains(scope) == true &&
                c.Scopes.Contains(scope);
            if (!active && !stableInitializer)
                throw new EmissionException("E_EMIT_UNSUPPORTED", "Captured object owner requires an exact lexical owner carrier.", at);
            Place(Route(id), c, at);
            Add(c, new(IrOp.SlotRef, at));
        }

        private void CheckStableInitializer(int id, V6Route owner, Context c)
        {
            var protectedOwners = new HashSet<string>(StringComparer.Ordinal) { owner.SymbolId };
            foreach (int scope in c.Scopes.Take(c.ActiveScopes)
                .Concat(c.StableInitializerScopes ?? Array.Empty<int>()))
                if (layouts[scope].Scope.OwnerSymbolId is { } ancestor)
                    protectedOwners.Add(ancestor);
            var pending = new Stack<int>();
            var seen = new HashSet<int>();
            pending.Push(id);
            while (pending.TryPop(out var current))
            {
                if (!seen.Add(current)) continue;
                var node = Node(current);
                if (node.Kind == V6BoundKind.Call || node.Kind == V6BoundKind.SelfBind ||
                    node.Bind is { } bind && protectedOwners.Contains(bind.Target.SymbolId))
                    throw new EmissionException("E_EMIT_UNSUPPORTED", "Initializer may change its live owner; exact owner carrier is required.", node.Span);
                if (node.Kind == V6BoundKind.Declaration && node.DeclaredSignatures is not null)
                    continue; // closure body is not executed at declaration
                foreach (var child in Op(current).Inputs) pending.Push(child);
            }
        }
        private bool IsDescendantScope(int scopeId, int rootScopeId)
        {
            for (int? current = scopeId; current is int id; current = scopeParents.GetValueOrDefault(id))
                if (id == rootScopeId) return true;
            return false;
        }

        private bool IsCaptureFreeCallable(int bodyId)
        {
            var body = Op(bodyId);
            if (body.Value.Kind != V6BoundKind.Body || body.Inputs.Count != 1 ||
                !bodyScopes.TryGetValue(body.Value.Span, out var callableScope))
                return false;
            var pending = new Stack<int>();
            var seen = new HashSet<int>();
            pending.Push(body.Inputs[0]);
            while (pending.TryPop(out int current))
            {
                if (!seen.Add(current)) continue;
                var node = Node(current);
                if (!LocalOk(node.Route?.SymbolId) || !LocalOk(node.Bind?.Target.SymbolId) ||
                    !LocalOk(node.SelectionOwnerRoute?.SymbolId))
                    return false;
                foreach (int child in Op(current).Inputs) pending.Push(child);
            }
            return true;

            bool LocalOk(string? symbolId)
            {
                if (symbolId is null || !symbols.TryGetValue(symbolId, out var sym)) return true;
                if (sym.EntityId is not null) return true;
                return symbolScopes.TryGetValue(symbolId, out var sid) && IsDescendantScope(sid, callableScope);
            }
        }

        private void Place(V6Route route, Context c, SourceSpan at)
        {
            if (symbols.TryGetValue(route.SymbolId, out var gs) && gs.EntityId is { } geid &&
                globalIndices.TryGetValue(geid, out int gslot))
            {
                Add(c, new(IrOp.Global, at, (uint)gslot));
                return;
            }
            if (!symbols.TryGetValue(route.SymbolId, out var s) || s.EntityId is not null ||
                symbolScopes[route.SymbolId] != route.ScopeId)
                throw new EmissionException("E_EMIT_UNSUPPORTED", "No local storage for the selected route.", at);
            var layout = layouts[route.ScopeId];
            if (layout.Scope.OwnerSymbolId is not null)
            {
                Owner(route.ScopeId, c, at);
                Add(c, new(IrOp.Child, at, Symbol: s.CanonicalName));
                return;
            }
            if (!layout.Slots.TryGetValue(route.SymbolId, out var slot))
                throw new EmissionException("E_EMIT_UNSUPPORTED", "Selected symbol has no lexical storage.", at);
            for (var depth = 0; depth < c.Scopes.Count; depth++)
                if (c.Scopes[depth] == route.ScopeId)
                {
                    Add(c, new(IrOp.Local, at, (uint)slot, (uint)depth));
                    return;
                }
            throw new EmissionException("E_EMIT_UNSUPPORTED", "Selected lexical scope is not captured.", at);
        }

        private void Reference(int id, Context c, V6Rights consumer = V6Rights.None)
        {
            var op = Op(id);
            var n = op.Value;
            var at = n.OperatorSpan ?? n.Span;
            // Access is checked by SLOT_REF; traversal's Enter is checked by
            // the subsequent CHILD. Other role requests must have a concrete
            // consumer (READ, call gate, or ROW operation).
            if (n.Request is { } request &&
                (request.Required & ~(V6Rights.Access | consumer)) != 0)
                throw Unsupported(n);
            if (n.EvaluatedReferenceInput && op.Inputs.Count == 1)
            {
                Value(op.Inputs[0], c, consumer);
                return;
            }
            if (n.IsSelfReference)
            {
                Add(c, new(IrOp.Self, at));
                return;
            }
            var route = n.Route ?? throw Unsupported(n);
            if (op.Inputs.Count == 0)
            {
                if (symbols.TryGetValue(route.SymbolId, out var sym) && sym.EntityId is { } peid &&
                    policyIndices.TryGetValue(peid, out int pslot))
                {
                    Add(c, new(IrOp.HostRef, n.TerminalNameSpan ?? at, (uint)pslot));
                    return;
                }
                Place(route, c, n.TerminalNameSpan ?? at);
                Add(c, new(IrOp.SlotRef, at));
                return;
            }
            // Explicit Enter traversal must use the already evaluated parent,
            // not re-resolve the canonical child's lexical owner.
            var first = op.Inputs[0];
            if (Node(first).Kind != V6BoundKind.Reference) throw Unsupported(n);
            Reference(first, c, V6Rights.Enter);
            var previous = Node(first).Route;
            foreach (var next in op.Inputs.Skip(1).Append(id))
            {
                var step = Node(next);
                var child = step.Route;
                if (child is null || previous is null ||
                    !layouts.TryGetValue(child.ScopeId, out var layout) ||
                    layout.Scope.OwnerSymbolId != previous.SymbolId ||
                    !symbols.TryGetValue(child.SymbolId, out var target) ||
                    (next != id && (step.Kind != V6BoundKind.Reference || Op(next).Inputs.Count != 0 ||
                        step.Request is { } gate && (gate.Required & ~(V6Rights.Access | V6Rights.Enter)) != 0)))
                    throw Unsupported(n);
                Add(c, new(IrOp.Child, step.OperandSpan ?? step.Span, Symbol: target.CanonicalName));
                Add(c, new(IrOp.SlotRef, step.OperatorSpan ?? step.Span));
                previous = child;
            }
        }

        private int complexValueDepth;
        private const int MaxComplexValueDepth = 256;

        // Flat arithmetic and aggregate trees may be very deep without deep
        // source delimiters. Lower them with a post-order work stack instead of
        // consuming the C# stack. Calls, scopes and selectors retain their
        // explicit lowering routines and source evaluation order.
        private void Value(int id, Context c, V6Rights consumer = V6Rights.None)
        {
            if (complexValueDepth >= MaxComplexValueDepth)
                throw new EmissionException("E_RESOURCE", "Complex expression lowering depth exceeds the compiler limit.", Node(id).Span);
            complexValueDepth++;
            try
            {
                var pending = new Stack<(int Id, V6Rights Consumer, IrInstruction? After)>();
                pending.Push((id, consumer, null));
                while (pending.TryPop(out var item))
                {
                    if (item.After is { } after) { Add(c, after); continue; }
                    var op = Op(item.Id);
                    var n = op.Value;
                    if (n.IsBindingTarget) throw Unsupported(n);
                    if (op.Selection is not null)
                    {
                        ValueCore(item.Id, c, item.Consumer);
                        continue;
                    }
                    var at = n.OperatorSpan ?? n.Span;
                    IrInstruction? action = null;
                    switch (n.Kind)
                    {
                        case V6BoundKind.Group when op.Inputs.Count == 1:
                            if (n.Request is { } groupRequest &&
                                (groupRequest.Required & ~(V6Rights.Access | item.Consumer)) != 0)
                                throw Unsupported(n);
                            pending.Push((op.Inputs[0], item.Consumer, null));
                            continue;
                        case V6BoundKind.List:
                        case V6BoundKind.GroupedResult:
                            action = new(n.Kind == V6BoundKind.List ? IrOp.List : IrOp.Group, at, (uint)op.Inputs.Count);
                            break;
                        case V6BoundKind.Unary when op.Inputs.Count == 1:
                            action = new(n.Operator switch
                            {
                                "MINUS" => IrOp.Negate, "NOT" => IrOp.Not, _ => throw Unsupported(n)
                            }, at);
                            break;
                        case V6BoundKind.Binary when op.Inputs.Count == 2:
                            action = new(n.Operator switch
                            {
                                "PLUS" => IrOp.Add, "MINUS" => IrOp.Subtract, "STAR" => IrOp.Multiply,
                                "SLASH" => IrOp.Divide, "EQ" => IrOp.Equal, _ => throw Unsupported(n)
                            }, at);
                            break;
                        default:
                            ValueCore(item.Id, c, item.Consumer);
                            continue;
                    }
                    // A pure expression cannot implement an additional
                    // route-specific permission request by itself.
                    if (n.Request is { } request && (request.Required & ~item.Consumer) != 0)
                        throw Unsupported(n);
                    pending.Push((-1, V6Rights.None, action));
                    for (int i = op.Inputs.Count - 1; i >= 0; i--)
                        pending.Push((op.Inputs[i], V6Rights.None, null));
                }
            }
            finally { complexValueDepth--; }
        }

        private void ValueCore(int id, Context c, V6Rights consumer)
        {
            var op = Op(id);
            var n = op.Value;
            var at = n.OperatorSpan ?? n.Span;
            if (n.IsBindingTarget) throw Unsupported(n);
            // A selection carrying a role may still select a reference. The
            // SELECT operation itself never substitutes the owner payload.
            if (op.Selection is { } selection)
            {
                if (n.Request is { } request && (request.Required & ~(V6Rights.Access | V6Rights.Read | consumer)) != 0)
                    throw Unsupported(n);
                Selection(id, c, selection, row: false);
                if (n.Kind == V6BoundKind.Read || n.Requested == V6Rights.Read &&
                    n.SelectedCarrier is { Kind: V6BoundKind.Reference })
                    Add(c, new(IrOp.Read, at, (uint)V6Rights.Read));
                return;
            }
            switch (n.Kind)
            {
                case V6BoundKind.Literal when op.Inputs.Count == 0:
                case V6BoundKind.Unary when op.Inputs.Count == 0 && n.Operator == "MINUS" && n.Value.Constant is long.MinValue:
                    Add(c, new(IrOp.Constant, n.Kind == V6BoundKind.Unary ? n.Span : at, Constant: Scalar(n)));
                    return;
                case V6BoundKind.Reference:
                    Reference(id, c, consumer);
                    return;
                case V6BoundKind.Read:
                    if (n.Request is { } readRequest &&
                        (readRequest.Required & ~(V6Rights.Access | V6Rights.Read | consumer)) != 0)
                        throw Unsupported(n);
                    if (n.EvaluatedReferenceInput && op.Inputs.Count == 1) Value(op.Inputs[0], c, V6Rights.Read);
                    else Reference(id, c, V6Rights.Read | consumer);
                    Add(c, new(IrOp.Read, at, (uint)V6Rights.Read));
                    return;
                case V6BoundKind.Parameter when n.Ordinal is int ordinal && op.Inputs.Count == 0:
                    Parameter(c, n, ordinal);
                    return;
                case V6BoundKind.Body:
                    CaptureForBlock(id, c);
                    var index = Function(id, c, "block", IrSignature.Empty, 2, Code(c).Count);
                    Add(c, new(IrOp.ExecBlock, n.Span, (uint)index));
                    return;
                case V6BoundKind.Call:
                    Call(id, c);
                    return;
                default:
                    throw Unsupported(n);
            }
        }

        private int SelectionBase(int id, Context c, V6SelectionCheck selection, IReadOnlyList<int>? outerPrefix = null)
        {
            var op = Op(id);
            int baseIndex = op.Inputs.Count - selection.AxisIds.Count - 1;
            if (selection.OperationId != id || selection.AxisIds.Count == 0 ||
                baseIndex < 0 || op.Inputs[baseIndex] != selection.BaseId)
                throw Unsupported(op.Value);
            // Scoped attaches Enter steps to the outermost selection, not
            // necessarily to the first selector in a chained ROW.
            var prefix = (outerPrefix ?? Array.Empty<int>()).Concat(op.Inputs.Take(baseIndex)).ToArray();
            if (prefix.Length == 0) Value(selection.BaseId, c);
            else
            {
                // The selected graph explicitly supplies the owner prefix.
                // Preserve it rather than looking up the terminal's canonical
                // lexical owner a second time. Nested prefixes which need a
                // new carrier representation are still rejected.
                var first = prefix[0];
                if (Node(first).Kind != V6BoundKind.Reference) throw Unsupported(op.Value);
                Reference(first, c, V6Rights.Enter);
                var previous = Node(first).Route;
                foreach (int stepId in prefix.Skip(1).Append(selection.BaseId))
                {
                    var step = Node(stepId);
                    var target = step.Route;
                    if (step.Kind != V6BoundKind.Reference || Op(stepId).Inputs.Count != 0 ||
                        previous is null || target is null ||
                        !layouts.TryGetValue(target.ScopeId, out var layout) ||
                        layout.Scope.OwnerSymbolId != previous.SymbolId ||
                        !symbols.TryGetValue(target.SymbolId, out var symbol) ||
                        step.Request is { } gate &&
                        (gate.Required & ~(V6Rights.Access | V6Rights.Enter)) != 0)
                        throw Unsupported(op.Value);
                    Add(c, new(IrOp.Child, step.OperandSpan ?? step.Span, Symbol: symbol.CanonicalName));
                    Add(c, new(IrOp.SlotRef, step.OperatorSpan ?? step.Span));
                    previous = target;
                }
            }
            return baseIndex;
        }

        private void Selection(int id, Context c, V6SelectionCheck selection, bool row)
        {
            var op = Op(id);
            int baseIndex = SelectionBase(id, c, selection);
            for (var i = 0; i < selection.AxisIds.Count; i++)
            {
                var axis = selection.AxisIds[i];
                if (op.Inputs[baseIndex + i + 1] != axis) throw Unsupported(op.Value);
                Value(axis, c);
                Add(c, new(IrOp.MarkSpan, Node(axis).Span));
            }
            Add(c, new(row ? IrOp.RowTarget : IrOp.Select, selection.Span, (uint)selection.AxisIds.Count));
        }

        // Only flatten a fully linked, source-evaluated list selection chain.
        // This preserves the initial Ref and original axes, never re-selecting
        // a canonical binding or substituting one owner for another.
        private void RowSelection(int id, Context c, V6SelectionCheck last)
        {
            var terminal = Node(id);
            if (terminal.SelectionOwnerRoute is not { } owner || terminal.Coordinates is null)
                throw Unsupported(terminal);
            var segments = new List<(int Id, V6SelectionCheck Selection)>();
            var visited = new HashSet<int>();
            int current = id;
            V6SelectionCheck selection = last;
            while (true)
            {
                if (!visited.Add(current) || segments.Count >= 256)
                    throw Unsupported(terminal);
                var operation = Op(current);
                var value = Node(current);
                if (operation.Selection != selection ||
                    !SameRoute(value.SelectionOwnerRoute, owner))
                    throw Unsupported(terminal);
                int baseIndex = operation.Inputs.Count - selection.AxisIds.Count - 1;
                if (selection.OperationId != current || selection.AxisIds.Count == 0 ||
                    baseIndex < 0 || operation.Inputs[baseIndex] != selection.BaseId)
                    throw Unsupported(terminal);
                for (int axis = 0; axis < selection.AxisIds.Count; axis++)
                    if (operation.Inputs[baseIndex + axis + 1] != selection.AxisIds[axis])
                        throw Unsupported(terminal);
                segments.Add((current, selection));
                int prior = selection.BaseId;
                if (Node(prior).Kind != V6BoundKind.Selection ||
                    Op(prior).Selection is not { } previous)
                    break;
                // B2 deliberately forgets payload facts across initializer
                // boundaries. A single opaque projection of this exact owner
                // does not introduce a new executable Ref. ABI 8.2 checks the
                // full tuple against the original live owner at ROW_TARGET.
                var intermediate = Node(prior);
                if (intermediate.Request is not null ||
                    intermediate.Requested != V6Rights.None ||
                    (intermediate.Value.Kind != V6ValueKind.List &&
                     !OpaqueRowIntermediate(intermediate, owner)))
                    throw Unsupported(terminal);
                current = prior;
                selection = previous;
            }
            segments.Reverse();
            var initial = segments[0];
            var original = Node(initial.Selection.BaseId);
            if (original.Kind is not (V6BoundKind.Reference or V6BoundKind.Group) ||
                !SameRoute(original.Route, owner))
                throw Unsupported(terminal);
            int count = 0;
            foreach (var segment in segments)
                count = checked(count + segment.Selection.AxisIds.Count);
            if (count != terminal.Coordinates.Count || count > 1_048_576)
                throw Unsupported(terminal);
            // Only the outermost scoped wrapper may supply a prefix outside
            // the initial selector. Do not discard or reorder other prefixes.
            var outerPrefix = Array.Empty<int>();
            for (int i = 1; i < segments.Count; i++)
            {
                var segment = segments[i];
                var inputs = Op(segment.Id).Inputs;
                int prefixCount = inputs.Count - segment.Selection.AxisIds.Count - 1;
                if (prefixCount == 0) continue;
                if (i != segments.Count - 1) throw Unsupported(terminal);
                outerPrefix = inputs.Take(prefixCount).ToArray();
            }
            SelectionBase(initial.Id, c, initial.Selection, outerPrefix);
            foreach (var segment in segments)
                foreach (int axis in segment.Selection.AxisIds)
                {
                    Value(axis, c);
                    Add(c, new(IrOp.MarkSpan, Node(axis).Span));
                }
            Add(c, new(IrOp.RowTarget, last.Span, (uint)count));
        }

        // AddUnknown in V6CarrierProjection makes a non-executable literal
        // witness with the original locator but no selected reference route.
        // Do not admit mixed alternatives, scalar-only results or actual
        // Reference/Command carriers as a new intermediate owner.
        private static bool OpaqueRowIntermediate(V6BoundNode n, V6Route owner) =>
            n.Value.Kind == V6ValueKind.Unknown && !n.ScalarOnly && !n.Borrowed &&
            n.Kind == V6BoundKind.Selection && SameRoute(n.Route, owner) &&
            SameRoute(n.LocatorRoute, owner) && SameRoute(n.SelectionOwnerRoute, owner) &&
            n.SelectionAlternatives is [var witness] && ReferenceEquals(n.SelectedCarrier, witness) &&
            witness.Kind == V6BoundKind.Literal && witness.Value.Kind == V6ValueKind.Unknown &&
            witness.Children.Count == 0 && witness.Route is null && witness.Request is null &&
            witness.Requested == V6Rights.None && !witness.Borrowed &&
            SameRoute(witness.LocatorRoute, owner);

        private static bool SameRoute(V6Route? a, V6Route? b) =>
            a is not null && b is not null && a.ScopeId == b.ScopeId &&
            a.SymbolId == b.SymbolId && a.EntityId == b.EntityId &&
            a.Path.SequenceEqual(b.Path);

        private void Parameter(Context c, V6BoundNode n, int ordinal)
        {
            var fnSig = functions[c.Function].Signature;
            var slot = fnSig.Ordinal((uint)ordinal);
            var at = n.OperatorSpan ?? n.Span;
            if (slot is null)
            {
                if (functions[c.Function].Flags != 2 || n.Requested != V6Rights.Read || n.Borrowed ||
                    c.ParameterOwner is not int owner || !parameterCaptures.TryGetValue(owner, out var plan) ||
                    !plan.Slots.TryGetValue(ordinal, out var captured))
                    throw Unsupported(n);
                CaptureLocal(c, plan.Scope, captured.Slot, at);
                Add(c, new(IrOp.SlotRef, at));
                Add(c, new(IrOp.Read, at, (uint)V6Rights.Read));
                return;
            }
            if (fnSig.Convention == V6CallConvention.Inner && fnSig.Destination is not null &&
                ordinal == 1 && n.Requested == V6Rights.Transfer)
            {
                Add(c, new(IrOp.Destination, at));
                return;
            }
            if (n.Requested == V6Rights.Transfer && slot.Mode == V6ArgumentMode.Ref)
                Add(c, new(IrOp.ParameterRef, at, (uint)ordinal));
            else if (n.Requested is V6Rights.Read or V6Rights.Configure && slot.Mode == V6ArgumentMode.Row)
            {
                Add(c, new(IrOp.ParameterRow, at, (uint)ordinal));
                Add(c, new(IrOp.ReadRow, at, (uint)n.Requested));
            }
            else if (n.Requested is V6Rights.Read or V6Rights.Configure)
                Add(c, new(IrOp.Parameter, at, (uint)ordinal, (uint)n.Requested));
            else throw Unsupported(n);
        }

        private IrSignature Signature(V6ManifestSignature signature, SourceSpan at)
        {
            if (signature.Result != V6ValueKind.Result || signature.Explicit.Count > MaxLocals)
                throw new EmissionException("E_EMIT_UNSUPPORTED", "Unsupported signature result or arity.", at);
            IrParameter Convert(V6ManifestParameter p)
            {
                var type = p.Type switch
                {
                    V6ValueKind.Int => new IrType(1), V6ValueKind.Decimal => new IrType(2),
                    V6ValueKind.Byte => new IrType(3), V6ValueKind.Character => new IrType(4),
                    V6ValueKind.Text => new IrType(5), V6ValueKind.Command => IrType.Command,
                    V6ValueKind.List => IrType.List, V6ValueKind.Result => IrType.Result,
                    V6ValueKind.Reference when p.NominalName is not null => new IrType(9,
                        V6SyntaxContext.CanonicalSpelling(p.NominalName), p.NominalModule ?? module),
                    V6ValueKind.Reference when p.ExactOwnerSymbolId is { } ownerId &&
                        symbols.TryGetValue(ownerId, out var ownerSym) => new IrType(9, ownerSym.CanonicalName, module),
                    _ => throw new EmissionException("E_EMIT_UNSUPPORTED", "Signature has no ABI type identity.", at)
                };
                return new(type, p.Required, p.Mode);
            }
            return new(signature.Convention,
                signature.Receiver is { } receiver ? Convert(receiver) : null,
                signature.Destination is { } destination ? Convert(destination) : null,
                signature.Explicit.Select(Convert).ToArray());
        }

        private void Call(int id, Context c)
        {
            var op = Op(id);
            var n = op.Value;
            var call = n.Call ?? throw Unsupported(n);
            var at = n.OperatorSpan ?? n.Span;
            if (n.DeferredCallFailure is not null ||
                op.Inputs.Count != call.Explicit.Count + (call.Receiver is null ? 1 : 2) + (call.Destination is null ? 0 : 1))
                throw Unsupported(n);
            var signature = Signature(call.Signature, at);
            // Binder stores the selected callable last. ABI evaluation order
            // requires this exact target FIRST, before receiver and operands.
            var target = op.Inputs[^1];
            if (Node(target).Route?.SymbolId != call.Callable.SymbolId)
                throw Unsupported(n);
            if (call.Convention == V6CallConvention.Inner)
            {
                if (signature.Receiver is not { } ownerSlot || call.Receiver?.Route is not { } ownerRoute ||
                    !layouts.TryGetValue(call.Callable.ScopeId, out var ownerScope) ||
                    ownerScope.Scope.OwnerSymbolId != ownerRoute.SymbolId ||
                    !symbols.TryGetValue(call.Callable.SymbolId, out var child))
                    throw Unsupported(n);
                Value(op.Inputs[0], c, ownerSlot.Roles | V6Rights.Inner);
                Add(c, new(IrOp.PrepInner, at, Signature: signature, Symbol: child.CanonicalName));
                int next = 1;
                if (signature.Destination is { } destination)
                    Argument(op.Inputs[next++], c, destination);
                foreach (var parameter in signature.Explicit)
                    Argument(op.Inputs[next++], c, parameter);
                Add(c, new(IrOp.CallInner, at, Signature: signature, Symbol: child.CanonicalName));
                return;
            }
            if (call.Destination is not null) throw Unsupported(n);
            bool imported = importIndices.TryGetValue(call.Callable.EntityId, out int importIndex);
            if (imported)
            {
                if (imports[importIndex].Signature.Key != signature.Key)
                    throw new EmissionException("E_LINK", "Selected import signature differs from linked provider.", at);
            }
            else
            {
                Value(target, c, V6Rights.Call);
                Add(c, new(IrOp.MarkSpan, Node(target).OperatorSpan ?? at));
            }
            var offset = 0;
            if (signature.Receiver is { } receiver)
            {
                Argument(op.Inputs[offset++], c, receiver);
            }
            foreach (var parameter in signature.Explicit)
                Argument(op.Inputs[offset++], c, parameter);
            if (imported)
                Add(c, new(IrOp.CallImport, at, (uint)importIndex, Signature: signature));
            else if (staticCallableFunctions.TryGetValue(call.Callable.SymbolId, out int staticFunc) &&
                functions[staticFunc].Parent is null && functions[staticFunc].Signature.Key == signature.Key)
                Add(c, new(IrOp.CallStatic, at, (uint)staticFunc, Signature: signature));
            else
                Add(c, new(IrOp.CallRef, at, Signature: signature));
        }

        private void Argument(int id, Context c, IrParameter parameter)
        {
            var op = Op(id);
            var n = op.Value;
            var at = n.OperatorSpan ?? n.Span;
            var requested = n.Request?.Requested ?? n.Requested;
            // ABI REF args need an original bound Ref. A READ snapshot must
            // not pass by accidental matching nominal/callable payload type.
            if (parameter.Mode == V6ArgumentMode.Ref &&
                (n.Kind == V6BoundKind.Read || requested == V6Rights.Read))
                throw Unsupported(n);
            if (parameter.Mode == V6ArgumentMode.Row)
            {
                if (n.Kind == V6BoundKind.Parameter && n.Ordinal is int rowOrd &&
                    functions[c.Function].Signature.Ordinal((uint)rowOrd)?.Mode == V6ArgumentMode.Row)
                {
                    Add(c, new(IrOp.ParameterRow, at, (uint)rowOrd));
                    Add(c, new(IrOp.MarkSpan, at));
                    Add(c, new(IrOp.MakeRowArg, at, (uint)requested));
                    return;
                }
                if (op.Selection is not { } selection || n.SelectionOwnerRoute is null)
                    throw Unsupported(n);
                // A row target is one evaluated owner plus the complete tuple.
                // A chained selector is NOT a succession of SELECT snapshots:
                // doing so would lose the exact owner before the ROW borrow.
                if (n.Coordinates?.Count == selection.AxisIds.Count &&
                    Node(selection.BaseId).Kind is V6BoundKind.Reference or V6BoundKind.Group &&
                    SameRoute(Node(selection.BaseId).Route, n.SelectionOwnerRoute))
                    Selection(id, c, selection, row: true);
                else
                    RowSelection(id, c, selection);
                Add(c, new(IrOp.MarkSpan, at));
                Add(c, new(IrOp.MakeRowArg, at, (uint)requested));
                return;
            }
            // One syntactic WITH argument bound to a List slot is an explicit
            // list of its top-level operands; nested groups stay nested.
            if (parameter.Mode == V6ArgumentMode.Value && parameter.Type.Kind == 7 &&
                n.Kind == V6BoundKind.Group && op.Inputs.Count == 1 &&
                Node(op.Inputs[0]).Kind == V6BoundKind.GroupedResult)
            {
                var parts = Op(op.Inputs[0]).Inputs;
                foreach (var part in parts) Value(part, c);
                Add(c, new(IrOp.List, at, (uint)parts.Count));
            }
            else
            {
                Value(id, c, requested);
                if (parameter.Mode == V6ArgumentMode.Value && n.Kind == V6BoundKind.Selection &&
                    n.SelectedCarrier is null && n.SelectionAlternatives?.Any(option =>
                        option.Value.Kind is V6ValueKind.Reference or V6ValueKind.Command or V6ValueKind.Unknown) == true)
                    throw Unsupported(n);
                int unwrappedId = id;
                while (Node(unwrappedId).Kind == V6BoundKind.Group && Op(unwrappedId).Inputs.Count == 1)
                    unwrappedId = Op(unwrappedId).Inputs[0];
                var unwrapped = Node(unwrappedId);
                if (parameter.Mode == V6ArgumentMode.Value &&
                    unwrapped.Kind is not (V6BoundKind.Read or V6BoundKind.Parameter) &&
                    (unwrapped.Kind == V6BoundKind.Reference ||
                     unwrapped.Kind == V6BoundKind.Selection && unwrapped.SelectedCarrier is { Kind: V6BoundKind.Reference }))
                {
                    var role = (n.Request?.Required ?? requested) & (V6Rights.Read | V6Rights.Configure);
                    if (role is not (V6Rights.Read or V6Rights.Configure)) throw Unsupported(n);
                    Add(c, new(IrOp.Read, at, (uint)role));
                }
            }
            Add(c, new(IrOp.MarkSpan, at));
            Add(c, new(IrOp.MakeArg, at, (uint)requested));
        }
    }

    private static IrConstant Scalar(V6BoundNode node) => (node.Value.Kind, node.Value.Constant) switch
    {
        (V6ValueKind.Int, long value) => new(ConstantKind.Integer, value),
        (V6ValueKind.Decimal, double value) when double.IsFinite(value)
            => new(ConstantKind.Decimal, BitConverter.DoubleToInt64Bits(value)),
        (V6ValueKind.Byte, byte value) => new(ConstantKind.Byte, value),
        (V6ValueKind.Character, string value) when Rune.TryGetRuneAt(value, 0, out var rune) &&
            rune.Utf16SequenceLength == value.Length => new(ConstantKind.Character, rune.Value),
        (V6ValueKind.Text, string value) => new(ConstantKind.Text, Text: value),
        _ => throw Unsupported(node)
    };

    private static EmissionException Unsupported(V6BoundNode node) =>
        new("E_EMIT_UNSUPPORTED", $"The emitter cannot represent {node.Kind} with the available ABI contract.",
            node.OperatorSpan ?? node.Span);
}
