# Nopen Script · AI Agent Operating Rules

This repository is managed through [CONTROL-001 / Issue #20](https://github.com/nopenstudio/NopenScript/issues/20). **Read this file before acting.** These rules apply to ChatGPT, Codex, human-led automation and any agent reading the repository.

## Source of truth and priority

1. The project owner has final authority over language policy, release scope and spending.
2. Management dispatches exactly **one authorized worker task** at a time through the relevant GitHub Issue. A previous comment or a planned issue does not automatically authorize execution.
3. The task's latest explicit `[MANAGEMENT ORDER]`, the issue acceptance criteria and versioned, **approved** language specification control implementation. Draft docs and chat brainstorms are not normative.
4. An implementation order does not grant permission to start new tasks, broaden scope, merge, publish, purchase credits, reveal secrets or rewrite the language architecture.

## Roles, with separate task contexts

- **MANAGER:** maintains queue, accepted decisions, criteria and review gates; selects work and issues bounded orders. Does not represent a draft as approved grammar.
- **ACTIVE_WORKER:** edits only the assigned issue on an isolated branch; produces reproducible tests, CI and a PR. Posts a report with the exact HEAD SHA, then **stops**.
- **INDEPENDENT_REVIEWER:** uses a separate context from the worker; independently checks the exact specified PR commit, tests, negative cases and CI. Posts `PASS`, `FAIL` or `BLOCKED` with evidence and then **stops**. No edits, merges or task delegation.
- **PROJECT_OWNER:** decides language features or scope conflicts only when concrete evidence requires a decision. Owner approval is mandatory for a v1.0 release.

## Lifecycle

`QUEUED → DISPATCHED → REVIEW_READY → REVIEWING → PASS → ACCEPTED`

`REVIEWING → FAIL → REWORK → REVIEW_READY`; `BLOCKED` and `HALTED` suspend work. Only the manager can authorize a new worker dispatch, a rework and a merge. A new commit invalidates an earlier exact-HEAD review. **Maximum two autonomous rework cycles** before manager escalation. No self-sustaining infinite task loop.

Use the exact structured report format in [agent operations](docs/AGENT-OPERATIONS.md). The optional event-ledger GitHub Action only reports verified-shaped comments into Issue #20; it **never** starts a paid model, claims review independence, merges a PR or authorizes another job.

## Safety and money

- **Never auto-merge to main, tag a release, delete branches, change secrets, spend money or connect third-party accounts** without separate owner authorization.
- **No new OpenAI API billing by default.** ChatGPT Plus Codex Cloud use and GitHub Actions/API billing are separate. Do not add an `OPENAI_API_KEY` to Actions without a scoped budget and explicit approval.
- Keep `GITHUB_TOKEN` permissions minimal. Never execute untrusted PR code inside a privileged `issue_comment`/`pull_request_target` workflow.
- Do not store tokens, passwords or credentials in issue comments, logs, source files or PRs.
- The 1.0 stop condition requires all published acceptance criteria, three genuine `.ns` application tests, release artifacts, independent exact-head PASS and owner release sign-off. A green documentation CI is not a language release.

## Project status at protocol creation (2026-11-07)

NS-001 and NS-002 are completed. **NS-003 / Issue #5 is still OPEN**, and its specification PR #22 is a non-normative draft awaiting independent review. NS-004 / Issue #23 lists future v1.0 application tests. Premature NS-005 / Issue #24 was revoked and closed. A GitHub comment does not itself start a Codex Cloud task.

When instructions conflict or the action would cost money or modify `main`, stop and bring the decision to management.
