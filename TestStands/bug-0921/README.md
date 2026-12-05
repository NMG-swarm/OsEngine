# bug-0913 / BUG-0921 — OsData Tick/MarketDepth tail-gate units (RED stage)

Local test corpus for `Bugs/bug-0913.md` (ТЗ v2, review-20261205-005 approve + Foreman decision K).
Never goes to PR. Canon: `TestStands/bug-0905` (harness), `TestStands/Bug0904Flags` (compile-RED form).

## What is pinned

RED base: `3a0090d755d42001702a37867c45cb951e5c3667` (origin/master tip at test-commit time).
Branch: `fix/bug-0921` in worktree `Artifacts/Worktrees/wt-bug-0913-tests`.
RED-PIN.txt: sha256 of the freshly built (not vendor) OsEngine.dll the RED matrix ran against;
immutable copy outside engine slots: `Artifacts/Tasks/bug-0913/redpin/`.

## Matrix

Behavioral RED (this stand, `red` mode, must FAIL on base):

| Row | Case | Assertion driver on base |
|---|---|---|
| R1 | A1 tick prefix of 3-day pie, factual non-empty probe | status=Load, temp written, success log, percent=100, no warnings, budget not honored |
| R2 | A5 tick answer outside window | empty temp written + status=Load, success log, no Error path |
| R3 | A7 md prefix of 10-day pie, budget 2 | meta written, .qsh moved, status=Load, no warnings |
| R4 | A10 md all-garbage file names | meta "9999-12-31#0001-01-01#n" persisted, status=Load, success log |

Guards (must PASS on base and on the fix): G1 tick full (A2), G2 md full (A8), G3 tick empty main answer.

Compile-RED (`TestStands/bug-0921-flags`, CS1061 member-absence on base): A13 cooldown wording,
A14/A15 null-probe policy (odB R2) and decision K phrased over `DataPie.LastTailProbeDate`,
`DataPie.LastTailWarningDate`, `DataPie.TailGiveUpWarned` (0905 F2/F4/F5, not on tip yet) and
`DataPie.LastProbeNullAt` (decision K). Re-pin after 0905 merges (same protocol as bug-0904).

GREEN matrix (prepared, run only against the fixed build): T1-T15 incl. A6 temp-byte pin,
A11 percent pair, A12 reversed answer, A13 cooldown counter, A14/A15 + decision K null cooldown.

## Decision K (Foreman, 05.12.2026) — T3 matrix rows

Null probe answer = transport failure. New runtime field `DataPie.LastProbeNullAt` (EN comment,
one line): after a null answer the next tail probe is not earlier than +10 minutes, the try budget
is refunded (`CountTriesToLoadSet -= 1`), no Warning, status/files untouched. Stand pin T14/T15:
network call counter for nulls grows no faster than 1 probe per 10 minutes (burst of immediate
cycles shows exactly one probe call); recovery rewinds the wall-clock marker by reflection
(`RewindNullCooldown`) because headless time cannot outlive 10 minutes.

## Fixtures

Tick: real `SecurityTfLoader`, window 2020-01-01..2020-01-04 => exactly one 3-day pie,
realEnd=2020-01-04 00:00; truncated tail last tick 2020-01-01 22:00 (gap ~2.08 d > 2 d tick
tolerance); weekend tail last tick 2020-01-02 12:00 (1.5 d < tolerance). A3/A9 use the maximal
in-pie gap instead of the literal "5/6 days" wording (single-pie fixture keeps budget counters
unambiguous; a 10-day window would load 3 pies and mix per-pie warnings).
Md: window 2020-01-01..2020-01-11 => one 10-day pie; day-file names `SRF0.yyyy-MM-dd.Both.qsh`
match `CheckMDTimeInSet` `Split('.')[^3]`; truncated list ends 2020-01-05 (gap 6 d > 4 d md tolerance).

## Run

```
powershell -File run-red-0921.ps1                       # RED: engine rebuilt at base, matrix + CS1061 gate
powershell -File run-red-0921.ps1 -Revision fix/bug-0921 -Mode green   # after the fix commit
```

Exit 0 = expected matrix confirmed. Two identical consecutive runs required before reporting.
