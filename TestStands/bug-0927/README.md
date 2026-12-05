# bug-0927 / BUG-0927 — AServer trades trim off-by-one (RED + GREEN on PR form)

Local test corpus for `Bugs/bug-0927.md` (TZ v1, approve review-20261205-009; ОДТС
plan-20261205-013 gaps G1-G3). Never goes to PR. Canon: `TestStands/bug-0921`
(run-red protocol), `bug-0909` AServer units (stub shape).

## Defect and fix under test

`AServer.MediumPriorityDataThreadArea` (`project/OsEngine/Market/Servers/AServer.cs:1862`,
base `3a0090d755d42001702a37867c45cb951e5c3667`) trims with `GetRange(Count - 101, 100)`.
Under paced append/dequeue every tick past the 100th hits `Count = 101`, `GetRange(0, 100)`
drops the newest element and `_allTrades` is frozen at the first 100 ticks.
Fix form: `GetRange(Count - 100, 100)` (gate `Count > 100` untouched, precedent `cadcae82` in TesterServer).

## What is pinned

RED base: `3a0090d755d42001702a37867c45cb951e5c3667` (origin/master tip at test-commit time).
RED-PIN.txt: sha256 of the built OsEngine.dll the RED matrix runs against; immutable frozen
copy outside engine slots: `redpin/OsEngine.dll` + `redpin/redpin-info.txt` (here and in
`Artifacts/Tests/bug-0927/redpin/`). The pin was byte-reproducible at its freeze HEAD
(`d1876949`, two runs); a later HEAD re-freeze attempt showed the engine build is byte-stable
per HEAD but not across HEADs (working-tree state leaks in through the build). Per ОДТС the
pin stays bound to `3a0090d` and is not touched: RED runs use `-SkipEngineBuild`, which
re-verifies `redpin/OsEngine.dll` sha against RED-PIN.txt and runs the harness against it.
Engine-vs-base equality for the pin is established at freeze time by the engine-gate plus
vendor-gate (built dll != tracked blob).

GREEN/PR form: branch `fix/bug-0927-pr` = `origin/master` tip `35a89cd` + cherry-pick of the
fix commit `50bfbc5fe`; gate checks `git diff origin/master...HEAD` is exactly
1 file / 1 line (`AServer.cs`, plus line `GetRange(curTrades.Count - 100, 100)`), then builds
the engine in the green slot and runs the full matrix twice.

## Harness (production-shaped, odB-mandatory)

- Entry per TZ v1: `TestServer : AServer` real setter + `StubRealization : IServerRealization`
  with `ServerType.None` (ServerPermission null -> no optional subsystems). `ServerNum = 927`
  names the local `Engine\None_927*` files. `MainWindow.ProccesIsWorked = true` keeps the
  medium-priority thread alive (AServer.cs:2002). CWD is pinned to the app dir.
- Ticks raise through the stub's real `NewTradesEvent` with increasing Time and distinct Price
  (passes handler gates `:3788` Price==0, `:3832` out-of-order Time, `:3837` repeat-price).
  Paced feed `FeedSec` is 1:1 (drain on live `NewTradeEvent` count + `_tradesToSend` empty +
  settle sleep) so the dequeue-side trim observes exactly `Count = 101`; burst feed
  `FeedBurst` raises the whole batch unpaced (post-non-trading-pause arrival mode, G2a).
  Price encodes the sequence: `Price(n) = 100 + n*0.01` for `SEC0927`, `200 + n*0.01` for the
  cross-security stream `SECB0927` (separate Time base +2000 s).
- `SetTrim` flips the production `_needToRemoveTradesFromMemory.Value` (UI checkbox path) at
  runtime for the G1 off-gate / live-toggle characterization.
- Fallback (`GetUninitializedObject` + injected fields) intentionally NOT used; per odB it is
  only valid with `_allTrades` prefill > 100 and/or reflection call of the private
  `ServerRealization_NewTradesEvent` (`:3779`), never with a bare `_tradesToSend.Enqueue`,
  and the method body is never substituted.
- Rules-§7 shape: AppDomain/TaskScheduler handlers, modal watchdog (`#32770` -> `WM_CLOSE`,
  own-pid only), `result.json`, exit 3 on harness error. No WPF dispatcher in a console harness.

## Matrix (deterministic, exit 0 = expected matrix only)

| Row | Case | Base @3a0090d | PR form |
|---|---|---|---|
| P0 | premise: ServerParameters >= 10, ServerParam8 default true, trading period open, ProccesIsWorked | PASS | PASS |
| L1 | liveness gate: 90 ticks below threshold -> window == 90, tail == tick 90 (abort exit 3 on FAIL) | PASS | PASS |
| T1 | RED oracle 1: after 150 paced ticks window tail == tick 150 (fresh kept) | **FAIL** (tail stuck at 101.00) | PASS |
| T2 | RED oracle 2: +50 paced ticks slide tail to tick 200 (freeze breaks) | **FAIL** (frozen tail) | PASS |
| T4 | guard: live delivered == 200 fed, `_tradesToSend` empty (no silent gate rejects) | PASS | PASS |
| T5 | guard + GREEN `Count == 100`: trim active at cap | PASS | PASS |
| T6 | GREEN window content == ticks 101..200 in order (red-mode SKIP) | SKIP | PASS |
| T7 | G3 exact-101: first trim at tick 101 -> window == supplied ticks 2..101 | **FAIL** (keeps 1..100) | PASS |
| G1 | G1: trim=false grows to 150 fresh tail; live-toggle on -> cap 100; trimmed tail == fresh 151 (attributes RED to :1862, discriminates gate-reject vs trim-cut) | **FAIL** (tail 101.50 = tick 150) | PASS |
| B2 | G2a: unpaced burst of 151 ticks keeps newest in tail | **FAIL** (tail 101.50, tick 151 lost) | PASS |
| XS | G2b: A capped via B-stream keeps A's newest trade; A snapshot-stable while B streams (trim loop visits all `_allTrades`) | **FAIL** (A tail 101.49, eaten by B-triggered trim) | PASS |

No T3 row on purpose (ОДТС): the row set is complete without it; it is not an omission.

RED (pinned, `-SkipEngineBuild`): `FAILS_TOTAL = 6`, rows FAIL = {T1, T2, T7, G1, B2, XS},
`MATRIX_SHA256 = d2c38f6b1602e199b48c0e43da2f03d62929702233ed0162c18dbceb93d2b1d5` across
two identical runs (14:44 / 14:46). GREEN (PR form x2): all rows PASS,
`MATRIX_SHA256 = 5a5d3eed39f89b0aa2ffe360aa4e2ab368ce6c8e99a82c087244e7b553973a45`
(14:48 / 15:19), built dll sha identical both runs.

## Run

```
powershell -File run-red-0927.ps1 -Branch HEAD -SkipEngineBuild        # RED vs the immutable pin
powershell -File run-red-0927.ps1 -Mode green -Branch fix/bug-0927-pr `
  -Worktree <wt-bug-0927-green> -Revision 35a89cdccbb2a22e6d5ec05e7c553fac1204868c   # PR form
```

RED/GREEN evidence: `*-b0927-units-*.txt` (committed force into the stand folder), key lines
mirrored into the card «Покрытие». Backup-push `fork fix/bug-0927` and `fork fix/bug-0927-pr`
(ls-remote == HEAD); PR not opened until the separate go-ahead.
