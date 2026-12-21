# Compiler-only inventory sample

Nine explicit source modules form a dependency chain: quantity → reserve → shipment → packaging → audit → warehouse → dispatch → reconcile → report. Each exports F; all but quantity import the previous module's F as G. The application imports report/F as G. The example exercises quantity adjustment, reservation, shipment and packaging arithmetic, alias preservation, object child access, a conditional with a captured lexical slot, explicit list and grouped result selection.

From repository root after a successful Release build:

```sh
node Tests/compiler-scale.mjs Compiler/bin/Release/net10.0/Nopen.Compiler.dll
```

This invokes actual compiler processes on the checked-in example and on a deterministic generated workload of 108 distinct source modules with explicit transitive references, twice in independent temporary output directories. The program never starts Runtime. It compares complete package bytes and reports sizes and elapsed compilation times; generated workloads are not the independent application exams of issue #23. These are separate modules, not a claimed XML/.nt or multi-source single-module implementation. The test is NOT RUN at source delivery.
