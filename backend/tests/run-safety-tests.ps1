param(
    [ValidateSet('All', 'Unit', 'Integration', 'System', 'Acceptance')]
    [string]$Level = 'All',
    [string]$CaseId,
    [string]$RetryFromTrx,
    [ValidateSet(1, 2, 3)][int]$Round = 1,
    [switch]$ListTests
)
$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$runDirectory = Join-Path $repoRoot ("artifacts/safety-test-standardization/round-$Round/" + [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssfff'))
New-Item -ItemType Directory -Force -Path $runDirectory | Out-Null
$unitProject = 'backend/tests/SmartPool.UnitTests/SmartPool.UnitTests.csproj'
$integrationProject = 'backend/tests/SmartPool.IntegrationTests/SmartPool.IntegrationTests.csproj'
$catalog = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Safety.TestCatalog/catalog.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$selectedCase = $null
$retryCases = @()
if ($CaseId -and $RetryFromTrx) { throw 'Choose CaseId or RetryFromTrx, not both.' }
if ($RetryFromTrx) {
    [xml]$previous = Get-Content -LiteralPath $RetryFromTrx -Raw
    foreach ($failed in @($previous.TestRun.Results.UnitTestResult | Where-Object { $_.outcome -eq 'Failed' })) {
        $matches = @($catalog.cases | Where-Object { $failed.testName.Contains($_.id) })
        if ($matches.Count -ne 1) { throw "Failed result does not map to one ID: $($failed.testName)" }
        $retryCases += $matches[0]
    }
    $retryCases = @($retryCases | Sort-Object id -Unique)
    if (-not $retryCases.Count) { throw 'The supplied TRX contains no mapped failed results.' }
}
if ($CaseId) {
    $selected = @($catalog.cases | Where-Object { $_.id -ceq $CaseId })
    if ($selected.Count -ne 1) { throw "Unknown or duplicated TestCaseId: $CaseId" }
    $selectedCase = $selected[0]
    if ($Level -eq 'All') { $Level = $selectedCase.level }
    if ($Level -ne $selectedCase.level) { throw 'Case ID does not belong to the selected test level.' }
}

function Invoke-SafetyTests([string]$Name, [string]$Project, [string]$Filter) {
    if ($selectedCase -and $selectedCase.framework -ne 'xunit') { return }
    if ($selectedCase) {
        $Filter = if (@($selectedCase.args).Count) { "DisplayName~$CaseId" } else { "TestCaseId=$CaseId" }
    }
    $retryLevel = @($retryCases | Where-Object { $_.framework -eq 'xunit' -and $_.level -ieq $Name })
    if ($RetryFromTrx) {
        if (-not $retryLevel.Count) { return }
        $Filter = '(' + (($retryLevel | ForEach-Object {
            if (@($_.args).Count) { "DisplayName~$($_.id)" } else { "TestCaseId=$($_.id)" }
        }) -join '|') + ')'
    }
    Write-Host "Running $Name"
    $ErrorActionPreference = 'Continue'
    if ($ListTests) {
        & dotnet test $Project --no-restore --list-tests --filter $Filter --verbosity quiet *> (Join-Path $runDirectory "$Name-list.txt")
    } else {
        & dotnet test $Project --no-restore --filter $Filter --logger "trx;LogFileName=$Name.trx" --logger 'console;verbosity=normal' --results-directory $runDirectory *> (Join-Path $runDirectory "$Name.log")
    }
    $testExitCode = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    if (-not $ListTests) {
        Get-Content -LiteralPath (Join-Path $runDirectory "$Name.log") -Tail 12
        $resultPath = Join-Path $runDirectory "$Name.trx"
        if (-not (Test-Path -LiteralPath $resultPath)) { throw "No TRX produced for $Name; no pass may be inferred." }
        [xml]$result = Get-Content -LiteralPath $resultPath -Raw
        $rows = @($result.TestRun.Results.UnitTestResult)
        if ($selectedCase -and $rows.Count -ne 1) { throw "Case filter selected $($rows.Count) results, expected one." }
        if ($RetryFromTrx -and $rows.Count -ne $retryLevel.Count) { throw 'Retry filter/result count mismatch.' }
    }
    if ($testExitCode -ne 0) { throw "$Name failed (exit $testExitCode). Evidence: $runDirectory" }
}

Push-Location $repoRoot
try {
    if ($Level -in @('All', 'Unit')) {
        Invoke-SafetyTests 'unit' $unitProject 'SafetyScope=true&TestLevel=Unit'
        if (-not $ListTests -and -not $RetryFromTrx -and (-not $selectedCase -or $selectedCase.framework -eq 'node')) {
        Push-Location 'frontend/thanh-minh-smart-pool'
        try {
            $files = @(Get-ChildItem src/features/safety -Recurse -File | Where-Object { $_.Name -match '\.test\.(mjs|js)$' } | ForEach-Object { $_.FullName })
            if ($selectedCase) {
                $file = Join-Path $repoRoot $selectedCase.file
                & node --test --test-name-pattern "^\[$CaseId\]" --test-reporter=../../backend/tests/Safety.TestCatalog/node-reporter.mjs $file > (Join-Path $runDirectory 'node.jsonl')
            } else {
                & node --test --test-reporter=../../backend/tests/Safety.TestCatalog/node-reporter.mjs $files src/services/signalrClient.test.mjs src/features/equipments/hooks/cameraPlayerLifecycle.test.mjs src/pages/admin/safety/CameraListPage.test.mjs > (Join-Path $runDirectory 'node.jsonl')
            }
            if ($LASTEXITCODE -ne 0) { throw "Frontend unit tests failed. Evidence: $runDirectory" }
        } finally { Pop-Location }
        }
        if (-not $ListTests -and -not $RetryFromTrx -and (-not $selectedCase -or $selectedCase.framework -eq 'unittest')) {
            $pythonArguments = @('backend/tests/Safety.TestCatalog/run-python.py', '--output', (Join-Path $runDirectory 'python.json'))
            if ($selectedCase) { $pythonArguments += @('--case', $CaseId) }
            $ErrorActionPreference = 'Continue'
            & python @pythonArguments *> (Join-Path $runDirectory 'python.log')
            $pythonExitCode = $LASTEXITCODE
            $ErrorActionPreference = 'Stop'
            if ($pythonExitCode -ne 0) { throw "Python tracking tests failed. Evidence: $runDirectory" }
        }
    }
    if ($Level -in @('All', 'Integration')) {
        Invoke-SafetyTests 'integration' $integrationProject 'SafetyScope=true&TestLevel=Integration'
    }
    if ($Level -in @('All', 'System', 'Acceptance')) {
        # Use installed dependencies only. External Cloudinary and simulator tests
        # keep their own opt-in guards; this runner never starts a simulator.
        $env:SMARTPOOL_SAFETY_TEST_PYTHON = (Get-Command python.exe -ErrorAction SilentlyContinue).Source
        $env:SMARTPOOL_CAMERA_TEST_FFMPEG = (Get-Command ffmpeg.exe -ErrorAction SilentlyContinue).Source
        $env:SMARTPOOL_SAFETY_TEST_FFPROBE = (Get-Command ffprobe.exe -ErrorAction SilentlyContinue).Source
        $env:SMARTPOOL_SAFETY_TEST_FONT = 'C:/Windows/Fonts/arial.ttf'
        if (-not $env:SMARTPOOL_CAMERA_TEST_WEBRTC_PORT_START) {
            # Windows can reserve different UDP ranges after reboot. Check actual
            # loopback binds; do not change system exclusions or production ports.
            foreach ($candidate in @(55000, 56000, 57000, 58000)) {
                $sockets = @()
                $available = $true
                try {
                    foreach ($port in $candidate..($candidate + 127)) {
                        $socket = New-Object System.Net.Sockets.UdpClient
                        $sockets += $socket
                        $socket.Client.ExclusiveAddressUse = $true
                        $socket.Client.Bind([System.Net.IPEndPoint]::new([System.Net.IPAddress]::Loopback, $port))
                    }
                } catch [System.Net.Sockets.SocketException] { $available = $false }
                finally { foreach ($socket in $sockets) { $socket.Dispose() } }
                if ($available) {
                    $env:SMARTPOOL_CAMERA_TEST_WEBRTC_PORT_START = "$candidate"
                    $env:SMARTPOOL_CAMERA_TEST_WEBRTC_PORT_END = "$($candidate + 127)"
                    break
                }
            }
            if (-not $env:SMARTPOOL_CAMERA_TEST_WEBRTC_PORT_START) { throw 'No available loopback UDP range for WebRTC tests.' }
        }
        if (-not $env:SMARTPOOL_CAMERA_TEST_WEBRTC_PORT_END) { $env:SMARTPOOL_CAMERA_TEST_WEBRTC_PORT_END = "$([int]$env:SMARTPOOL_CAMERA_TEST_WEBRTC_PORT_START + 127)" }
        Write-Host "WebRTC test UDP ports: $env:SMARTPOOL_CAMERA_TEST_WEBRTC_PORT_START-$env:SMARTPOOL_CAMERA_TEST_WEBRTC_PORT_END"
    }
    if ($Level -in @('All', 'System')) {
        Invoke-SafetyTests 'system' $integrationProject 'SafetyScope=true&TestLevel=System'
    }
    if ($Level -in @('All', 'Acceptance')) {
        $env:SMARTPOOL_SAFETY_REPORT_BROWSER = '1'
        $env:SMARTPOOL_SAFETY_REPORT_ARTIFACTS = Join-Path $runDirectory 'browser'
        Invoke-SafetyTests 'acceptance' $integrationProject 'SafetyScope=true&TestLevel=Acceptance'
    }
    Write-Host "Evidence: $runDirectory"
} finally { Pop-Location }
