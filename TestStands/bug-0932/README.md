# TestStands/bug-0932 — TesterServer.ReadFile silent-catch units (RED leg)

BUG-0932: `TesterServer.ReadFile(string, ref SecurityTester)` wraps the whole QScalp binary parse
in `catch { return; }` (TesterServer.cs, `catch` site inside ReadFile; :5788-5791 at tip
`35a89cd`). Any parse exception rejects the file with no log line and the run starts on shortened
data. Introduced by `6fa2bac88` «QSH оптимизация» (extracted ReadFile with the silent catch; chain
documented in the bug card). TZ U1: `catch (Exception error)` + one `SendLogMessage(..., Error)`
with file name, full path, `error.GetType().Name`, `error.Message`, then the unchanged `return`.
Observability only — file rejection and registries do not change.

Production code is NOT touched by this commit: tests-only session, engine fix comes later on the
same branch. Local harness canon (bug-0895/0933): `GetUninitializedObject(TesterServer)`, private
`LoadMarketDepthFromFolder` via reflection on a temp folder, log sink = `LogMessageEvent`
(`Action<string, LogMessageType>`).

## Fixtures

Deterministic writers mirror the reader layout (ReadFileHeader / ReadQuotesFile):

* valid `*.Quotes.bin`: raw prefix `QScalp History Data`, version byte 4, appName, empty comment,
  Int64 header ticks, streamCount=1, StreamType.Quotes (0x10), security name `SEC:MOEX:SPAA:0:1`
  (5 colon parts, price step = index 4), frame +0 ms (levels +100000/+5, +10/-3), frame +5500 ms
  (level 0/+7), EOF.
* corrupt `*.Quotes.bin`: prefix + version 4 + appName, then EOF inside the comment `ReadString`
  → `EndOfStreamException` (pinned by the T1 FirstChance probe).
* text `*.Quotes.bin`: plain ASCII — fails `GetDataStream` prefix/gzip/deflate, silent null-return.

Temp folders use fixed names under `%TEMP%\opencode\bug-0932` so two runs are byte-identical.

## Matrix and predictions (recorded BEFORE the first run)

| Test | Folder | RED on base 35a89cd | GREEN on fix (fixed, not run in this session) |
|---|---|---|---|
| T1 | valid SINA day1 + corrupt SINB day2 (endFile) | FAIL: 0 Error lines about SINB (silent catch reproduced); registries/bounds of SINA intact | exactly 1 Error line: contains file name, full path, `EndOfStreamException`, non-empty message tail, one physical line; SINA bounds exact; SINB stays registered with unset bounds |
| T2 | only valid SINA day1+day2 | PASS: 0 lines, merged bounds exact | PASS unchanged (0 lines on happy path) |
| T3 | single corrupt SINB (start==end → ReadFile called twice) | FAIL: 0 Error lines | exactly 2 Error lines, one per call, no dedup; paper registered with unset bounds, period empty |
| T4 | text `X.2026-01-01.Quotes.bin` + locked-file probe | PASS: 0 lines (early-return path untouched); locked file still throws IOException (File.OpenRead outside try) | PASS unchanged |

Oracle control: T2/T4 PASS on the unfixed base and are legitimate guards; the oracle
discriminates because T1/T3 FAIL exactly where the fix adds the line(s). Expected RED exit 1
(T1/T3 fail by design), GREEN exit 0.

## Run

```powershell
# RED leg: checkout base tip in this worktree, then
powershell -File TestStands\bug-0932\run-red-0932.ps1 -PinDir <role Artifacts\Tasks\bug-0932\redpin>
# GREEN leg (later code session): checkout fix/bug-0932 with the fix commit, then
powershell -File TestStands\bug-0932\run-red-0932.ps1 -Mode green -ExpectHead <fix-sha>
```

Runner gates: HEAD == `-ExpectHead` == `-Revision` (no branch switching); engine `--no-incremental`
build; vendor-gate built dll != tracked blob; harness `OsEngine.dll` sha-gate; stdout of 2 runs
byte-identical (`MATRIX_DETERMINISTIC=1`, per-run `MATRIX_SHA256`). Exit: 0 GREEN / 1 FAILS
(incl. designed RED) / 2 determinism break / PS-fatal (FATAL in log, no PHASE_EXIT line).

`RED-PIN.txt` holds the sha256 of the base OsEngine.dll this matrix was pinned to; the immutable
dll copy lives outside the repo (`-PinDir`, role Tasks, never committed). Do not run the RED and
GREEN legs over the same checkout without `--no-incremental` rebuild — the runner enforces it.
