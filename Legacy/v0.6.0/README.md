# Legacy Nopen Compiler v0.6.0 — read-only historical snapshot

**Origin:** Nine C# source files uploaded by the project owner in this Nopen Script conversation (2026-11-06). This archive exists to support the **NS-002 audit** (Issue #4), **not** as a shipping source tree.

## Chain of custody
- Historical input: 9 source files, 1,277 lines counted on the original uploaded files.
- Transferred into this isolated Git branch as UTF-8 textual content. During text extraction, original UTF-8 BOM and CRLF line endings were normalized. Thus **the Git blob hashes are not equal to the original raw-file SHA-256**. The semantic text (excluding BOM/line endings) is preserved.
- No code edits, build fixes, refactoring, or behavior changes were intentionally performed as part of the transfer.
- Raw input SHA-256 is recorded below for provenance, **not** as hash verification of the normalized GitHub copies.
- Keep this branch as a reference. Do not merge all legacy sources into `main`, and do not treat legacy syntax/opcodes as the current language specification.
- `NopenInterpreter.cs` is retained only for historical analysis; it must **not** be imported into the current C# Compiler as an interpreter.

| Source | Original raw SHA-256 |
|---|---|
| ConfigInfo.cs | `35e949ce03ef5f23ba368f57118092727141d6a97a8e711397941a954f3144f8` |
| DataInterface.cs | `2a5b061af493d68931a941a17a503e93020a97fce39d0579e1286e6b7bf199cb` |
| Etken.cs | `db815a8aaef21e606a1f0c65b28b212ceb5c33df0d7c04f9e544920dd65bb2f4` |
| NopenCompilerConfig.cs | `db5b6d95e63107d11a69b62e88fcbb40753dcf507799090955148c1cd4ec9e28` |
| NopenInterpreter.cs | `459e32048cce85321065f8fa4cabc781214a0e5383e8c2ababe3e684cbc99f5b` |
| NopenCompiler.cs | `a69c3b3dda654bdb3301a114ea11e41dbe6751540e6f7ffc2a0aefccaff09d43` |
| NopenLexer.cs | `d7e8f2add68eb5bc791d432c9473386d361212a6664c1fc60983c3d2e58745e9` |
| NopenNode.cs | `98f9d3c1fc4209fc4d98e6d638b898ab4886f0c487aec28988bcaae45bb6b743` |
| NopenParser.cs | `87687ab9fc09a6cf06d60c79a3d60ad012fdd17846e9473f80c957b990d26952` |

## Required audit contract
1. Compare to **current** architecture in Issue #3 and the latest language prototype in PR #2, distinguishing confirmed rules from proposed examples.
2. Identify data structures/algorithms that can be reused, modules that require changes, legacy-only concepts to archive, and bugs with evidence.
3. Create diagnostic/reproducible tests where possible. An incomplete standalone legacy project may be **BLOCKED** for a full compile; document missing dependencies and do not invent them.
4. Keep work in a separate `audit/ns-002-legacy` branch based on `main` (or project-approved work branch). Reference this snapshot by exact commit; avoid copying these files into the production Compiler tree.
5. Independent reviewer audits a single exact HEAD SHA and CI. This reference branch is not proof of functionality.

**No production implementation is authorized by this archive.**
