# bug-0905 / BUG-0905 - OsData tail-completeness gate units (RED stage)

Defect: `OsDataSet.cs` `LoadCandleDataPieFromServer` marks any non-empty answer as `DataPieStatus.Load`
without checking that the answer tail reached `realEnd`; a truncated answer reports `PercentLoad = 100`
and logs "Candles Load Successfully" (BR2020: 1100/598/340/151 candles instead of a full January 2020).
Origin: 1f7203f8c ("OsData v2"). TZ v2 approved by OdB (review-20261204-029 "Razbor v2").

Fixture: real `SecurityTfLoader` (Min15, one pie for the window 2020-01-01..2020-01-31, `realEnd` clamped
by BUG-0437 to `TimeEnd`), driven through public `Process(IServer, SettingsToLoadSecurity)` with a scratch
CWD; `FakeServer : IServer` scripts the main answer and the tail-probe answer and counts every call;
engine logs are captured on `NewLogMessageEvent`. Culture is pinned to invariant so date tokens in
Warning lines are stable.

## Matrix

| id | case | red-mode expectation | content |
|----|------|----------------------|---------|
| R1 | A1  | RED (fails > 0) | truncated ~30% answer must not flip Load, no temp file, tail Warning with last-candle date + expected end, single give-up Warning after 3 tries, no success log, percent < 100 |
| R2 | A5  | RED (fails > 0) | non-empty answer entirely outside the window must log "Error. No candles", keep status != Load, write no file (base: Load + empty file) |
| R3 | A6  | RED (fails > 0) | NeedToUpdate refetch with truncated answer must keep file content byte-identical, one Warning/day, no second tail probe same day (probe cooldown; main refetch cadence unchanged), success logged once (base: overwrite + no cooldown/Warning) |
| R4 | A14 | RED (fails > 0) | null tail-probe answer = transport failure: null series keeps status != Load, no temp file, try budget intact (0), no tail-gap Warning, no give-up, System "probe failed" log; recovery via explicit empty probe list loads (base: first truncated answer is Load => RED) |
| G1 | A2  | PASS on base | full answer: Load, one "Load Successfully", exactly 1 server call, 2881 file lines, percent 100 |
| G2 | empty | PASS on base | empty answer: "Error. No candles", status != Load, no file |

Guards G1/G2 pin behavior that must not change in either direction; a false RED here invalidates the pin run.

Green mode (T2 oracle, prepared only - run after the fix commit): T1=A1(+cooldown/try-budget pins),
T2=A2, T3=A3 holiday tail via one empty probe, T4=A4 weekend gap inside tolerance without probe,
T5=A5, T6=A6, T7=A7 BUG-0418/0437 clamp+filter regression, T9=A9 percent signal pins,
T10=A10 unsorted answer accepted (per OdB ruling T10 does NOT assert absence of the head "Candles
partial" log; only the tail Warning must be absent), T14=A14 null-probe transport policy (series of
null probes: no cooldown, no try spend, no tail-gap Warning; recovery by empty list loads).

Log-contract substrings shared with the fix session: F4 Warning contains `incomplete` plus
`<lastStart>.ToString()` and `<realEnd>.ToString()`; F5 give-up Warning contains `abandoned`; both
carry `LogMessageType.Warning`. Null tail-probe answer logs `probe failed` with `LogMessageType.System`
only - no Warning, no cooldown, try refunded (Prorab decision from review-20261205-005 R1).

## Run

RED (base == 3a0090d75, engine-gated):

    powershell -File run-red-0905.ps1

GREEN (only after the fix commit on fix/bug-0905):

    powershell -File run-red-0905.ps1 -Revision fix/bug-0905 -Mode green

The runner rebuilds `OsEngine.dll` inside the pinned worktree (`--no-incremental`), proves the built dll
differs from the tracked vendor blob (stale-build gate), seeds the closure into the harness bin and
re-verifies `sha256(harness OsEngine.dll) == PIN_DLL_SHA256` before executing. `RED-PIN.txt` holds the
pin sha; the immutable out-of-slot copy lives in `Fixer\Artifacts\Tests\bug-0905\redpin\`.

Exit: 0 = expected matrix confirmed, 1 = mismatch, 3 = harness error.

Harness never goes to PR; it lives on branch `fix/bug-0905` as the RED pin, base commit 3a0090d75.
