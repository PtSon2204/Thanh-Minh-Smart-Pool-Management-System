"""Explicit business coverage/gaps and current static source inventory."""
import ast
import hashlib
import json
import re
from pathlib import Path
from audit_workflow import ART, HERE, ROOT, load, save

catalog = load(HERE/'catalog.json')
cases = catalog['cases']
by_id = {c['id']:c for c in cases}
parsed = load(ART/'current-source.json')
methods = {(m['file'],m['name']):m for m in parsed['methods']}
procedures=load(HERE/'acceptance-procedures.json')
procedures['history']=['Given two saved rescue incidents, open history as LIFEGUARD.',
    'Search Acceptance East; select Camera AI to see no matching row, then Cứu hộ viên to restore the matching manual incident.',
    'Inspect the matching description. Search an unmatched term and verify an empty result.']
procedures['thresholds']=['Open current AI thresholds as ADMIN.',
    'Save confidence .83; submit invalid warning ratio .95 and observe validation feedback.',
    'Reload to verify the last accepted values, then verify LIFEGUARD has a read-only form.']
procedures['threshold-effect']=['With an ADMIN fixture session, verify that .8 drowning detections are rejected at confidence threshold .9.',
    'Use the threshold form to save confidence .7 and confirm the change.',
    'Feed the same controlled detections to the existing engine and observe a WARNING for Camera A.']
procedures['logout']=['Open an operator WebRTC view using the supplied LIFEGUARD session.',
    'Clear that auth session and verify native view/peer/Hub cleanup.',
    'Restore the fixture auth session and verify resubscription and current alert synchronization; no login form is exercised.']
procedures['manual-network']=['Set the operator browser context offline.',
    'Confirm rescue; observe the local alarm and the explicit unsaved warning.',
    'Stop the alarm, restore networking and verify that no server incident was created.']
save(HERE/'acceptance-procedures.json',procedures)

def ids_matching(expression, code_expression=None):
    result=[]
    for case in cases:
        if not re.search(expression, case['method']): continue
        if code_expression and not re.search(code_expression, methods.get((case['file'],case['method']),{}).get('code','')): continue
        result.append(case['id'])
    return result

requirements=[]
def criterion(use_case, number, description, ids=(), additional=(), gap=''):
    selected=list(dict.fromkeys([*ids,*additional]))
    missing=set(selected)-set(by_id)
    if missing: raise RuntimeError('Unknown requirement mapping: '+str(missing))
    requirements.append(dict(id=f'{use_case}-{number:02}', use_case=use_case, description=description,
        source='Current user task; as-built behavior checked against linked executable source. Official SRS identity unverified.',
        automated_cases=[dict(id=i, level=by_id[i]['level'], primary=by_id[i]['primary_use_case']==use_case) for i in selected],
        coverage_status='Gap / partial coverage' if gap else 'Executable coverage; acceptance approval pending', gap=gap,
        human_signed_off_by=''))

criterion('SC-64',1,'View available cameras and search by name/location',['CAM-ST-017-01'], ids_matching('CameraSearch_ApiFilters|SearchCameras_NameOrLocation'))
criterion('SC-64',2,'View live video from a selected camera',['CAM-ST-017-01','CAM-ST-022-01'])
criterion('SC-64',3,'Monitor normal-swimming footage without false danger',['SC64-ST-AI-001'],additional=ids_matching('EngineToPostgres_RejectsWeakEvidence'),
    gap='Controlled normal detections are covered, but no approved labelled normal-swimming video and accuracy criterion is available. Native blue/clip playback does not establish absence of false positives on representative swimmers.')
criterion('SC-64',4,'Sustained danger displays WARNING and escalates to CRITICAL',['MSA-HI-ST-001-01','RT-AT-002-01-01','SC64-ST-AI-002'],
    gap='Business state transitions use controlled detection/risk input. The real-model pipeline is separately executed but conditional alert branches are not claimed when the supplied clip produces no alert.')
criterion('SC-64',5,'Risk clearance automatically cancels without a human handler or incident',['SC64-IT-EXP-001','RT-AT-002-01-01','MSA-AL-AT-002-01'])
criterion('SC-64',6,'Missing current evidence follows the ten-second fallback',['SC64-IT-EXP-004','RT-AT-001-01-03'])
criterion('SC-64',7,'View complete alert details, snapshot and understandable Vietnamese status',['RT-AT-002-01-01','SC65-AT-001'],
    gap='Stored snapshot URL/identity and displayed details are covered. Controlled HTTPS images and test doubles do not prove dedicated Cloudinary image delivery; opt-in remote-storage cases are skipped without test credentials.')
criterion('SC-64',8,'Monitor multiple cameras and preserve camera/metadata association',['CAM-ST-017-01'],ids_matching('Parallel|ThreeCameras|AnalysisCapture_ConcurrentReaders'))
criterion('SC-64',9,'Restore monitoring after RTSP interruption',additional=ids_matching('SimulatorReconnect|RealRtspSourceRestart'),
    gap='Native RTSP/WebRTC reconnection contracts are Integration coverage. A complete operator business journey across an independently interrupted physical RTSP camera remains unverified.')
criterion('SC-64',10,'Restore monitoring after inference process crash or hang',['MSA-AL-ST-002-01','MSA-AL-ST-002-02','MSA-AL-ST-004-01','MSA-AL-ST-004-02'],
    gap='Process recovery and new tracking sessions are verified at Integration scope. No claim that a forced process fault alone proves end-user recovery or confirmed swimmer safety.')
criterion('SC-64',11,'Deliver realtime danger only to authorized operators',['RT-AT-001-01-01','RT-ST-002-01'])
criterion('SC-64',12,'Reject unauthorized monitoring access',additional=ids_matching('SafetyOperator_SwitchesToCustomer|PoliciesRestrict|Anonymous|Unauthorized'),
    gap='Per-endpoint role matrices and browser identity changes are covered. Official role/use-case matrix is unavailable; source policies are characterized rather than declared approved.')
criterion('SC-64',13,'Verify defined performance and resource limits',['CAM-ST-017-01'],ids_matching('Capacity|BoundsMemory|ReservesCriticalCapacity|FrameSamplingIsRateLimited'),
    gap='Technical bounds and observed native cadence are retained. No approved numerical FPS, latency, throughput or recovery SLO was found; observations are not business acceptance thresholds.')
criterion('SC-64',14,'Old/future/other-camera evidence and reused episodes cannot retain a previous risk',['SC64-UT-EXP-001','SC64-IT-EXP-005'],ids_matching('ReplayedObservation|NewerClearAfter|OlderRiskAfter|ReconnectedCamera|UnrelatedOrOldClearFrame|SameTrackInNewEpisode|LatchedTrack|StaleEvidenceOrFuture'))

criterion('SC-65',1,'Acknowledge an active WARNING',['SC65-AT-001'])
criterion('SC-65',2,'Acknowledge a CRITICAL emergency and notify operators',['MSA-HI-ST-001-01','RT-AT-002-01-01'])
criterion('SC-65',3,'Cancel an active alert',['MSA-AL-AT-002-01'],ids_matching('WarningAcknowledgementAndCancellation_DoNotCreateIncident'))
criterion('SC-65',4,'Reject outdated severity without an incident',['MSA-HI-ST-001-01'],ids_matching('StaleSeverity|StaleWarningPopup'))
criterion('SC-65',5,'Two operators cannot create duplicate incidents',['MSA-HI-IT-016-01'],ids_matching('TwoOperators|Concurrent.*Acknowledg|ConcurrentEpisodeWriters'))
criterion('SC-65',6,'Acknowledgement and expiry preserve the winning transaction',['SC65-IT-EXP-002','SC64-IT-EXP-001'])
criterion('SC-65',7,'Reject actions against an automatically cancelled alert',['SC64-IT-EXP-001'])
criterion('SC-65',8,'Outdated expiry cannot overwrite an escalated alert',['SC65-IT-EXP-003'])
criterion('SC-65',9,'Reload preserves alert/incident state and notification outcome',['SC65-AT-001','RT-AT-002-01-01','RT-AT-001-01-05'])

criterion('SC-66',1,'A lifeguard can activate rescue and operators receive a notification',['SC66-ST-001','RT-AT-002-01-03'])
criterion('SC-66',2,'Cancel confirmation without activation',['RT-AT-002-01-02'])
criterion('SC-66',3,'Stop the active local alarm without deleting the rescue incident',['RT-AT-002-01-03','RT-AT-001-01-09'])
criterion('SC-66',4,'Network outage is clearly shown without falsely claiming persistence',['RT-AT-001-01-10'])
criterion('SC-66',5,'Unauthorized users cannot activate rescue',['SC66-ST-001'],ids_matching('ActivateSafetyAlert|Manual.*Unauthorized'))
criterion('SC-66',6,'Define manual-rescue notification recipients',['RT-ST-002-01'],
    gap='Current implementation broadcasts manual safety_alert to all authenticated Hub clients, including CUSTOMER. Official authorized-recipient policy is absent; this is characterized and flagged for requirement clarification, not silently changed.')

criterion('SC-67',1,'View and locate saved manual and AI incident history',['SC67-ST-001','SC67-AT-001','MSA-HI-ST-001-01','MSA-HI-IT-013-01'])
criterion('SC-67',2,'Search supported text criteria and combine source/status filters',['SC67-ST-001','SC67-AT-001'],ids_matching('SearchIncidents_'))
criterion('SC-67',3,'Pagination returns distinct records and correct filtered counts',['SC67-ST-001'],ids_matching('SearchIncidents_FirstPage|IncidentPagination|Incident.*Pagination'))
criterion('SC-67',4,'Inspect complete details of the correct incident',['SC67-ST-001','SC67-AT-001'])
criterion('SC-67',5,'Empty results and unauthorized access',['SC67-ST-001','SC67-AT-001'],ids_matching('Incident.*Unauthorized|SafetyOperatorCanViewAlert'))
criterion('SC-67',6,'Date boundaries and combined date/source/text filters',additional=ids_matching('SearchIncidents_', 'FromDate|ToDate'),
    gap='Date predicates are checked at repository/API scope where linked. A complete browser journey for combined date boundaries and pagination is not yet implemented.')

criterion('SC-68',1,'View the current AI configuration',['SC68-ST-001','SC68-AT-001'])
criterion('SC-68',2,'ADMIN saves valid configuration',['SC68-ST-001','SC68-AT-001','CFG-IT-001-01'])
criterion('SC-68',3,'Invalid changes show validation errors and preserve the last accepted settings',['SC68-ST-001','SC68-AT-001'],ids_matching('InvalidThresholdBoundary'))
criterion('SC-68',4,'Updated thresholds reach active monitoring configuration',['CFG-IT-001-01','CFG-IT-010-01','SC68-ST-001','SC68-AT-002'],ids_matching('HotReload|ThresholdSnapshots'),
    gap='Live provider/engine interaction is covered with controlled evidence. No approved real-footage before/after danger-accuracy criterion is available for business acceptance.')
criterion('SC-68',5,'Reload/restart retains the stored configuration',['SC68-ST-001','SC68-AT-001'])
criterion('SC-68',6,'LIFEGUARD is read-only and unauthorized users cannot change thresholds',['SC68-ST-001','SC68-AT-001'],ids_matching('GetSafetyThresholds_Anonymous|Threshold.*Forbidden|PoliciesRestrict'))
save(HERE/'audit/requirements-coverage-matrix.json', requirements)
for case in cases:
    case['requirement_refs']=[r['id'] for r in requirements if any(x['id']==case['id'] for x in r['automated_cases'])]
    case['requirement_support']='Explicit criterion evidence' if case['requirement_refs'] else 'Technical regression supporting the primary scenario; no additional business criterion inferred'
save(HERE/'catalog.json',catalog)

audit=load(HERE/'audit/audit-matrix.json')
save(HERE/'audit/old-to-new-mapping.json', [dict(old_id=a['existing_id'],new_ids=a['replacement_ids'],
    old_level=a['existing_level'],new_level=by_id[a['existing_id']]['level'],
    old_method=a['method'],new_method=by_id[a['existing_id']]['method'],decision=a['decision']) for a in audit if a['existing_level']!='New'])

# Static scope only. Runtime snapshots, generated output and credentials are not source inventory.
files={c['file'] for c in cases}
files.update(parsed['files'])
for directory in ('backend/src/SmartPool.Application/Features/SafetyMonitoring',
    'backend/src/SmartPool.Application/Features/ManageSafetyAlerts',
    'backend/src/SmartPool.Infrastructure/SafetyMonitoring','backend/src/SmartPool.Infrastructure/Cameras',
    'frontend/thanh-minh-smart-pool/src/features/safety','frontend/thanh-minh-smart-pool/src/pages/admin/safety'):
    files.update(p.relative_to(ROOT).as_posix() for p in (ROOT/directory).rglob('*')
        if p.is_file() and p.suffix in ('.cs','.js','.jsx','.mjs','.py'))
for path in (ROOT/'backend/tests/Safety.TestCatalog').glob('*'):
    if path.suffix in ('.cs','.py','.mjs','.json','.csproj') and path.name!='scope-inventory.json': files.add(path.relative_to(ROOT).as_posix())
files.update(['backend/tests/run-safety-tests.ps1','backend/ai/worker.py','backend/tests/ai/unit/test_tracking.py',
    'backend/tests/SmartPool.IntegrationTests/SafetyMonitoring/ControlledObservationBoundary.cs',
    'backend/tests/SmartPool.IntegrationTests/SafetyMonitoring/Browser/safety-real-model.mjs',
    'backend/tests/Safety.TestCatalog/build-workbooks.mjs', 'backend/src/SmartPool.API/Controllers/AlertsController.cs',
    'backend/src/SmartPool.API/Controllers/SafetyAlertsController.cs','backend/src/SmartPool.API/Controllers/ThresholdsController.cs',
    'backend/src/SmartPool.Infrastructure/Persistence/Repositories/MonitoringRepository.cs',
    'backend/src/SmartPool.Infrastructure/Persistence/Repositories/SafetyMonitoring/SafetyIncidentReader.cs',
    'backend/tests/SmartPool.IntegrationTests/IntegrationTestDatabase.cs',
    'backend/tests/SmartPool.IntegrationTests/IntegrationTestSettings.cs',
    'frontend/thanh-minh-smart-pool/tests/support/safetyCase.mjs',
    'backend/tests/ai/fixtures/two_swimmers_detections.json',
    'backend/src/SmartPool.Domain/Entities/Warning.cs', 'backend/src/SmartPool.Domain/Entities/Incident.cs'])
inventory=[]
for file in sorted(files):
    path=ROOT/file
    content=path.read_bytes()
    inventory.append(dict(file=file,sha256=hashlib.sha256(content).hexdigest(),lines=len(content.splitlines()),
        functions=[m['name'] for m in parsed['methods'] if m['file']==file],
        role='Executable test' if any(c['file']==file for c in cases) else 'Production dependency, fixture, runner or audit tooling'))
save(HERE/'scope-inventory.json',inventory)
save(HERE/'audit/source-review-index.json',dict(original_snapshot='artifacts/safety-audit-2026-12-11/baseline-source',
    original_case_count=676, current_case_count=len(cases), source_files=inventory,
    limitation='External legacy harness and official SRS are unavailable; no content review is claimed for either.'))
print('Wrote',len(requirements),'business criteria, original-case mapping and',len(inventory),'static source inventory records.')
