# bug-0940 - RED-pinning driver for OptimizerDataStorage Folder-store units (canon: run-red-0938.ps1).
# Local file, never goes to PR. ASCII-only (PS 5.1 + -File without BOM).
# RED runs against immutable dll copies under .\redpin-* (frozen by freeze-redpin-0940.ps1 BEFORE any code,
# shas recorded in RED-PIN-0940.txt). Two pins of the same base commit 3a0090d755:
#   evidence  F7C78AF7... = dll of the recorded a7/base-s6a+s6b runs (card Razbor)
#   basepin   7D74BD44... = build attested by Artifacts/Tasks/bug-0940/base-pin.txt
# Gates: source-side (stands worktree HEAD + clean tracked sources), pin sha, harness app-dir sha,
# x2 determinism per pin, parity between pins, row-status expectation.
# usage:
#   RED:   powershell -File run-red-0940.ps1                                  # both pins, x2 each, parity
#   GREEN: powershell -File run-red-0940.ps1 -Profile green -EngineProject <wt-bug-0940-fix>\project\OsEngine\OsEngine.csproj
param(
    [string]$Profile = 'red',
    [string]$Pins = 'evidence,basepin',
    [string]$EngineProject = '',
    [string]$OutLog = ''
)
$ErrorActionPreference = 'Stop'
if ($Profile -notin @('red','green')) { throw "Profile must be red or green" }
$BaseCommit = '3a0090d755d42001702a37867c45cb951e5c3667'
$Stands = 'C:\Users\Worker\source\repos\nmg\NMG.App\bin\Debug\Deploy\dcc52e861654429a967857c25969a179\App\Fixer\Artifacts\Worktrees\wt-bug-0940-stands'
$BasePinTxt = 'C:\Users\Worker\source\repos\nmg\NMG.App\bin\Debug\Deploy\dcc52e861654429a967857c25969a179\App\Fixer\Artifacts\Tasks\bug-0940\base-pin.txt'
$ExpEvidence = 'F7C78AF70897DC0DDB24B33A4CD808EDAC5E158E8F94FB8770FBDDDAF74B9D93'
$ExpBasepin  = '7D74BD44862D769ADB7C3286950FA876EFFE8B14ED2286A58A727E27DBA09BEC'
if (-not $OutLog) { $OutLog = Join-Path $PSScriptRoot ($Profile + '-b0940-units-' + (Get-Date -Format 'yyyyMMdd-HHmm') + '.txt') }

function Log([string]$line) {
    Write-Host $line
    [IO.File]::AppendAllText($OutLog, $line + [Environment]::NewLine, [Text.Encoding]::ASCII)
}

function RowGate([string[]]$rows, [hashtable]$expect, [string]$tag) {
    $mismatch = @()
    foreach ($r in $rows) {
        $parts = $r.Split(' ')
        $exp = $expect[$parts[0]]
        Log ("ROW[{0}] {1}: expected={2} actual={3}" -f $tag, $parts[0], $exp, $parts[1])
        if ($parts[1] -ne $exp) { $mismatch += $parts[0] }
    }
    return $mismatch
}

function RunTwice([string]$harnessBin, [string]$profile) {
    $exe = Join-Path $harnessBin 'Bug0940FolderStoreUnits.exe'
    $prev = (Get-Location).Path
    Set-Location $harnessBin
    try {
        $o1 = & $exe $profile 'result-run1.json' 2>&1
        $r1 = $LASTEXITCODE
        $o2 = & $exe $profile 'result-run2.json' 2>&1
        $r2 = $LASTEXITCODE
    } finally { Set-Location $prev }
    foreach ($ol in $o1) { Log ("[run1] {0}" -f $ol) }
    foreach ($ol in $o2) { Log ("[run2] {0}" -f $ol) }
    $rows1 = @($o1 | Where-Object { $_ -match '^T[1-7] (PASS|FAIL|ERROR) ' })
    $rows2 = @($o2 | Where-Object { $_ -match '^T[1-7] (PASS|FAIL|ERROR) ' })
    return @{ Rc1 = $r1; Rc2 = $r2; Rows1 = $rows1; Rows2 = $rows2 }
}

function MatrixSha([string[]]$rows) {
    $sha = [Security.Cryptography.SHA256]::Create()
    return ([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes(($rows -join "`n"))))).Replace('-','').ToLower()
}

Log "== bug-0940 Folder-store units | profile=$Profile pins=$Pins =="

$expect = $null
if ($Profile -eq 'red')   { $expect = @{T1='FAIL';T2='FAIL';T3='FAIL';T4='PASS';T5='FAIL';T6='PASS';T7='PASS'} }
if ($Profile -eq 'green') { $expect = @{T1='PASS';T2='PASS';T3='PASS';T4='PASS';T5='PASS';T6='PASS';T7='PASS'} }

$pinList = @($Pins -split ',' | ForEach-Object { $_.Trim() })
$statusesPerPin = @{}
$t6PerPin = @{}

if ($Profile -eq 'red') {
    Log "== 1. source-side gate: stands worktree @ $BaseCommit, tracked sources clean =="
    $head = (git -C $Stands rev-parse HEAD).Trim()
    if ($head -ne $BaseCommit) { throw "stands worktree HEAD=$head != $BaseCommit" }
    $dirty = git -C $Stands status --porcelain -- project/ | Where-Object { $_ -notmatch '/(bin|obj)/' }
    if ($LASTEXITCODE -ne 0) { throw "git status failed" }
    if ($dirty) { throw "source-gate: tracked sources dirty:`n$dirty" }
    Log "source-gate=ok head=$head"
}

foreach ($pinName in $pinList) {
    Log "== 2. pin gate: $pinName =="
    $pinDll = $null
    if ($Profile -eq 'red') {
        $dirName = if ($pinName -eq 'evidence') { 'redpin-evidence-F7C78AF7' } elseif ($pinName -eq 'basepin') { 'redpin-basepin-7D74BD44' } else { throw "unknown pin $pinName" }
        $pinDll = Join-Path $PSScriptRoot ($dirName + '\OsEngine.dll')
        if (-not (Test-Path $pinDll)) { throw "pin copy missing: $pinDll (run freeze-redpin-0940.ps1)" }
        $h = (Get-FileHash $pinDll -Algorithm SHA256).Hash
        $exp = if ($pinName -eq 'evidence') { $ExpEvidence } else { $ExpBasepin }
        if ($h -ne $exp) { throw "pin-gate: $pinName sha=$h != recorded $exp" }
        if ($pinName -eq 'basepin') {
            $bpLine = (Get-Content $BasePinTxt) | Where-Object { $_ -like 'dll_sha256=*' }
            if (-not $bpLine -or $bpLine.Split('=')[1].Trim().ToUpper() -ne $h) { throw "pin-gate: basepin != base-pin.txt" }
        }
        Log "PIN_SHA256_$pinName=$($h.ToLower()) gate=ok"
        $harnessBuild = @{ OsEngineDll = $pinDll }
    } else {
        if (-not $EngineProject) { throw "green profile needs -EngineProject" }
        $proj = Join-Path (Split-Path $EngineProject) 'bin\Debug\OsEngine.dll'
        Log "engine build via EngineProject=$EngineProject"
        dotnet build $EngineProject -c Debug --no-incremental -p:UseSharedCompilation=false --nodeReuse:false -v m 2>&1 | ForEach-Object { Log "[engine] $_" }
        if ($LASTEXITCODE -ne 0) { throw "engine build RC=$LASTEXITCODE" }
        $pinDll = $proj
        Log "GREEN_SHA256=$((Get-FileHash $pinDll).Hash.ToLower())"
        $harnessBuild = @{ EngineProject = $EngineProject }
    }

    Log "== 3. harness build against $pinName =="
    # pinned copies land in bin as read-only; clear the attribute before the rebuild swaps the dll
    $hBin = Join-Path $PSScriptRoot 'bin\Debug\net10.0-windows\OsEngine.dll'
    if (Test-Path $hBin) { (Get-Item $hBin).IsReadOnly = $false }
    if ($Profile -eq 'red') {
        dotnet build (Join-Path $PSScriptRoot 'Bug0940FolderStoreUnits.csproj') -p:OsEngineDll=$pinDll --no-incremental -p:UseSharedCompilation=false --nodeReuse:false -v m 2>&1 | ForEach-Object { Log "[harness] $_" }
    } else {
        dotnet build (Join-Path $PSScriptRoot 'Bug0940FolderStoreUnits.csproj') -p:EngineProject=$EngineProject --no-incremental -p:UseSharedCompilation=false --nodeReuse:false -v m 2>&1 | ForEach-Object { Log "[harness] $_" }
    }
    if ($LASTEXITCODE -ne 0) { throw "harness build RC=$LASTEXITCODE" }
    $harnessBin = Join-Path $PSScriptRoot 'bin\Debug\net10.0-windows'
    $engineBin = Join-Path $Stands 'project\OsEngine\bin\Debug'
    robocopy $engineBin $harnessBin /NDL /NJH /NJS /XF Bug0940FolderStoreUnits.* OsEngine.* | Out-Null
    if ($LASTEXITCODE -gt 7) { throw "deps seed robocopy RC=$LASTEXITCODE" }
    Copy-Item $pinDll (Join-Path $harnessBin 'OsEngine.dll') -Force
    $hb = (Get-FileHash (Join-Path $harnessBin 'OsEngine.dll')).Hash
    $pr = (Get-FileHash $pinDll).Hash
    if ($hb -ne $pr) { throw "sha-gate: harness OsEngine.dll ($hb) != pinned ($pr)" }
    Log "HARNESS_OSENGINE_SHA256=$($hb.ToLower()) gate=ok"

    Log "== 4. matrix x2 determinism ($pinName, profile=$Profile) =="
    $r = RunTwice $harnessBin $Profile
    if ($r.Rc1 -eq 3 -or $r.Rc2 -eq 3) { throw "harness error (rc1=$($r.Rc1) rc2=$($r.Rc2))" }
    if ($r.Rows1.Count -ne 7 -or $r.Rows2.Count -ne 7) { throw "matrix rows: run1=$($r.Rows1.Count) run2=$($r.Rows2.Count), expected 7" }
    $ms1 = MatrixSha $r.Rows1
    $ms2 = MatrixSha $r.Rows2
    Log "MATRIX_SHA_run1=$ms1"
    Log "MATRIX_SHA_run2=$ms2"
    if ($ms1 -ne $ms2) { Log "DETERMINISM=FAIL"; Log "OUT_LOG=$OutLog"; exit 1 }
    Log "DETERMINISM=ok (x2 identical)"
    $mm = RowGate $r.Rows1 $expect $pinName
    if ($mm.Count -gt 0) { Log "MATRIX_MISMATCH_$pinName=$($mm -join ',')"; Log "OUT_LOG=$OutLog"; exit 1 }
    $statusesPerPin[$pinName] = (@($r.Rows1 | ForEach-Object { $_.Split(' ')[0] + '=' + $_.Split(' ')[1] }) -join ',')
    $t6 = @($r.Rows1 | Where-Object { $_ -match '^T6 ' })
    $t6PerPin[$pinName] = ($t6 -join '')
    Log "PINMATRIX_$pinName=$($statusesPerPin[$pinName]) sha=$ms1"
}

if ($pinList.Count -gt 1) {
    Log "== 5. parity across pins =="
    $first = $statusesPerPin[$pinList[0]]
    foreach ($p in $pinList) {
        if ($statusesPerPin[$p] -ne $first) { Log "PARITY=FAIL $p=$($statusesPerPin[$p]) vs $($pinList[0])=$first"; Log "OUT_LOG=$OutLog"; exit 1 }
    }
    if ($t6PerPin[$pinList[0]] -ne $t6PerPin[$pinList[-1]]) { Log "PARITY_T6_FACT=FAIL"; Log "OUT_LOG=$OutLog"; exit 1 }
    Log "PARITY=ok (row statuses and T6 A/B fact identical across pins)"
}

if ($Profile -eq 'red') {
    $pinFile = Join-Path $PSScriptRoot 'RED-MATRIX-PIN.txt'
    $info = @(
        "bug-0940 RED matrix pin (created by run-red-0940.ps1, profile=red)",
        "evidence_dll=" + $ExpEvidence.ToLower(),
        "basepin_dll=" + $ExpBasepin.ToLower(),
        "base_commit=" + $BaseCommit,
        "statuses=" + $statusesPerPin[$pinList[0]],
        "t6_ab=" + $t6PerPin[$pinList[0]],
        'green session gate: T1-T7 all PASS and T6 fact byte-equal to t6_ab (A/B BC parity), T4 substantive once T3 passes'
    )
    [IO.File]::WriteAllLines($pinFile, $info, [Text.Encoding]::ASCII)
    Log "PIN_FILE=$pinFile"
}

Log "PHASE_EXIT=0"
Log "OUT_LOG=$OutLog"
exit 0
