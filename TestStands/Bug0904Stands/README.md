# Bug0904Stands / Bug0904Flags — RED pins for BUG-0904 / bug-0904

Behavioural and flag-derivation stands for the OsData per-security time window fix
(plan T1-T5, T6 is a separate MCP stand). Lives on branch `fix/bug-0904` only, never in the PR.
Test code only; the engine sources are not modified here.

## Layout

| project | content | baseline @e5c2df9ad | fixed tip |
|---|---|---|---|
| Bug0904Stands | T1 window survive, T2 persistence, T3 BC guard + legacy load, T5 SaveSettings body replica | COMPILES, T1/T2/T5 FAIL (RED), T3 PASS | all PASS |
| Bug0904Flags | T4 derivation U1/U2, new-record inheritance U3 (OdB remark (в)) | COMPILE-RED: CS1061 `TimeWindowFollowsSet` is not a member of `SecurityToLoad` | all PASS |

## Baseline RED pin

- engine: OsEngine @ `e5c2df9adf28e404fa398b295283a842ef69d016`, Debug, `dotnet build OsEngine/OsEngine.csproj --no-incremental`, SDK 10.0.302
- `OsEngine.dll` sha256 `1f5805fe30e0b5994c2990739d668d1ebbc6a4cb2515944ac37adbf46657fe84`
- immutable copy: `<role>/Artifacts/Tasks/bug-0904/redpin/OsEngine.dll` (outside any engine bin slot)

## Build

1. Engine: `dotnet build project/OsEngine/OsEngine.csproj` (any pin: baseline or fix tip).
2. Seed the run dll: copy the chosen `OsEngine.dll` into `TestStands/Bug0904Stands/bin/Debug/`
   and `TestStands/Bug0904Flags/bin/Debug/`, then `dotnet build` the project.
   `HintPath` points at the seeded file; to switch pins after a build, copy the dll again
   (the exes sha-gate at startup and refuse mismatches with exit 9).
3. The OsEngine dependency closure must sit next to the exe (deps.json resolves from app dir);
   copying the engine bin output together is the safe seed.

## Run

```
Bug0904Stands.exe all --sha 1f5805fe   # baseline RED run: exit 1, RESULT RED
Bug0904Flags.exe --sha <fixed-tip-sha> # post-fix only; on baseline this project does not compile
```

Exit: 0 all checks passed; 1 FAILs present; 2 usage; 8 crash; 9 sha gate mismatch.

## Oracles (what each check pins)

| check | baseline e5c2df9ad | fixed (F1-F3) |
|---|---|---|
| T1.1 BRG0 individual row keeps window B after set apply | FAIL: window overwritten by set window C | PASS |
| T1.2/T1.3 following rows get window C | PASS (propagation guard) | PASS |
| T1.4/T1.5 TF flags and source name mass apply | PASS | PASS |
| T2.1/T2.2 Settings.txt / GetSaveStr keep B after apply+Save | FAIL | PASS |
| T2.4 fresh Load keeps B | FAIL | PASS |
| T3.1 following-only file applies C to every row (BC) | PASS | PASS |
| T3.2-T3.4 legacy file (reproduced 1f7203f8 writer) loads, window equals set | PASS | PASS |
| T5.1 file-level A1: BRG0 line keeps B after OK-replica Save | FAIL | PASS |
| T5.2/T5.3 following lines got C in file | PASS | PASS |
| T5.4 reload after OK-replica keeps B | FAIL | PASS |
| T*.9 no engine Error logs (silent overwrite proof) | PASS | PASS |
| U1.1-U1.3 flags true/false/true on Load (mixed file: modern following, modern individual, legacy line) | compile-RED (no member) | PASS |
| U2 same flags via LoadSecurityFromFile | compile-RED | PASS |
| U3 fresh record inherits window C with flag true | compile-RED | PASS |

## Fixtures

- Every `Settings.txt` is written by the real engine writers in-process (`OsDataSet.Save` →
  `SecurityToLoad.GetSaveStr`). The individual window is set as direct field values before that Save,
  which reproduces the on-disk state of the only baseline-reachable path: a manual `Settings.txt` edit.
- Legacy fixture: `LegacyWriter.cs` reproduces the writer of OsEngine commit
  `1f7203f8c0c2c7a386374917bd3f79c4948692fd` verbatim (7-field lines, 25-field blob, default-culture
  date concatenation). It is a reproduced old-build writer, not a hand-rolled blob (OdB requirement).
  Dates in the legacy fixture are day==month symmetric (01.01.2020, 05.05.2020), so both the
  invariant and the culture-dependent parse branches of `SettingsToLoadSecurity.Load` yield the
  same instants on any host culture.
- Mixed file (Flags U1/U2): modern following + modern individual lines from the current writer,
  plus one legacy-format line appended through the reproduced old writer.

## GREEN oracles

GREEN runs of both projects belong to the fix session (fixed tip sha). Do not treat T3 PASS
at baseline as the fix evidence; it is the BC guard only.
