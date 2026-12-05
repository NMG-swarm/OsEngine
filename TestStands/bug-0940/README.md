# bug-0940 — Folder-store not restored after restart: unit harness (in-process, headless)

Target: `project/OsEngine/Market/Servers/Optimizer/OptimizerDataStorage.cs`.
Host: net10.0-windows console, dll-reference by `HintPath`.
No engine exe runs here; no live-OOM content (owner ban).

## Files

- `Program.cs` — T1..T7, run by name, `all` = full matrix with exit code
- `Bug0940FolderStoreUnits.csproj` — `-p:OsEngineDll=<immutable dll>` (RED) or `-p:EngineProject=<csproj>` (GREEN rebuild)
- `run-red-0940.ps1` — driver: source-side gate, pin sha gate, harness build, deps seed, run ×2 determinism, cross-pin parity
- `freeze-redpin-0940.ps1` — copies base dll(s) out of mutable slots to `redpin-*`, sha-gates, sets read-only
- `RED-PIN-0940.txt` — freeze attestation (created by freeze script)
- `redpin-evidence-F7C78AF7/` — evidence dll of the a7 / base-s6a+s6b live runs (the pinned RED build)
- `redpin-basepin-7D74BD44/` — rebuild of the same commit 3a0090d755 from base-pin.txt (cross-check pin)
- `RED-MATRIX-PIN.txt` — pinned RED matrix + T6 A/B fact for green rerun

## RED attestation (2026-12-05, evidence + basepin pins, x2 each, all identical)

```
T1 FAIL fact=line4_is_X=0 securities=0 err=0 (RED base: silent S6b reopen)
T2 FAIL fact=ctor_reset=0 err=0 sys=0 papers=0 file_untouched=1 source=Folder (no U1)
T3 FAIL fact=line4_is_X=0 lines=9 rest_intact=1 (setter writes nothing)
T4 PASS fact=no_rewrite=1 (green_only marker: vacuous on RED by design)
T5 FAIL fact=threw=0 err=0 empty_list=1 events=1 (silent skip, no U5 Error)
T6 PASS fact=T6AB names=SYM1.csv+SYM2.csv count=2 min=634303008000000000 max=634303073400000000 err=0
T7 PASS fact=legacy err=0 papers=2 garbage threw=0 err=0 defaulted_to_Set=1
FAILS_TOTAL=4  MATRIX_SHA=f9755ddf8a574ac5fe726067ead51102c46bb22439787904bde80d18d22dfb38
DETERMINISM=ok  PARITY across both pins=ok
```

## How to run

RED (against immutable pins):

```powershell
.\run-red-0940.ps1 -Profile red -OutLog red-b0940-units-runA.txt
```

GREEN (after the fix, rebuild engine from the worktree; A = evidence pin for the
U1 one-time fact, B = green build for T4 and full matrix):

```powershell
.\run-red-0940.ps1 -Profile green -EngineProject <worktree>\project\OsEngine\OsEngine.csproj -OutLog green-b0940-units.txt
```

T6 A/B note (P-8): the A-side `T6AB` fact is printed by T6 on any build; compare
it byte-for-byte with `RED-MATRIX-PIN.txt` after the green run.

## Exit codes

- `10` = RED pass (only T1/T2/T3/T5 fail, matrix matches expected)
- `1`  = unexpected failure or uncaught exception
- `0`  = all rows pass (green profile expectation)

## Safety

- All file writes go to `%TEMP%\b0940-<profile>\...` per-test CWD (the config
  path `Engine\PrimeOptimizerDataStorage.txt` is CWD-relative in base).
- The harness never writes to engine source or build slots; it only reads the
  pins and seeds deps with robocopy /XF OsEngine.* Bug0940*.*
- Read-only pins: the driver clears the read-only attribute on the bin copy of
  OsEngine.dll before each rebuild; the `redpin-*` sources stay locked.
