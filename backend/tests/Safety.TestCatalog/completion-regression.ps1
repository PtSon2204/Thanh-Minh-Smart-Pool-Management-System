$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
Set-Location -LiteralPath $repo
$env:ConnectionStrings__DefaultConnection = 'Host=localhost;Port=55439;Database=smartpool_test;Username=postgres'
$env:SMARTPOOL_SIMULATOR_TEST_URL = 'rtsp://127.0.0.1:18554/safetyreport1'
$env:SMARTPOOL_SIMULATOR_TEST_SECOND_URL = 'rtsp://127.0.0.1:18554/safetyreport2'
$env:SMARTPOOL_SIMULATOR_TEST_URLS = '["rtsp://127.0.0.1:18554/safetyreport1","rtsp://127.0.0.1:18554/safetyreport2","rtsp://127.0.0.1:18554/safetyreport3"]'
$env:SMARTPOOL_LIVE_BROWSER_SCRIPT = Join-Path $repo 'backend/tests/system/camera/test-live-playback.mjs'
$env:SMARTPOOL_LIVE_PERF_SECONDS = '30'
$logRoot = Join-Path $repo 'artifacts/safety-audit-2026-12-11/completion-regression'
New-Item -ItemType Directory -Path $logRoot -Force | Out-Null
$runs = @()
foreach ($level in @('Unit','Integration','System','Acceptance')) {
    $started = [DateTime]::UtcNow.ToString('o')
    Write-Output "Starting final $level regression at $started"
    & powershell -NoProfile -ExecutionPolicy Bypass -File backend/tests/run-safety-tests.ps1 -Level $level -Round 3 *> (Join-Path $logRoot "$level.log")
    $runs += [pscustomobject]@{ level=$level; startedUtc=$started; finishedUtc=[DateTime]::UtcNow.ToString('o'); exitCode=$LASTEXITCODE }
    $runs | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $logRoot 'stages.json') -Encoding UTF8
    Write-Output "Finished $level; exit code $LASTEXITCODE"
}
if (@($runs | Where-Object exitCode -ne 0).Count) { exit 1 }
