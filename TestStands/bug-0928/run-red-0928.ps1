# bug-0928 - RED-pinning script for OptimizerDataStorage set-resolve units (canon: run-red-0927.ps1).
# Local file, never goes to PR. ASCII-only on purpose (PS 5.1 + -File without BOM).
# Worktree slot wt-bug-0928-red under Artifacts\Worktrees holds branch fix/bug-0928 (tests-only
# commits); the engine-gate below proves project/ equals the RED base 3a0090d regardless of those commits.
# RED runs against the immutable dll copy under .\redpin (frozen on first run, sha-gated against
# every rebuild and against the harness app dir).
# Profile haz builds the disposable F1-without-leaf intermediate (patch applied, built, reverted):
# it hazard-pins U6-absolute and U7 on the F1:F2:leaf pair and NEVER enters fix/bug-0928 or any PR.
# usage:
#   RED:      powershell -File run-red-0928.ps1                                    # U1-U6 + U7 vs redpin
#   HAZ:      powershell -File run-red-0928.ps1 -Profile haz                       # disposable F1-no-leaf pin
#   GREEN:    powershell -File run-red-0928.ps1 -Profile green -Revision fix/bug-0928   # code stage only
param(
    [string]$Clone = 'C:\Users\Worker\source\repos\nmg\NMG.App\bin\Debug\Deploy\dcc52e861654429a967857c25969a179\App\OsEngine',
    [string]$Revision = '3a0090d755d42001702a37867c45cb951e5c3667',
    [string]$Worktree = 'C:\Users\Worker\source\repos\nmg\NMG.App\bin\Debug\Deploy\dcc52e861654429a967857c25969a179\App\Fixer\Artifacts\Worktrees\wt-bug-0928-red',
    [string]$Profile = 'red',
    [string]$OutLog = ''
)
$ErrorActionPreference = 'Stop'
if ($Profile -notin @('red','haz','green')) { throw "Profile must be red, haz or green" }
$prefix = $Profile
if (-not $OutLog) { $OutLog = Join-Path $PSScriptRoot ($prefix + '-b0928-units-' + (Get-Date -Format 'yyyyMMdd-HHmm') + '.txt') }
$patchFile = Join-Path $PSScriptRoot 'hazpin\f1-no-leaf.patch'

function Log([string]$line) {
    Write-Host $line
    [IO.File]::AppendAllText($OutLog, $line + [Environment]::NewLine, [Text.Encoding]::ASCII)
}

function BuildEngine([string]$wt) {
    $proj = Join-Path $wt 'project\OsEngine\OsEngine.csproj'
    $built = Join-Path $wt 'project\OsEngine\bin\Debug\OsEngine.dll'
    if (Test-Path $built) { Remove-Item $built -Force }
    Get-ChildItem (Join-Path $wt 'project\OsEngine') -Filter '*_wpftmp.csproj' -File -ErrorAction SilentlyContinue | Remove-Item -Force
    Remove-Item (Join-Path $wt 'project\OsEngine\obj') -Recurse -Force -ErrorAction SilentlyContinue
    dotnet build $proj -c Debug --no-incremental -p:UseSharedCompilation=false --nodeReuse:false -p:IncludeSourceRevisionInInformationalVersion=false -p:_TargetAssemblyProjectName=OsEngine -v m 2>&1 | ForEach-Object { Log "[build] $_" }
    if ($LASTEXITCODE -ne 0) { throw "engine build RC=$LASTEXITCODE" }
    if (-not (Test-Path $built)) { throw "built dll absent" }
    return $built
}

function RunExe([string]$harnessBin, [string]$exeArg, [string]$workdir, [string]$resultName) {
    $exe = Join-Path $harnessBin 'Bug0928SetResolveUnits.exe'
    $prev = (Get-Location).Path
    Set-Location $workdir
    try {
        $outLines = & $exe $exeArg ($workdir + '\' + $resultName) 2>&1
        $rc = $LASTEXITCODE
    } finally { Set-Location $prev }
    foreach ($ol in $outLines) { Log ([string]$ol) }
    return @{ Rc = $rc; Lines = $outLines }
}

Log "== bug-0928 set-resolve units | profile=$Profile revision=$Revision =="

Log "== 1. worktree @ fix/bug-0928, engine code must equal $Revision =="
if (-not (Test-Path (Join-Path $Worktree '.git'))) { throw "worktree missing: $Worktree (create with: git worktree add -b fix/bug-0928 <path> $Revision)" }
$prevEap = $ErrorActionPreference
$ErrorActionPreference = 'Continue'
git -C $Worktree restore . 2>&1 | Out-Null
$ErrorActionPreference = $prevEap
$wtBranch = (git -C $Worktree rev-parse --abbrev-ref HEAD).Trim()
if ($wtBranch -ne 'fix/bug-0928') { throw "worktree branch $wtBranch != fix/bug-0928" }
if ($Profile -eq 'red') {
    $engDiff = git -C $Worktree diff --name-only $Revision -- project/
    if ($LASTEXITCODE -ne 0) { throw "engine-gate diff failed RC=$LASTEXITCODE" }
    $engUntracked = git -C $Worktree ls-files --others --exclude-standard -- project/ | Where-Object { $_ -notmatch '^(project/OsEngine/(bin|obj)/|project/.*\.dll$)' -and $_ -notmatch '/(bin|obj)/' }
    if ($engDiff) { throw "engine-gate: project/ differs from RED base:`n$engDiff" }
    if ($engUntracked) { throw "engine-gate: untracked sources under project/:`n$engUntracked" }
}
Log "engine-gate=ok branch=$wtBranch HEAD=$((git -C $Worktree rev-parse HEAD).Trim()) base=$Revision"

Log "== 2. OsEngine build (no-incremental, nodeReuse off, VCS revision stripped) =="
$engineBin = Join-Path $Worktree 'project\OsEngine\bin\Debug'
$built = BuildEngine $Worktree
$builtHash = (Get-FileHash $built -Algorithm SHA256).Hash
Log "BUILT_SHA256=$($builtHash.ToLower())"
Log "PIN_DLL_SIZE=$((Get-Item $built).Length)"

Log "== 3. vendor/pin gates =="
$pinnedDll = $built
if ($Profile -eq 'red') {
    $blobFile = Join-Path $env:TEMP 'b0928-vendor.dll'
    cmd /c "git -C `"$Worktree`" cat-file blob $Revision`:project/OsEngine/bin/Debug/OsEngine.dll > `"$blobFile`""
    if ($LASTEXITCODE -ne 0) { throw "vendor blob extract RC=$LASTEXITCODE" }
    $blobHash = (Get-FileHash $blobFile -Algorithm SHA256).Hash
    Log "VENDOR_SHA256=$($blobHash.ToLower())"
    if ($builtHash -eq $blobHash) { throw "vendor-gate: built dll == vendor blob - stale build" }

    $redDir = Join-Path $PSScriptRoot 'redpin'
    $redDll = Join-Path $redDir 'OsEngine.dll'
    if (-not (Test-Path $redDll)) {
        New-Item -ItemType Directory -Force -Path $redDir | Out-Null
        Copy-Item $built $redDll
        $info = @(
            "bug-0928 RED pin, built from $Revision (branch fix/bug-0928 @ origin/master tip, tests-only)",
            'built with -p:IncludeSourceRevisionInInformationalVersion=false -p:_TargetAssemblyProjectName=OsEngine: same bytes rebuild from any commit on the branch',
            "OsEngine.dll sha256=$($builtHash.ToLower())",
            "built with --no-incremental in wt-bug-0928-red, vendor-gate passed (blob $($blobHash.ToLower()))",
            ("created " + (Get-Date -Format 'yyyy-MM-dd HH:mm')),
            'run-red-0928.ps1: rebuild sha must equal this pin; harness runs against this file only'
        )
        [IO.File]::WriteAllLines((Join-Path $redDir 'redpin-info.txt'), $info, [Text.Encoding]::ASCII)
        Log "REDPIN_FROZEN=$redDll"
    } else {
        $redHash = (Get-FileHash $redDll -Algorithm SHA256).Hash
        Log "REDPIN_SHA256=$($redHash.ToLower())"
        if ($redHash -ne $builtHash) { throw "redpin-gate: rebuild $builtHash != immutable redpin $redHash" }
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
if ($Profile -eq 'haz') {
    if (-not (Test-Path $patchFile)) { throw "haz patch missing: $patchFile (F1-without-leaf diff, local only)" }
    # (re)apply F1-without-leaf on a clean tree, build once, then revert: disposable intermediate
    git -C $Worktree restore . 2>&1 | Out-Null
    git -C $Worktree apply --whitespace=nowarn $patchFile
    if ($LASTEXITCODE -ne 0) { throw "haz patch apply RC=$LASTEXITCODE" }
    $hazDiff = git -C $Worktree diff --name-only
    if (-not $hazDiff -or ($hazDiff -join ',') -notmatch 'OptimizerDataStorage\.cs') { throw "haz-gate: patch did not touch OptimizerDataStorage.cs" }
    Log "haz-patch-files=$($hazDiff -join ',')"
    $built = BuildEngine $Worktree
    $builtHash = (Get-FileHash $built -Algorithm SHA256).Hash
    Log "HAZ_BUILT_SHA256=$($builtHash.ToLower())"
    $dllText = [Text.Encoding]::GetEncoding('ISO-8859-1').GetString([IO.File]::ReadAllBytes($built))
    if ($dllText.IndexOf('ResolveSetPath', [StringComparison]::Ordinal) -lt 0) { throw "haz-gate: built dll has no ResolveSetPath - F1 not compiled in" }
    $redDll = Join-Path $PSScriptRoot 'redpin\OsEngine.dll'
    if ((Test-Path $redDll) -and ((Get-FileHash $redDll).Hash -eq (Get-FileHash $built).Hash)) { throw "haz-gate: haz dll == redpin dll" }
    $hazDir = Join-Path $PSScriptRoot 'hazpin'
    New-Item -ItemType Directory -Force -Path $hazDir | Out-Null
    Copy-Item $built (Join-Path $hazDir 'OsEngine.dll') -Force
    $info = @(
        "bug-0928 HAZ pin: disposable F1-without-leaf intermediate (F1 resolve sites applied, CheckSet leaf + LoadSingleSecurity GetFileName NOT applied).",
        "built from fix/bug-0928 working tree with hazpin/f1-no-leaf.patch on top of $Revision; tree reverted after build.",
        "OsEngine.dll sha256=$($builtHash.ToLower())",
        ("created " + (Get-Date -Format 'yyyy-MM-dd HH:mm')),
        'hazard-pin only: proves F1 alone breaks U6-absolute + U7, i.e. F1 requires F2+leaf. NEVER in fix/bug-0928, NEVER in PR.'
    )
    [IO.File]::WriteAllLines((Join-Path $hazDir 'hazpin-info.txt'), $info, [Text.Encoding]::ASCII)
    Log "HAZPIN_FROZEN=$(Join-Path $hazDir 'OsEngine.dll')"
    $prevEap = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    git -C $Worktree restore . 2>&1 | Out-Null
    $ErrorActionPreference = $prevEap
    $dirty = git -C $Worktree diff --name-only -- project/
    if ($dirty) { throw "haz-revert-gate: tracked files still differ after revert:`n$dirty" }
    Log "haz-revert=ok (worktree clean, F1 code lives only in the built hazpin dll)"
    $pinnedDll = Join-Path $hazDir 'OsEngine.dll'
}

Log "== 4. build harness against pinned dll =="
dotnet build (Join-Path $PSScriptRoot 'Bug0928SetResolveUnits.csproj') -p:OsEngineDll=$pinnedDll --no-incremental -p:UseSharedCompilation=false --nodeReuse:false -v m 2>&1 | ForEach-Object { Log "[harness] $_" }
if ($LASTEXITCODE -ne 0) { throw "harness build RC=$LASTEXITCODE" }
$harnessBin = Join-Path $PSScriptRoot 'bin\Debug\net10.0-windows'
robocopy $engineBin $harnessBin /NDL /NJH /NJS /XF Bug0928SetResolveUnits.* OsEngine.* | Out-Null
if ($LASTEXITCODE -gt 7) { throw "deps seed robocopy RC=$LASTEXITCODE" }
Copy-Item $pinnedDll (Join-Path $harnessBin 'OsEngine.dll') -Force
$hbHash = (Get-FileHash (Join-Path $harnessBin 'OsEngine.dll') -Algorithm SHA256).Hash
$pinRef = (Get-FileHash $pinnedDll -Algorithm SHA256).Hash
if ($hbHash -ne $pinRef) { throw "sha-gate: harness OsEngine.dll ($hbHash) != pinned ($pinRef)" }
Log "HARNESS_OSENGINE_SHA256=$($hbHash.ToLower()) gate=ok"

Log "== 5. run matrix U1-U6 (profile=$Profile) =="
$main = RunExe $harnessBin $Profile $harnessBin 'result-main.json'
if ($main.Rc -eq 3) { throw "harness error in matrix run (exit 3)" }

Log "== 6. copy app dir to '_' path and run U7 =="
$usDir = Join-Path $PSScriptRoot 'bug0928_us'
if (Test-Path $usDir) { Remove-Item $usDir -Recurse -Force }
robocopy $harnessBin $usDir /E /NFL /NDL /NJH /NJS /XD bug0928_us sandbox_u2 sandbox_u5 Logs /XF result-main.json result-u7.json | Out-Null
if ($LASTEXITCODE -gt 7) { throw "u7 copy robocopy RC=$LASTEXITCODE" }
$u7 = RunExe $usDir ('u7' + $Profile) $usDir 'result-u7.json'
if ($u7.Rc -eq 3) { throw "harness error in U7 run (exit 3)" }

Log "== 7. combined matrix and gates =="
$rows = @()
foreach ($l in @($main.Lines + $u7.Lines)) {
    if ($l -match '^(U[1-8]|S2) (PASS|FAIL|ERROR) ') { $rows += $l }
}
if ($rows.Count -ne 9) { throw "combined matrix has $($rows.Count) rows, expected 9" }
$expect = $null
if ($Profile -eq 'red')   { $expect = @{U1='PASS';U2='FAIL';U3='FAIL';U4='PASS';U5='FAIL';U6='FAIL';U7='PASS';U8='PASS';S2='FAIL'} }
if ($Profile -eq 'haz')   { $expect = @{U1='PASS';U2='PASS';U3='FAIL';U4='PASS';U5='PASS';U6='FAIL';U7='FAIL';U8='PASS';S2='PASS'} }
if ($Profile -eq 'green') { $expect = @{U1='PASS';U2='PASS';U3='PASS';U4='PASS';U5='PASS';U6='PASS';U7='PASS';U8='PASS';S2='PASS'} }
$mismatch = @()
foreach ($r in $rows) {
    $parts = $r.Split(' ')
    $st = $parts[1]
    $exp = $expect[$parts[0]]
    Log ("ROW {0}: expected={1} actual={2}" -f $parts[0], $exp, $st)
    if ($st -ne $exp) { $mismatch += $parts[0] }
}
$joined = ($rows -join "`n")
$sha = [Security.Cryptography.SHA256]::Create()
$matrixSha = ([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($joined)))).Replace('-','').ToLower()
Log "MATRIX_SHA256=$matrixSha"
Log "MATRIX_ROWS=$($rows.Count)"
if ($mismatch.Count -gt 0) { Log "MATRIX_MISMATCH=$($mismatch -join ',')"; Log "PHASE_EXIT=1"; Log "OUT_LOG=$OutLog"; exit 1 }
if ($main.Rc -ne 0 -or $u7.Rc -ne 0) { Log "PHASE_EXIT=1 (sub-run rc main=$($main.Rc) u7=$($u7.Rc))"; Log "OUT_LOG=$OutLog"; exit 1 }

$pinFile = Join-Path $PSScriptRoot ($prefix.ToUpper() + '-PIN.txt')
if ($Profile -eq 'red') {
    [IO.File]::WriteAllText($pinFile, $builtHash.ToLower() + [Environment]::NewLine + "matrix_sha=$matrixSha" + [Environment]::NewLine, [Text.Encoding]::ASCII)
    Log "PIN_FILE=$pinFile"
}

Log "PHASE_EXIT=0"
Log "OUT_LOG=$OutLog"
exit 0
