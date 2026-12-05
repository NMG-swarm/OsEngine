# bug-0927 - RED-pinning script for AServer trades-trim units (canon: run-red-0921.ps1).
# Local file, never goes to PR. ASCII-only on purpose (PS 5.1 + -File without BOM).
# Worktree slot wt-bug-0927-tests under Artifacts\Worktrees holds branch fix/bug-0927; the
# engine-gate below proves project/ equals the RED base 3a0090d regardless of test commits.
# RED runs against the immutable dll copy under .\redpin (frozen on first run, sha-gated
# against every rebuild and against the harness app dir).
# usage:
#   RED:   powershell -File run-red-0927.ps1                                        # mode red, engine == base, pin-gated
#   GREEN (PR form): powershell -File run-red-0927.ps1 -Mode green -Branch fix/bug-0927-pr `
#            -Worktree <wt-bug-0927-green> -Revision <pr-base sha> -PrBase origin/master
param(
    [string]$Clone = 'C:\Users\Worker\source\repos\nmg\NMG.App\bin\Debug\Deploy\dcc52e861654429a967857c25969a179\App\OsEngine',
    [string]$Revision = '3a0090d755d42001702a37867c45cb951e5c3667',
    [string]$Worktree = 'C:\Users\Worker\source\repos\nmg\NMG.App\bin\Debug\Deploy\dcc52e861654429a967857c25969a179\App\Fixer\Artifacts\Worktrees\wt-bug-0927-tests',
    [string]$Mode = 'red',
    [string]$Branch = 'fix/bug-0927',
    [string]$PrBase = 'origin/master',
    [switch]$SkipEngineBuild,
    [string]$OutLog = ''
)
$ErrorActionPreference = 'Stop'
if ($Mode -ne 'red' -and $Mode -ne 'green') { throw "Mode must be red or green" }
$prefix = if ($Mode -eq 'red') { 'red' } else { 'green' }
if (-not $OutLog) { $OutLog = Join-Path $PSScriptRoot ($prefix + '-b0927-units-' + (Get-Date -Format 'yyyyMMdd-HHmm') + '.txt') }

function Log([string]$line) {
    Write-Host $line
    [IO.File]::AppendAllText($OutLog, $line + [Environment]::NewLine, [Text.Encoding]::ASCII)
}

Log "== bug-0927 trades-trim units | mode=$Mode revision=$Revision =="

Log "== 1. worktree @ fix/bug-0927, engine code must equal $Revision =="
if (-not (Test-Path (Join-Path $Worktree '.git'))) { throw "worktree missing: $Worktree (create with: git worktree add -b fix/bug-0927 <path> $Revision)" }
$prevEap = $ErrorActionPreference
$ErrorActionPreference = 'Continue'
git -C $Worktree restore . 2>&1 | Out-Null
$ErrorActionPreference = $prevEap
$wtBranch = (git -C $Worktree rev-parse --abbrev-ref HEAD).Trim()
if ($wtBranch -ne $Branch) { throw "worktree branch $wtBranch != $Branch" }
if ($Mode -eq 'red') {
    $engDiff = git -C $Worktree diff --name-only $Revision -- project/
    if ($LASTEXITCODE -ne 0) { throw "engine-gate diff failed RC=$LASTEXITCODE" }
    $engUntracked = git -C $Worktree ls-files --others --exclude-standard -- project/ | Where-Object { $_ -notmatch '^(project/OsEngine/(bin|obj)/|project/.*\.dll$)' -and $_ -notmatch '/(bin|obj)/' }
    if ($engDiff) { throw "engine-gate: project/ differs from RED base:`n$engDiff" }
    if ($engUntracked) { throw "engine-gate: untracked sources under project/:`n$engUntracked" }
} else {
    # PR-form gate: exactly one file, one changed line vs the PR base, fixed line in place
    $files = @(git -C $Worktree diff --name-only ($PrBase + '...HEAD'))
    if ($files.Count -ne 1 -or $files[0] -ne 'project/OsEngine/Market/Servers/AServer.cs') { throw "PR-form gate: diff files: $($files -join ', ')" }
    $patch = git -C $Worktree diff --unified=0 ($PrBase + '...HEAD')
    $minus = @($patch | Where-Object { $_ -match '^-' -and $_ -notmatch '^--- ' })
    $plus = @($patch | Where-Object { $_ -match '^\+' -and $_ -notmatch '^\+\+\+ ' })
    if ($minus.Count -ne 1 -or $plus.Count -ne 1) { throw "PR-form gate: changed lines $($minus.Count)/$($plus.Count)" }
    Log "PR_DIFF_STAT: 1 file, 1 line ($($minus[0].Substring(0, [Math]::Min(40, $minus[0].Length))) -> $($plus[0].Substring(0, [Math]::Min(40, $plus[0].Length))))"
    if (-not ($plus[0] -match 'GetRange\(curTrades\.Count - 100, 100\)')) { throw "PR-form gate: plus line is not the fix" }
}
Log "engine-gate=ok branch=$wtBranch HEAD=$((git -C $Worktree rev-parse HEAD).Trim()) base=$Revision"

$redDllPath = Join-Path (Join-Path $PSScriptRoot 'redpin') 'OsEngine.dll'
$engineBin = Join-Path $Worktree 'project\OsEngine\bin\Debug'
if ($Mode -eq 'red' -and $SkipEngineBuild) {
    # deterministic engine build is per-HEAD state-dependent; the frozen pin (3a0090d base) is the truth
    Log "== 2-4 skipped: existing immutable RED pin used (SkipEngineBuild) =="
    if (-not (Test-Path $redDllPath)) { throw 'skip-build: redpin missing' }
    $builtHash = (Get-FileHash $redDllPath -Algorithm SHA256).Hash
    Log "PIN_SHA256=$($builtHash.ToLower())"
    $pinTxt0 = Join-Path $PSScriptRoot 'RED-PIN.txt'
    if ((Test-Path $pinTxt0) -and ((Get-Content $pinTxt0 -First 1).Trim() -ne $builtHash.ToLower())) { throw 'skip-build: RED-PIN.txt != redpin file' }
    Log "REDPIN_SHA256=$($builtHash.ToLower()) gate=ok (sha matches RED-PIN.txt)"
    $pinnedDll = $redDllPath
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
$blobFile = Join-Path $env:TEMP 'b0927-vendor.dll'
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
            "bug-0927 RED pin, built from $Revision (branch fix/bug-0927 @ origin/master tip)",
            'built with -p:IncludeSourceRevisionInInformationalVersion=false: same bytes rebuild from any commit on the branch',
            "OsEngine.dll sha256=$($builtHash.ToLower())",
            "built with --no-incremental in wt-bug-0927-tests, vendor-gate passed (blob $($blobHash.ToLower()))",
            ("created " + (Get-Date -Format 'yyyy-MM-dd HH:mm')),
            'run-red-0927.ps1: rebuild sha must equal this pin; harness runs against this file only'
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
}
}

Log "== 5. build harness against pinned dll =="
dotnet build (Join-Path $PSScriptRoot 'Bug0927TradeTrimUnits.csproj') -p:OsEngineDll=$pinnedDll --no-incremental -p:UseSharedCompilation=false --nodeReuse:false -v m 2>&1 | ForEach-Object { Log "[harness] $_" }
if ($LASTEXITCODE -ne 0) { throw "harness build RC=$LASTEXITCODE" }
$harnessBin = Join-Path $PSScriptRoot 'bin\Debug\net10.0-windows'
robocopy $engineBin $harnessBin /NDL /NJH /NJS /XF Bug0927TradeTrimUnits.* OsEngine.* | Out-Null
if ($LASTEXITCODE -gt 7) { throw "deps seed robocopy RC=$LASTEXITCODE" }
Copy-Item $pinnedDll (Join-Path $harnessBin 'OsEngine.dll') -Force
$hb = Join-Path $harnessBin 'OsEngine.dll'
$hbHash = (Get-FileHash $hb -Algorithm SHA256).Hash
$pinRef = (Get-FileHash $pinnedDll -Algorithm SHA256).Hash
if ($hbHash -ne $pinRef) { throw "sha-gate: harness OsEngine.dll ($hbHash) != pinned ($pinRef)" }
Log "HARNESS_OSENGINE_SHA256=$($hbHash.ToLower()) gate=ok"

Log "== 6. run ($Mode) =="
$exe = Join-Path $harnessBin 'Bug0927TradeTrimUnits.exe'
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
