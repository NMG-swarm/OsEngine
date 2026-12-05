# FEATURE-0146 static checks: A-L10N, A-EDIT-VALIDATE error text, dialog wiring,
# A-NODELTA (diff scope + zero deletions on untouched contracts), call-site preservation.
# Run at RED: expected STATIC_FAIL (new content absent). Run at code phase with -Base
# pointing at the RED test commit: expected STATIC_PASS.
param(
    [string]$Repo = (Split-Path -Parent $PSScriptRoot),
    [string]$Base = '35a89cdcc'
)

$ErrorActionPreference = 'Stop'
$fail = 0
function Say([string]$line) { Write-Host $line }

$language = Join-Path $Repo 'project\OsEngine\Language\DataLocal.cs'
$osdataDir = Join-Path $Repo 'project\OsEngine\OsData'

# S1 A-L10N: new labels must start at Label103 (Label1..102 are taken on base)
$dataLocal = Get-Content $language -Raw
$allLabels = @([regex]::Matches($dataLocal, 'public string Label(\d+) => OsLocalization\.ConvertToLocString'))
$newLabel = @($allLabels | Where-Object { [int]$_.Groups[1].Value -ge 103 })
if ($newLabel.Count -ge 4) { Say "RESULT: S1_labels PASS ($($newLabel.Count) new DataLocal labels from 103)" }
else { $fail++; Say "RESULT: S1_labels FAIL new DataLocal labels not found (need >=4 from Label103, found $($newLabel.Count))" }

# S2 A-EDIT-VALIDATE: dialog error text carries the MCP validation wording (OsDataApi.cs:739)
if ($dataLocal -match 'Date from must be less than or equal to date to') { Say 'RESULT: S2_error_text PASS' }
else { $fail++; Say 'RESULT: S2_error_text FAIL DataLocal has no MCP-worded date validation label' }

# S3 wiring: dialog files exist and reference points are present
if ((Test-Path (Join-Path $osdataDir 'SecurityTimeWindowUi.xaml')) -and (Test-Path (Join-Path $osdataDir 'SecurityTimeWindowUi.xaml.cs'))) {
    Say 'RESULT: S3a_dialog PASS SecurityTimeWindowUi.xaml exists'
} else { $fail++; Say 'RESULT: S3a_dialog FAIL SecurityTimeWindowUi.xaml missing' }

$uiCs = Get-Content (Join-Path $osdataDir 'OsDataSetUi.xaml.cs') -Raw
if ($uiCs -match 'ApplyTimeWindowToAllSecurities') { Say 'RESULT: S3b_button PASS set window calls mass apply' }
else { $fail++; Say 'RESULT: S3b_button FAIL OsDataSetUi does not call ApplyTimeWindowToAllSecurities' }

$painter = Get-Content (Join-Path $osdataDir 'OsDataSetPainter.cs') -Raw
if ($painter -match 'SecurityTimeWindowUi') { Say 'RESULT: S3c_grid PASS painter opens SecurityTimeWindowUi' }
else { $fail++; Say 'RESULT: S3c_grid FAIL painter has no SecurityTimeWindowUi reference' }

# S4 A-NODELTA: diff touches only OsData + DataLocal (harness dir excluded),
# and OsDataSet.cs / DataLocal.cs stay purely additive (CopySettingsFromParam/Load/GetSaveStr untouched).
Push-Location $Repo
try {
    $files = git diff --name-only "$Base..HEAD" | Where-Object { $_ -notmatch '^_feat0146_tests/' }
    $outOfScope = $files | Where-Object { $_ -notmatch '^project/OsEngine/(OsData/.+|Language/DataLocal\.cs)$' }
    if ($outOfScope) { $fail++; Say ("RESULT: S4a_scope FAIL out-of-scope files: " + ($outOfScope -join ', ')) }
    else { Say 'RESULT: S4a_scope PASS diff confined to OsData + DataLocal' }

    $deletions = git diff -U0 "$Base..HEAD" -- 'project/OsEngine/OsData/OsDataSet.cs' 'project/OsEngine/Language/DataLocal.cs' |
        Select-String -Pattern '^-[^-]'
    if ($deletions) { $fail++; Say ("RESULT: S4b_additive FAIL " + @($deletions).Count + " deleted lines in OsDataSet.cs/DataLocal.cs") }
    else { Say 'RESULT: S4b_additive PASS OsDataSet.cs and DataLocal.cs purely additive' }
}
finally { Pop-Location }

# S5 call sites of CopySettingsFromParam must survive (mass paths not bypassed)
$setCs = Get-Content (Join-Path $osdataDir 'OsDataSet.cs') -Raw
$setCalls = ([regex]::Matches($setCs, '\.CopySettingsFromParam\(')).Count
$masterCs = Get-Content (Join-Path $osdataDir 'OsDataMaster.cs') -Raw
$masterCalls = ([regex]::Matches($masterCs, '\.CopySettingsFromParam\(')).Count
$benchCs = Get-Content (Join-Path $osdataDir 'Benchmark.cs') -Raw
$benchCalls = ([regex]::Matches($benchCs, '\.CopySettingsFromParam\(')).Count
if ($setCalls -ge 6 -and $masterCalls -ge 1 -and $benchCalls -ge 1) {
    Say "RESULT: S5_callsites PASS (set=$setCalls master=$masterCalls benchmark=$benchCalls)"
} else {
    $fail++; Say "RESULT: S5_callsites FAIL (set=$setCalls master=$masterCalls benchmark=$benchCalls)"
}

if ($fail -eq 0) { Say 'STATIC_PASS' } else { Say "STATIC_FAIL=$fail" }
exit $fail
