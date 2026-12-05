# bug-0882 - RED-pinning script for axis-bounds overflow units (canon: run-red-0927.ps1).
# Local file, never goes to PR. ASCII-only on purpose (PS 5.1 + -File without BOM).
# Worktree slot wt-bug-0882-fix holds branch fix/bug-0882 (tests-only commits on top of base);
# the engine-gate below proves project/ equals the RED base 35a89cd regardless of test commits.
# RED runs against the immutable dll copy under .\redpin (frozen on first run, sha-gated
# against every rebuild and against the harness app dir).
# usage:
#   RED:   powershell -File run-red-0882.ps1                          # mode red, engine == base, pin-gated
#   GREEN (PR form): powershell -File run-red-0882.ps1 -Mode green -Branch fix/bug-0882 `
#            -Worktree <wt-bug-0882-fix> -PrBase origin/master
param(
    [string]$Clone = 'C:\Users\Worker\source\repos\nmg\NMG.App\bin\Debug\Deploy\dcc52e861654429a967857c25969a179\App\OsEngine',
    [string]$Revision = '35a89cdccbb2a22e6d5ec05e7c553fac1204868c',
    [string]$Worktree = 'C:\Users\Worker\source\repos\nmg\NMG.App\bin\Debug\Deploy\dcc52e861654429a967857c25969a179\App\Fixer\Artifacts\Worktrees\wt-bug-0882-fix',
    [string]$Mode = 'red',
    [string]$Branch = 'fix/bug-0882',
    [string]$PrBase = 'origin/master',
    [switch]$SkipEngineBuild,
    [switch]$SkipBaseDiff,
    [string]$PinnedDll = '',
    [string]$ExpectDllSha = '',
    [string]$ExpectHead = '',
    [string]$OutLog = ''
)
$ErrorActionPreference = 'Stop'
if ($Mode -ne 'red' -and $Mode -ne 'green') { throw "Mode must be red or green" }
$prefix = if ($Mode -eq 'red') { 'red' } else { 'green' }
if (-not $OutLog) { $OutLog = Join-Path $PSScriptRoot ($prefix + '-b0882-units-' + (Get-Date -Format 'yyyyMMdd-HHmm') + '.txt') }

function Log([string]$line) {
    Write-Host $line
    [IO.File]::AppendAllText($OutLog, $line + [Environment]::NewLine, [Text.Encoding]::ASCII)
}

# True when both files share size and differ only inside the per-compile stamp slots of this
# exact PE layout: PE TimeDateStamp, MVID heap entry, debug-directory TimeDateStamp,
# CodeView GUID and the embedded PDB signature. Everything else must be byte-identical.
function Test-StampTolerantEqual([string]$PathA, [string]$PathB) {
    if ((Get-Item $PathA).Length -ne (Get-Item $PathB).Length) { return $false }
    $a = [IO.File]::ReadAllBytes($PathA)
    $b = [IO.File]::ReadAllBytes($PathB)
    $stampRanges = @(@(136, 139), @(10937908, 10937923), @(12577404, 12577407), @(12577488, 12577503), @(12577692, 12577723))
    $blockSize = 4096
    for ($off = 0; $off -lt $a.Length; $off += $blockSize) {
        $len = [Math]::Min($blockSize, $a.Length - $off)
        $same = $true
        for ($i = 0; $i -lt $len; $i++) {
            if ($a[$off + $i] -ne $b[$off + $i]) { $same = $false; break }
        }
        if ($same) { continue }
        # a differing block is tolerated only if every differing byte in it sits in a stamp slot
        for ($i = 0; $i -lt $len; $i++) {
            if ($a[$off + $i] -eq $b[$off + $i]) { continue }
            $idx = $off + $i
            $inStamp = $false
            foreach ($r in $stampRanges) {
                if ($idx -ge $r[0] -and $idx -le $r[1]) { $inStamp = $true; break }
            }
            if (-not $inStamp) { return $false }
        }
    }
    return $true
}

Log "== bug-0882 axis-bounds units | mode=$Mode revision=$Revision =="

Log "== 1. worktree @ fix/bug-0882, engine code must equal $Revision =="
if (-not (Test-Path (Join-Path $Worktree '.git'))) { throw "worktree missing: $Worktree (create with: git worktree add -b fix/bug-0882 <path> $Revision)" }
$prevEap = $ErrorActionPreference
$ErrorActionPreference = 'Continue'
git -C $Worktree restore . 2>&1 | Out-Null
$ErrorActionPreference = $prevEap
$wtBranch = (git -C $Worktree rev-parse --abbrev-ref HEAD).Trim()
if ($wtBranch -ne $Branch) { throw "worktree branch $wtBranch != $Branch" }
if ($ExpectHead) {
    $headNow = (git -C $Worktree rev-parse HEAD).Trim()
    if ($headNow -ne $ExpectHead) { throw "ExpectHead gate: HEAD $headNow != expected $ExpectHead" }
    Log "ExpectHead gate=ok HEAD=$headNow"
}
if ($Mode -eq 'red' -and -not $SkipBaseDiff) {
    $engDiff = git -C $Worktree diff --name-only $Revision -- project/
    if ($LASTEXITCODE -ne 0) { throw "engine-gate diff failed RC=$LASTEXITCODE" }
    $engUntracked = git -C $Worktree ls-files --others --exclude-standard -- project/ | Where-Object { $_ -notmatch '^(project/OsEngine/(bin|obj)/|project/.*\.dll$)' -and $_ -notmatch '/(bin|obj)/' }
    if ($engDiff) { throw "engine-gate: project/ differs from RED base:`n$engDiff" }
    if ($engUntracked) { throw "engine-gate: untracked sources under project/:`n$engUntracked" }
} elseif ($Mode -eq 'red') {
    # after prod commits land on the branch the red run is pinned by redpin bytes, not by a base diff of project/
    Log 'engine-gate: base-diff skipped (SkipBaseDiff); redpin sha-gate is the truth'
} else {
    # PR-form gate: exactly the four declared files of the 0882 PR, none outside.
    # TestStands/bug-0882 harness files ride test-commits on the branch and are not PR content (PR goes from prod-only fix/bug-0882-pr).
    $files = @(git -C $Worktree diff --name-only ($PrBase + '...HEAD') | Where-Object { $_ -notmatch '^TestStands/bug-0882/' })
    $expect = @('project/OsEngine/Charts/ClusterChart/ChartClusterPainter.cs', 'project/OsEngine/Journal/JournalUi.xaml.cs', 'project/OsEngine/OsOptimizer/OptimizerReportUi.xaml.cs', 'project/OsEngine/OsOptimizer/OptimizerUi.xaml.cs')
    $extra = @($files | Where-Object { $expect -notcontains $_ })
    $missing = @($expect | Where-Object { $files -notcontains $_ })
    if ($extra.Count -ne 0 -or $missing.Count -ne 0) { throw "PR-form gate: files $(($files) -join ', ')" }
    Log "PR_DIFF_STAT: 4 files as declared in the TZ"
}
Log "engine-gate=ok branch=$wtBranch HEAD=$((git -C $Worktree rev-parse HEAD).Trim()) base=$Revision"

$redDllPath = Join-Path (Join-Path $PSScriptRoot 'redpin') 'OsEngine.dll'
$engineBin = Join-Path $Worktree 'project\OsEngine\bin\Debug'
if ($PinnedDll) {
    # discrimination run: harness builds against one supplied immutable dll; no engine build, no pin writes
    Log "== 2-4 skipped: supplied immutable dll (discrimination run) =="
    if (-not (Test-Path $PinnedDll)) { throw "PinnedDll missing: $PinnedDll" }
    $builtHash = (Get-FileHash $PinnedDll -Algorithm SHA256).Hash
    Log "SUPPLIED_DLL_SHA256=$($builtHash.ToLower())"
    if ($ExpectDllSha -and ($builtHash.ToLower() -ne $ExpectDllSha.ToLower())) { throw "ExpectDllSha gate: supplied $builtHash != $ExpectDllSha" }
    if ($ExpectDllSha) { Log "ExpectDllSha gate=ok" }
    $pinnedDll = (Resolve-Path $PinnedDll).Path
    $noPinWrite = $true
} elseif ($SkipEngineBuild) {
    # deterministic engine build is per-HEAD state-dependent; the frozen pin is the truth
    Log "== 2-4 skipped: existing immutable $Mode pin used (SkipEngineBuild) =="
    $pinDll = if ($Mode -eq 'red') { $redDllPath } else { Join-Path (Join-Path $PSScriptRoot 'greenpin') 'OsEngine.dll' }
    if (-not (Test-Path $pinDll)) { throw "skip-build: ${Mode}pin missing" }
    $builtHash = (Get-FileHash $pinDll -Algorithm SHA256).Hash
    Log "PIN_SHA256=$($builtHash.ToLower())"
    $pinTxt0 = Join-Path $PSScriptRoot ($prefix.ToUpper() + '-PIN.txt')
    if ((Test-Path $pinTxt0) -and ((Get-Content $pinTxt0 -First 1).Trim() -ne $builtHash.ToLower())) { throw "skip-build: $prefix PIN.txt != pin file" }
    Log "${prefix.ToUpper()}_SHA256=$($builtHash.ToLower()) gate=ok (sha matches $prefix-PIN.txt)"
    $pinnedDll = $pinDll
    $noPinWrite = $true
} else {
Log "== 2. OsEngine build (clean obj, no-incremental, nodeReuse off; VCS revision stripped for commit-independent pin) =="
$proj = Join-Path $Worktree 'project\OsEngine\OsEngine.csproj'
$engineBin = Join-Path $Worktree 'project\OsEngine\bin\Debug'
$built = Join-Path $engineBin 'OsEngine.dll'
if (Test-Path $built) { Remove-Item $built -Force }
# stale generated AssemblyInfo in obj (e.g. one with an embedded VCS revision) leaks into wpftmp builds; obj is untracked
Get-ChildItem (Join-Path $Worktree 'project\OsEngine') -Filter '*_wpftmp.csproj' -File -ErrorAction SilentlyContinue | Remove-Item -Force
Remove-Item (Join-Path $Worktree 'project\OsEngine\obj') -Recurse -Force -ErrorAction SilentlyContinue
dotnet build $proj -c Debug --no-incremental -p:UseSharedCompilation=false --nodeReuse:false -p:IncludeSourceRevisionInInformationalVersion=false -v m 2>&1 | ForEach-Object { Log "[build] $_" }
if ($LASTEXITCODE -ne 0) { throw "engine build RC=$LASTEXITCODE" }
if (-not (Test-Path $built)) { throw "built dll absent" }
$builtSize = (Get-Item $built).Length
$builtHash = (Get-FileHash $built -Algorithm SHA256).Hash
Log "BUILT_SHA256=$($builtHash.ToLower())"
Log "PIN_DLL_SIZE=$builtSize"

Log "== 3. vendor-gate: built dll != base-blob dll =="
$blobFile = Join-Path $env:TEMP 'b0882-vendor.dll'
cmd /c "git -C `"$Worktree`" cat-file blob $Revision`:project/OsEngine/bin/Debug/OsEngine.dll > `"$blobFile`""
if ($LASTEXITCODE -ne 0) { throw "vendor blob extract RC=$LASTEXITCODE" }
$blobHash = (Get-FileHash $blobFile -Algorithm SHA256).Hash
Log "VENDOR_SHA256=$($blobHash.ToLower())"
if ($builtHash -eq $blobHash) { throw "vendor-gate: built dll == vendor blob - stale build" }

Log "== 4. immutable RED pin (frozen copy outside engine slots) =="
$pinnedDll = $built
if ($Mode -eq 'red') {
    $redDir = Join-Path $PSScriptRoot 'redpin'
    $redDll = Join-Path $redDir 'OsEngine.dll'
    if (-not (Test-Path $redDll)) {
        New-Item -ItemType Directory -Force -Path $redDir | Out-Null
        Copy-Item $built $redDll
        $info = @(
            "bug-0882 RED pin, built from $Revision (branch fix/bug-0882 @ origin/master tip)",
            'built with -p:IncludeSourceRevisionInInformationalVersion=false: same bytes rebuild from any commit on the branch',
            "OsEngine.dll sha256=$($builtHash.ToLower())",
            "built with --no-incremental in wt-bug-0882-fix, vendor-gate passed (blob $($blobHash.ToLower()))",
            ("created " + (Get-Date -Format 'yyyy-MM-dd HH:mm')),
            'run-red-0882.ps1: rebuild sha must equal this pin; harness runs against this file only'
        )
        [IO.File]::WriteAllLines((Join-Path $redDir 'redpin-info.txt'), $info, [Text.Encoding]::ASCII)
        Log "REDPIN_FROZEN=$redDll"
    } else {
        $redHash = (Get-FileHash $redDll -Algorithm SHA256).Hash
        Log "REDPIN_SHA256=$($redHash.ToLower())"
        if ($redHash -ne $builtHash) { throw "redpin-gate: rebuild $builtHash != immutable redpin $redHash" }
        # the harness rebuilds the engine from HEAD; VCS revision in the version string would break byte-equality across commits
        $revShort = $Revision.Substring(0, 7)
        $dllText = [Text.Encoding]::GetEncoding('ISO-8859-1').GetString([IO.File]::ReadAllBytes($redDll))
        if ($dllText.IndexOf($revShort, [StringComparison]::Ordinal) -ge 0) {
            throw "redpin-gate: pinned dll embeds source revision $revShort"
        }
        Log 'redpin-gate: no VCS revision metadata in pinned dll'
        $pinTxt = Join-Path $PSScriptRoot 'RED-PIN.txt'
        if ((Test-Path $pinTxt) -and ((Get-Content $pinTxt -First 1).Trim() -ne $builtHash.ToLower())) { throw "redpin-gate: RED-PIN.txt != rebuild sha" }
        Log "redpin-gate=ok (rebuild reproduces the pinned bytes)"
    }
    $pinnedDll = $redDll
} else {
    # same bytes rebuild from any test-only commit on the branch (project/ is unchanged by them)
    $greenDir = Join-Path $PSScriptRoot 'greenpin'
    $greenDll = Join-Path $greenDir 'OsEngine.dll'
    $greenTxt = Join-Path $PSScriptRoot 'GREEN-PIN.txt'
    if (-not (Test-Path $greenDll)) {
        if ((Test-Path $greenTxt) -and ((Get-Content $greenTxt -First 1).Trim() -ne $builtHash.ToLower())) { throw "greenpin freeze: GREEN-PIN.txt pre-pins $($builtHash.ToLower())" }
        New-Item -ItemType Directory -Force -Path $greenDir | Out-Null
        Copy-Item $built $greenDll
        $ginfo = @(
            "bug-0882 GREEN pin, built from fix/bug-0882 (prod tip c5ae82a2b content) on $((Get-Date -Format 'yyyy-MM-dd HH:mm'))",
            'OsEngine.dll sha256=' + $builtHash.ToLower(),
            'vendor-gate passed (blob ' + $blobHash.ToLower() + ')',
            'per-build greenpin-gate: each rebuild sha must equal this pin'
        )
        [IO.File]::WriteAllLines((Join-Path $greenDir 'greenpin-info.txt'), $ginfo, [Text.Encoding]::ASCII)
        Log "GREENPIN_FROZEN=$greenDll"
    } else {
        $greenHash = (Get-FileHash $greenDll -Algorithm SHA256).Hash
        Log "GREENPIN_SHA256=$($greenHash.ToLower())"
        if ($greenHash -ne $builtHash) {
            # environment eras can shift per-compile stamp fields only; anything beyond them must match
            if (-not (Test-StampTolerantEqual $greenDll $built)) { throw "greenpin-gate: rebuild $builtHash != immutable greenpin $greenHash (diff outside stamp slots)" }
            if ((Test-Path $greenTxt) -and ((Get-Content $greenTxt -First 1).Trim() -ne $greenHash.ToLower())) { throw "greenpin-gate: GREEN-PIN.txt != pin file" }
            Log "greenpin-gate=ok stamp-tolerant (diff vs pin only in PE TimeDateStamp/MVID/debug stamp/PDB id slots; harness runs on the pinned bytes)"
        } else {
            if ((Test-Path $greenTxt) -and ((Get-Content $greenTxt -First 1).Trim() -ne $builtHash.ToLower())) { throw "greenpin-gate: GREEN-PIN.txt != rebuild sha" }
            Log "greenpin-gate=ok (rebuild reproduces the pinned bytes)"
        }
    }
    $pinnedDll = $greenDll
}
}

Log "== 5. build harness against pinned dll =="
dotnet build (Join-Path $PSScriptRoot 'Bug0882RedUnits.csproj') -p:OsEngineDll=$pinnedDll --no-incremental -p:UseSharedCompilation=false --nodeReuse:false -v m 2>&1 | ForEach-Object { Log "[harness] $_" }
if ($LASTEXITCODE -ne 0) { throw "harness build RC=$LASTEXITCODE" }
$harnessBin = Join-Path $PSScriptRoot 'bin\Debug\net10.0-windows'
robocopy $engineBin $harnessBin /NDL /NJH /NJS /XF Bug0882RedUnits.* OsEngine.* System.Windows.Forms.DataVisualization.* | Out-Null
if ($LASTEXITCODE -gt 7) { throw "deps seed robocopy RC=$LASTEXITCODE" }
Copy-Item $pinnedDll (Join-Path $harnessBin 'OsEngine.dll') -Force
$hb = Join-Path $harnessBin 'OsEngine.dll'
$hbHash = (Get-FileHash $hb -Algorithm SHA256).Hash
$pinRef = (Get-FileHash $pinnedDll -Algorithm SHA256).Hash
if ($hbHash -ne $pinRef) { throw "sha-gate: harness OsEngine.dll ($hbHash) != pinned ($pinRef)" }
Log "HARNESS_OSENGINE_SHA256=$($hbHash.ToLower()) gate=ok"

Log "== 6. run ($Mode) =="
$exe = Join-Path $harnessBin 'Bug0882RedUnits.exe'
Push-Location $harnessBin
try {
    $outLines = & $exe $Mode 2>&1
    $rc = $LASTEXITCODE
} finally { Pop-Location }
foreach ($ol in $outLines) { Log ([string]$ol) }
Log "PHASE_EXIT=$rc"

$pinFile = Join-Path $PSScriptRoot ($prefix.ToUpper() + '-PIN.txt')
if ($noPinWrite -or $Mode -eq 'green') {
    # pins are frozen identities (green era-shifts stamps); only the missing-pin freeze path can write them
    Log "PIN_FILE=$pinFile untouched (pins are rewritten only by the freeze path of a missing pin)"
} else {
[IO.File]::WriteAllText($pinFile, $builtHash.ToLower() + [Environment]::NewLine, [Text.Encoding]::ASCII)
Log "PIN_FILE=$pinFile"
}
Log "OUT_LOG=$OutLog"
exit $rc
