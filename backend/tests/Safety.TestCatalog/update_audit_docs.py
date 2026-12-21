"""Publish current English documentation; preserve every pre-task report separately."""
import collections
import importlib.metadata
import json
import shutil
import subprocess
import sys
from datetime import datetime, timezone
from pathlib import Path
from audit_workflow import ART, HERE, ROOT, load, save

summary=load(HERE/'audit/current-execution.json')
catalog=load(HERE/'catalog.json')
data=load(HERE/'audit/report-data.json')
historical=HERE/'audit/historical-reports'
historical.mkdir(parents=True,exist_ok=True)
for file in (HERE/'reports').glob('*'):
    if file.is_file() and not (historical/file.name).exists():
        shutil.copy2(file,historical/file.name)
if not (historical/'README-before-audit.md').exists(): shutil.copy2(HERE/'README.md',historical/'README-before-audit.md')

readme='''# Safety Monitoring test audit and reproducible execution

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
powershell -NoProfile -ExecutionPolicy Bypass -File backend/tests/support/safety-testing/safety-report-simulator.ps1 -Action Start -Port 18554
$env:SMARTPOOL_SIMULATOR_TEST_URL = 'rtsp://127.0.0.1:18554/safetyreport1'
$env:SMARTPOOL_SIMULATOR_TEST_SECOND_URL = 'rtsp://127.0.0.1:18554/safetyreport2'
$env:SMARTPOOL_SIMULATOR_TEST_URLS = '["rtsp://127.0.0.1:18554/safetyreport1","rtsp://127.0.0.1:18554/safetyreport2","rtsp://127.0.0.1:18554/safetyreport3"]'
$env:SMARTPOOL_LIVE_BROWSER_SCRIPT = (Resolve-Path backend/tests/system/camera/test-live-playback.mjs).Path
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

Excel authoring requires the bundled `@oai/artifact-tool` runtime. This workstation resolves it through the existing `backend/tests/support/safety-testing/node_modules` junction to the bundled runtime dependencies; no repository dependencies or external package installation were used. The canonical builder is under Safety.TestCatalog so it is not hidden by the `/backend/tests/support/safety-testing/` ignore rule. The four workbooks are in `outputs/safety-audit-2026-12-11/`; each contains Test Cases, Setup and Run, Code and Mapping, Test Data lookup, Use-case index, Audit and Traceability and Evidence. Source values are split into readable lookup rows without discarding their contents. Formula counts exclude section bands. Signed Off By stays blank.

`classify_audit.py` and `reconcile_lifecycle.py` are one-time current-audit transforms. The older initialize/stamp/split scripts and `--legacy` report branches are historical transformations, not refresh commands. Do not rerun them on the finalized source.

## Known outcome and CI

`SC64-UT-EXP-001` deliberately remains a failing regression for confirmed production issue `SAFETY-EXP-001`: an older clear frame can cancel newer accepted risk evidence. Production files were not modified. No Skip or weakened assertion hides this failure. The ordinary backend CI's full-solution discovery will expose it until a separate production fix is reviewed. Existing backend/frontend CI still discovers the same projects/frameworks; reclassification is implemented in actual traits/catalog and the cross-project safety runner.

Automated Acceptance is not human UAT. The official requirements, dedicated remote-storage credentials, representative labelled footage and an authorized human sign-off remain explicit gaps or blockers in `audit/requirement-gaps.json` and the coverage matrix.
'''
readme=readme.replace('**687 cases**',f"**{summary['current_cases']} cases**").replace('Eleven missing scenarios were added.',
    'The first audit added eleven scenarios. This continuation preserves all 687 baseline cases and adds seven ordering regressions, one actual-worker regression, one threshold-effect acceptance journey and two strict labelled-model scenarios. The last two remain blocked without ground truth.')
old_known=readme[readme.index('`SC64-UT-EXP-001` deliberately'):readme.index('\n\nAutomated Acceptance')]
readme=readme.replace(old_known,
    '`SAFETY-EXP-001` is fixed in AlertExpiryTracker only. The unchanged SC64-UT-EXP-001 was reproduced failing before the fix and passes afterward. A separate accepted-observation watermark rejects older/equal timestamp replays; matching risk alone renews fallback. First valid observation wins at equal timestamps; a strictly newer clear/new episode may expire the old alert. The isolated production patch, root-cause trace and exact before/after evidence are in audit/production-defects.json and audit/production-fix.patch. Ordered manual-first and worker-first commit outcomes remain explicit integration checks. Existing CI still discovers the same projects and frameworks.')
readme=readme.replace('## Evidence and report generation','''## Strict labelled real-model scenarios

SC64-ST-AI-001 (normal) and SC64-ST-AI-002 (drowning) require SMARTPOOL_LABELLED_NORMAL_MANIFEST and SMARTPOOL_LABELLED_DROWNING_MANIFEST respectively. Each JSON manifest must contain label (NORMAL or DROWNING), labelledBy, video, videoSha256, model, modelSha256, startSeconds, endSeconds, testDurationSeconds and rtspUrl. Paths resolve against the repository. The declared source interval must be published on the specified loopback RTSP source by the test operator. The test records actual effective confidence/ratios/window/hold settings unchanged. Test duration is an explicit bounded fixture setting, not a latency SLO. No filename is treated as ground truth.

The drowning case also requires a dedicated Cloudinary test account. It cannot pass without WARNING followed by CRITICAL on the same alert ID, real-model tracking/inference, persisted remote image, correct camera/episode and a visible operator popup/details/live video. It cleans assets owned by its isolated database. It is currently Skipped with a Blocked reason because labelled manifests are unavailable. These unexecuted branches are not validation evidence; the requirements matrix retains the pixel-to-frame accuracy and full operational recovery gaps.

The previously unavailable external UI harness remains independently selectable and Skipped. Its implementation was never supplied, so assertion equivalence with a repository journey cannot honestly be established. Repository journeys cover declared operator business access separately; they do not silently replace unknown legacy assertions.

## Evidence and report generation''')
readme=readme.replace('node backend/tests/Safety.TestCatalog/build-workbooks.mjs',
    'python backend/tests/Safety.TestCatalog/editorial_report.py\npython backend/tests/Safety.TestCatalog/completion_evidence.py\nnode backend/tests/Safety.TestCatalog/build-workbooks.mjs')
readme=readme.replace('Formula counts exclude section bands.',
    'Main sheets contain readable English scripts and asserted-value contracts. Exact code, framework, single-case command, base source URL caveat and primary/secondary requirement references are in Code and Mapping. Assertion guards resolve each Theory row; unresolved runtime guards remain explicit. FE-UT-046-01 includes six interpolation positions and the near() tolerance. Formula counts exclude scenario and functional section bands.')
(HERE/'README.md').write_text(readme,encoding='utf-8')

for level in ('UNIT','INTEGRATION','SYSTEM','ACCEPTANCE'):
    shutil.copy2(HERE/'audit'/f'{level}_TEST_REPORT.md',HERE/'reports'/f'{level}_TEST_REPORT.md')
save(HERE/'reports/execution-summary.json',summary)
mapping=load(HERE/'audit/old-to-new-mapping.json')
lines=['# Safety Monitoring original-to-current mapping','',
    'Original automated IDs are retained. Level tokens in legacy IDs are not classification authority. Full source/assertion records are in ../audit/audit-matrix.json.','',
    '| Original ID | Current ID | Old level | Current level | Decision | Original method | Current method |',
    '|---|---|---|---|---|---|---|']
for row in mapping:
    lines.append('| '+' | '.join([row['old_id'],', '.join(row['new_ids']),row['old_level'],row['new_level'],row['decision'],row['old_method'],row['new_method']])+' |')
(HERE/'reports/TEST_CASE_MAPPING.md').write_text('\n'.join(lines)+'\n',encoding='utf-8')

lines=['# Safety Monitoring audit — current execution summary','',
    f"Original executable cases: **{summary['original_cases']}**. Current cases: **{summary['current_cases']}**. Additions: **{summary['additions']}**. Removed or merged executable IDs: **0**.",
    '', '| Level | Total | Passed | Failed | Skipped | Not Executed |','|---|---:|---:|---:|---:|---:|']
for level, counts in summary['counts'].items():
    lines.append('| '+level+' | '+str(sum(counts.values()))+' | '+' | '.join(str(counts.get(s,0)) for s in ('Passed','Failed','Skipped','Not Executed'))+' |')
transitions=collections.Counter((r['old_level'],r['new_level']) for r in mapping if r['old_level']!=r['new_level'])
lines += ['', 'Actual level migrations: '+ '; '.join(f'{old} → {new}: {count}' for (old,new),count in sorted(transitions.items()))+'. IDs remain stable.']
lines += ['', 'The initial audit added eleven cases. This continuation preserves all 687 prior cases and adds eleven: seven deterministic ordering Unit rows, one actual expiry-worker interaction, two strictly required real-model scenarios (blocked pending labelled fixtures) and one user-facing threshold-effect journey. No original boundary row was removed. Native protocol/storage tests retain their integration classification.',
    '', 'All five proposed business scenarios have System and automated Acceptance cases. The detailed 41-criterion matrix records partial scopes and blockers, including unapproved official UC mapping, real-footage accuracy and performance acceptance gaps. Automated acceptance has no human signature.',
    '', 'SAFETY-EXP-001 is fixed by the isolated AlertExpiryTracker change. The original failing expectation is unchanged; actual pre-fix and post-fix results are retained. A separate watermark blocks old/equal timestamp replays without renewing fallback. Deterministic manual-first handling and worker-first cancellation preserve committed decisions. Report guards prevent opposite Theory branches from appearing as simultaneous expected outcomes.',
    '', 'Current manifests and raw evidence: artifacts/safety-audit-2026-12-11/. Complete audit and mapping: backend/tests/Safety.TestCatalog/audit/. Four Excel reports: outputs/safety-audit-2026-12-11/. Prior reports are preserved under audit/historical-reports/.']
(HERE/'reports/REFACTOR_SUMMARY.md').write_text('\n'.join(lines)+'\n',encoding='utf-8')

save(HERE/'audit/resolved-test-defects.json',[
    dict(id='TEST-AUDIT-001',cases=['SC67-AT-001'],status='Fixed',reason='Empty-result selector matched a hidden SVG title; select the actual table placeholder.'),
    dict(id='TEST-AUDIT-002',cases=['SC68-AT-001'],status='Fixed',reason='Ant Design numeric-field accessible name differed; select the stable form field identifier.'),
    dict(id='TEST-AUDIT-003',cases=['SC68-AT-001'],status='Fixed',reason='Synchronize Popconfirm transitions and response promises before the next save.'),
    dict(id='TEST-AUDIT-004',cases=['SC68-ST-001'],status='Fixed',reason='Normalize the acknowledgement timestamp to PostgreSQL microseconds, then compare the exact persisted DTO before and after a rejected update.'),
])
env=dict(captured_utc=datetime.now(timezone.utc).isoformat(),python=sys.version,
    dotnet=subprocess.check_output(['dotnet','--list-sdks'],text=True).strip(),
    node=subprocess.check_output(['node','--version'],text=True).strip(), packages={})
for package in ('numpy','onnxruntime','onnxruntime-directml','ultralytics','scipy'):
    try: env['packages'][package]=importlib.metadata.version(package)
    except importlib.metadata.PackageNotFoundError: env['packages'][package]='Not installed under this distribution name'
for executable in ('ffmpeg','ffprobe'):
    resolved=shutil.which(executable)
    env[executable]=subprocess.check_output([resolved,'-version'],text=True,stderr=subprocess.STDOUT).splitlines()[0] if resolved else 'Unavailable'
save(HERE/'audit/environment.json',env)

assets=[]
for relative in ('model/best.onnx','tools/camera-simulator/videos/video_test_4.mp4','tools/camera-simulator/videos/video_test_5.mp4','backend/tests/ai/fixtures/two_swimmers_detections.json'):
    file=ROOT/relative
    if file.exists():
        import hashlib
        digest=hashlib.sha256()
        with file.open('rb') as stream:
            for chunk in iter(lambda:stream.read(1024*1024),b''): digest.update(chunk)
        assets.append(dict(file=relative,bytes=file.stat().st_size,sha256=digest.hexdigest()))
save(HERE/'audit/test-assets.json',assets)
observations=ART/'native-observations';observations.mkdir(exist_ok=True)
for relative in ('tools/camera-simulator/.runtime/live-acceptance.json','backend/.test-runtime/fluid-browser-results.json','backend/.test-runtime/fluid-three-cameras.png','backend/.test-runtime/fluid-server-diagnostics.json'):
    file=ROOT/relative
    if file.exists(): shutil.copy2(file,observations/file.name)
print('Updated current English docs/reports, preserved historical reports and recorded environment/assets/native observations.')
