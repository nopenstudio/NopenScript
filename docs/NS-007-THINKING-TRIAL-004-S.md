# NS-007-THINKING-TRIAL-004-S

Base `a9738c9ae26f18cc9faa5715e737f8ba10e8e99c`. This package follows the [ROOT semantic work order](https://github.com/nopenstudio/NopenScript/pull/38#issuecomment-7633190395).

## Semantic transfer

B2 and evaluated capture flow share scalar arithmetic, including checked signed integer math, finite decimal results, Byte promotion, text addition and logical negation. The structural list addition logic remains in the carrier projector. The flow observes operand values in their already established evaluation order. Equal operand facts can remain known. Disagreeing alternatives become an unknown value or tag rather than introducing an arbitrary representative or enumerating pairs. Arithmetic failures discovered during provisional flow evaluation are checked again against the converged inputs. The static arithmetic diagnostic is emitted before permission verification. Root lexical reads that B2 already invalidated after an enclosing effect remain conservative, preserving the existing nested-frame oracle. Actual invocation-local operands and direct operation results use evaluated witnesses. `Root` still contains B2 source-oriented hints and is not a dump of every evaluated B3 value.

## Callable payload and the normative boundary

V6 §3 builds candidates from visible Fiil declarations, with source-declared signatures or the matching provider manifest. V6 §4 distinguishes rebinding a slot, preserving an alias to the earlier identity, and storing a snapshot as data. ABI v1.1 §8.4 checks live callable identity, closure and signature at invocation. Its payload rules also allow typed entities to reject incompatible replacement. A Komut value by itself does not constitute a visible Fiil overload or guarantee dispatch.

The current Binder selects callable signatures in `V6StaticCalls.Callable`. Its capture flow seeds source callable slots with a Command payload and locates source graphs by declaration symbol. That supports ordinary declared calls and Command snapshots. The texts leave an implementation question for ROOT when an operation attempts to replace the payload of a source-declared Fiil with a scalar or another closure. The source-visible declaration still supplies a signature, while the ABI describes live callable compatibility and incompatible payload rejection. Whether this source operation is rejected at the write, changes subsequent call viability, or permits a particular same-signature replacement requires an explicit decision. This package leaves Binder dispatch and write classification unchanged. [Language v6](../Specifications/v6.0/NS-003-SOZ-DIZIMI-v6.0.md) · [ABI v1.1](../Specifications/NS-004-ABI-v1.1.md)

## Existing Binder-to-IR API

- `V6Binder.Bind(SourceText, V6BindingInput)` returns an integrated `V6BindingResult`. A failed result has diagnostics and no executable root or successful operation plan. `ProjectStatic` exposes the structural B2 root only. It omits evaluated Bind alternatives, invocation proofs and permission facts.
- Read `Operations` as one result-owned ID space. IDs index the returned plan and are valid for that compilation only. Treat the records and backing lists as read-only. `Inputs` carry semantic operand order and `Execution` identifies sequence, frame, branch, repeat, call, write and contribution boundaries. The ID order describes graph construction. It is not an instruction to execute callable bodies or both alternatives of a branch.
- `Value`, `Place` and `Selection` retain source spans, typed declarations, exact path/identity hints and selector axis IDs. A selector and a persistence operation have distinct checkpoints. Callable receiver, destination and explicit arguments remain separate. Invocation proofs distinguish the actual call site and the source template.
- For a persistent Bind, use the operation's `PersistentOperandId` and its `EvaluatedBindings`. `V6EvaluatedBind` relates the root invocation and invocation site to the actual operand, route, storage identity/version, ceiling and borrow-frame evidence. Root-level records may use the negative non-invocation sentinel. Join records by the enclosing operation plus their invocation context. Several alternatives can be present. `V6BoundNode.Bind.Source` is a B2 hint and cannot choose the evaluated source. A data value can have no source route. A symbolic reference requires runtime binding and must not be converted to an exact route from an unrelated alternative.
- A permission fact links to the actual operation and, when applicable, its template/invocation context. Requests and checked facts do not replace runtime checks. `EscapeObligations` link the operand and sink and must run before persistence. Live binding, generation, frame, tuple and callable guards retain their specified checkpoints. Neither the public graph nor the existing JSON test adapter executes these guards. The adapter's root projection currently omits `EvaluatedBindings`; consume the typed result for that field.

## Verification scope

The added `Tests/Golden/v6-binder-ordinary-arithmetic.mjs` derives ordinary controls from normative §4. The unavailable Reviewer-02 artifact was not used. Security review and RES002 acceptance remain open. No IR, Runtime, authority enforcement, resource cap or old oracle changes are part of this package.

Run the Release and ordinary regression gates from the checkout.

```sh
dotnet build Tests/Golden/V6Frontend -c Release --disable-build-servers -m:1
bash Tests/smoke-compiler.sh
node scripts/generate_v6_grammar.mjs --check
node Tests/Golden/run.mjs check
node Tests/Golden/v6-frontend.mjs --self-bind
node Tests/Golden/v6-declaration.mjs
node Tests/Golden/v6-binder.mjs --ledger
node Tests/Golden/v6-binder-review.mjs
node Tests/Golden/v6-binder-review.mjs --core
node Tests/Golden/v6-binder-review.mjs --continuation
node Tests/Golden/v6-binder-komut-eq.mjs
node Tests/Golden/v6-binder-ordinary-arithmetic.mjs
```

## Follow-up consolidation

Subsequent consolidation of root/callable scalar evaluation (`SEM005`), interned evaluated text ropes (`RES002` 1024-operand capacity restoration), lexical slot rebinding vs entity identity separation, the `SEM006` policy decision matrix, and direct typed public API consumer checks (`Tests/Golden/v6-binder-consumer.mjs`) is documented in [NS-007-GEMINI-TRIAL-001.md](./NS-007-GEMINI-TRIAL-001.md).

