# Safety Monitoring test audit and reproducible execution

The current audit began on 11 December 2026. The original boundary is **676 executable cases**, including every Theory row; the current catalog has **687 cases**. Eleven missing scenarios were added. No original executable ID was removed, merged or renumbered. Legacy UT/ST/AT text in an ID is historical: `TestLevel`, actual test objective and catalog metadata determine classification.

The four reporting levels follow the test object and objective in ISTQB CTFL v4.0.1 §2.2.1. This requested four-level structure groups component integration and system integration under Integration. A real dependency alone does not determine a level. Durable queue/storage/worker interactions are Integration even when the source remains in the former UnitTests project; the runner selects both projects. Controlled detections and HTTPS image/speech fixtures are disclosed. A passed native playback smoke does not prove that a labelled drowning video produced an alert.

## Requirements and audit records

SC-64 through SC-68 are the task's proposed business scenario identifiers. Official SRS/use-case identity and human acceptance approval could not be verified: no official document is available locally, and the connected Drive requires reauthentication. Do not label these as approved official UC IDs. `audit/requirements-coverage-matrix.json` records 41 business criteria, actual supporting IDs and explicit gaps. All five proposed scenarios have System and automated Acceptance coverage; that does not imply every proposed criterion or real-footage accuracy claim is complete.

The complete original/current records are in `audit/audit-matrix.json`, `audit/old-to-new-mapping.json`, `audit/requirements-traceability.json`, `audit/assertion-changes.json` and `audit/acceptance-review.json`. Each original case has source inputs, assertions, fixture/double evidence, classification rationale and a disposition. Existing boundary rows and native transport assertions are retained. The previous `baseline.json`, `scenario-splits.json` and equivalence records remain historical; the immutable current-audit source boundary is `artifacts/safety-audit-2026-12-11/baseline-source/`. No new equivalent coverage was assumed merely because a test passed.

## Run safely

Use an isolated local PostgreSQL test cluster. Fixtures create/drop `smartpool_test_<32 hex>` databases. Never use operational databases, camera credentials or Cloudinary accounts. The cluster used here listens on localhost:55439.

```powershell
$env:ConnectionStrings__DefaultConnection = 'Host=localhost;Port=55439;Database=smartpool_test;Username=postgres'
powershell -NoProfile -ExecutionPolicy Bypass -File backend/tests/run-safety-tests.ps1 -Level All -ListTests
powershell -NoProfile -ExecutionPolicy Bypass -File backend/tests/run-safety-tests.ps1 -Level Unit -Round 1
powershell -NoProfile -ExecutionPolicy Bypass -File backend/tests/run-safety-tests.ps1 -Level Integration -Round 1
powershell -NoProfile -ExecutionPolicy Bypass -File backend/tests/run-safety-tests.ps1 -Level System -Round 1
powershell -NoProfile -ExecutionPolicy Bypass -File backend/tests/run-safety-tests.ps1 -Level Acceptance -Round 1
```

`-Level All` executes all levels and returns a failing exit code if any stage fails. It continues collecting other stages after an ordinary test failure. `-CaseId` selects exactly one Fact, Theory row, Node or Python scenario. `-RetryFromTrx` selects only actual failed IDs; combine it with the appropriate level and an actual round number. Do not invent Round 2/3 results. Multiple real attempts within a round remain separately visible.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File backend/tests/run-safety-tests.ps1 -CaseId MSA-AL-UT-026-02 -Round 1
powershell -NoProfile -ExecutionPolicy Bypass -File backend/tests/run-safety-tests.ps1 -CaseId FE-UT-008-01 -Round 1
powershell -NoProfile -ExecutionPolicy Bypass -File backend/tests/run-safety-tests.ps1 -CaseId AI-UT-001-01 -Round 1
powershell -NoProfile -ExecutionPolicy Bypass -File backend/tests/run-safety-tests.ps1 -RetryFromTrx <failed.trx> -Level System -Round 2
```

Native initialization is driven by each selected case's capabilities, including native Integration tests. Installed FFmpeg, FFprobe, Python/ONNX and an available loopback WebRTC range are prepared before the relevant level. The runner does not install software or start external simulators. Native fixtures clean up their owned processes and views. Dedicated Cloudinary tests and the supplementary legacy external UI harness retain explicit opt-in skips when missing. The legacy harness is Integration wrapper coverage, not business acceptance.

For the explicitly configured simulator run:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools/testing/safety-report-simulator.ps1 -Action Start -Port 18554
$env:SMARTPOOL_SIMULATOR_TEST_URL = 'rtsp://127.0.0.1:18554/safetyreport1'
$env:SMARTPOOL_SIMULATOR_TEST_SECOND_URL = 'rtsp://127.0.0.1:18554/safetyreport2'
$env:SMARTPOOL_SIMULATOR_TEST_URLS = '["rtsp://127.0.0.1:18554/safetyreport1","rtsp://127.0.0.1:18554/safetyreport2","rtsp://127.0.0.1:18554/safetyreport3"]'
$env:SMARTPOOL_LIVE_BROWSER_SCRIPT = (Resolve-Path tools/camera-simulator/test-live-playback.mjs).Path
$env:SMARTPOOL_LIVE_PERF_SECONDS = '30'
```

The existing native browser harness has a configured 20 FPS smoke gate. It is retained as a technical regression configuration, not an approved business SLO. Source clips are `video_test_4.mp4` and `video_test_5.mp4`; the real-model run's observed alert branches and metrics are saved separately. No normal-swimming/drowning accuracy criterion or numerical business performance requirement is invented.

## Evidence and report generation

Current runs are stored under `artifacts/safety-audit-2026-12-11/round-N/<UTC timestamp>/`. TRX, Node JSONL, Python JSON, browser logs/screenshots, source hashes and run manifests preserve exact commands, installed versions and tested working-tree identity. Current result means the latest actual attempt for an ID; earlier failures and historical evidence remain visible. Missing evidence is Not Executed, never Passed. `audit/historical-reports/` preserves the pre-task reports unchanged. Baseline and run-level build/wrapper/environment failures remain in the raw audit evidence.

The source scanner is pinned to .NET 8 by its local global.json; invoke it from this directory:

```powershell
Push-Location backend/tests/Safety.TestCatalog
dotnet run --no-restore -- (Resolve-Path ../../..).Path (Join-Path (Resolve-Path ../../..).Path 'artifacts/safety-audit-2026-12-11/current-source.json')
Pop-Location
node backend/tests/Safety.TestCatalog/inspect-node.mjs (Get-Location).Path
node backend/tests/Safety.TestCatalog/inspect-browser.mjs (Get-Location).Path
python backend/tests/Safety.TestCatalog/register_current.py
python backend/tests/Safety.TestCatalog/validate.py
python backend/tests/Safety.TestCatalog/finalize_audit_metadata.py
python backend/tests/Safety.TestCatalog/report.py
node backend/tests/Safety.TestCatalog/build-workbooks.mjs
python backend/tests/Safety.TestCatalog/verify_workbooks.py
python backend/tests/Safety.TestCatalog/update_audit_docs.py
python backend/tests/Safety.TestCatalog/package_audit.py
```

Excel authoring requires the bundled `@oai/artifact-tool` runtime. This workstation resolves it through the existing `tools/testing/node_modules` junction to the bundled runtime dependencies; no repository dependencies or external package installation were used. The canonical builder is under Safety.TestCatalog so it is not hidden by the `/tools/testing/` ignore rule. The four workbooks are in `outputs/safety-audit-2026-12-11/`; each contains Test Cases, Setup and Run, Code and Mapping, Test Data lookup, Use-case index, Audit and Traceability and Evidence. Source values are split into readable lookup rows without discarding their contents. Formula counts exclude section bands. Signed Off By stays blank.

`classify_audit.py` and `reconcile_lifecycle.py` are one-time current-audit transforms. The older initialize/stamp/split scripts and `--legacy` report branches are historical transformations, not refresh commands. Do not rerun them on the finalized source.

## Known outcome and CI

`SC64-UT-EXP-001` deliberately remains a failing regression for confirmed production issue `SAFETY-EXP-001`: an older clear frame can cancel newer accepted risk evidence. Production files were not modified. No Skip or weakened assertion hides this failure. The ordinary backend CI's full-solution discovery will expose it until a separate production fix is reviewed. Existing backend/frontend CI still discovers the same projects/frameworks; reclassification is implemented in actual traits/catalog and the cross-project safety runner.

Automated Acceptance is not human UAT. The official requirements, dedicated remote-storage credentials, representative labelled footage and an authorized human sign-off remain explicit gaps or blockers in `audit/requirement-gaps.json` and the coverage matrix.
