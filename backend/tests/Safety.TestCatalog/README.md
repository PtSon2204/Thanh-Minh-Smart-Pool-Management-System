# Safety test catalog

Run commands from the repository root in PowerShell unless a working directory is specified. This catalog covers only Safety Monitoring and its camera, incident, authorization and frontend dependencies. No production implementation is modified.

## Execute

Use an isolated PostgreSQL test instance. The integration fixture creates and drops its own test databases; never supply a production connection or production service credentials. The instance used for this report is localhost:55439, database smartpool_test, user postgres, on an isolated trust-authenticated test cluster.

The owned PostgreSQL test instance and simulator were stopped after execution. If reusing this workstation's existing isolated test cluster, start it before database tests (an elevated process may be required by Windows):

```powershell
& 'C:/Program Files/PostgreSQL/18/bin/pg_ctl.exe' -D backend/.test-runtime/pgtest -l backend/.test-runtime/safety-audit/postgres.log -o '-p 55439 -h 127.0.0.1' start
```

This command assumes that test cluster already exists; do not substitute an operational database directory.

```powershell
$env:ConnectionStrings__DefaultConnection = 'Host=localhost;Port=55439;Database=smartpool_test;Username=postgres'
powershell -NoProfile -ExecutionPolicy Bypass -File backend/tests/run-safety-tests.ps1 -Level Unit -Round 1
powershell -NoProfile -ExecutionPolicy Bypass -File backend/tests/run-safety-tests.ps1 -Level Integration -Round 1
powershell -NoProfile -ExecutionPolicy Bypass -File backend/tests/run-safety-tests.ps1 -Level System -Round 1
powershell -NoProfile -ExecutionPolicy Bypass -File backend/tests/run-safety-tests.ps1 -Level Acceptance -Round 1
```

Levels run in that order with `-Level All`. A failed level stops the script; its TRX and log remain available. Each invocation writes a separate UTC-named directory under `artifacts/safety-test-standardization/round-N/`. Round numbers describe actual attempts, not a requirement to invent three successful runs.

Run one case or list discovered .NET tests:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File backend/tests/run-safety-tests.ps1 -CaseId CAM-UT-002-02 -Round 3
powershell -NoProfile -ExecutionPolicy Bypass -File backend/tests/run-safety-tests.ps1 -CaseId FE-UT-001-01 -Round 3
powershell -NoProfile -ExecutionPolicy Bypass -File backend/tests/run-safety-tests.ps1 -CaseId AI-UT-001-01 -Round 3
powershell -NoProfile -ExecutionPolicy Bypass -File backend/tests/run-safety-tests.ps1 -Level All -ListTests
```

`-RetryFromTrx path/to/failed.trx -Level System -Round 2` retries only failed .NET IDs from that TRX. It never repeats Node/Python suites. The runner checks exact result counts for single cases and retry selections. Facts use `TestCaseId=ID`; theory rows use `DisplayName~ID`, with the ID as the first InlineData argument. No method-level trait falsely represents several theory rows. Node names begin `[ID]`; Python methods contain their ID and the Python adapter accepts `--case ID`.

## Dependencies

.NET 8 SDK, restored NuGet packages, Node/frontend dependencies, Python with the existing AI requirements and PostgreSQL are required. Native system tests additionally require installed FFmpeg/ffprobe, the configured AI model, local RTSP simulator and a browser. The runner uses installed dependencies and probes a free loopback UDP range; it does not install services or start a simulator.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/testing/safety-report-simulator.ps1 -Action Start -Port 18554
$env:SMARTPOOL_SIMULATOR_TEST_URL = 'rtsp://127.0.0.1:18554/safetyreport1'
$env:SMARTPOOL_SIMULATOR_TEST_SECOND_URL = 'rtsp://127.0.0.1:18554/safetyreport2'
$env:SMARTPOOL_SIMULATOR_TEST_URLS = '["rtsp://127.0.0.1:18554/safetyreport1","rtsp://127.0.0.1:18554/safetyreport2","rtsp://127.0.0.1:18554/safetyreport3"]'
$env:SMARTPOOL_LIVE_BROWSER_SCRIPT = (Resolve-Path tools/camera-simulator/test-live-playback.mjs).Path
$env:SMARTPOOL_LIVE_PERF_SECONDS = '30'
```

Cloudinary cases require dedicated test credentials through their existing opt-in fixture. The legacy external UI harness requires `SMARTPOOL_SAFETY_UI_SCRIPT`. Missing dependencies are reported as skipped by the respective fixture, never as passed. The repository's browser acceptance journeys use real HTTP, PostgreSQL and SignalR with controlled detection input; they do not claim to exercise physical speech hardware or real-model inference. Native simulator cases explicitly run the real model; a model run does not imply every alert branch occurred.

## Refresh documentation and validate

Run the scanner inside this directory so `global.json` selects the .NET 8 SDK:

```powershell
Push-Location backend/tests/Safety.TestCatalog
dotnet run --no-restore -- (Resolve-Path ../../..).Path (Join-Path (Resolve-Path ../../..).Path 'artifacts/safety-test-standardization/stamped.json')
node inspect-node.mjs (Resolve-Path ../../..).Path
python report.py
python validate.py
python summary.py
Pop-Location
```

`catalog.json` is the canonical per-scenario registry. `baseline.json` preserves pre-refactor method identities and assertions. `scenario-splits.json` records old-to-new method edges; the report resolves intermediate edges to leaf methods. `assertion-equivalence-decisions.json` binds source-review explanations to assertion fingerprints. Validation fails on duplicate IDs, row mismatches or unreviewed assertion changes. Do not regenerate review decisions merely to silence a failure; inspect the source first.

Migration scripts (`initialize`, `stamp`, split scripts) are historical, one-time transformations. Do not rerun them on the final source. Report generation reads only new evidence under `round-1`, `round-2`, `round-3`; absent results remain Not Executed. Each report preserves all attempts and identifies their exact evidence files. Signed Off By remains empty: automated acceptance does not provide human business sign-off.

The before/after count is source-expanded runner cases, not a count of already-independent business scenarios: 534 → 661. xUnit methods changed from 214 → 288; 40 original methods resolve to 114 final scenario methods. Parameter rows account for the difference between method and case totals.
