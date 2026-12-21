using System.Text;
using System.Text.Json;
using Nopen.Compiler.Binding;
using Nopen.Compiler.Declarations;
using Nopen.Compiler.Syntax;

internal static class BinderConsumerChecks
{
    private static readonly V6DeclarationLocation ProviderOrigin = V6DeclarationLocation.Package("consumer/provider");

    internal static void Run()
    {
        var cases = new (string Name, Action Check)[]
        {
            ("plan ID topology and ProjectStatic vs Bind boundary", CheckPlanIdTopologyAndStaticBoundary),
            ("semantic Inputs order across ordinary arithmetic and call conventions", CheckSemanticInputOrderAndCallConventions),
            ("storage identity and version continuity across local, Fiil and imported rebinds", CheckStorageIdentityAndVersionContinuity),
            ("EvaluatedBindings diverge cleanly from B2 static Bind.Source hints", CheckEvaluatedBindingsVsB2Hints),
            ("invocation context keying distinguishes symbolic, root and nested calls", CheckInvocationContextKeying),
            ("selection, escape and contribution export checkpoints remain connected", CheckSelectionEscapeAndExportCheckpoints),
            ("atomic rejection publishes empty graph, plan, obligations and invocations", CheckAtomicRejectionPublishesEmptyPlan),
            ("live callable rebinding updates invocation declaration, captures and CallableShape", CheckLiveCallableConsumerContract),
        };

        var failures = 0;
        foreach (var (name, check) in cases)
        {
            try
            {
                check();
                Console.WriteLine(JsonSerializer.Serialize(new { name, status = "PASS" }));
            }
            catch (Exception ex)
            {
                failures++;
                Console.WriteLine(JsonSerializer.Serialize(new { name, status = "FAIL", detail = ex.Message }));
            }
        }
        Console.WriteLine(JsonSerializer.Serialize(new { passed = cases.Length - failures, failed = failures, total = cases.Length }));
        if (failures != 0)
            Environment.ExitCode = 1;
    }

    private static SourceText Source(string text) => SourceText.FromUtf8(Encoding.UTF8.GetBytes(text), "consumer.ns");

    private static V6BindingInput Input(IReadOnlyList<V6HostBinding>? hosts = null,
        IReadOnlyList<V6Capability>? capabilities = null, bool denyUnlisted = false)
    {
        hosts ??= [];
        var imports = hosts.Select(host => new V6ImportSurface(
            host.Path[^1],
            host.Signatures.Count != 0 ? V6DeclarationKind.Callable : V6DeclarationKind.Object,
            host.EntityId,
            host.Path.Take(host.Path.Count - 1).ToArray(),
            ProviderOrigin)).ToArray();
        return new V6BindingInput(new("consumer", false, imports, []), [], capabilities ?? [])
        {
            Hosts = hosts,
            DenyUnlistedCapabilities = denyUnlisted,
        };
    }

    private static V6Route RouteFor(SourceText source, V6BindingInput input, string entityId)
    {
        var declared = V6DeclarationGate.Analyze(Lexer.Lex(source, SourceDialect.V60), input.Project);
        Require(declared.Diagnostics.Count == 0, "Declaration analysis failed in consumer helper.");
        foreach (var scope in declared.Scopes)
            foreach (var symbol in scope.Symbols)
                if (symbol.EntityId == entityId)
                    return new(scope.ScopeId, symbol.SymbolId, symbol.EntityId, symbol.Path);
        throw new InvalidOperationException($"Entity '{entityId}' was not declared.");
    }

    private static V6Capability Policy(V6Route route, V6Rights mask) => new(route, mask, mask, mask, mask);

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private static void CheckPlanIdTopologyAndStaticBoundary()
    {
        var source = Source("X: 1 + 2. Y: X * 3. Y tut.");
        var input = Input();
        var staticResult = V6Binder.ProjectStatic(source, input);
        Require(staticResult.Stage == "binder", $"Expected binder stage, got {staticResult.Stage}.");
        Require(staticResult.Root is not null, "ProjectStatic must publish a B2 root.");
        Require(staticResult.Diagnostics.Count == 0, "ProjectStatic must have no diagnostics.");
        Require(staticResult.Operations.Count == 0, "ProjectStatic must omit integrated Operations.");
        Require(staticResult.Obligations.Count == 0, "ProjectStatic must omit permission Obligations.");
        Require(staticResult.Invocations.Count == 0, "ProjectStatic must omit Invocations.");
        Require(staticResult.Callables.Count == 0, "ProjectStatic must omit Callables.");
        Require(staticResult.EscapeObligations.Count == 0, "ProjectStatic must omit EscapeObligations.");

        var integrated = V6Binder.Bind(source, input);
        Require(integrated.Stage == "permission", $"Expected permission stage, got {integrated.Stage}.");
        Require(integrated.Root is not null, "Bind must publish a root.");
        Require(integrated.Diagnostics.Count == 0, "Bind must succeed.");
        Require(integrated.Operations.Count > 0, "Bind must publish semantic Operations.");
        Require(ReferenceEquals(integrated.Operations[^1].Value, integrated.Root),
            "The last operation in Operations must match Root.");

        for (var i = 0; i < integrated.Operations.Count; i++)
        {
            var op = integrated.Operations[i];
            Require(op.Id == i, $"Operation ID {op.Id} must equal plan index {i}.");
            foreach (var inputId in op.Inputs)
                Require(inputId >= 0 && inputId < i,
                    $"Operation {i} references non-preceding input {inputId}.");
            if (op.PersistentOperandId is int persistent)
                Require(op.Inputs.Contains(persistent),
                    $"Operation {i} PersistentOperandId {persistent} must be in Inputs.");
        }

        Require(integrated.Operations[^1].Execution == V6ExecutionShape.Sequence, "Root program must be Sequence.");
        Require(integrated.Operations.Count(op => op.Execution == V6ExecutionShape.Write) == 2,
            "Expected two Write operations for X and Y.");
        Require(integrated.Operations.Count(op => op.Execution == V6ExecutionShape.Contribution) == 1,
            "Expected one Contribution operation for Y tut.");
    }

    private static void CheckSemanticInputOrderAndCallConventions()
    {
        var arithmetic = V6Binder.Bind(Source("10 - 3 tut. 12 / (2 + 1) tut."), Input());
        Require(arithmetic.Diagnostics.Count == 0 && arithmetic.Operations.Count > 0,
            "Arithmetic compilation must succeed.");
        var sub = arithmetic.Operations.Single(op => op.Value.Operator == "MINUS");
        Require(sub.Inputs.Count == 2, "Binary subtraction must have 2 inputs.");
        Require(arithmetic.Operations[sub.Inputs[0]].Value.Value.Constant is 10L,
            "Subtraction Inputs[0] must be left operand 10.");
        Require(arithmetic.Operations[sub.Inputs[1]].Value.Value.Constant is 3L,
            "Subtraction Inputs[1] must be right operand 3.");
        Require(sub.Value.Value.Constant is 7L, "10 - 3 must fold to 7.");

        var div = arithmetic.Operations.Single(op => op.Value.Operator == "SLASH");
        Require(div.Inputs.Count == 2, "Binary division must have 2 inputs.");
        Require(arithmetic.Operations[div.Inputs[0]].Value.Value.Constant is 12L,
            "Division Inputs[0] must be dividend 12.");
        Require(arithmetic.Operations[div.Inputs[1]].Value.Kind == V6BoundKind.Group,
            "Division Inputs[1] must be grouped divisor.");
        Require(div.Value.Value.Constant is 4L, "12 / (2 + 1) must fold to 4.");

        var screen = new V6HostBinding(["Ekran"], "screen", new(V6ValueKind.Reference), "Screen", []);
        var dest = new V6HostBinding(["Kutu"], "box", new(V6ValueKind.Reference), "Box", []);
        var externalSig = new V6ManifestSignature("append/int", V6CallConvention.External,
            new(V6ArgumentMode.Ref, V6ValueKind.Reference, V6Rights.Transfer, "Screen"),
            null,
            [new(V6ArgumentMode.Value, V6ValueKind.Int, V6Rights.None)]);
        var innerSig = new V6ManifestSignature("put/box", V6CallConvention.Inner,
            new(V6ArgumentMode.Ref, V6ValueKind.Reference, V6Rights.Inner, "Screen"),
            new(V6ArgumentMode.Ref, V6ValueKind.Reference, V6Rights.Transfer, "Box"),
            [new(V6ArgumentMode.Value, V6ValueKind.Int, V6Rights.None)]);
        var append = new V6HostBinding(["ekle"], "append", new(V6ValueKind.Command), null, [externalSig]);
        var place = new V6HostBinding(["Ekran", "koy"], "put", new(V6ValueKind.Command), null, [innerSig]);

        var extResult = V6Binder.Bind(Source("Ekran a 5 ekle."), Input([screen, append]));
        Require(extResult.Diagnostics.Count == 0, "External call must succeed.");
        var extCall = extResult.Operations.Single(op => op.Execution == V6ExecutionShape.Invocation);
        Require(extCall.Inputs.Count == 3, "External call must have receiver, explicit arg, callable inputs.");
        Require(extResult.Operations[extCall.Inputs[0]].Place?.Route.EntityId == "screen",
            "External call Inputs[0] must be receiver Ekran.");
        Require(extResult.Operations[extCall.Inputs[1]].Value.Value.Constant is 5L,
            "External call Inputs[1] must be explicit Int 5.");
        Require(extResult.Operations[extCall.Inputs[2]].Place?.Route.EntityId == "append",
            "External call Inputs[2] must be callable ekle.");

        var innerResult = V6Binder.Bind(Source("Ekran dan Kutu ya 42 koy."), Input([screen, dest, place]));
        Require(innerResult.Diagnostics.Count == 0, "Inner destination call must succeed.");
        var innerCall = innerResult.Operations.Single(op => op.Execution == V6ExecutionShape.Invocation);
        Require(innerCall.Inputs.Count == 4, "Inner call must have receiver, destination, explicit arg, callable inputs.");
        Require(innerResult.Operations[innerCall.Inputs[0]].Place?.Route.EntityId == "screen",
            "Inner call Inputs[0] must be receiver Ekran.");
        Require(innerResult.Operations[innerCall.Inputs[1]].Place?.Route.EntityId == "box",
            "Inner call Inputs[1] must be destination Kutu.");
        Require(innerResult.Operations[innerCall.Inputs[2]].Value.Value.Constant is 42L,
            "Inner call Inputs[2] must be explicit Int 42.");
        Require(innerResult.Operations[innerCall.Inputs[3]].Place?.Route.EntityId == "put",
            "Inner call Inputs[3] must be callable koy.");
    }

    private static void CheckStorageIdentityAndVersionContinuity()
    {
        // Local slot rebinding preserves prior entity/version on alias.
        var local = V6Binder.Bind(Source("X: 7. Y: X. X: 0. Z: Y."), Input());
        Require(local.Diagnostics.Count == 0, "Local rebind sequence must succeed.");
        var localBinds = local.Operations.Where(op => op.Value.Bind is not null).ToArray();
        Require(localBinds.Length == 4, "Expected 4 Bind operations.");

        var xInit = localBinds[0].EvaluatedBindings.Single();
        var yAlias = localBinds[1].EvaluatedBindings.Single();
        var xRebind = localBinds[2].EvaluatedBindings.Single();
        var zAlias = localBinds[3].EvaluatedBindings.Single();

        Require(xInit.RootInvocationOperationId == -1 && xInit.InvocationOperationId == -1,
            "Root Bind must use (-1, -1) non-invocation sentinel.");
        Require(xInit.Source is null && xInit.StorageEntityId is null && xInit.StorageVersion is null &&
            !xInit.RequiresRuntimeBinding, "Detached scalar Bind must have null source/storage.");
        Require(xRebind.Source is null && xRebind.StorageEntityId is null,
            "Scalar rebind X: 0 must have null source/storage.");
        Require(yAlias.Source?.Path[0] == "x" && yAlias.StorageEntityId is not null && yAlias.StorageVersion < 0,
            "Y: X must record X's exact detached storage entity and negative B3 version.");
        Require(zAlias.Source?.Path[0] == "y" && zAlias.StorageEntityId == yAlias.StorageEntityId &&
            zAlias.StorageVersion == yAlias.StorageVersion,
            "Z: Y must preserve the exact old entity/version of X: 7 after X: 0.");
        Require(zAlias.SourceCeilings?.Route.Path[0] == "x",
            "Z: Y ceiling chain must retain X origin.");

        // Source-declared Fiil rebinding preserves original callable entity (version 0) on alias.
        var fiil = V6Binder.Bind(Source("oluştur |F|: () { 1 tut. } X: F. F: 9. Y: X."), Input());
        Require(fiil.Diagnostics.Count == 0, "Fiil rebind sequence must succeed.");
        var fiilBinds = fiil.Operations.Where(op => op.Value.Bind is not null).ToArray();
        Require(fiilBinds.Length == 3, "Expected 3 Bind operations for Fiil sequence.");
        var xFromF = fiilBinds[0].EvaluatedBindings.Single();
        var fRebind = fiilBinds[1].EvaluatedBindings.Single();
        var yFromX = fiilBinds[2].EvaluatedBindings.Single();
        Require(xFromF.Source?.Path[0] == "f" && xFromF.StorageVersion == 0 && xFromF.StorageEntityId is not null,
            "X: F must bind to F's initial callable entity (version 0).");
        Require(fRebind.Source is null && fRebind.StorageEntityId is null,
            "F: 9 must be a detached scalar slot rebind.");
        Require(yFromX.Source?.Path[0] == "x" && yFromX.StorageEntityId == xFromF.StorageEntityId &&
            yFromX.StorageVersion == 0,
            "Y: X must retain F's original entity (version 0) after F: 9.");

        // Imported object rebinding preserves version 0 on prior alias while new alias sees fresh negative version.
        var panel = new V6HostBinding(["Panel"], "panel", new(V6ValueKind.Int, 7L), null, []);
        var imported = V6Binder.Bind(Source("X: Panel. Panel: \"abc\". Y: X. Z: Panel."), Input([panel]));
        Require(imported.Diagnostics.Count == 0, "Imported rebind sequence must succeed.");
        var impBinds = imported.Operations.Where(op => op.Value.Bind is not null).ToArray();
        Require(impBinds.Length == 4, "Expected 4 Bind operations for imported sequence.");
        var xPanel = impBinds[0].EvaluatedBindings.Single();
        var yOldPanel = impBinds[2].EvaluatedBindings.Single();
        var zNewPanel = impBinds[3].EvaluatedBindings.Single();
        Require(xPanel.StorageEntityId == "panel" && xPanel.StorageVersion == 0,
            "X: Panel must bind to original host entity version 0.");
        Require(yOldPanel.StorageEntityId == "panel" && yOldPanel.StorageVersion == 0,
            "Y: X must preserve original host entity version 0 after Panel rebind.");
        Require(zNewPanel.StorageEntityId == "panel" && zNewPanel.StorageVersion < 0,
            "Z: Panel must observe the new detached version created by Panel: \"abc\".");
    }

    private static void CheckEvaluatedBindingsVsB2Hints()
    {
        var panel = new V6HostBinding(["Panel"], "panel", new(V6ValueKind.Int, 7L), null, []);
        var other = new V6HostBinding(["Other"], "other", new(V6ValueKind.Int, 8L), null, []);
        var index = new V6HostBinding(["I"], "index", new(V6ValueKind.Int), null, []);

        // Dynamic selector: B2 Bind.Source is null, B3 EvaluatedBindings exposes both candidate storages.
        var dynamicSel = V6Binder.Bind(Source("X: [Panel, Other]_I_."), Input([panel, other, index]));
        Require(dynamicSel.Diagnostics.Count == 0, "Dynamic selector alias Bind must succeed.");
        var selBind = dynamicSel.Operations.Single(op => op.Value.Bind is not null);
        Require(selBind.Value.Bind!.Source is null && !selBind.Value.Bind.IsAlias,
            "B2 Bind.Source hint must be null for dynamic multi-entity selector.");
        Require(selBind.EvaluatedBindings.Count == 2,
            $"B3 EvaluatedBindings must preserve both alternatives, got {selBind.EvaluatedBindings.Count}.");
        var entities = selBind.EvaluatedBindings.Select(b => b.StorageEntityId).OrderBy(s => s, StringComparer.Ordinal).ToArray();
        Require(entities.SequenceEqual(["other", "panel"]),
            "B3 EvaluatedBindings must expose both 'other' and 'panel' storage entities.");
        Require(selBind.EvaluatedBindings.All(b => b.StorageVersion == 0 && b.RootInvocationOperationId == -1),
            "Both evaluated alternatives must record version 0 at root sentinel.");

        // Nested RHS effect: B2 Bind.Source only knows lexical X, while B3 EvaluatedBindings tracks Panel storage.
        var nestedEffect = V6Binder.Bind(Source("X: 9. Y: ({ X: Panel. }). Z: X."), Input([panel]));
        Require(nestedEffect.Diagnostics.Count == 0, "Nested RHS effect Bind must succeed.");
        var zBind = nestedEffect.Operations.Last(op => op.Value.Bind is not null);
        Require(zBind.Value.Bind!.Source?.Path[0] == "x", "B2 hint on Z: X names lexical slot X.");
        var zEval = zBind.EvaluatedBindings.Single();
        Require(zEval.Source?.Path[0] == "x" && zEval.StorageEntityId == "panel" && zEval.StorageVersion == 0 &&
            zEval.SourceCeilings?.Route.EntityId == "panel",
            "B3 EvaluatedBindings on Z: X must carry actual 'panel' storage and ceiling through nested effect.");
    }

    private static void CheckInvocationContextKeying()
    {
        var panel = new V6HostBinding(["Panel"], "panel", new(V6ValueKind.Int, 7L), null, []);

        // Distinct root invocations calling the same callable G.
        var multi = V6Binder.Bind(
            Source("oluştur |G|: Tam Sayı { Y: X. Y in tut. } X: Panel. (1)u G. X: 9. (2)u G."),
            Input([panel]));
        Require(multi.Diagnostics.Count == 0, "Multi-invocation compilation must succeed.");
        var calls = multi.Operations.Where(op => op.Execution == V6ExecutionShape.Invocation).ToArray();
        Require(calls.Length == 2, "Expected two root call sites to G.");
        var yBindInG = multi.Operations.Single(op => op.Value.Bind?.Target.Path[0] == "y");

        var symbolic = yBindInG.EvaluatedBindings.Where(b => b.RootInvocationOperationId == -1 && b.InvocationOperationId < -1).ToArray();
        var atCall1 = yBindInG.EvaluatedBindings.Single(b => b.RootInvocationOperationId == calls[0].Id && b.InvocationOperationId == calls[0].Id);
        var atCall2 = yBindInG.EvaluatedBindings.Single(b => b.RootInvocationOperationId == calls[1].Id && b.InvocationOperationId == calls[1].Id);

        Require(symbolic.Length >= 1, "Template symbolic sentinel context must be retained.");
        Require(atCall1.StorageEntityId == "panel" && atCall1.StorageVersion == 0 && atCall1.SourceCeilings is not null,
            "First call context must see Panel alias storage and ceiling.");
        Require(atCall2.StorageVersion < 0 && atCall2.SourceCeilings is null,
            "Second call context must see detached X: 9 storage without Panel ceiling.");
        Require(multi.Invocations.Count == 2, "Invocations list must contain both call sites.");
        Require(multi.Obligations.Any(o => o.OperationId == calls[0].Id && o.TemplateOperationId is not null &&
            o.Request.Required == V6Rights.Read),
            "Obligations must link the first invocation operation ID to the template Read operation.");

        // Nested invocation F -> G distinguishes RootInvocationOperationId (call F) from InvocationOperationId (call G).
        var nested = V6Binder.Bind(
            Source("oluştur |G|: Tam Sayı { Y: X. Y in tut. } oluştur |F|: Tam Sayı { X: 9. (1)u G. } X: Panel. (1)u F."),
            Input([panel]));
        Require(nested.Diagnostics.Count == 0, "Nested invocation compilation must succeed.");
        var nestedCalls = nested.Operations.Where(op => op.Execution == V6ExecutionShape.Invocation).ToArray();
        var callG = nestedCalls.Single(op => op.Value.Call!.Callable.Path[0] == "g");
        var callF = nestedCalls.Single(op => op.Value.Call!.Callable.Path[0] == "f");
        var nestedYBind = nested.Operations.Single(op => op.Value.Bind?.Target.Path[0] == "y");
        var nestedRecord = nestedYBind.EvaluatedBindings.Single(b =>
            b.RootInvocationOperationId == callF.Id && b.InvocationOperationId == callG.Id);
        Require(nestedRecord.RootInvocationOperationId != nestedRecord.InvocationOperationId,
            "Nested call record must distinguish root invocation ID from inner call site ID.");
        Require(nestedRecord.StorageVersion < 0 && nestedRecord.SourceCeilings is null,
            "Nested G called from F must observe F's X: 9 write rather than root's X: Panel.");
    }

    private static void CheckSelectionEscapeAndExportCheckpoints()
    {
        var opaque = new V6HostBinding(["Panel"], "panel", new(V6ValueKind.Unknown), null, []);
        var index = new V6HostBinding(["I"], "index", new(V6ValueKind.Int), null, []);

        var selResult = V6Binder.Bind(Source("X: Panel_I_."), Input([opaque, index]));
        Require(selResult.Diagnostics.Count == 0, "Dynamic opaque aggregate selection must succeed.");
        var selOp = selResult.Operations.Single(op => op.Selection is not null);
        var bindOp = selResult.Operations.Single(op => op.Value.Bind is not null);
        Require(selOp.Selection!.CheckPoint == V6CheckPoint.BeforeSelection,
            "Selection check must carry BeforeSelection checkpoint.");
        Require(selOp.Selection.OperationId == selOp.Id, "SelectionCheck.OperationId must equal op.Id.");
        Require(selOp.Inputs.Contains(selOp.Selection.BaseId), "SelectionCheck.BaseId must be in op.Inputs.");
        Require(selOp.Selection.AxisIds.Count == 1 && selOp.Inputs.Contains(selOp.Selection.AxisIds[0]),
            "SelectionCheck.AxisIds must index coordinate inputs.");
        Require(selResult.EscapeObligations.Any(e =>
            e.CheckPoint == V6CheckPoint.BeforePersistence &&
            e.SinkId == bindOp.Id &&
            e.OperandId == bindOp.PersistentOperandId),
            "Dynamic opaque Bind must publish a connected BeforePersistence EscapeObligation.");

        var exportResult = V6Binder.Bind(
            Source("oluştur |G|: Tam Sayı { Panel tut. } X: ((1)u G)_1_."),
            Input([opaque]));
        Require(exportResult.Diagnostics.Count == 0, "Export ceiling check must succeed.");
        var emitOp = exportResult.Operations.Single(op => op.Execution == V6ExecutionShape.Contribution);
        Require(emitOp.CarrierExportCeiling == (V6Rights.Access | V6Rights.Read),
            "Contribution operation must carry Access | Read CarrierExportCeiling.");
        Require(exportResult.Operations.Where(op => op.Execution != V6ExecutionShape.Contribution)
            .All(op => op.CarrierExportCeiling is null),
            "Non-contribution operations must have null CarrierExportCeiling.");
    }

    private static void CheckAtomicRejectionPublishesEmptyPlan()
    {
        var panel = new V6HostBinding(["Panel"], "panel", new(V6ValueKind.Int, 7L), null, []);
        var permSource = Source("Panel in tut.");
        var permInput = Input([panel], denyUnlisted: true);
        var panelRoute = RouteFor(permSource, permInput, "panel");
        var deniedInput = permInput with { Capabilities = [Policy(panelRoute, V6Rights.Access)] };

        var oversizeRoute = new V6Route(0, new string('k', 1_000_000), "large", ["large"]);
        var resourceInput = Input(capabilities: [Policy(oversizeRoute, V6Rights.None)]);

        var cases = new (string Label, SourceText Src, V6BindingInput Inp, string Stage, string Code)[]
        {
            ("division by zero", Source("1 / 0 tut."), Input(), "binder", "E_DIV_ZERO"),
            ("signed overflow", Source("9223372036854775807 + 1 tut."), Input(), "binder", "E_RANGE"),
            ("rebound Fiil alias Command equality", Source("oluştur |F|: () { 1 tut. } X: F. F: 9. X = 1 tut."), Input(), "binder", "E_TYPE"),
            ("definitely noncallable rebound Fiil call", Source("oluştur |F|: () { 1 tut. } F: 9. F."), Input(), "binder", "E_NOT_CALLABLE"),
            ("denied Read permission", permSource, deniedInput, "permission", "E_PERMISSION"),
            ("resource exhaustion", Source(""), resourceInput, "binder", "E_RESOURCE"),
        };

        foreach (var (label, src, inp, expectedStage, expectedCode) in cases)
        {
            var result = V6Binder.Bind(src, inp);
            Require(result.Diagnostics.Count == 1, $"{label}: expected 1 diagnostic, got {result.Diagnostics.Count}.");
            var diagnostic = result.Diagnostics[0];
            Require(diagnostic.Stage == expectedStage && diagnostic.Code == expectedCode,
                $"{label}: expected {expectedStage} {expectedCode}, got {diagnostic.Stage} {diagnostic.Code}.");
            Require(result.Root is null, $"{label}: rejected result must have null Root.");
            Require(result.Operations.Count == 0, $"{label}: rejected result must publish 0 Operations.");
            Require(result.Obligations.Count == 0, $"{label}: rejected result must publish 0 Obligations.");
            Require(result.EscapeObligations.Count == 0, $"{label}: rejected result must publish 0 EscapeObligations.");
            Require(result.Callables.Count == 0, $"{label}: rejected result must publish 0 Callables.");
            Require(result.Invocations.Count == 0, $"{label}: rejected result must publish 0 Invocations.");
        }
    }

    private static void CheckLiveCallableConsumerContract()
    {
        var panel = new V6HostBinding(["Panel"], "panel", new(V6ValueKind.Int, 7L), null, []);
        var cond = new V6HostBinding(["C"], "cond", new(V6ValueKind.Int), null, []);

        // F rebound to compatible G: invocation record must bind to G's DeclarationId and captures.
        var rebound = V6Binder.Bind(
            Source("oluştur |F|: Tam Sayı { 1 tut. } oluştur |G|: Tam Sayı { Panel in tut. } F: G. (1)u F."),
            Input([panel]));
        Require(rebound.Diagnostics.Count == 0, "Compatible callable rebind must succeed.");
        var fSummary = rebound.Callables.Single(c => rebound.Operations[c.DeclarationId].Place?.Route.Path[0] == "f");
        var gSummary = rebound.Callables.Single(c => rebound.Operations[c.DeclarationId].Place?.Route.Path[0] == "g");
        var callOp = rebound.Operations.Single(op => op.Execution == V6ExecutionShape.Invocation);
        var inv = rebound.Invocations.Single(i => i.OperationId == callOp.Id);
        Require(inv.DeclarationId == gSummary.DeclarationId && inv.DeclarationId != fSummary.DeclarationId,
            "Rebound invocation must record live callee G's DeclarationId rather than stale F.");
        Require(inv.Contributions.Select(c => c.TemplateOperationId).SequenceEqual(gSummary.ResultOperations),
            "Rebound invocation contributions must reference live callee G's result operations.");
        Require(inv.Captures.Any(c => c.Route.EntityId == "panel" && c.Permission?.Required == V6Rights.Read),
            "Rebound invocation captures must record live callee G's Panel Read.");
        Require(rebound.Obligations.Any(o =>
            o.Request.Required == V6Rights.Call &&
            o.Request.SourceCeilings?.Route.Path[0] == "g" &&
            o.RuntimeChecks.HasFlag(V6RuntimeChecks.CallableShape)),
            "Call permission fact must carry live G ceiling and CallableShape runtime check.");

        // Mixed conditional rebind (F or G): invocation aggregates contributions from both callees.
        var mixed = V6Binder.Bind(
            Source("oluştur |F|: Tam Sayı { 1 tut. } oluştur |G|: Tam Sayı { 2 tut. } C ise { F: G. } (1)u F."),
            Input([cond]));
        Require(mixed.Diagnostics.Count == 0, "Conditional compatible callable rebind must succeed.");
        var mixedCall = mixed.Operations.Single(op => op.Execution == V6ExecutionShape.Invocation);
        var mixedInv = mixed.Invocations.Single(i => i.OperationId == mixedCall.Id);
        Require(mixedInv.Contributions.Count == 2,
            $"Mixed F/G invocation must include both callees' contribution sites, got {mixedInv.Contributions.Count}.");
        Require(mixed.Obligations.Any(o =>
            o.Request.Required == V6Rights.Call &&
            o.RuntimeChecks.HasFlag(V6RuntimeChecks.CallableShape)),
            "Mixed call must retain CallableShape runtime check.");
    }
}
