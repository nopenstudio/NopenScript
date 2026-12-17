# Nopen project contract v1

Authority: ROOT/Owner approval [issue #39, 7819706222](https://github.com/nopenstudio/NopenScript/issues/39#issuecomment-7819706222). This is the worker-selected serialization of the three approved project architecture decisions. Project schema version 1, language 6.0 and package ABI 1.1 R2 are independent. This document does not change language, ABI, permissions or the historical Foundation .no/Project.xml format.

## Project manifest

A UTF-8 XML file named explicitly on the command line (e.g. inventory.xml). Optional UTF-8 BOM and XML declaration; if declared, encoding must be UTF-8. No XML namespace in v1. Elements and attributes are case-sensitive, unknown fields rejected. Comments and whitespace between elements are allowed; no element character data, DTD or external XML resources. The file contains exactly one root:

```xml
<nopen-project version="1" language="6.0" name="inventory" aliases="inventory.nt">
  <target name="arithmetic" module="mathlib" entry="math.ns" output="out/math.nbl">
    <export name="F"/>
  </target>
  <target name="report" module="inventory" entry="report.ns" output="out/report.app">
    <part path="definitions.ns"/>
    <library name="mathlib" product="arithmetic"/>
    <import local="Calculate" provider="mathlib" symbol="F"/>
  </target>
  <target name="audit" module="audit" entry="audit.ns" output="out/audit.app">
    <part path="definitions.ns"/>
    <library name="mathlib" product="arithmetic"/>
    <import local="Calculate" provider="mathlib" symbol="F"/>
  </target>
</nopen-project>
```

Root attributes version, language and name are required; aliases is optional and names a separate .nt file. At least one target. Every target requires name (product identity), module (ABI module identity), entry (one .ns file) and output (.app or .nbl). No implicit default entry/output. Product identities and library module identities must be unique; multiple app targets may deliberately share a module identity because they are separately loaded products. Project, product, module and provider identities are single-word v6 identifiers. Export, import local and symbol names retain the existing v6 single-segment (possibly multiword) rule. Canonical equality uses existing v6 spelling, not platform case collation.

Target children, repeatable unless noted:

| Element | Attributes | Meaning |
|---|---|---|
| part | path | Ordered declaration-only .ns before entry, same existing --part semantics |
| export | name | Explicit bare callable export; required for .nbl, prohibited for .app |
| library | name, exactly one of path or product | Named existing .nbl path or explicit dependency on a library target in this manifest |
| native | name, path | Named existing NPM2 descriptor (.npm2); never loads native code |
| import | local, provider, symbol | Existing library import mapping |
| native-import | local, provider, symbol | Existing native import mapping |

All attributes listed are required except the mutually exclusive choice above. Children have no nested elements. A library product reference must match its module identity, not its product name. Named file providers must match the actual validated package/descriptor module. Import names and provider/symbol mappings follow existing Binder/linker rules. No automatic imports, native discovery, or package versions are synthesized. An explicit internal dependency includes that target's explicitly declared transitive provider inventory; identical inherited provider kind/name/path records coalesce, conflicting names/paths fail. External libraries' binary dependency graphs must still be fully satisfied by that inventory. A target cannot refer to an executable product. Cycles, unknown products and duplicate local provider declarations fail before compiling. Canonical product-name ordinal ordering breaks topological ties. Source parts retain declared order; other provider ordering is handled by the existing canonical linker.

Paths are nonempty relative filesystem paths, resolved once against the manifest directory (including explicit parent directories); absolute paths and URI syntax are not accepted. No glob, search path or current-directory inference. File extensions are checked case-insensitively. Path equality uses normalized full paths and OS path case rules. Distinct source basenames within each assembled module retain existing --part constraint. No repeated input source in a target. Output paths must be distinct globally and must not equal any manifest, alias document, source or external provider input path. An output file cannot be a parent directory of any other project input or output. Output parent directories are created on build. Symbolic-link and hard-link aliases of paths are not a portable project identity mechanism; avoid them. No file is modified by plan.

## Separate alias document

Optional UTF-8 XML stored as a .nt file (not inline manifest aliases). Same UTF-8/XML restrictions.

```xml
<nopen-nt version="1">
  <alias name="artı" terminal="+"/>
  <alias name="sakla" terminal="tut"/>
</nopen-nt>
```

Each alias has exactly name and terminal attributes, no children; empty document selects explicit alias mode with no aliases. Names are one word, normalized by existing v6 spelling rules. Existing terminal whitelist and NFC/Turkish name/role collision rules are authoritative. Every target sees the same project-wide alias inventory; no scoped or inherited alias-file overrides. Additional --alias name terminal entries on the project command are allowed; duplicate canonical keys (even identical mapping) are rejected, never silently overwritten. A collision with a declaration/import or visible role continues to be diagnosed by the existing declaration gate. Alias metadata contributes no grant.

## CLI

```sh
nopen plan inventory.xml
nopen build inventory.xml
nopen build inventory.xml --target report
nopen build inventory.xml --measure --optimize
```

plan prints JSON with canonical project name, target ordering and resolved paths. build defaults to all products; repeat --target to select a subset and all their internal library prerequisites. All project definitions are validated, including unselected product graph structure. Both commands accept --alias; build additionally accepts --measure and --optimize. No other explicit source CLI options are accepted for project commands: the manifest owns source, module, output and import selection. Existing compile/validate/diagnostics/format/symbols/signatures/grant-requests commands for explicit source inputs are unchanged. Historical Project.xml is not automatically imported. A standalone .nt is not source or project manifest.

Each selected target is compiled by the existing integrated Binder and Emitter with one entry. Each .app retains its own root, locals, repeats and Tut channel. No dispatcher or executable concatenation. Library prerequisites are built before consumers. All outputs stage next to their destination and are published only after every selected build succeeds. A normal parse/bind/link/emission failure leaves previous products unchanged and deletes staging outputs. Publication uses individual atomic moves; an OS failure during the final sequence is not a multi-file filesystem transaction and may leave already published products. The build report contains canonical product/module, output path, byte length and SHA-256; --measure additionally includes existing per-target compiler reports. No timing/random path affects package contents. No Runtime execution.

## Diagnostics and limits

Project/schema/identity/path/target errors: declaration E_PROJECT; invalid alias document or duplicate alias key: declaration E_ALIAS; provider identity/dependency/signature errors: link E_LINK (or existing format/verify diagnostic for invalid binary). Existing source diagnostics are reported unchanged for each target. Invalid command arguments use E_USAGE. Failure exits nonzero. Project documents are bounded to 4 MiB each and at most 4096 targets; exceeding these engineering limits produces E_RESOURCE, not successful truncation. Project plans and build reports are JSON on stdout; diagnostics and failing target identity are on stderr. Path display is not embedded in the emitted source maps except existing source basename rules.

For explicit-source formatting, the optional `--canonical-roles` switch additionally proposes parameter and simple named-selector role rewrites, using the same reparse/rebind and typed-CODE equivalence gate as the existing formatter. The default formatter remains byte-compatible with its historical regression vectors. No unproved edit is published.
