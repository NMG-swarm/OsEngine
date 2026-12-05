# bug-0927 / BUG-0927 — AServer trades trim off-by-one (RED stage)

Local test corpus for `Bugs/bug-0927.md` (TZ v1, approve review-20261205-009).
Never goes to PR. Canon: `TestStands/bug-0921` (run-red protocol), `bug-0909` AServer units (stub shape).

## Defect and fix under test

`AServer.MediumPriorityDataThreadArea` (`project/OsEngine/Market/Servers/AServer.cs:1862`,
base `3a0090d755d42001702a37867c45cb951e5c3667`) trims with `GetRange(Count - 101, 100)`.
Under paced append/dequeue every tick past the 100th hits `Count = 101`, `GetRange(0, 100)`
drops the newest element and `_allTrades` is frozen at the first 100 ticks.
Fix form: `GetRange(Count - 100, 100)` (gate `Count > 100` untouched, precedent `cadcae82` in TesterServer).

## What is pinned

RED base: `3a0090d755d42001702a37867c45cb951e5c3667` (origin/master tip at test-commit time).
Branch: `fix/bug-0927` in worktree `Artifacts/Worktrees/wt-bug-0927-tests` (test commit only,
no production code in this thread).
RED-PIN.txt: sha256 of the freshly built (not vendor) OsEngine.dll the RED matrix runs against;
immutable frozen copy outside engine slots: `redpin/OsEngine.dll` + `redpin/redpin-info.txt`
(here and in `Artifacts/Tests/bug-0927/redpin/`). Every RED run re-builds, requires rebuild sha
== redpin sha (vendor-gate: built != tracked blob), then executes the harness app-dir OsEngine.dll
copied from the redpin file, sha-gated again.

## Harness (production-shaped, odB-mandatory)

- Entry per TZ v1: `TestServer : AServer` real setter + `StubRealization : IServerRealization`
  with `ServerType.None` (ServerPermission null -> no optional subsystems). `ServerNum = 927`
  names the local `Engine\None_927*` files. `MainWindow.ProccesIsWorked = true` keeps the
  medium-priority thread alive (AServer.cs:2002). CWD is pinned to the app dir.
- 150 + 50 ticks with increasing Time and distinct Price (passes handler gates
  `:3788` Price==0, `:3832` out-of-order Time, `:3837` repeat-price) raised through the stub's
  real `NewTradesEvent`. Feed is paced 1:1 (drain on live `NewTradeEvent` count + `_tradesToSend`
  empty + settle sleep) so the dequeue-side trim observes exactly `Count = 101`; all assertions
  run after the queue is empty (odB remark 8, GREEN `Count == 100` needs the dequeue trim done).
- Fallback (`GetUninitializedObject` + injected fields) intentionally NOT used; per odB it is
  only valid with `_allTrades` prefill > 100 and/or reflection call of the private
  `ServerRealization_NewTradesEvent` (`:3779`), never with a bare `_tradesToSend.Enqueue`,
  and the method body is never substituted. Recorded here in case the штатный path dies at
  code stage on another machine.
- Rules-§7 shape: AppDomain/TaskScheduler handlers, modal watchdog (`#32770` -> `WM_CLOSE`,
  own-pid only), `result.json`, exit 3 on harness error. No WPF dispatcher in a console harness,
  so `DispatcherUnhandledException` is not applicable (no pump).

## Matrix (deterministic, exit 0 = expected matrix only)

| Row | Case | Base @3a0090d | Fix |
|---|---|---|---|
| P0 | premise: ServerParameters >= 10, ServerParam8 default true, trading period open, ProccesIsWorked | PASS | PASS |
| L1 | liveness gate: 90 ticks below threshold -> window == 90, tail == tick 90 (abort exit 3 on FAIL, never a RED claim) | PASS | PASS |
| T1 | RED oracle 1: after 150 paced ticks window tail == tick 150 (fresh kept) | **FAIL** (tail stuck at 101.00) | PASS |
| T2 | RED oracle 2: +50 paced ticks slide tail to tick 200 (freeze breaks) | **FAIL** (frozen tail) | PASS |
| T4 | guard: live delivered == 200 fed, `_tradesToSend` empty (no silent gate rejects) | PASS | PASS |
| T5 | guard + GREEN `Count == 100`: trim active at cap | PASS | PASS |
| T6 | GREEN window content == ticks 101..200 in order (prepared, red-mode SKIP) | SKIP | PASS |

RED: `FAILS_TOTAL = 2`, `PHASE_EXIT = 0`, matrix rows fixed above, `MATRIX_SHA256` equal across
two identical runs. GREEN (code stage, `-Revision fix/bug-0927 -Mode green`): all rows PASS.

## Run

```
powershell -File run-red-0927.ps1                                   # RED vs redpin
powershell -File run-red-0927.ps1 -Revision fix/bug-0927 -Mode green  # code stage only
```

RED evidence stays local: `red-b0927-units-*.txt` (git-ignored), key lines mirrored into the
card «Покрытие». The stand was committed to `TestStands/bug-0927/` before the RED runs;
backup-push `fork fix/bug-0927` (ls-remote == HEAD).
