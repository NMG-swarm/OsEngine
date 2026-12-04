# bug-0905 - RED-pinning script for OsData tail-completeness gate units (canon: run-red-0909.ps1).
# Local file, never goes to PR. ASCII-only on purpose (PS 5.1 + -File without BOM).
# Worktree slot wt-bug-0905-tests under Artifacts\Worktrees holds branch fix/bug-0905; the
# engine-gate below proves project/ equals the RED base 3a0090d75 regardless of test commits.
# usage:
#   RED:   powershell -File run-red-0905.ps1                                        # mode red, engine == base
#   GREEN: powershell -File run-red-0905.ps1 -Revision fix/bug-0905 -Mode green    # only after the fix commit
param(
    [string]$Clone = 'C:\Users\Worker\source\repos\nmg\NMG.App\bin\Debug\Deploy\dcc52e861654429a967857c25969a179\App\OsEngine',
    [string]$Revision = '3a0090d755d42001702a37867c45cb951e5c3667',
    [string]$Worktree = 'C:\Users\Worker\source\repos\nmg\NMG.App\bin\Debug\Deploy\dcc52e861654429a967857c25969a179\App\Fixer\Artifacts\Worktrees\wt-bug-0905-tests',
    [string]$Mode = 'red',
    [string]$OutLog = ''
)
$ErrorActionPreference = 'Stop'
if ($Mode -ne 'red' -and $Mode -ne 'green') { throw "Mode must be red or green" }
$prefix = if ($Mode -eq 'red') { 'red' } else { 'green' }
if (-not $OutLog) { $OutLog = Join-Path $PSScriptRoot ($prefix + '-b0905-units-' + (Get-Date -Format 'yyyyMMdd-HHmm') + '.txt') }

function Log([string]$line) {
    Write-Host $line
    [IO.File]::AppendAllText($OutLog, $line + [Environment]::NewLine, [Text.Encoding]::ASCII)
}

Log "== bug-0905 osdata-tail-gate units | mode=$Mode revision=$Revision =="

Log "== 1. worktree @ fix/bug-0905, engine code must equal $Revision =="
if (-not (Test-Path (Join-Path $Worktree '.git'))) { throw "worktree missing: $Worktree (create with: git worktree add -b fix/bug-0905 <path> $Revision)" }
$prevEap = $ErrorActionPreference
$ErrorActionPreference = 'Continue'
git -C $Worktree restore . 2>&1 | Out-Null
$ErrorActionPreference = $prevEap
$wtBranch = (git -C $Worktree rev-parse --abbrev-ref HEAD).Trim()
if ($wtBranch -ne 'fix/bug-0905') { throw "worktree branch $wtBranch != fix/bug-0905" }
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
$blobFile = Join-Path $env:TEMP 'b0905-vendor.dll'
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
dotnet build (Join-Path $PSScriptRoot 'Bug0905OsDataTailGateUnits.csproj') -p:OsEngineDll=$built --no-incremental -p:UseSharedCompilation=false --nodeReuse:false -v m 2>&1 | ForEach-Object { Log "[harness] $_" }
if ($LASTEXITCODE -ne 0) { throw "harness build RC=$LASTEXITCODE" }
$harnessBin = Join-Path $PSScriptRoot 'bin\Debug\net10.0-windows'
robocopy $engineBin $harnessBin /NDL /NJH /NJS /XF Bug0905OsDataTailGateUnits.* OsEngine.* | Out-Null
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
$exe = Join-Path $harnessBin 'Bug0905OsDataTailGateUnits.exe'
Push-Location $harnessBin
try {
    $outLines = & $exe $Mode 2>&1
    $rc = $LASTEXITCODE
} finally { Pop-Location }
foreach ($ol in $outLines) { Log ([string]$ol) }
Log "PHASE_EXIT=$rc"

$pinFile = Join-Path $PSScriptRoot ($prefix.ToUpper() + '-PIN.txt')
[IO.File]::WriteAllText($pinFile, $builtHash.ToLower() + [Environment]::NewLine, [Text.Encoding]::ASCII)
Log "PIN_FILE=$pinFile"
Log "OUT_LOG=$OutLog"
exit $rc
