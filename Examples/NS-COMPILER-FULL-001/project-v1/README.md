# Approved project v1 examples

These are actual .ns source projects consumed by the project driver, not a substitute compiler or Runtime application.

- small.xml: single root, independent inventory.nt aliases.
- inventory.xml: nine source library modules linked in a dependency chain and one application (existing inventory workload). Every dependency and import is explicit. The driver builds the internal transitive closure without ambient discovery.
- multi.xml: two independent executable products share the explicit common.ns declaration part and one library. Only audit-root.ns has a repeat marker. The two apps are not combined and do not share runtime state.

From the repository root after Release build:

```sh
compiler=Compiler/bin/Release/net10.0/Nopen.Compiler.dll
dotnet "$compiler" plan Examples/NS-COMPILER-FULL-001/project-v1/inventory.xml
dotnet "$compiler" build Examples/NS-COMPILER-FULL-001/project-v1/small.xml
dotnet "$compiler" build Examples/NS-COMPILER-FULL-001/project-v1/multi.xml --target stock --measure
dotnet "$compiler" build Examples/NS-COMPILER-FULL-001/project-v1/inventory.xml
node Tests/compiler-project-v1-examples.mjs "$compiler"
```

The test copies the source projects to two independent temporary directories, compiles each target set, checks SHA-256, full byte equivalence and separate entry/repeat records. No Runtime execution or complete #23 acceptance is claimed. See docs/PROJECT-V1.md.
