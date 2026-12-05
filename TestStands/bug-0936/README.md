# bug-0936 RED units — ServerTickStorage tick-saver vs AServer trade-memory trim

BUG-0936 / bug-0936. RED-stage test stand (pin + matrix on unmodified code). Local test code:
never goes to PR. Test type is new; it inherits nothing from foreign stand types.

Canon: `run-red-0938.ps1` shape — worktree engine-gate, vendor-gate vs the tracked blob,
immutable `redpin/` freeze + sha-gates, deps-seeded harness bin, MATRIX_SHA determinism.

## Layout

- `Bug0936TickSaverUnits.csproj` + `Program.cs` — harness (net10.0-windows, WPF+WF, UO-injected
  `ServerTickStorage` running the real `TickSaverSpaceInOneFile` thread, RU-ru culture).
- `run-red-0936.ps1` — engine build, gates, redpin freeze, matrix x2, memory watchdog.
- `redpin/OsEngine.dll` — immutable RED pin built at master tip (sha in `redpin-info.txt`
  and `RED-PIN.txt`). Not committed (`.gitignore`).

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

Timing: all cases run concurrently; the production saver cycle is 15 s, so the matrix wall is ~70 s.
The matrix has 11 rows since the review-20261205-019 rework; the historical 10-row RED control
(a38ba807...) belongs to the pre-B1 Program.cs at 9f5f53d3d and is only reproduced from that revision.

## Memory gate (owner ban on memory-exhaustion runs, tr#572)

- Biggest seeded file: 300 000 lines (row A). No case drives OOM.
- Harness self-aborts above 1.4 GB working set; `run-red-0936.ps1` kills the process above
  1.5 GB (`-MemCapMb`, default 1500). Peak observed: ~220 MB.

## Run

```powershell
powershell -File run-red-0936.ps1                    # RED: gates + matrix x2 vs redpin
powershell -File run-red-0936.ps1 -Profile green -Revision fix/bug-0938   # code stage only
```

GREEN-stage note: row X is a race trigger; the GREEN profile must invert it into
"hammer ran, zero error events" — adjust when the fix lands (separate task).
