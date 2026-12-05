# Bug0904Stands / Bug0904Flags — RED pins for BUG-0904 / bug-0904

Behavioural and flag-derivation stands for the OsData per-security time window fix
(plan T1-T5 plus OdtS gap units G1/G2/G3 from plan-20261205-003; T6 is a separate MCP stand).
Lives on branch `fix/bug-0904` only, never in the PR.
Test code only; the engine sources are not modified here.

## Layout

| project | content | baseline @e5c2df9ad | fixed tip @2a2971c4 |
|---|---|---|---|
| Bug0904Stands | T1 window survive, T2 persistence, T3 BC guard + legacy load, T5 SaveSettings body replica, G1 asymmetric windows + freeze, G2 legacy individual + FC-1 dates + garbage row, G3 three apply cycles | COMPILES, 26 FAIL (T1/T2/T5 + G1/G2/G3 keeps-checks), T3 PASS | 61/61 PASS, exit 0 |
| Bug0904Flags | T4 derivation U1/U2, new-record inheritance U3 (OdB remark (в)), G1f asym flags, G2f legacy/FC-1 flags, G3f flag stability | COMPILE-RED: 48 x CS1061 `TimeWindowFollowsSet` is not a member of `SecurityToLoad` | 27/27 PASS, exit 0 |

## Baseline RED pin

- engine: OsEngine @ `e5c2df9adf28e404fa398b295283a842ef69d016`, Debug, `dotnet build OsEngine/OsEngine.csproj --no-incremental`, SDK 10.0.302
- `OsEngine.dll` sha256 `1f5805fe30e0b5994c2990739d668d1ebbc6a4cb2515944ac37adbf46657fe84`
- immutable copy: `<role>/Artifacts/Tasks/bug-0904/redpin/OsEngine.dll` (outside any engine bin slot)

## Fix GREEN pin

- engine: OsEngine @ `2a2971c4` (fix/bug-0904 tip, F1-F3), Debug, clean obj, `--no-incremental`
- `OsEngine.dll` sha256 `18608213f3dad6fb35e4cc1e83f5d569566b4b0ddab87579c176a38c2e0a449f`
- immutable copy: `<role>/Artifacts/Tasks/bug-0904/greenpin/OsEngine.dll` (outside any engine bin slot)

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
Bug0904Stands.exe all --sha 1f5805fe   # baseline RED run: exit 1, RESULT RED (26 FAIL)
Bug0904Stands.exe all --sha 18608213   # fixed pin GREEN run: exit 0, 61/61
Bug0904Flags.exe --sha 18608213         # fixed pin GREEN run: exit 0, 27/27; on baseline this project does not compile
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
| G1.1/G1.2/G1.3 asymmetric rows (S1 Start==set, S2 End==set, S3 both differ) keep BOTH fields after apply | FAIL: whole window overwritten | PASS |
| G1.4-G1.8 file lines, reload and second apply keep asymmetric windows (idempotency) | FAIL (file rows), gates PASS | PASS |
| G1.M mirror shapes keep both fields | FAIL | PASS |
| G1.F1-G1.F3 freeze mode: base moves, all-individual set changes no window in memory/file/reload | FAIL | PASS |
| G1.E1/G1.E2 empty SecuritiesLoad survives apply+Save+reload | PASS | PASS |
| G2.A1 dotted legacy dates parse culture-correct (culture catch branch) | PASS | PASS |
| G2.A2/G2.A3 legacy individual window (row year != set year) survives apply+Save | FAIL | PASS |
| G2.B1-G2.B3 FC-1 asymmetric dates: actual parse pinned, individual survives apply | B1/B2 PASS (pinned actuals), B3 FAIL | PASS |
| G2.X1/X2 garbage saveArray[6] row: exactly one engine Error, three good rows survive, process alive | PASS | PASS |
| G3.1-G3.9 three apply cycles with moving base C->D->E: individual never moves, following track base | FAIL from cycle 1 | PASS |
| G1f.1-G1f.5 asymmetric/mirror/all-individual rows derive flag false | compile-RED | PASS |
| G2f.1-G2f.3 legacy individual and FC-1 rows derive flag false (row differs from set under either parse branch) | compile-RED | PASS |
| G3f.1-G3f.3 flags identical across three reload cycles (false/true/true, no flip-flop) | compile-RED | PASS |

## FC-1 culture note (PR-note declaration)

The legacy writer (1f7203f8) concatenated dates with the default `ToString()`, so old `Settings.txt`
files carry dotted dates. `SettingsToLoadSecurity.Load` first tries `InvariantCulture` (MM/dd) and on
failure re-reads both dates with the current culture. Probe on ru-RU host: day 31 in the End value
rejects the invariant interpretation for the whole pair, the culture branch wins and yields the
written dd.MM instants; these observed values are pinned as `Fc1*Actual` constants, not beautified.
A reader under a different host culture can shift such dates; that hazard predates and is untouched
by this fix — the F2 derivation compares parsed instants, whatever culture produced them.

## Fixtures

- Every `Settings.txt` is written by the real engine writers in-process (`OsDataSet.Save` →
  `SecurityToLoad.GetSaveStr`). The individual window is set as direct field values before that Save,
  which reproduces the on-disk state of the only baseline-reachable path: a manual `Settings.txt` edit.
- Legacy fixture: `LegacyWriter.cs` reproduces the writer of OsEngine commit
  `1f7203f8c0c2c7a386374917bd3f79c4948692fd` verbatim (7-field lines, 25-field blob, default-culture
  date concatenation). It is a reproduced old-build writer, not a hand-rolled blob (OdB requirement).
  T3 uses day==month symmetric dates (01.01.2020, 05.05.2020): both parse branches of
  `SettingsToLoadSecurity.Load` yield the same instants on any host culture. G2 deliberately uses
  asymmetric dotted dates, see the FC-1 culture note.
- Mixed file (Flags U1/U2): modern following + modern individual lines from the current writer,
  plus one legacy-format line appended through the reproduced old writer.

## GREEN oracles

GREEN runs of both projects belong to the fix session (fixed tip sha). Do not treat T3 PASS
at baseline as the fix evidence; it is the BC guard only.
