# Issue #23 compile-only application slices

These examples exercise language-side portions of the three required applications, not their complete functional exams.

- Guess: state, equality, two typed scalar parameters, success/failure branches.
- Snake: bounded coordinate step, two typed parameters, list selection, object/child initialization and boundary condition.
- Bot: text routing, typed input, conditional Result contributions, separate source definition file.

The explicit entry and declaration part are compiled together by the production CLI. No generated native implementation, Runtime, console adapter, timer, renderer, JSON or network service is executed. Full console input, random/seeded gameplay, complete snake state update loop, JSON/native bridge, localhost mock and runtime transcript remain open. These are source-level compile candidates only.

Run `node Tests/compiler-exams-measurements.mjs Compiler/bin/Release/net10.0/Nopen.Compiler.dll` after a successful Release build. The suite emits each package twice in separate directories, checks complete byte equality and records hashes/size, then reports cold-process opt-in compiler measurements on a matched optimization sample. No timings are claimed at source delivery.

Run `node Tests/compiler-rounds.mjs` after a Release build for the extended deterministic inputs. Guess checks the first matching attempt across three indexed guesses. Snake projects a nested head object, applies two successive steps and checks a boundary. Bot reads three queue entries through a child object and dispatches each message. These tests check generated instructions, hashes and measurements only.
