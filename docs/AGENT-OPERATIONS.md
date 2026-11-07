# Nopen Script · Agent Operations / Kontrol Düzlemi v1

**Status:** Infrastructure draft. GitHub orchestration is not equivalent to a fully autonomous, always-on Codex manager. This document describes exactly what is automatic now, what requires a Cloud/Work trigger, and what remains behind a human gate.

## 1. Central queue and current work

- [CONTROL-001 #20](https://github.com/nopenstudio/NopenScript/issues/20) is the **communication and decision ledger**. Only management can issue binding task orders.
- [NS-003 #5](https://github.com/nopenstudio/NopenScript/issues/5) is the current open *language-specification* task. [PR #22](https://github.com/nopenstudio/NopenScript/pull/22) is **DRAFT** and has an exact-HEAD independent review order; it is not approved/merged.
- [NS-004 #23](https://github.com/nopenstudio/NopenScript/issues/23) contains three future **real** language application acceptance tests: console guessing game, deterministic Snake, local API/bot. Prior feasibility results were all blocked by design; they were not executed programs.
- [NS-005 #24](https://github.com/nopenstudio/NopenScript/issues/24) was **revoked** as premature and is **CLOSED / NOT PLANNED**.

**No work starts solely because an Issue exists.** Dispatched means the worker's Codex Cloud task was actually launched. A message on GitHub is instruction/record only, not a launch button.

## 2. Protocol state machine

| State | Entry evidence | Authorized next action |
|---|---|---|
| QUEUED | accepted scope, no execution assignment | MANAGER may dispatch one worker |
| DISPATCHED | issue + exact management order + actual task launch | WORKER can execute bounded task |
| REVIEW_READY | worker PR + exact 40-hex HEAD + tests/CI links | MANAGER verifies and requests review |
| REVIEWING | immutable HEAD checked in distinct review context | REVIEWER reports PASS/FAIL/BLOCKED |
| FAIL | evidence-linked blocking defects | MANAGER can issue narrow REWORK |
| REWORK | current PR only, maximum 2 autonomous rounds | WORKER fixes and submits a new HEAD |
| PASS | independent review exact-HEAD PASS, CI checked | MANAGER may accept or reject |
| ACCEPTED | manager acceptance, merge only if separately authorized | queue next approved issue |
| BLOCKED | proven blocker / evidence | manager resolves or escalates to owner |
| HALTED | stop condition, spend/security/manual stop | no execution until explicit reauthorization |
| RELEASED | all v1.0 acceptance gates + owner release sign-off | stop autonomous work |

**Hard stop:** No more than two automatic rework rounds for a single assignment. A changed HEAD makes all earlier reviews stale. A stale PASS is not sufficient for merge. Final release must be signed off by the owner.

## 3. Structured agent report envelopes (as PR comments)

The format is rigid to enable *non-authoritative* event-ledger detection:

```text
[NOPEN:REVIEW_READY]
Issue: #5
PR: #22
HEAD: 0123456789abcdef0123456789abcdef01234567
Evidence: <test names, GitHub Actions run URLs, constraints>
```

```text
[NOPEN:PASS]
Issue: #5
PR: #22
HEAD: 0123456789abcdef0123456789abcdef01234567
Evidence: <file/line/CI findings>
```

Other outcomes: `[NOPEN:FAIL]`, `[NOPEN:BLOCKED]`. Reports must be posted on the **PR** they describe. Use the actual HEAD in every report. Only authorized repository collaborators' reports will be mirrored to Issue #20 by the optional ledger workflow.

These tags report claims; they **do not prove** that an independent AI ran or that the result is true. The manager must verify the evidence.

## 4. Three agent prompts

### Manager (separate Work task or controlled chat)

Read Issue #20, current NS issue, actual PR HEAD and current status. Respect a single authorized worker. Compare exact-head CI and reviewer reports. Resolve routine engineering choices, not every owner decision. If `FAIL`, produce a narrow REWORK order limited to evidence. If verified `PASS`, record acceptance and request owner/manager merge authorization. Queue the next stage; do not silently start a new paid agent. Never merge automatically. Halt when spending, permissions or language-policy decisions are unresolved.

### Worker (Codex Cloud task with published NopenScript environment)

Read `AGENTS.md`, Issue #20 and the **latest explicit** current task order. Work only in the named scope, using the checked-out repository. Add honest tests and CI. No speculative language features. Present PR, exact HEAD and actual verified test outputs. Post `[NOPEN:REVIEW_READY]` with evidence, then STOP.

### Independent reviewer (separate Codex/Work task and context)

Read `AGENTS.md`, specific PR and management review order. Inspect only the **specified exact HEAD SHA**, diff and CI evidence. Try adverse examples, check regression and build reproducibility. Post `[NOPEN:PASS]`, `[NOPEN:FAIL]` or `[NOPEN:BLOCKED]` with file/line evidence to the PR. Do not modify code, merge or open new tasks. STOP.

## 5. No-extra-billing deployment paths

**Path A · Current Plus/Codex Cloud (recommended first):**
1. Publish the validated NopenScript cloud environment from Codex web environment settings.
2. Start **a single worker task** in that published environment with the current approved issue and restricted prompt.
3. Run tests using existing GitHub Actions.
4. Create **a separate independent reviewer task** for the exact submitted commit.
5. A manager/Work event task can react to authorized GitHub **PR activity** where available, but eligibility and connection must be explicitly configured in ChatGPT Work. It does **not** mean GitHub can arbitrarily launch Codex work without a separate integration.
6. After a reviewed iteration, management may dispatch the next permitted task. Observe actual Plus limits.

**Path B · Fully event-driven CI agent execution (NOT ACTIVE):** The official `openai/codex-action` can be used to start coding agents from GitHub Actions. It **requires separately billed OpenAI API credentials** (or configured service identity), a credit budget and owner authorization. **Do not activate this path** from the protocol itself. Plus automatic recharge OFF does not cap API usage.

**Raspberry Pi 5:** Not required for Path A. A self-hosted runner may be considered later, but is not a free security boundary and should not run privileged, untrusted PRs.

## 6. What the event-ledger workflow does

`.github/workflows/nopen-agent-ledger.yml` runs **only after this infrastructure PR is reviewed and merged into the default branch**. It reacts to PR comments bearing recognized, structured `[NOPEN:...]` tags. It:

1. Checks the comment author's write-level repository permission.
2. Checks PR number and verifies that the reported SHA equals the PR's **current HEAD**.
3. Posts a brief pointer/status receipt into Issue #20.
4. **Never runs agent prompts, checks out or executes PR code, uses OpenAI API, merges or edits source.**

It cannot authenticate that a reviewer is intellectually independent. A separate review context and independent negative tests remain required.

## 7. Release stop condition: Nopen Script v1.0

A version tag alone does not make a release. Stop the iterative system only after all are true:

- NS-003 normative grammar and semantic fixtures signed off, no unresolved structural ambiguities.
- C# Compiler genuinely compiles `.ns` to versioned artifacts; C Runtime executes compiled operations.
- All three NS-004 acceptance projects actually compile/run, with real positive/negative tests.
- Cross-platform/ABI/security/memory test gates are evidenced for advertised targets.
- Exact-HEAD independent review PASS for final release candidate, verified CI and artifact checksums.
- **PROJECT_OWNER explicitly authorizes final v1.0 release**. Publish, record release SHA, then transition to `RELEASED`.

## 8. Safety and review references

- [Using Codex Cloud](https://help.openai.com/en/articles/20001545-using-codex-cloud)
- [Codex GitHub Action](https://github.com/openai/codex-action)
- [ChatGPT Work GitHub event-triggered tasks](https://help.openai.com/en/articles/20001275-chatgpt-work-and-codex)
- [GitHub Actions security](https://docs.github.com/en/actions/reference/security/secure-use)

No claim is made that a perpetual agent has already been launched. This document is the control-plane contract for doing so safely.
