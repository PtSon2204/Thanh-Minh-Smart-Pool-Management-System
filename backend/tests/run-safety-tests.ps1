param(
    [ValidateSet('All', 'Unit', 'Integration', 'System', 'Acceptance')]
    [string]$Level = 'All'
)
$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$runDirectory = Join-Path $repoRoot ('artifacts/safety-monitoring-audit/' + [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssfff'))
New-Item -ItemType Directory -Force -Path $runDirectory | Out-Null
$unitProject = 'backend/tests/SmartPool.UnitTests/SmartPool.UnitTests.csproj'
$integrationProject = 'backend/tests/SmartPool.IntegrationTests/SmartPool.IntegrationTests.csproj'
$safetyNamespace = 'FullyQualifiedName~SmartPool.IntegrationTests.SafetyMonitoring'

# Native tests belong to the system stage. Discover their names from their opt-in
# attributes, including theory rows, rather than silently running them as skips in integration.
$nativeMethods = @(Get-ChildItem (Join-Path $PSScriptRoot 'SmartPool.IntegrationTests/SafetyMonitoring') -Filter '*.cs' | ForEach-Object {
    $source = Get-Content -LiteralPath $_.FullName -Raw
    foreach ($match in [regex]::Matches($source, '\[(?:NativeSafetyFact|NativeSafetyTheory|LiveCrashTheory|SimulatorLiveFact|LiveBrowserPlaybackFact)[^\r\n]*\]\s*public async Task (\w+)')) {
        $match.Groups[1].Value
    }
})
if ($nativeMethods.Count -eq 0) { throw 'No native system tests discovered; check attribute discovery.' }
$systemMethods = @('SafetySystem_', 'RealSignalR_', 'RealHub_') + $nativeMethods
$systemFilter = '(' + (($systemMethods | ForEach-Object { "FullyQualifiedName~$_" }) -join '|') + ')'
$integrationFilter = $safetyNamespace + '&FullyQualifiedName!~RealBrowser&' + (($systemMethods | ForEach-Object { "FullyQualifiedName!~$_" }) -join '&')

function Invoke-SafetyTests([string]$Name, [string]$Project, [string]$Filter) {
    Write-Host "Running $Name"
    $ErrorActionPreference = 'Continue'
    & dotnet test $Project --no-restore --filter $Filter --logger "trx;LogFileName=$Name.trx" --logger 'console;verbosity=normal' --results-directory $runDirectory *> (Join-Path $runDirectory "$Name.log")
    $testExitCode = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    Get-Content -LiteralPath (Join-Path $runDirectory "$Name.log") -Tail 12
    if ($testExitCode -ne 0) { throw "$Name failed (exit $testExitCode). Evidence: $runDirectory" }
}

Push-Location $repoRoot
try {
    if ($Level -in @('All', 'Unit')) {
        Invoke-SafetyTests 'unit' $unitProject 'FullyQualifiedName~SafetyMonitoring|FullyQualifiedName~SafetyAlertsAuthorization'
        Push-Location 'frontend/thanh-minh-smart-pool'
        try {
            $files = @(Get-ChildItem src/features/safety -Recurse -File | Where-Object { $_.Name -match '\.test\.(mjs|js)$' } | ForEach-Object { $_.FullName })
            & node --test --test-reporter=tap $files src/services/signalrClient.test.mjs src/features/equipments/hooks/cameraPlayerLifecycle.test.mjs src/pages/admin/safety/CameraListPage.test.mjs > (Join-Path $runDirectory 'frontend.tap')
            if ($LASTEXITCODE -ne 0) { throw "Frontend unit tests failed. Evidence: $runDirectory" }
        } finally { Pop-Location }
    }
    if ($Level -in @('All', 'Integration')) {
        Invoke-SafetyTests 'integration' $integrationProject $integrationFilter
    }
    if ($Level -in @('All', 'System', 'Acceptance')) {
        # Use installed dependencies only. External Cloudinary and simulator tests
        # keep their own opt-in guards; this runner never starts a simulator.
        $env:SMARTPOOL_SAFETY_TEST_PYTHON = (Get-Command python.exe).Source
        $env:SMARTPOOL_CAMERA_TEST_FFMPEG = (Get-Command ffmpeg.exe).Source
        $env:SMARTPOOL_SAFETY_TEST_FFPROBE = (Get-Command ffprobe.exe).Source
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
        Invoke-SafetyTests 'system' $integrationProject "$safetyNamespace&$systemFilter"
    }
    if ($Level -in @('All', 'Acceptance')) {
        $env:SMARTPOOL_SAFETY_REPORT_BROWSER = '1'
        $env:SMARTPOOL_SAFETY_REPORT_ARTIFACTS = Join-Path $runDirectory 'browser'
        Invoke-SafetyTests 'acceptance' $integrationProject "$safetyNamespace&FullyQualifiedName~RealBrowser"
    }
    Write-Host "Evidence: $runDirectory"
} finally { Pop-Location }
