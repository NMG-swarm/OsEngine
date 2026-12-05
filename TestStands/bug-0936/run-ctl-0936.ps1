# bug-0936 mutation controls for the required_gaps rows U2/W/OOO/CTOR. Local test code, never goes to PR.
# Each control: one targeted mutation in ServerTickStorage.cs, engine rebuild, source restored immediately,
# harness rebuilt against the mutated dll, matrix runs (default x2). The matching row must FAIL in every run.
# ASCII-only (PS 5.1). Memory gate tr#572: watchdog kills the harness above the working-set cap.
param(
    [string]$Mutation = 'All',           # U2 | W | OOO | CTOR | All
    [string]$Worktree = 'C:\Users\Worker\source\repos\nmg\NMG.App\bin\Debug\Deploy\dcc52e861654429a967857c25969a179\App\Fixer\Artifacts\Worktrees\wt-bug-0936-red',
    [int]$Runs = 2,
    [int]$MemCapMb = 1500
)
$ErrorActionPreference = 'Stop'
$log = Join-Path $PSScriptRoot ('ctl-b0936-' + $Mutation + '-' + (Get-Date -Format 'yyyyMMdd-HHmm') + '.txt')
$memCap = [long]$MemCapMb * 1MB
function Log([string]$line) {
    Write-Host $line
    [IO.File]::AppendAllText($log, $line + [Environment]::NewLine, [Text.Encoding]::ASCII)
}

$srcRel = 'project/OsEngine/Market/Servers/ServerTickStorage.cs'
$src = Join-Path $Worktree 'project\OsEngine\Market\Servers\ServerTickStorage.cs'
$proj = Join-Path $Worktree 'project\OsEngine\OsEngine.csproj'
$built = Join-Path $Worktree 'project\OsEngine\bin\Debug\OsEngine.dll'
$engineBin = Join-Path $Worktree 'project\OsEngine\bin\Debug'
$harnessBin = Join-Path $PSScriptRoot 'bin\Debug\net10.0-windows'

# each mutation is a literal, single-occurrence replacement in the saver source
$muts = [ordered]@{
    U2   = @{ find = 'if (savedTrade.Time >= lastSavedTime)'; into = 'if (savedTrade.Time > lastSavedTime)' }
    W    = @{ regex = 'SendNewLogMessage\("TickSaver\. Saved watermark is newer[\s\S]{0,200}?LogMessageType\.Warning\);'; into = ';' }
    OOO  = @{ find = 'bool alreadySaved = trades[j].Time < savedTime'; into = 'bool alreadySaved = false && trades[j].Time < savedTime' }
    CTOR = @{ find = '_tradeSaveInfo = new List<TradeSaveInfo>();'; into = '_tradeSaveInfo = null;' }
}
$targets = @{ U2 = 'U2'; W = 'W'; OOO = 'OOO'; CTOR = 'CTOR' }
$list = if ($Mutation -eq 'All') { @($muts.Keys) } else { @($Mutation) }

function RestoreSrc() {
    $prev = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    git -C $Worktree restore -- $srcRel | Out-Null
    $ErrorActionPreference = $prev
}

function RunExe([string]$runTag) {
    $exe = Join-Path $harnessBin 'Bug0936TickSaverUnits.exe'
    $outF = Join-Path $env:TEMP ("b0936-ctl-out-$runTag.txt")
    $errF = Join-Path $env:TEMP ("b0936-ctl-err-$runTag.txt")
    $p = Start-Process -FilePath $exe -ArgumentList @('green', (Join-Path $harnessBin "result-ctl-$runTag.json")) `
        -WorkingDirectory $harnessBin -PassThru -NoNewWindow -RedirectStandardOutput $outF -RedirectStandardError $errF
    $peak = [long]0
    $deadline = (Get-Date).AddSeconds(300)
    $killed = $false
    while ($true) {
        Start-Sleep -Milliseconds 1000
        try { $p.Refresh() } catch { }
        if ($p.WorkingSet64 -gt $peak) { $peak = $p.WorkingSet64 }
        if ($p.WorkingSet64 -gt $memCap) { try { $p.Kill() } catch { }; $killed = $true; break }
        if ($p.WaitForExit(500)) { break }
        if ((Get-Date) -gt $deadline) { try { $p.Kill() } catch { }; throw "ctl run $runTag exceeded 300s" }
    }
    if ($killed) { throw "MEMORY-GATE: ctl run $runTag killed above ${MemCapMb}MB (owner ban)" }
    $outLines = @()
    if (Test-Path $outF) { $outLines = @(Get-Content $outF) }
    return @{ Peak = $peak; Lines = $outLines }
}

Log "== bug-0936 mutation controls | Mutation=$Mutation Runs=$Runs memcap=${MemCapMb}MB =="
$stale = @(Get-Process -Name Bug0936TickSaverUnits -ErrorAction SilentlyContinue)
if ($stale.Count -gt 0) { throw ("harness processes still running: " + (($stale | ForEach-Object Id) -join ',')) }
$allOk = $true
foreach ($m in $list) {
    Log "-- control $m --"
    RestoreSrc
    if (-not (Test-Path $src)) { throw "saver source missing" }
    $raw = [IO.File]::ReadAllText($src)
    $mut = $muts[$m]
    if ($mut.ContainsKey('regex')) {
        if ($raw -notmatch $mut.regex) { throw "$m pattern not found" }
        $new = [regex]::Replace($raw, $mut.regex, $mut.into)
    } else {
        $cnt = ([regex]::Matches($raw, [regex]::Escape($mut.find))).Count
        if ($cnt -ne 1) { throw "$m find occurs $cnt times, expected 1" }
        $new = $raw.Replace($mut.find, $mut.into)
    }
    if ($new -eq $raw) { throw "$m mutation produced no change" }
    [IO.File]::WriteAllText($src, $new)
    Log "mutation applied ($m), building engine"
    if (Test-Path $built) { Remove-Item $built -Force }
    Get-ChildItem (Join-Path $Worktree 'project\OsEngine') -Filter '*_wpftmp.csproj' -File -ErrorAction SilentlyContinue | Remove-Item -Force
    dotnet build $proj -c Debug --no-incremental -p:UseSharedCompilation=false --nodeReuse:false -p:IncludeSourceRevisionInInformationalVersion=false -p:_TargetAssemblyProjectName=OsEngine -v m 2>&1 | ForEach-Object { Log "[build] $_" }
    $buildRc = $LASTEXITCODE
    RestoreSrc
    Log "source restored; build RC=$buildRc"
    if ($buildRc -ne 0 -or -not (Test-Path $built)) { throw "$m mutated build failed RC=$buildRc" }
    $ctlDir = Join-Path $PSScriptRoot ('ctl\' + $m)
    New-Item -ItemType Directory -Force -Path $ctlDir | Out-Null
    $mutDll = Join-Path $ctlDir 'OsEngine.dll'
    Copy-Item $built $mutDll -Force
    Log ("MUT_DLL_SHA256_{0}={1}" -f $m, (Get-FileHash $mutDll -Algorithm SHA256).Hash.ToLower())

    dotnet build (Join-Path $PSScriptRoot 'Bug0936TickSaverUnits.csproj') -p:OsEngineDll=$mutDll --no-incremental -p:UseSharedCompilation=false --nodeReuse:false -v m 2>&1 | ForEach-Object { Log "[harness] $_" }
    if ($LASTEXITCODE -ne 0) { throw "$m harness build RC=$LASTEXITCODE" }
    robocopy $engineBin $harnessBin /NDL /NJH /NJS /XF Bug0936TickSaverUnits.* OsEngine.* | Out-Null
    if ($LASTEXITCODE -gt 7) { throw "deps seed robocopy RC=$LASTEXITCODE" }
    Copy-Item $mutDll (Join-Path $harnessBin 'OsEngine.dll') -Force
    $hbHash = (Get-FileHash (Join-Path $harnessBin 'OsEngine.dll') -Algorithm SHA256).Hash.ToLower()
    $mutHash = (Get-FileHash $mutDll -Algorithm SHA256).Hash.ToLower()
    if ($hbHash -ne $mutHash) { throw "$m sha-gate: harness dll $hbHash != mutated $mutHash" }

    $tgt = $targets[$m]
    $fails = 0
    for ($run = 1; $run -le $Runs; $run++) {
        $r = RunExe ("{0}-{1}" -f $m, $run)
        Log ("MEM_PEAK_MB={0} control={1} run={2}" -f [math]::Round($r.Peak / 1MB, 0), $m, $run)
        $row = $r.Lines | Where-Object { $_ -match ('^ROW ' + $tgt + ' ') } | Select-Object -First 1
        $rowCount = @($r.Lines | Where-Object { $_ -match '^ROW [A-Z0-9]+ (PASS|FAIL|ERROR) ' }).Count
        foreach ($rl in $r.Lines) { if ($rl -match '^ROW ') { Log ("ROW " + ($rl -replace '^ROW ', '')) } }
        if (-not $row) { Log "control $m run ${run}: target row $tgt missing (rows=$rowCount)"; $fails++; continue }
        $st = $row.Split(' ')[2]
        $detail = ($row -replace '^ROW \S+ \S+ ', '')
        Log ("CONTROL_ROW {0} run{1}: {2} | {3}" -f $tgt, $run, $st, $detail)
        $bad = @($r.Lines | Where-Object { $_ -match '^ROW [A-Z0-9]+ (FAIL|ERROR) ' } | ForEach-Object { ($_ -split ' ')[1] })
        Log ("COLLATERAL_FAILS run{0}: {1} (rows={2})" -f $run, ($bad -join ','), $rowCount)
        if ($st -eq 'FAIL') { $fails++ }
    }
    if ($fails -eq $Runs) { Log "CTL_RESULT {0}=ok (row $tgt FAILed in all $Runs runs)" -f $m }
    else { Log "CTL_RESULT {0}=BAD (row $tgt FAILed in $fails/$Runs runs)" -f $m; $allOk = $false }
}
RestoreSrc
Log "CTL_ALL=$(if ($allOk) { 'ok' } else { 'BAD' })"
Log "OUT_LOG=$log"
if ($allOk) { exit 0 } else { exit 1 }
