$ErrorActionPreference = 'Stop'
$role = 'C:\Users\Worker\source\repos\nmg\NMG.App\bin\Debug\Deploy\dcc52e861654429a967857c25969a179\App\Fixer'
$tests = Join-Path $role 'Artifacts\Tests\bug-0940'
$srcEvidence = Join-Path $role 'Artifacts\Worktrees\wt-bug-0911-stands\project\OsEngine\obj\Debug\OsEngine.dll'
$srcBasePin  = Join-Path $role 'Artifacts\Worktrees\wt-bug-0940-stands\project\OsEngine\bin\Debug\OsEngine.dll'
$EXP_EVID = 'F7C78AF70897DC0DDB24B33A4CD808EDAC5E158E8F94FB8770FBDDDAF74B9D93'
$EXP_BP   = '7D74BD44862D769ADB7C3286950FA876EFFE8B14ED2286A58A727E27DBA09BEC'

# source-side gate: stands worktree must be the recorded base commit with clean tracked sources
$wt = Join-Path $role 'Artifacts\Worktrees\wt-bug-0940-stands'
$head = (git -C $wt rev-parse HEAD).Trim()
if ($head -ne '3a0090d755d42001702a37867c45cb951e5c3667') { throw "stands worktree HEAD=$head" }
$dirty = git -C $wt status --porcelain -- project/ | Where-Object { $_ -notmatch '/(bin|obj)/' }
if ($dirty) { throw "stands worktree tracked-source dirty outside bin/obj:`n$dirty" }

$d1 = Join-Path $tests 'redpin-evidence-F7C78AF7'
$d2 = Join-Path $tests 'redpin-basepin-7D74BD44'
New-Item -ItemType Directory -Force -Path $d1 | Out-Null
New-Item -ItemType Directory -Force -Path $d2 | Out-Null
$c1 = Join-Path $d1 'OsEngine.dll'
$c2 = Join-Path $d2 'OsEngine.dll'
if (Test-Path $c1) { Set-ItemProperty $c1 -Name IsReadOnly -Value $false }
if (Test-Path $c2) { Set-ItemProperty $c2 -Name IsReadOnly -Value $false }
Copy-Item $srcEvidence $c1 -Force
Copy-Item $srcBasePin  $c2 -Force
$h1 = (Get-FileHash $c1 -Algorithm SHA256).Hash
$h2 = (Get-FileHash $c2 -Algorithm SHA256).Hash
if ($h1 -ne $EXP_EVID) { throw "evidence copy sha mismatch: $h1" }
if ($h2 -ne $EXP_BP)   { throw "base-pin copy sha mismatch: $h2" }
(Get-Item $c1).IsReadOnly = $true
(Get-Item $c2).IsReadOnly = $true

# base-pin.txt must attest its own build
$bpTxt = Get-Content (Join-Path $role 'Artifacts\Tasks\bug-0940\base-pin.txt')
Write-Output "base-pin dll_sha256 line: $($bpTxt[1])"

$pin = @(
  'bug-0940 RED pins (tests-only session, created before any code)',
  "evidence_dll_sha256=$($h1.ToLower())",
  'evidence_dll_source=wt-bug-0911-stands obj\Debug (dll of recorded a7/base-s6a+s6b runs, card Razbor)',
  "basepin_dll_sha256=$($h2.ToLower())",
  'basepin_dll_source=wt-bug-0940-stands bin\Debug, attested by Artifacts/Tasks/bug-0940/base-pin.txt (built=2026-12-05T07:08, log base-build-log.txt)',
  'base_commit=3a0090d755d42001702a37867c45cb951e5c3667 (origin/master as of 2026-12-05)',
  'note: task/card name base sha F7C78AF7 (evidence); base-pin.txt records rebuild 7D74BD44 of the same commit;',
  'note: same-commit rebuilds are not bit-identical (precedent bug-0938 DFD49D10, MEMORY sha-gate lesson);',
  'note: RED matrix runs against both copies, row statuses must match (parity gate in run-red-0940.ps1)',
  'copies are read-only, outside engine slots; run-red-0940.ps1 sha-gates them on every run'
)
[IO.File]::WriteAllLines((Join-Path $tests 'RED-PIN-0940.txt'), $pin, [Text.Encoding]::ASCII)
Write-Output "PINNED evidence=$($h1.ToLower())"
Write-Output "PINNED basepin=$($h2.ToLower())"
Write-Output 'RED_PIN_OK'
