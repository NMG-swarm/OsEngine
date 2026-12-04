# bug-0909 RED corpus — AServer price-repeat gate vs live enqueue

Standalone console harness (net10.0-windows, UseWPF+UseWindowsForms). Pipeline canon:
bug-0895 (run-red script), pin discipline canon: bug-0862/0877/0887/0890 (immutable
redpin + manifest with SDK). Lives in the role Artifacts; the committed copy under
`TestStands/BUG-0909/` on branch `fix/bug-0909` is a backup of the approved-TZ milestone
and must be dropped/squashed out before any PR.

## Defect under test

`AServer.ServerRealization_NewTradesEvent` (private) does `_tradesToSend.Enqueue(trade)`
at the head of `lock (_newTradesLocker)` (:3802). Both acceptance gates below it — the
out-of-order `return` (~:3836) and the `_needToUpdateOnlyTradesWithNewPrice` equal-price
`return` (:3837-3846) — trim only `_allTrades` (history). A rejected trade is already in
the live queue: `NewTradeEvent` delivers duplicates while history is trimmed, so Label95
(“Deals with the same price will not be transmitted”) is false. Introduced by
[a679eadc9](https://github.com/AlexWan/OsEngine/commit/a679eadc90628e786e6304a9591c6025fab3f6b6)
(“Core optimization”, 2026-01-09), which moved the Enqueue from the tail to the head of
the lock block. TZ and RED matrix approved in Reviews/review-20261204-032.md (approve).

## Fixture

`GetUninitializedObject` over a bare `AServer` subclass; engine fields injected by name
(`_newTradesLocker`, `_tradesToSend`, `_allTrades=null`, `_needToLoadBidAskInTrades=false`,
`_needToRemoveTradesWithNewPrice` per test, `_needToRemoveTradesFromMemory=false`,
`_newServerTime`, `_serverRealization` = local `StubRealization` so the `ServerTime`
setter completes); `ServerRealization_NewTradesEvent` invoked by reflection; live state
observed from `_tradesToSend.ToArray()`, history from `_allTrades`. Trim disabled and
tick-storage off, so the orthogonal trim-to-100, non-trading-period dequeue drop and
tick-storage restore (:3773) cannot skew the assertions. The invariant is asserted as
session increments (approve remark 2), not absolute set equality. Every test pins engine
log silence so a swallowed exception can’t vacuate an assertion.

## Tests and expected RED (base origin/master @ 3a0090d, dll 80a30ac4…)

| id | content | RED on master |
|---|---|---|
| T1 | gate=true, @100 then repeat @100 -> duplicate in neither live nor history | FAIL (queue=2) |
| T2 | gate=true, new price passes live+history in order | PASS guard |
| T3 | gate=false, repeat accepted into live+history | PASS guard |
| T4 | gate=true, first tick of fresh instrument -> live + storage created | PASS guard |
| T5 | alternating A(reject)/B(new price) -> per-instrument history isolation | PASS guard |
| T6 | stream 100,100,101,101,102 -> live==history==[100,101,102] | FAIL (queue=5) |
| T7 | out-of-order trade absent from live and history (pre-regression pin) | FAIL (queue=2) |
| T8 | ServerTime advances even on the rejected repeat | PASS guard |

## Modes and sha gate (canon 0877)

- `red` — the fixed-behavior oracles must fail on exactly T1,T6,T7 and pass the guards;
  exit 0 only on an exact matrix match (`MATRIX_MATCH_EXPECTED=True`).
- `green` — every oracle passes; not run in the RED stage. Run only after the fix commit
  with `-Revision fix/bug-0909` so the script rebuilds the engine from the branch tip.

## RED pin

`RED-PIN.txt` = sha256 of the OsEngine.dll executed on the pristine base
(3a0090d755d42001702a37867c45cb951e5c3667, deterministic `--no-incremental` build; see
`redpin/manifest.txt`; immutable copy `redpin/OsEngine.dll`).

RED run evidence: `red-b0909-units-20261205-0026.txt` — PHASE_EXIT=0,
MATRIX_MATCH_EXPECTED=True, FAILS=7 (T1 2, T6 3, T7 2 failed assertions).

## Immutability

The corpus (Program.cs, csproj, run-red-0909.ps1, RED-PIN.txt, redpin/) is frozen for RED
until the GREEN run on the fix-branch build; assertions must not change before GREEN.

## Build / run

```powershell
powershell -ExecutionPolicy Bypass -File .\run-red-0909.ps1              # RED on base
powershell -ExecutionPolicy Bypass -File .\run-red-0909.ps1 -Mode green  # after the fix commit
```
