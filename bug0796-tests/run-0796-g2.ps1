# bug-0796 G2/G1 A/B driver: builds OsEngine at -Rev in a detached worktree, then the
# Bug0796G2 harness against that exact dll (vendor/sha gates), then runs -Cases.
# Canon: run-u6p.ps1 / run-red.ps1 (bug-0792). ASCII-only on purpose (PS 5.1).
# usage:
#   RED  : powershell -File run-0796-g2.ps1 -Rev 9aacd328... -Expect unfixed -Cases U8,S1a1,S1a2
#   GREEN: powershell -File run-0796-g2.ps1 -Rev 96b77594... -Expect fixed   -Cases U8,U4,U5,U6,S1a1,S1a2,S1b,S1c
param(
    [string]$Clone = 'C:\Users\Worker\source\repos\nmg\NMG.App\bin\Debug\Deploy\dcc52e861654429a967857c25969a179\App\OsEngine',
    [string]$Rev = '96b7759455ec41eff53055209eea2a3a912aaef6',
    [string]$Expect = 'fixed',
    [string]$Cases = 'U8',
    [string]$Worktree = 'C:\Users\Worker\AppData\Local\Temp\opencode\b0796-g2-wt',
    [string]$HarnessDir = '',
    [string]$OutLog = ''
)
$ErrorActionPreference = 'Stop'
if (-not $HarnessDir) { $HarnessDir = $PSScriptRoot }
if (-not $OutLog) { $OutLog = Join-Path $env:TEMP ('g2-' + $Expect + '-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.txt') }

function Log([string]$line) {
    Write-Host $line
    [IO.File]::AppendAllText($OutLog, $line + [Environment]::NewLine, [Text.Encoding]::ASCII)
}

Log "== bug-0796 G2 | rev=$Rev expect=$Expect cases=$Cases =="

Log "== 1. worktree @ $Rev =="
$head = (git -C $Clone rev-parse $Rev).Trim()
if (-not (Test-Path (Join-Path $Worktree '.git'))) {
    $prevEap = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    git -C $Clone worktree add --detach $Worktree $head 2>&1 | Out-Null
    $ErrorActionPreference = $prevEap
}
else {
    $prevEap = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    git -C $Worktree restore . 2>&1 | Out-Null
    git -C $Worktree checkout --detach $head 2>&1 | Out-Null
    $ErrorActionPreference = $prevEap
}
$wtHead = (git -C $Worktree rev-parse HEAD).Trim()
if ($wtHead -ne $head) { throw "worktree HEAD $wtHead != $head" }
$porcelain = git -C $Worktree status --porcelain | Where-Object { $_ -notmatch 'bin/Debug/OsEngine\.(dll|exe|pdb|config)$' -and $_ -notmatch '_wpftmp\.csproj$' }
if ($porcelain) { throw "worktree dirty (non-build artifacts):`n$porcelain" }
Log "HEAD=$wtHead porcelain=clean (tracked bin\Debug OsEngine binaries excepted - build rewrites them)"

Log "== 2. OsEngine build (no-incremental, nodeReuse off) =="
$proj = Join-Path $Worktree 'project\OsEngine\OsEngine.csproj'
dotnet build $proj -c Debug --no-incremental -p:UseSharedCompilation=false --nodeReuse:false -v m 2>&1 | ForEach-Object { Log "[build] $_" }
if ($LASTEXITCODE -ne 0) { throw "engine build RC=$LASTEXITCODE" }
$engineBin = Join-Path $Worktree 'project\OsEngine\bin\Debug'
$built = Join-Path $engineBin 'OsEngine.dll'

Log "== 3. freshness gate: built dll must differ from the tracked vendor blob =="
$blobFile = Join-Path $env:TEMP 'b0796g2-vendor.dll'
git -C $Clone cat-file -e ("{0}:project/OsEngine/bin/Debug/OsEngine.dll" -f $head) 2>$null
if ($LASTEXITCODE -eq 0) {
    cmd /c "git -C `"$Clone`" cat-file blob $head`:project/OsEngine/bin/Debug/OsEngine.dll > `"$blobFile`""
    if ($LASTEXITCODE -eq 0) {
        $builtHash = (Get-FileHash $built -Algorithm SHA256).Hash
        $blobHash = (Get-FileHash $blobFile -Algorithm SHA256).Hash
        Log "BUILT_SHA256=$($builtHash.ToLower())"
        Log "VENDOR_SHA256=$($blobHash.ToLower())"
        if ($builtHash -eq $blobHash) { throw "vendor-gate: built dll == vendor blob - stale build" }
    } else {
        Log "vendor-gate: blob extract failed (untracked/locked) - fall back to fresh-build proof"
    }
} else {
    Log "vendor-gate: OsEngine.dll not tracked at HEAD - skipped (fresh build proves freshness)"
}
$builtHash = (Get-FileHash $built -Algorithm SHA256).Hash

Log "== 4. build harness against pinned dll =="
dotnet build (Join-Path $HarnessDir 'Bug0796G2.csproj') -p:OsEngineDll=$built --no-incremental -p:UseSharedCompilation=false --nodeReuse:false -v m 2>&1 | ForEach-Object { Log "[harness] $_" }
if ($LASTEXITCODE -ne 0) { throw "harness build RC=$LASTEXITCODE" }
$harnessBin = Join-Path $HarnessDir 'bin\Debug\net10.0-windows'
robocopy $engineBin $harnessBin /NDL /NJH /NJS /XF Bug0796G2.* OsEngine.* | Out-Null
if ($LASTEXITCODE -gt 7) { throw "deps seed robocopy RC=$LASTEXITCODE" }
$hb = Join-Path $harnessBin 'OsEngine.dll'
$hbHash = (Get-FileHash $hb -Algorithm SHA256).Hash
if ($hbHash -ne $builtHash) {
    robocopy $engineBin $harnessBin 'OsEngine.*' /NDL /NJH /NJS | Out-Null
    if ($LASTEXITCODE -gt 7) { throw "overlay robocopy RC=$LASTEXITCODE" }
    $hbHash = (Get-FileHash $hb -Algorithm SHA256).Hash
    if ($hbHash -ne $builtHash) { throw "sha-gate: harness OsEngine.dll ($hbHash) != built ($builtHash)" }
}
Log "HARNESS_OSENGINE_SHA256=$($hbHash.ToLower()) gate=ok"

Log "== 5. run cases =="
$exe = Join-Path $harnessBin 'Bug0796G2.exe'
$phaseFails = 0
foreach ($case in ($Cases -split ',')) {
    Push-Location $harnessBin
    try {
        $outLines = & $exe '--unit' $case '--expect' $Expect 2>&1
        $rc = $LASTEXITCODE
    } finally { Pop-Location }
    foreach ($ol in $outLines) { Log ([string]$ol) }
    Log "CASE=$case EXIT=$rc"
    if ($rc -ne 0) { $phaseFails++ }
}
Log "PHASE_FAILS=$phaseFails"
Log "PHASE_EXIT=$(if ($phaseFails -eq 0) { 0 } else { 1 })"
Log "OUT_LOG=$OutLog"
if ($phaseFails -eq 0) { exit 0 } else { exit 1 }
