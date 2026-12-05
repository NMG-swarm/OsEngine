# bug-0913 - RED-pinning script for OsData Tick/MarketDepth tail-gate units (canon: run-red-0905.ps1).
# Local file, never goes to PR. ASCII-only on purpose (PS 5.1 + -File without BOM).
# Worktree slot wt-bug-0913-tests under Artifacts\Worktrees holds branch fix/bug-0921; the
# engine-gate below proves project/ equals the RED base 3a0090d75 regardless of test commits.
# usage:
#   RED:   powershell -File run-red-0921.ps1                                        # mode red, engine == base
#   GREEN: powershell -File run-red-0921.ps1 -Revision fix/bug-0921 -Mode green    # only after the fix commit
param(
    [string]$Clone = 'C:\Users\Worker\source\repos\nmg\NMG.App\bin\Debug\Deploy\dcc52e861654429a967857c25969a179\App\OsEngine',
    [string]$Revision = '3a0090d755d42001702a37867c45cb951e5c3667',
    [string]$Worktree = 'C:\Users\Worker\source\repos\nmg\NMG.App\bin\Debug\Deploy\dcc52e861654429a967857c25969a179\App\Fixer\Artifacts\Worktrees\wt-bug-0913-tests',
    [string]$Mode = 'red',
    [string]$OutLog = ''
)
$ErrorActionPreference = 'Stop'
if ($Mode -ne 'red' -and $Mode -ne 'green') { throw "Mode must be red or green" }
$prefix = if ($Mode -eq 'red') { 'red' } else { 'green' }
if (-not $OutLog) { $OutLog = Join-Path $PSScriptRoot ($prefix + '-b0921-units-' + (Get-Date -Format 'yyyyMMdd-HHmm') + '.txt') }

function Log([string]$line) {
    Write-Host $line
    [IO.File]::AppendAllText($OutLog, $line + [Environment]::NewLine, [Text.Encoding]::ASCII)
}

Log "== bug-0913 tick-md-tail-gate units | mode=$Mode revision=$Revision =="

Log "== 1. worktree @ fix/bug-0921, engine code must equal $Revision =="
if (-not (Test-Path (Join-Path $Worktree '.git'))) { throw "worktree missing: $Worktree (create with: git worktree add -b fix/bug-0921 <path> $Revision)" }
$prevEap = $ErrorActionPreference
$ErrorActionPreference = 'Continue'
git -C $Worktree restore . 2>&1 | Out-Null
$ErrorActionPreference = $prevEap
$wtBranch = (git -C $Worktree rev-parse --abbrev-ref HEAD).Trim()
if ($wtBranch -ne 'fix/bug-0921') { throw "worktree branch $wtBranch != fix/bug-0921" }
$engDiff = git -C $Worktree diff --name-only $Revision -- project/
if ($LASTEXITCODE -ne 0) { throw "engine-gate diff failed RC=$LASTEXITCODE" }
$engUntracked = git -C $Worktree ls-files --others --exclude-standard -- project/ | Where-Object { $_ -notmatch '^(project/OsEngine/(bin|obj)/|project/.*\.dll$)' -and $_ -notmatch '/(bin|obj)/' }
if ($engDiff) { throw "engine-gate: project/ differs from RED base:`n$engDiff" }
if ($engUntracked) { throw "engine-gate: untracked sources under project/:`n$engUntracked" }
Log "engine-gate=ok branch=$wtBranch HEAD=$((git -C $Worktree rev-parse HEAD).Trim()) base=$Revision"

Log "== 2. OsEngine build (no-incremental, nodeReuse off) =="
$proj = Join-Path $Worktree 'project\OsEngine\OsEngine.csproj'
$engineBin = Join-Path $Worktree 'project\OsEngine\bin\Debug'
$built = Join-Path $engineBin 'OsEngine.dll'
if (Test-Path $built) { Remove-Item $built -Force }
dotnet build $proj -c Debug --no-incremental -p:UseSharedCompilation=false --nodeReuse:false -v m 2>&1 | ForEach-Object { Log "[build] $_" }
if ($LASTEXITCODE -ne 0) { throw "engine build RC=$LASTEXITCODE" }
if (-not (Test-Path $built)) { throw "built dll absent" }
$builtSize = (Get-Item $built).Length

Log "== 3. vendor-gate: built dll != HEAD-blob dll =="
$blobFile = Join-Path $env:TEMP 'b0913-vendor.dll'
cmd /c "git -C `"$Worktree`" cat-file blob $Revision`:project/OsEngine/bin/Debug/OsEngine.dll > `"$blobFile`""
if ($LASTEXITCODE -ne 0) { throw "vendor blob extract RC=$LASTEXITCODE" }
$builtHash = (Get-FileHash $built -Algorithm SHA256).Hash
$blobHash = (Get-FileHash $blobFile -Algorithm SHA256).Hash
Log "BUILT_SHA256=$($builtHash.ToLower())"
Log "VENDOR_SHA256=$($blobHash.ToLower())"
if ($builtHash -eq $blobHash) { throw "vendor-gate: built dll == vendor blob - stale build" }
Log "PIN_DLL_SHA256=$($builtHash.ToLower())"
Log "PIN_DLL_SIZE=$builtSize"

Log "== 4. build harness against pinned dll =="
dotnet build (Join-Path $PSScriptRoot 'Bug0921TickMdTailUnits.csproj') -p:OsEngineDll=$built --no-incremental -p:UseSharedCompilation=false --nodeReuse:false -v m 2>&1 | ForEach-Object { Log "[harness] $_" }
if ($LASTEXITCODE -ne 0) { throw "harness build RC=$LASTEXITCODE" }
$harnessBin = Join-Path $PSScriptRoot 'bin\Debug\net10.0-windows'
robocopy $engineBin $harnessBin /NDL /NJH /NJS /XF Bug0921TickMdTailUnits.* OsEngine.* | Out-Null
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

Log "== 5. run ($Mode) =="
$exe = Join-Path $harnessBin 'Bug0921TickMdTailUnits.exe'
Push-Location $harnessBin
try {
    $outLines = & $exe $Mode 2>&1
    $rc = $LASTEXITCODE
} finally { Pop-Location }
foreach ($ol in $outLines) { Log ([string]$ol) }
Log "PHASE_EXIT=$rc"

Log "== 6. compile gate Bug0921FieldsFlags (A13/A14/A15 + K member-absence) =="
$flagsProj = Join-Path $PSScriptRoot '..\bug-0921-flags\Bug0921FieldsFlags.csproj'
$flagsOut = dotnet build $flagsProj -p:OsEngineDll=$built --no-incremental -p:UseSharedCompilation=false --nodeReuse:false -v m 2>&1
$flagsRc = $LASTEXITCODE
$errLines = @($flagsOut | Select-String -Pattern 'error CS' | ForEach-Object { [string]$_ })
foreach ($el in $errLines) { Log "[flags] $el" }
$names = @('LastTailProbeDate','LastTailWarningDate','TailGiveUpWarned','LastProbeNullAt')
if ($Mode -eq 'red') {
    if ($flagsRc -eq 0) { throw "COMPILE-RED violated: flags project built on RED base" }
    $nonCs1061 = @($errLines | Where-Object { $_ -notmatch 'error CS1061' })
    $joined = $errLines -join ' '
    $namesOk = $true
    foreach ($n in $names) { if ($joined -notmatch $n) { $namesOk = $false; Log "flags-missing-name=$n" } }
    Log "COMPILE_RED=ok errors_cs1061=$(@($errLines | Where-Object { $_ -match 'error CS1061' }).Count) non_cs1061=$($nonCs1061.Count) NAMES_OK=$(if ($namesOk) {1} else {0})"
    if ($nonCs1061.Count -gt 0 -or -not $namesOk) { throw "compile-RED shape: expected CS1061-only for all four new members" }
} else {
    if ($flagsRc -ne 0) { throw "COMPILE-GREEN failed: flags project must build on the fixed dll" }
    Log "COMPILE_GREEN=ok"
    $flagsExe = Join-Path $PSScriptRoot '..\bug-0921-flags\bin\Debug\net10.0-windows\Bug0921FieldsFlags.exe'
    Push-Location (Split-Path $flagsExe)
    try {
        $fOut = & $flagsExe 2>&1
        $fRc = $LASTEXITCODE
    } finally { Pop-Location }
    foreach ($fl in $fOut) { Log "[flags-run] $fl" }
    Log "FLAGS_RUN_EXIT=$fRc"
    if ($fRc -ne 0) { throw "flags shape checks failed RC=$fRc" }
    if ($rc -eq 0 -and $fRc -ne 0) { $rc = $fRc }
}

$pinFile = Join-Path $PSScriptRoot ($prefix.ToUpper() + '-PIN.txt')
[IO.File]::WriteAllText($pinFile, $builtHash.ToLower() + [Environment]::NewLine, [Text.Encoding]::ASCII)
Log "PIN_FILE=$pinFile"
Log "OUT_LOG=$OutLog"
exit $rc
