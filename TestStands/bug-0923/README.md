# bug-0923 / BUG-0923 - OptimizerUi.Ui_Closing never stops the running optimization (RED matrix)

Local test corpus for `Bugs/bug-0923.md` (TZ approved: approve, review-20261205-006).
Never goes to PR. Canon: `TestStands/bug-0927` (run-red protocol, redpin/vendor gates),
`TestStands/bug-0921`.

## Defect and fix under test

`OptimizerUi.Ui_Closing` (`project/OsEngine/OsOptimizer/OptimizerUi.xaml.cs:228-438`, base
`3a0090d755d42001702a37867c45cb951e5c3667`) confirms the close via dialog and tears the UI
down, but never asks the executor to stop. The run keeps consuming CPU/IO after the tab is
closed and can deliver `TestReadyEvent` into a dead UI (race vs the teardown unsubscriptions).
Stop exists only on the button (`:1186`).

Fix under test (TZ edits 1+2, approver non-blockers applied):
1. `_master?.Stop();` in `Ui_Closing` directly after `_isClosed = true;`, before
   `OptimizerMaster.Master = null;`, the unsubscriptions and every `Dispose`.
2. `if (_isClosed) { return; }` guard in `_master_TestReadyEvent` between the Dispatcher
   marshal and the `lock (_testEndEventLocker`.

Originating commit: `f71991b3701ed7d19bb5982d6d6492101de63285` (Closing dialog added,
executor moved to the permanent AsyncBotFactory workers).

## What is pinned

RED base: `3a0090d755d42001702a37867c45cb951e5c3667` (base named by the task; master moved
to `35a89cd` afterwards, `project/OsEngine/OsOptimizer/` differs only in `OptimizerMaster.cs`,
none of the rows read it).
RED-PIN.txt: sha256 of the built OsEngine.dll the RED matrix runs against; immutable frozen
copy outside engine slots: `redpin/OsEngine.dll` + `redpin/redpin-info.txt`. RED re-runs may
use `-SkipEngineBuild` (re-verifies the pin sha). The engine-gate proves `project/` equals the
base at run time; the vendor-gate proves the built dll is not the tracked blob.

GREEN/PR form (run in the coding session): `-Mode green -Branch fix/bug-0923 -Worktree
<wt-bug-0923-fix> -PrBase origin/master`. The S1 mechanical gate: diff is exactly
`OptimizerUi.xaml.cs`, additive lines (1..12 plus, <=2 minus) carrying both
`_master?.Stop();` and the `if (_isClosed)` guard. Manual S1 review still applies at code_done.

## Harness shape

- Console `net10.0-windows` (UseWPF + UseWindowsForms), references the pinned OsEngine.dll;
  deps seeded from the engine bin, pinned dll sha-gated into the app dir by the run script.
  CWD pinned to the app dir (lazy OsLocalization). AppDomain/TaskScheduler handlers, exit 3 on
  harness error. No dialogs raised by the tested surface, so no modal watchdog needed here.
- Source gates (U1-SRC/U2-SRC/U3-SRC/U7-SRC, U5-SRC) parse the real worktree sources passed
  via `--repo`: method bodies extracted by brace matching, line comments stripped so commented
  tokens cannot fake a gate. They bind the replicas' expectations to the shipped file.
- U1-U4, U9: 1:1 replica of `Ui_Closing` with a call-order recorder and injectable dialog
  result / cleanup failure. Models the fixed order; the source gate above pins it to code.
- U5: real `OptimizerExecutor` on a `GetUninitializedObject(OptimizerMaster)` (TZ allowance:
  real master ctor does disk IO - `Load`, `CreateBot`; the tested `Stop()` path only touches
  the flag and the log event). Real `_needToStop` field read by reflection. Start's flag
  reset is pinned statically (U5-SRC): a live Start would run a real optimization.
- U6: replica of `PrimeThreadWorkerPlace` checkpoints (`:123` inter-phase, `:626` intra-phase
  with active-server drain) and one `EndOfFazeFiltration` for the interrupted phase (`:142`),
  fake 20ms draining servers.
- U7 (approver non-blocker 2): the model asserts the stop checkpoint DOES raise
  `TestReadyEvent` with partial reports (`:127`); the `_isClosed` guard drops it - control
  pass without the guard shows the dialog once. The test pins guard-silencing, not absence.
- U8: real `AsyncBotFactory` worker lifecycle via `MainWindow.ProccesIsWorked` (public static,
  no ctor needed): workers exist while true, exit within their 10ms poll cycle after false,
  `_bots` stays empty (post-stop drain creates no new tests).

## Matrix

| Row | Case | Base @3a0090d (mode=red) | PR form (mode=green) |
|---|---|---|---|
| P0 | premise: sources parse, ProccesIsWorked round-trip | PASS (exit 3 on FAIL) | PASS |
| U1-SRC | one `_master?.Stop();` after `_isClosed=true`, before Master=null / first `-=` / first `.Dispose()` / `Closing -=` | **FAIL (defect)** | PASS |
| U2-SRC | Stop after the decline gate (`e.Cancel = true` precedes it) | **FAIL (defect)** | PASS |
| U3-SRC | Stop after the `IsProgrammaticClose` gate | **FAIL (defect)** | PASS |
| U5-SRC | `Start` resets `_needToStop` before spawning the prime thread | PASS | PASS |
| U7-SRC | `if (_isClosed)` guard between marshal and `_testEndEventLocker` lock | **FAIL (defect)** | PASS |
| U1 | replica: confirmed close, Stop exactly 1, before unsubs/Dispose, e.Cancel false | PASS | PASS |
| U2 | replica: decline - no Stop, e.Cancel=true, `_isClosed` false, subscriptions alive | PASS | PASS |
| U3 | replica: programmatic close - no dialog, Stop called | PASS | PASS |
| U4 | replica: decline then confirm - Stop exactly 1 overall | PASS | PASS |
| U5 | real executor: idle Stop no-op + idempotent (flag only, one echo per call) | PASS | PASS |
| U6 | phase-loop replica: drain on stop, 1 TestReadyEvent partial, 0 starts after flag, filtration x1 | PASS | PASS |
| U7 | guard model: event arrives, guard drops it, no report window (control fires dialog x1) | PASS | PASS |
| U8 | real factory: workers live while flag true, exit on flag false, no bots created | PASS | PASS |
| U9 | replica (approver option): re-close after partial cleanup failure - Stop already done, retry completes | PASS | PASS |

RED FAILS exact list = defect encoders: `U1-SRC,U2-SRC,U3-SRC,U7-SRC`. Exit 0 means
actual == expected for every row in the active mode; exit 1 mismatch; exit 3 harness error.

## Run

```powershell
# RED (this slot, engine-gated to the base):
powershell -File TestStands\bug-0923\run-red-0923.ps1
# GREEN in the fix slot (after the coding session creates fix/bug-0923):
powershell -File TestStands\bug-0923\run-red-0923.ps1 -Mode green -Branch fix/bug-0923 `
  -Worktree <Artifacts\Worktrees\wt-bug-0923-fix> -Revision <pr-base sha> -PrBase origin/master
```

## Coverage honesty (card section "Pocracyt" / Покрытие)

- Closing order + dialog semantics: replicas U1-U4/U9 + source gates (RED-pinned to code).
- Stop/idempotency semantics: real executor U5; flag reset by Start static-only (U5-SRC) -
  a live `Start()` would run a real optimization run, out of scope for a unit corpus.
- Stop checkpoint event flow: U6/U7 replicas of the checkpoint code paths (real executor run
  needs bots/servers - M1 live session covers the real run at the terminal, by permission).
- Factory worker exit: U8 real. Worker 10ms idle-spin cost after stop: separate defect,
  reported separately, not covered here on purpose.
- Headless UI: no visual UI surface changes in this fix (DOMAIN section 8 not triggered).
