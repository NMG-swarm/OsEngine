# bug-0932 - RED-pinning runner for TesterServer.ReadFile silent-catch units.
# Canon: run-red-0895/0933 pipeline. This copy lives inside the repo at TestStands/bug-0932
# and builds IN PLACE in the current checkout; it never switches branches. The caller checks
# out the leg revision first and pins it via -ExpectHead (fail-closed).
# ASCII-only on purpose (PS 5.1 + -File without BOM).
# usage:
#   RED:   git checkout <base 35a89cd>; powershell -File run-red-0932.ps1
#   GREEN: git checkout fix/bug-0932 (with fix commit);
#          powershell -File run-red-0932.ps1 -Mode green -ExpectHead <fix-sha>
# Gates: HEAD == ExpectHead; built dll != tracked vendor blob (fresh build); harness host
# OsEngine.dll sha == built dll sha; two runs byte-identical stdout (MATRIX_SHA256 equality).
# Exit: matrix exit code (0 GREEN, 1 FAILS incl. expected RED), 2 determinism break,
#       PS termination (exit 1 with FATAL logged, no PHASE_EXIT line) on build/gate errors.
param(
    [string]$Mode = 'red',
    [string]$Revision = '35a89cdccbb2a22e6d5ec05e7c553fac1204868c',
    [string]$ExpectHead = '35a89cdccbb2a22e6d5ec05e7c553fac1204868c',
    [string]$PinDir = '',
    [string]$OutLog = ''
)
$ErrorActionPreference = 'Stop'
if ($Mode -ne 'red' -and $Mode -ne 'green') { throw "Mode must be red or green" }
$prefix = if ($Mode -eq 'red') { 'red' } else { 'green' }
if (-not $OutLog) { $OutLog = Join-Path $PSScriptRoot ($prefix + '-b0932-units-' + (Get-Date -Format 'yyyyMMdd-HHmm') + '.txt') }
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path

function Log([string]$line) {
    Write-Host $line
    [IO.File]::AppendAllText($OutLog, $line + [Environment]::NewLine, [Text.Encoding]::ASCII)
}

Log "== bug-0932 tester-depth-reject units | mode=$Mode revision=$Revision =="

Log "== 1. checkout gate (in-place, no switch) =="
$want = (git -C $repoRoot rev-parse $Revision).Trim()
$expect = (git -C $repoRoot rev-parse $ExpectHead).Trim()
if ($want -ne $expect) { throw "Revision $Revision and ExpectHead $ExpectHead differ" }
$head = (git -C $repoRoot rev-parse HEAD).Trim()
if ($head -ne $want) { throw "HEAD $head != expected $want - checkout the leg revision first" }
$dirtyRaw = git -C $repoRoot status --porcelain -- project/OsEngine ":(exclude)project/OsEngine/bin"
$dirty = ($dirtyRaw | Out-String).Trim()
if ($dirty -ne '') { throw "engine sources are dirty:`n$dirty" }
Log "HEAD=$head"

Log "== 2. OsEngine build (no-incremental, nodeReuse off) =="
$proj = Join-Path $repoRoot 'project\OsEngine\OsEngine.csproj'
dotnet build $proj -c Debug --no-incremental -p:UseSharedCompilation=false --nodeReuse:false -v m 2>&1 | ForEach-Object { Log "[build] $_" }
if ($LASTEXITCODE -ne 0) { throw "engine build RC=$LASTEXITCODE" }
$engineBin = Join-Path $repoRoot 'project\OsEngine\bin\Debug'
$built = Join-Path $engineBin 'OsEngine.dll'
$builtSize = (Get-Item $built).Length

Log "== 3. vendor-gate: built dll != HEAD-blob dll =="
$blobFile = Join-Path $env:TEMP 'b0932-vendor.dll'
git -C $repoRoot cat-file -e ("{0}:project/OsEngine/bin/Debug/OsEngine.dll" -f $head) 2>$null
if ($LASTEXITCODE -eq 0) {
    cmd /c "git -C `"$repoRoot`" cat-file blob $head`:project/OsEngine/bin/Debug/OsEngine.dll > `"$blobFile`""
    if ($LASTEXITCODE -ne 0) { throw "vendor blob extract RC=$LASTEXITCODE" }
    $builtHash = (Get-FileHash $built -Algorithm SHA256).Hash
    $blobHash = (Get-FileHash $blobFile -Algorithm SHA256).Hash
    Log "BUILT_SHA256=$($builtHash.ToLower())"
    Log "VENDOR_SHA256=$($blobHash.ToLower())"
    if ($builtHash -eq $blobHash) { throw "vendor-gate: built dll == vendor blob - stale build" }
} else {
    $builtHash = (Get-FileHash $built -Algorithm SHA256).Hash
    Log "BUILT_SHA256=$($builtHash.ToLower())"
    Log "vendor-gate: OsEngine.dll not tracked at HEAD - gate skipped (fresh build proves freshness)"
}
Log "PIN_DLL_SHA256=$($builtHash.ToLower())"
Log "PIN_DLL_SIZE=$builtSize"

Log "== 4. immutable pin copy + PIN file =="
$pinDirEff = if ($PinDir) { $PinDir } else { $PSScriptRoot }
if (-not (Test-Path $pinDirEff)) { New-Item -ItemType Directory -Force -Path $pinDirEff | Out-Null }
$pinDll = Join-Path $pinDirEff ("{0}-OsEngine-{1}.dll" -f $prefix.ToUpper(), $head.Substring(0, 9))
if (Test-Path $pinDll) {
    $pinnedHash = (Get-FileHash $pinDll -Algorithm SHA256).Hash
    if ($pinnedHash -ne $builtHash) { throw "immutable copy $pinDll differs from fresh build - do not overwrite a pin" }
    Log "PIN_COPY=$pinDll exists-and-matches"
} else {
    Copy-Item $built $pinDll
    $copyHash = (Get-FileHash $pinDll -Algorithm SHA256).Hash
    if ($copyHash -ne $builtHash) { throw "immutable copy hash mismatch right after copy" }
    Log "PIN_COPY=$pinDll created"
}
$pinFile = Join-Path $PSScriptRoot ($prefix.ToUpper() + '-PIN.txt')
[IO.File]::WriteAllText($pinFile, $builtHash.ToLower() + [Environment]::NewLine, [Text.Encoding]::ASCII)
Log "PIN_FILE=$pinFile"

Log "== 5. build harness against pinned engine sourceset =="
dotnet build (Join-Path $PSScriptRoot 'Bug0932TesterDepthRejectUnits.csproj') -p:EngineProject=$proj --no-incremental -p:UseSharedCompilation=false --nodeReuse:false -v m 2>&1 | ForEach-Object { Log "[harness] $_" }
if ($LASTEXITCODE -ne 0) { throw "harness build RC=$LASTEXITCODE" }
$harnessBin = Join-Path $PSScriptRoot 'bin\Debug\net10.0-windows'
robocopy $engineBin $harnessBin /NDL /NJH /NJS /XF Bug0932TesterDepthRejectUnits.* OsEngine.* | Out-Null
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

Log "== 6. deterministic runs x2 ($Mode) =="
$exe = Join-Path $harnessBin 'Bug0932TesterDepthRejectUnits.exe'
$sha256 = [Security.Cryptography.SHA256]::Create()
$runTexts = @()
$rcs = @()
for ($run = 1; $run -le 2; $run++) {
    Push-Location $harnessBin
    try {
        $outLines = & $exe $prefix.ToUpper() 2>&1
        $rc = $LASTEXITCODE
    } finally { Pop-Location }
    $text = ($outLines -join "`n")
    $matrixSha = [BitConverter]::ToString($sha256.ComputeHash([Text.Encoding]::UTF8.GetBytes($text + "`n"))).Replace("-", "").ToLowerInvariant()
    Log "RUN=$run PHASE_EXIT=$rc MATRIX_SHA256=$matrixSha"
    foreach ($ol in $outLines) { Log ("[run$run] " + [string]$ol) }
    $runTexts += $text
    $rcs += $rc
}
if ($runTexts[0] -ne $runTexts[1] -or $rcs[0] -ne $rcs[1]) {
    Log "MATRIX_DETERMINISTIC=0 - run stdout differs, exit 2"
    Log "OUT_LOG=$OutLog"
    exit 2
}
Log "MATRIX_DETERMINISTIC=1"
if ($rcs[0] -ne $rcs[1]) { Log "RUN_RC_MISMATCH"; Log "OUT_LOG=$OutLog"; exit 2 }

Log "PHASE_EXIT=$($rcs[0])"

Log "== 7. restore tracked bin store =="
$binDirtyRaw = git -C $repoRoot status --porcelain -- project/OsEngine/bin
if (($binDirtyRaw | Out-String).Trim() -ne '') {
    git -C $repoRoot restore -- project/OsEngine/bin
    Log "BIN_STORE_RESTORED"
} else {
    Log "BIN_STORE_CLEAN"
}

Log "OUT_LOG=$OutLog"
exit $rcs[0]
