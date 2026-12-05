# FEATURE-0146 RED/GREEN runner driver.
# Builds OsEngine from the feature worktree into an out-of-repo directory, builds the
# harness against that dll, runs the suite and writes a provenance report with the
# sha256 pin of the OsEngine.dll carrier.
#
# RED (unfixed base):   .\run-red.ps1
# GREEN (after code):   .\run-red.ps1 -Green
param(
    [switch]$Green,
    [string]$EngineRepo = (Split-Path -Parent $PSScriptRoot),
    [string]$EngineOut = (Join-Path $env:TEMP 'feat0146_engine'),
    [string]$RunnerOut = (Join-Path $env:TEMP 'feat0146_runner')
)

$ErrorActionPreference = 'Stop'

Write-Host "== build OsEngine ($EngineRepo) =="
dotnet build (Join-Path $EngineRepo 'project\OsEngine\OsEngine.csproj') -c Debug -o $EngineOut | Out-Null
if ($LASTEXITCODE -ne 0) { Write-Host 'VERDICT BLOCKED: OsEngine build failed'; exit 90 }

Write-Host "== build harness =="
dotnet build (Join-Path $PSScriptRoot 'Feat0146Tests.csproj') -c Debug -o $RunnerOut "-p:OsEngineBin=$EngineOut" | Out-Null
if ($LASTEXITCODE -ne 0) { Write-Host 'VERDICT BLOCKED: harness build failed'; exit 91 }

$dll = Join-Path $EngineOut 'OsEngine.dll'
$sha = (Get-FileHash $dll -Algorithm SHA256).Hash

$env:OSENGINE_BIN = $EngineOut
$exe = Join-Path $RunnerOut 'Feat0146Tests.exe'
$suiteOutput = & $exe 2>&1
$exit = $LASTEXITCODE

$head = @(
    "phase:        $(if ($Green) { 'GREEN' } else { 'RED' })",
    "engine_repo:  $EngineRepo",
    "engine_base:  $(git -C $EngineRepo rev-parse HEAD)",
    "engine_build: $EngineOut",
    "osengine_sha: $sha",
    "runner_exit:  $exit",
    "run_utc:      $([DateTime]::UtcNow.ToString('yyyy-MM-dd HH:mm:ss'))",
    '--- suite output ---'
)

$reportName = if ($Green) { 'GREEN_0146.log' } else { 'RED_0146.log' }
$report = Join-Path $PSScriptRoot $reportName
[IO.File]::WriteAllLines($report, ($head + ($suiteOutput | ForEach-Object { [string]$_ })))

$suiteOutput | ForEach-Object { Write-Host $_ }
Write-Host "== report: $report"
Write-Host "== osengine_sha: $sha"
Write-Host "== runner_exit: $exit"
exit $exit
