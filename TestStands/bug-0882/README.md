# bug-0882 RED unit harness — axis-bounds OverflowException sites

Tests-only harness for Ф4а. Pins the defect facts of the unclamped
`(double)` decimal→double axis-bound assignments before any prod code exists.
No production file is touched here; the fix goes to `fix/bug-0882` later.

## Defect under test

Decimal profit/equity/DD values reaching 2^96-epsilon overflow the `(double)`
cast path into chart axis Minimum/Maximum; the re-cast back to decimal throws
`OverflowException` inside the charting library (`Axis.FillLabels` /
`Axis.RoundedValues`). Sites (base 35a89cd):

- `Journal/JournalUi.xaml.cs` :1508/:1531 (equity), :1995 (volume, AxisY2
  disabled at :1938 → latent), :2264 (dd), DD padding arithmetic :2258/:2353
- `OsOptimizer/OptimizerUi.xaml.cs` :4491, `OptimizerReportUi.xaml.cs` :1304
- `Charts/ClusterChart/ChartClusterPainter.cs` ResizeYAxis :1517-18

Key numeric fact: `(double)N` rounds to exactly 2^96 =
79228162514264337593543950336 and re-casting that double to decimal throws
when |N − decimal.MaxValue| ≤ 2^42 = 4398046511104. Fixtures use exact
decimal literals inside that window (e.g. 75455392870727939612899000300m).

## Files

- `Program.cs` — harness body (T0 guard contract, R1-C/R1-Cb cluster leak,
  R2-Ja/Jv/Jb journal sites, R3-O/R3-R optimizer, R4-CTL canonical snapshots
  of all 10 valid-fixture sites). Headless: net10.0-windows, STA, WPF +
  WinForms + WinForms.DataVisualization 1.10.0, modal watchdog, exit≠0 on fail.
- `Bug0882RedUnits.csproj` — HintPath to the pinned OsEngine.dll (no ProjectReference).
- `run-red-0882.ps1` — gate driver. Run:
  `powershell -ExecutionPolicy Bypass -File .\run-red-0882.ps1 -Mode red -OutLog <log>`
  Gates: worktree engine == base rev; engine build exit 0; vendor-gate (built
  dll ≠ git blob dll); redpin-gate (rebuild byte-reproduces `redpin/OsEngine.dll`,
  no VCS revision metadata); harness app-dir dll == pin; PR-form gate in green mode.
- `RED-PIN.txt` / `redpin/redpin-info.txt` — pinned base dll identity.
  `redpin/OsEngine.dll` itself is NOT committed (immutable copy lives in the
  role Tests dir; rebuild must reproduce these bytes).
- `RED-MATRIX-PIN.txt` — pinned row facts + canonical snapshots + MATRIX_SHA256.
- `red-b0882-units-runA.txt`, `red-b0882-units-runB.txt` — the two canonical
  RED runs (deterministic sections byte-identical, x2 determinism evidence).

## RED result on base (pinned)

All 9 rows PASS with defect-fact semantics (a PASS row = predicted defect
holds), FAILS_TOTAL=0, MATRIX_MATCH_EXPECTED=RED-EXPECTED,
MATRIX_SHA256=0e49c6624d4cebb4d66108d0f798e035420948177728baf7ed5a9435375f61a7.
Crash-channel evidence frames captured: R2-Ja/Jb at `Axis.FillLabels`,
R3-O/R at `Axis.RoundedValues` (SuppressExceptions does not cover recompose).

## Declared deviations from ТЗ wording

- R1-Cb: `ChartControl.Paint` is not publicly visible in the 1.10.0 port and
  the OnMouseMove-without-handle / X2-label channels produce no cast on base
  headless; the row asserts leak persistence (inverted 0/2^96 and ordered
  2^96/100 through the :1517 assignment) and reports the silent channels.
  The op_Explicit crash anchor for the same mechanism stays with R2-Ja/Jb and
  R3-O/R on the same pinned dll.
- R2-Jv: AxisY2 is disabled at :1938, so the site is latent by assignment; the
  row pins the assignment fact, the runtime crash channel is not exercised.
- The throw-window literals were refined by probe (`Artifacts/Tasks/bug-0882/probe/`)
  to fit in decimal after padding while still casting to exactly 2^96.

## Green session (Ф4б, later)

`run-red-0882.ps1 -Mode green -Branch fix/bug-0882 -Worktree <wt> -PrBase origin/master`
applies the PR-form gate (exactly the 4 declared project files) and runs the
inverted matrix against the fixed build; R4 snapshots may drift only where
the guard declares it.

## Rework (review-20261205-023 blocker)

R5: flat single-cluster window (interactive Y-zoom to Size=1 on flat real price) is a valid view
state: ResizeYAxis must assign the degenerate [p,p] silently, as base did. The row asserts
zero Error entries and axis == [105,105]; passes on base and on the rework build, fails on
the first guard build (axis untouched + one Error). Guard contract (T0) unchanged.

PR-form gate excludes TestStands/bug-0882/ paths: harness files ride test-commits on
fix/bug-0882; the PR is cut from prod-only fix/bug-0882-pr. Gate scope = exactly the 4
declared project files between -PrBase and HEAD.

Green matrix after rework: 13 canon lines = the 12 pinned R4 lines byte-identical + R5-FLAT.

## Gap closure (F5, OДTS partial verdict plan-20261205-024)

- G1 matrix self-assert: the harness compares MATRIX_SHA256 with the active mode constant
  (`ExpectedMatrixRed` / `ExpectedMatrixGreen` in Program.cs); mismatch adds a failure and the
  driver exits with the harness rc (`exit $rc`, supplied/skip-build runs never rewrite pin files).
  `CanonSuite.Execute` additionally Requires every pinned R4 line byte-present (`RequireCanon`).
  Pins: red b5a721432059c0dcb0a94dd69608e2e71a300df49669804e718bce2bc25e3797 (supersedes
  0e49c662... of the immutable RED commit 055c061fd), green a7f92c94d854cd0e26174ff0ef16b3553666f292523e00cbc1a8d6cfb08fdfe8
  (supersedes 90f86868... pre-U8). Both changes are caused by the U8 rows, the T0 span/+Inf probes
  and the errors= counter on R4-DD0/R4-CLUSTER; GREEN-MATRIX-PIN.txt pins the green digest.
- G2: `PaintSeries` reports the throw; green R3-O/R3-R fail on any method throw and Require
  painted points > 0, so the != 2^96 assert can no longer pass vacuously.
- G3 U8: reject-branch taxonomy on ResizeYAxis with a mandatory painter `LogMessageEvent`
  subscription; exactly one Error per call for sentinel / flat>bound / flat-0; flat<=0 is the
  declared behavior change (base assigned [0,0] silently, the fix logs one Error — PR-note).
  Negative-flat is NOT a reject branch: ResizeYAxis seeds max=0, so a flat negative price yields
  the valid [-5,0] pair on both modes (deviation from the review wording, pinned by U8-NEGF).
  Non-zoom pass assigns 100/112 silently; equity reject covers all 4 ChartAreas (4 Errors, auto
  bounds kept); the volume Interval stays untouched (0) when the gate rejects.
- G4 discrimination (separate archived run files, dll copies immutable outside engine slots):
  `discrim-f4b-R5fail.txt` — supplied Ф4б dll f381565c, ROW R5 FAIL, FAILS_TOTAL=2, exit 1;
  `discrim-red-R5pass.txt` — RED pin c1ed082f, ROW R5 PASS with R5-FLAT assigned, MATRIX_REQUIRE=ok,
  exit 0, THROWS_TOTAL=5 first-chance overflows (R2-Ja/Jb + R3-O/R recasts and the :2316 dd
  noise; the review note said 7, the observed process-wide count is 5).
  `greenpin/OsEngine.dll` re-issued: it now holds the pinned f5e52f9c bytes (was the superseded
  f381565c); the driver freezes/gates it per rebuild (`greenpin-gate`). Era-shift note: after the
  toolchain environment change on 2026-12-05 the same inputs rebuild with different per-compile
  stamp fields only (71 bytes: PE TimeDateStamp, MVID, debug-dir stamp, CodeView GUID, embedded PDB
  signature); `greenpin-gate` tolerates stamp-slot-only drift (`Test-StampTolerantEqual`) and the
  harness always executes against the pinned f5e52f9c file itself; pin files are never rewritten by
  green runs (only the freeze path of a missing pin may write them).

Driver additions: `-SkipBaseDiff` (red runs after prod commits; redpin sha-gate stays the truth),
`-PinnedDll`/`-ExpectDllSha` (discrimination against a supplied immutable dll, no pin writes),
`-ExpectHead` (green canonical runs must run at the expected test tip).
