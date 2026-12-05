# bug-0928 / BUG-0928 — OptimizerDataStorage Set-path resolve vs CWD (RED stage)

Local test corpus for `Bugs/bug-0928.md` (TZ v2, approve review-20261205-011).
Never goes to PR. Canon: `TestStands/bug-0927` (run-red + redpin protocol), dll-host headless-WPF.

## Defect and fix-under-test matrix

`OptimizerDataStorage` resolves the data set relative to process CWD (`_activeSet = "Data\Set_<name>"`,
silent `return` at the `!Directory.Exists(_activeSet)` gate, `CheckSet` on relative `@"Data"`,
`LoadSingleSecurity` depth-bound `Split('\\')[3]`). After a common-dialog CWD mutation the load
dies silently (S1 fact of bug-0897). Fix under test = TZ v2 exactly: F1 resolve at consumption
(`ResolveSetPath` against `AppDomain.CurrentDomain.BaseDirectory`), F2 `Path.GetFileName` routing,
F3 one stable Error line `Optimizer: data set folder not found. Path: <resolved>`, F4 `CheckSet`
leaf normalization (`Path.GetFileName(folders[i])` at :483).

## What is pinned

RED base: `3a0090d755d42001702a37867c45cb951e5c3667` (origin/master tip). Branch `fix/bug-0928`
in worktree `wt-bug-0928-red` carries tests under `TestStands/bug-0928/` only; engine-gate proves
`project/` equals the RED base on every red run. RED-PIN.txt: sha256 of the freshly built OsEngine.dll
(vendor-gated against the tracked blob); immutable frozen copy outside engine slots: `redpin/OsEngine.dll`.
Every red run re-builds, requires rebuild sha == redpin sha, and runs the harness against the redpin bytes.

## Hazard pin: disposable F1-without-leaf intermediate (profile haz)

`-Profile haz` applies `hazpin/f1-no-leaf.patch` (local file, never committed, never in PR) to a
clean `project/`, builds ONE intermediate OsEngine.dll, freezes it to `hazpin/OsEngine.dll` and
reverts the worktree (gate: tracked `project/` diff empty after revert). The intermediate carries
F1 resolve at the Set load sites (`LoadSecurities` gate/`GetDirectories`) and at `CheckSet`,
but NOT F2 and NOT the CheckSet leaf. Matrix on it proves the
pair: U2 PASS (resolve works, load returns) while U6 abs=0 and U7 sets=[] (F1 without F2+leaf is
harmful) — i.e. F1 requires F2 and the leaf in the same diff.

## Matrix (assertions always encode the POST-FIX expectation; normalized facts -> MATRIX_SHA256)

| Row | Case | red (tip) | haz (F1 only) | green (fix) |
|---|---|---|---|---|
| U1 | SetNewSet + ReloadSecurities(true), CWD==Base: count=2, names, tmin/tmax fingerprint, event=1, no Error | PASS | PASS | PASS |
| U2 | core: CWD -> empty sandbox, ReloadSecurities(true): count==U1, event=1, no Error | **FAIL** (silent: count=0 ev=0 err=0) | PASS | PASS |
| U3 | SetNewSet(ZZ_MISSING)+reload: exactly one Error `data set folder not found` with `<BASE>\Data\Set_ZZ_MISSING` | **FAIL** (err_total=0) | **FAIL** (F3 absent) | PASS |
| U4 | format stability: ActiveSet/config line1 `Data\Set_0928A`, TF file `OptimizerServerSecuritiesTfSetCandleDataSet_0928A.txt` body, OptimizerApi StartsWith gate | PASS | PASS | PASS |
| U5 | reflection CheckSet under mutated CWD: no `temp\Data` created, Sets from Base `[0928A+0928T]` | **FAIL** (tmp_data=1 sets=[]) | PASS (F1 removes the CWD dependency: tmp_data=0 sets=[0928A+0928T]) | PASS |
| U6 | reflection LoadSingleSecurity: rel `Data\Set_0928T\SYM2T` routes Tick; abs `<BASE>\...\SYM2T` must route too | **FAIL** (rel=1 abs=0) | **FAIL** (rel=1 abs=0; production-path abs via U2=PASS) | PASS |
| U7 | app-dir copy with '_' (`bug0928_us`): U1-load + reflection CheckSet: Sets strictly `[US1]`, ActiveSet relative | PASS (relative-lucky) | **FAIL** (sets=[]) | PASS |

red `FAILS_TOTAL=4` (U2 U3 U5 U6), haz `FAILS_TOTAL=3` (U3 U6 U7: U2/U5 flip to PASS, U6-absolute and U7 break), green all PASS.
Exit: 0 = observed matrix == expected for the profile, 1 = mismatch, 3 = harness error.
U1-U6 run in `bin\Debug\net10.0-windows`, U7 runs as second process from `bug0928_us` (app dir contains '_').
Facts are normalized (`<BASE>` placeholder, no timestamps) so two runs must print an identical MATRIX_SHA256.

## Run

```
powershell -File run-red-0928.ps1                                    # RED vs redpin (x2 for determinism)
powershell -File run-red-0928.ps1 -Profile haz                       # disposable F1-without-leaf hazard pin
powershell -File run-red-0928.ps1 -Profile green -Revision fix/bug-0928   # code stage only
```

RED/HAZ evidence stays local: `*-b0928-units-*.txt`, `redpin/`, `hazpin/`, `bug0928_us/` (git-ignored).
Stand committed to `TestStands/bug-0928/` (diff contains TestStands/ only), backup-push to fork.
