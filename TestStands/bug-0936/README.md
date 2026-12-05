# bug-0936 RED units — ServerTickStorage tick-saver vs AServer trade-memory trim

BUG-0936 / bug-0936. RED-stage test stand (pin + matrix on unmodified code). Local test code:
never goes to PR. Test type is new; it inherits nothing from foreign stand types.

Canon: `run-red-0938.ps1` shape — worktree engine-gate, vendor-gate vs the tracked blob,
immutable `redpin/` freeze + sha-gates, deps-seeded harness bin, MATRIX_SHA determinism.

## Layout

- `Bug0936TickSaverUnits.csproj` + `Program.cs` — harness (net10.0-windows, WPF+WF, UO-injected
  `ServerTickStorage` running the real `TickSaverSpaceInOneFile` thread, RU-ru culture).
- `run-red-0936.ps1` — engine build, gates, redpin freeze, matrix x2, memory watchdog.
- `run-ctl-0936.ps1` — mutation controls for the four gap rows (see below).
- `redpin/OsEngine.dll` — immutable RED pin built at master tip (sha in `redpin-info.txt`
  and `RED-PIN.txt`). Not committed (`.gitignore`). `greenpin/` holds the immutable GREEN
  pin of the current code stage the same way.

## Matrix (profile=red; every defect row expected FAIL, guards PASS)

| Row | Mechanism | RED observable |
|---|---|---|
| A  | LoadTick watermark 300000 + trim slot-swap | gate :173 blocks forever, 0 new lines in 300k-line file |
| B  | watermark 400, head-300 trim, 400 live | holes T400..T699 lost (301 absent incl. held last) |
| C  | full re-trim, Count(50) < watermark(400) | 50 newest trades never written, 0 new lines |
| R7 | file older than DaysToLoad + live trades | cold start, full tail repeat: 50 dups, file 50→109 |
| R8 | same file + trailing blank line | same cold start; blank line parses w/o throw into Time=default (guard needed on GREEN) |
| D  | recent tail eaten by skip `i2 += 100` (:290-294) | no seed before early-continue, cold start: 80 dups |
| E  | empty file, one-trade backlog | empty scan re-creates the file every cycle |
| X  | trim slot-swap (:1863) hammered during saver access | AOORE spam caught at :208 (site :178..:191 in OBS) |
| G1 | guard: no trim, 3 cycles | PASS on RED: 102 lines, each once, last held |
| G2 | guard: microsecond generator across seed | PASS on RED: steps 10..390 monotone |
| B1 | regression anchor: hold-back inside the watermark second (Micro=0), then live trades | FAIL on fix tip before the rework (id7 silently lost); PASS on RED pin (master wrote positionally) |
| U2 | gap U2-SEED: raw IQFeed line (parser micro=0), same-Time tie 2030-06-01, future watermark | forward-max seed takes the later tie line micro=200; future watermark freezes appends; 13-line file untouched, 0 errors |
| W  | gap WARN: watermark ahead of stuck older memory (20 trades) | exactly one watermark Warning per saver cycle (2 wakes in the 40 s deadline), zero append, watermark unchanged |
| OOO | gap OOO-C: older-than-watermark memory characterization | 40 lines stay, watermark unchanged, 0 errors (skipping is the intended behavior) |
| CTOR | gap CTOR-SMOKE: `new ServerTickStorage(host)` on a realization-injected UO host | `_tradeSaveInfo` non-null and empty immediately after the constructor, before any harness injection |

Timing: all cases run concurrently; the production saver cycle is 15 s, so the matrix wall is ~70 s
(gap rows use 40 s / 20 s deadlines). The matrix has 15 rows since the required_gaps round;
the historical 10-row and 11-row control shas (a38ba807..., cd1ebe2b...) belong to earlier
Program.cs revisions and are only reproduced from those revisions. On the RED pin the four gap
rows are documented observations (U2/W/CTOR expected FAIL, OOO is a master-also-passing
characterization), not gates: the red profile cannot run on the fix branch (engine-gate), the
anti-vacuum check against `redpin/` is a manual harness run.

## Memory gate (owner ban on memory-exhaustion runs, tr#572)

- Biggest seeded file: 300 000 lines (row A). No case drives OOM.
- Harness self-aborts above 1.4 GB working set; `run-red-0936.ps1` kills the process above
  1.5 GB (`-MemCapMb`, default 1500). Peak observed: ~220 MB.

## Run

```powershell
powershell -File run-red-0936.ps1                    # RED: gates + matrix x2 vs redpin
powershell -File run-red-0936.ps1 -Profile green -Revision fix/bug-0936   # code stage only
```

The runner cleans `project/` only (tracked TestStands sources survive a rerun).

## Mutation controls (run-ctl-0936.ps1)

`run-ctl-0936.ps1` proves the four gap rows actually catch regressions: it applies one targeted
mutation to `ServerTickStorage.cs`, rebuilds the engine, runs the harness twice, restores the
source immediately, and requires the target row to FAIL in both runs. Collateral FAILs of other
rows are logged, not gated. Logs land in `ctl-b0936-*.txt` and `ctl/` (both gitignored).

```powershell
powershell -File run-ctl-0936.ps1 -Mutation All   # or U2 / W / OOO / CTOR
```

| Mutation | Change | Expected target outcome |
|---|---|---|
| U2 | seed forward scan `>=` -> `>` (tie keeps the earlier line) | U2 FAIL, micro=100 |
| W  | watermark-ahead `SendNewLogMessage` removed | W FAIL, warns=0 |
| OOO | `alreadySaved = false &&` (skip disabled) | OOO FAIL, older memory appended |
| CTOR | constructor init replaced with `_tradeSaveInfo = null` | CTOR FAIL, field null |

GREEN-stage note: row X inverts into "hammer ran, zero error events" under `-Profile green`;
all 15 rows are expected PASS on the fix branch.
