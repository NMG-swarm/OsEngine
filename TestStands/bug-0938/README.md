# bug-0938 / BUG-0938 — OptimizerDataStorage non-Set config paths vs CWD (RED stage)

Local test corpus for `Bugs/bug-0938.md` (TZ v1, approve by ОДБ, scope F1+F3 after review-20261205-017.1).
Never goes to PR. Canon: `TestStands/bug-0928` (run-red + redpin protocol), dll-host headless-WPF.

## Defect and fix-under-test matrix

`OptimizerDataStorage` resolves its non-Set config paths relative to process CWD: main config
`Engine\<name>OptimizerDataStorage.txt` (Load gate/reader/Save writer, and the `Save()` inside
`ReloadSecurities(false)`), per-timeframe files `Engine\OptimizerServerSecuritiesTf…`. After a
common-dialog CWD mutation the settings silently move or vanish (empty catches in Save and TF-save).
Fix under test = TZ F1+F3 exactly: F1 resolve at the four consumption sites against
`AppDomain.CurrentDomain.BaseDirectory` (shared 0928 helper), F3 one stable Error line with the
actual absolute path in the empty catches (config Save, config Load, TF save). Absence of the
config file stays silent (first run). F2 (margin/tax tables) was dropped by prorab decision —
sites `LoadTableFromFile`/`SaveTableToFile` and the TF-load catch are deliberately not referenced here.

## What is pinned

RED base: `35a89cdccbb2a22e6d5ec05e7c553fac1204868c` (origin/master tip at RED time; re-pinned from
the stale `3a0090d75` after master moved — the target file blob is identical on both). Branch
`fix/bug-0938` in worktree `wt-bug-0938-red` carries
tests under `TestStands/bug-0938/` only; the engine-gate proves `project/` equals the RED base on
every red run. RED-PIN.txt: sha256 of the freshly built OsEngine.dll (vendor-gated against the
tracked blob; pinned sha `7234e2b1b5091846da64e03323d96c36e65902d1733680a73fe858d7a83d2357`);
immutable frozen copy outside engine slots: `redpin/OsEngine.dll`. Every red run
re-builds, requires rebuild sha == redpin sha, and runs the harness against the redpin bytes.

## Matrix (assertions always encode the POST-FIX expectation; normalized facts -> MATRIX_SHA256)

| Row | Case | red (tip) | green (fix) |
|---|---|---|---|
| V1 | BC reference: config seeded in Base, CWD==Base: ctor values == seed, direct Save() byte-identical, no Error | PASS | PASS |
| V2 | core: CWD -> empty sandbox, Save() (MarginRegime): Base config line6 updated, sandbox clean | **FAIL** (silent: base not updated, nothing anywhere) | PASS |
| V3 | trigger: CWD -> sandbox, setter TypeTesterData (:92 Save + :93 ReloadSecurities(false) -> :602): Base config line2 updated | **FAIL** (silent, 2 saves lost) | PASS |
| V4 | TF: CWD -> sandbox, SaveSetSecuritiesTimeFrameSettings: file with unchanged key in Base, reload returns Min5 | **FAIL** (silent: no file, defaults) | PASS |
| V5 | observability: directory at config path -> direct Save(): exactly one Error with absolute path | **FAIL** (err_total=0, empty catch) | PASS |

red `FAILS_TOTAL=4` (V2 V3 V4 V5), green all PASS. Note: the TypeTesterData setter hits two save
sites and logs 2 Error lines on F3 pins — V5 asserts the direct Save (exactly 1 line) only.
Exit: 0 = observed matrix == expected for the profile, 1 = mismatch, 3 = harness error.
Facts are normalized (`<BASE>` placeholder, no timestamps) so two runs must print an identical MATRIX_SHA256.

## Run

```
powershell -File run-red-0938.ps1                                    # RED vs redpin (x2-x3 for determinism)
powershell -File run-red-0938.ps1 -Profile green -Revision fix/bug-0938   # code stage only
```

RED evidence stays local: `*-b0938-units-*.txt`, `redpin/`, `RED-PIN.txt` (git-ignored).
Stand committed to `TestStands/bug-0938/` (diff contains TestStands/ only), backup-push to fork.
