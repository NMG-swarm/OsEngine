# FEATURE-0146 test harness (RED phase)

Model-layer unit suite + static checks for «явное массовое применение окна дат в OsData +
редактор по бумаге». Base: master `35a89cdcc`, branch `feature/feat-0146`.

## Layout
- `Suite.cs` — runtime tests (console runner, `net10.0-windows`, reference to built
  `OsEngine.dll`; loads the engine from `$env:OSENGINE_BIN`). New members
  (`OsDataSet.ApplyTimeWindowToAllSecurities`, `SecurityToLoad.SetOwnTimeWindow`,
  `SecurityToLoad.FollowSetTimeWindow`) are invoked via reflection so the assembly
  compiles against both unfixed base and fixed build. Absent member = substantive
  `FAIL MEMBER_ABSENT`, never a harness-only build break.
- `static-checks.ps1` — A-L10N, dialog wiring, A-EDIT-VALIDATE error text,
  A-NODELTA (diff scope + OsDataSet.cs/DataLocal.cs purely additive, so
  `CopySettingsFromParam`/`Load`/`GetSaveStr` stay untouched), call-site preservation.
- `MANUAL_CASES.md` — A-GRID manage-buttons regression and A-UI screenshots: stand/manual,
  deliberately not substituted by automation.

## Run
```powershell
# RED (on unfixed base):
.\run-red.ps1
# GREEN (code phase):
.\run-red.ps1 -Green
# static (code phase, Base = test commit):
.\static-checks.ps1 -Base <RED-test-commit-sha>
```
`run-red.ps1` builds OsEngine into `%TEMP%\feat0146_engine` (out of the repo), writes
provenance report `RED_0146.log`/`GREEN_0146.log` with the sha256 pin of the tested
`OsEngine.dll`. Exit code = number of failed tests; `VERDICT FAIL=<n> TOTAL=<n>` is the
authoritative line.

## Expected matrix (RED on 35a89cdcc)
| Test | Covers | RED | GREEN |
|---|---|---|---|
| T1_AppliedAll_WindowsFlagsAndClearedCount | A-APPLY-1 (model) | FAIL MEMBER_ABSENT | PASS |
| T2_AppliedAll_PersistedToFile | A-APPLY-1 (save) | FAIL MEMBER_ABSENT | PASS |
| T3_SetOwnTimeWindow_RowAndLoaderSync | A-EDIT-APPLY | FAIL MEMBER_ABSENT | PASS |
| T4_SetOwnTimeWindow_SurvivesReload | A-EDIT-APPLY reload | FAIL MEMBER_ABSENT | PASS |
| T5_FollowSetTimeWindow_ReturnsToSetWindow | A-EDIT-FOLLOW | FAIL MEMBER_ABSENT | PASS |
| T6_RegAccept_OverridesSurviveFollowingUpdates | A-REG-APPLY (BUG-0904) | PASS | PASS |
| T7_RegPaths_UpdaterAndUpdateSetAndBenchmarkSemantics | A-REG-PATHS | PASS | PASS |
| T8_CompatPreFeatureFileReloadsWithDerivedFlags | A-COMPAT-RELOAD | PASS | PASS |
| T9_AddSecurities_StartsFollowingNoInheritedOverride | A-REG-NEWSEC | PASS | PASS |
| T10_SaveReload_RoundtripKeepsWindowsAndFlags | save side-effect guard | PASS | PASS |
| static S1..S5 | A-L10N, A-EDIT-VALIDATE text, wiring, A-NODELTA, call sites | STATIC_FAIL (content absent) | STATIC_PASS |

PASS-at-RED rows are characterization of BUG-0904 semantics the feature must not regress;
they also prove the harness runs against the base (RED non-vacuity).

## Immutability
Suite sources here are frozen by the RED commit. Do not edit them after the RED report
without orchestrator approval. GREEN phase: rerun the same sources against the fixed build,
re-pin the dll hash, never touch the RED carrier or `RED_0146.log`.

## Not covered by unit (honest gaps)
- Panel-picker→BaseSettings write, confirm dialog, journal line (M1), validations (M2/M3),
  cancel (M4), grid layout/click routing (M5), themes/screenshots (M6).
- Live download and active-load race: connectors are never launched (CONNECTORS rule);
  path identical to existing Accept, recorded as a risk in ТЗ.
