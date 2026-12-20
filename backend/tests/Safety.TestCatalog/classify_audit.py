"""Reviewed component-purpose classification; retain all original executable IDs.

The legacy UT/ST/AT spelling is deliberately stable. TestLevel and catalog.level
are authoritative; no transport assertion is deleted to obtain cleaner counts.
"""
import ast
import collections
import hashlib
import json
import re
from pathlib import Path
from audit_workflow import ART, HERE, ROOT, load, save

SYSTEM_METHODS = {
    'SafetySystem_EngineEscalation_RequiresReviewedHttpAcknowledgement_AndPublishesCommittedIncident',
    'SimulatorBrowserPlayback_ThreeRealCameras_ReportsFrameCadenceAndHandlesShortStalls',
    'SimulatorRtsp_ExercisesExistingLivePipeline_WithRealModelAndDatabase',
}
ACCEPTANCE_METHODS = {
    'SafetyOperator_ReviewsEscalatedLiveAlert_CreatesOneIncidentAndAnnouncement',
    'Lifeguard_CancelsManualRescueConfirmation_SendsNoActivation',
    'Lifeguard_ConfirmsAndStopsManualRescue_KeepsIncidentPending',
    'LiveRisk_OperatorAndNonOperatorSessions_ReceiveOnlyAuthorizedPopups',
    'ManualRescue_NetworkUnavailable_ShowsUnsavedAlarmAndAllowsStop',
}
COMPONENT_WORKER_METHODS = {
    'F02_CriticalAcceptedIntoRam_ShouldNotDisappearWhenDiskOutboxIsFull',
    'SlowWarnings_LeaveCapacityForEscalationOfTheSameEpisode',
    'SlowEpisode_DoesNotBlockOtherCameras_AndDuplicateEpisodeIsNotUploadedConcurrently',
    'StageAcceptedWarning_DiskFullThenAvailable_PreservesUntilDurable',
    'WorkerRecordsBroadcastOutcomeWithPayloadIdentityAndTiming',
    'ThreeCamerasStayBoundedAndIndependent_WithoutWorseningHealthyBroadcasts',
    'CoalescesMetadata_WithoutBlockingFramesOnSlowClients',
    'F05_HealthyCameraMetadata_ShouldNotWaitForSevenOtherSendTimeouts',
}
QUEUE_UNIT_GUARDS = {
    'StageSnapshot_InvalidRenderedJpeg_RejectsWithoutStaging',
    'StageSnapshot_InvalidSourceJpeg_RejectsWithoutStaging',
}
USE_CASE_NAMES = {
    'SC-64': 'Monitor cameras and safety alerts',
    'SC-65': 'Acknowledge an alert',
    'SC-66': 'Trigger an alert manually',
    'SC-67': 'Search incident history',
    'SC-68': 'Update AI alert thresholds',
}

def purpose(case, code):
    """Map actual asserted operation, with secondary references and source anchors."""
    method = case['method']
    if re.search(r'Threshold|RiskOptions|Configuration', method) and re.search(r'threshold|RiskOptions|Options', code, re.I):
        return 'SC-68', ['SC-64']
    if re.search(r'IncidentReader|IncidentStatistics|IncidentReport|IncidentHistory|ListIncidents|SearchIncident|History', method):
        return 'SC-67', ['SC-65', 'SC-66']
    if re.search(r'Manual|ActivateSafety|Activation|Rescue', method) and not re.search(r'RiskDecisionEngine|Recovery', method):
        return 'SC-66', ['SC-67']
    if re.search(r'Acknowledg|HandleAsync|HandleAlert|CancelExpired|CancelAlert|StaleSeverity|ReviewedHttp|CancelFrom|PopupEscalat|Incident_Without', method):
        return 'SC-65', ['SC-64', 'SC-67']
    return 'SC-64', []

def classify(case, method):
    name, code = case['method'], method.get('body', '') or ''
    if name == 'SafetyBrowser_ConfiguredLegacyHarness_EnforcesOperatorAccess':
        return 'Integration', 'Only the external harness process/API contract is observable in this repository; unavailable harness contents cannot establish a System or Acceptance objective.'
    if name in ACCEPTANCE_METHODS:
        return 'Acceptance', 'Actor journey in real frontend/HTTP/Hub/PostgreSQL; assertions validate visible business outcome. Controlled AI input is disclosed.'
    if name in SYSTEM_METHODS:
        return 'System', 'Assembled application journey across external interfaces, persisted outcomes and notifications; substituted inference boundary is disclosed where used.'
    if case['level'] == 'Acceptance':
        return 'System', 'Browser regression checks assembled behavior (ordering, timers, subscriptions, RTP or API compatibility), not a documented business acceptance criterion.'
    if case['level'] == 'System':
        return 'Integration', 'Primary assertions concern component/protocol/storage or process interaction; native RTSP/RTP/WebRTC/model assertions are retained.'
    if name in COMPONENT_WORKER_METHODS:
        return 'Integration', 'Executes a real background worker with collaborating state/queue/dispatcher; mocked network boundary does not make component interaction isolated logic.'
    if 'AlertSnapshotQueueTests.cs' in case['file'] and name not in QUEUE_UNIT_GUARDS:
        return 'Integration', 'Primary assertion verifies durable outbox files, shutdown drain, capacity against disk or recovery through another queue instance.'
    if case['framework'] == 'node' and (
        '/hooks/useLiveAlertActions.test.mjs' in case['file']
        or case['id'] in {'FE-UT-114-01', 'FE-UT-115-01', 'FE-UT-116-01', 'FE-UT-117-01'}):
        return 'Integration', 'Executes the actual hook with real state/reconciliation helpers and controlled HTTP/stream boundaries; verifies component collaboration without network.'
    if case['level'] == 'Integration':
        return 'Integration', 'Actual assertions verify API/auth/service/repository, persistence, transaction, media or external interface interactions.'
    return 'Unit', 'Primary object is isolated logic/state/policy or a service with mocked collaborators; a local fixture alone does not change the test level.'

def capabilities(case, method):
    code = method.get('code', '') or ''
    attrs = [a['name'] for a in method.get('attributes', [])]
    deps = set()
    if case.get('class_name', '').endswith('.SafetyMonitoringTests') or 'SmartPoolDbContext' in code:
        deps.add('postgresql')
    if any(a in attrs for a in ['CameraFact', 'CameraTheory', 'NativeSafetyFact', 'NativeSafetyTheory', 'LiveCrashTheory', 'SimulatorLiveFact', 'LiveBrowserPlaybackFact']):
        deps.add('native')
    if 'Browser' in case['method'] or 'SafetyReportBrowserFact' in attrs or 'SafetyLegacyUiFact' in attrs:
        deps.add('browser')
    if any(s in code for s in ['RTCPeerConnection', 'streams.OpenAsync', 'OpenView', 'RunBrowserEdgeScenarioAsync']):
        deps.update(['webrtc', 'native'])
    if 'Simulator' in ''.join(attrs) or 'LiveBrowserPlaybackFact' in attrs:
        deps.add('simulator')
    if 'RunBrowserEdgeScenarioAsync' in code:
        deps.update(['native', 'webrtc', 'browser'])
    if 'realCloudinary: true' in code or 'CloudinaryFact' in ''.join(attrs):
        deps.add('cloudinary-test-account')
    return sorted(deps)

def main():
    original = load(ART/'original-catalog.json')
    source = load(ART/'original-source.json')
    methods = {(m['file'], m['name']): m for m in source['methods']}
    node = load(ROOT/'artifacts/safety-test-standardization/node-source.json')
    node_by_id = {r['id']: r for r in node}
    py_source = (ROOT/'backend/tests/ai/unit/test_tracking.py').read_text(encoding='utf-8')
    py_tree = ast.parse(py_source)
    py = {n.name: ast.get_source_segment(py_source, n) for n in ast.walk(py_tree) if isinstance(n, ast.FunctionDef)}
    audit, cases = [], []
    for old in original['cases']:
        case = dict(old)
        key = (old['file'], old['method'])
        if old['framework'] == 'xunit':
            method = methods[key]
            code = method['body'] or ''
            assertions = method['assertions']
            inputs = method['inputs']
            fixtures = [s['code'] for s in source['supports'] if s['file'] == old['file']]
            # Shared partial class fixture is part of every affected case's setup.
            if old['class_name'].endswith('.SafetyMonitoringTests'):
                fixtures += [s['code'] for s in source['supports'] if s['file'].endswith('/SafetyMonitoringTests.cs') or s['file'].endswith('/SafetyMonitoringApiTests.cs')]
        elif old['framework'] == 'node':
            row = node_by_id[old['id']]
            code = row['code']
            method = dict(body=code, code=code, attributes=[])
            assertions, inputs, fixtures = row['assertions'], row['declarations'], row['helpers']
        else:
            code = py[old['method']]
            method = dict(body=code, code=code, attributes=[])
            assertions = [line.strip() for line in code.splitlines() if 'self.assert' in line]
            inputs, fixtures = [{'source': code}], ['Controlled detections; local clip JSON fixture; production worker tracking functions loaded without ONNX inference.']
        level, reason = classify(old, method)
        primary, secondary = purpose(old, code)
        case.update(level=level, legacy_ids=[old['id']], primary_use_case=primary,
            secondary_use_cases=secondary, requirement_status='Proposed acceptance scenario; official SRS/UC identity not available',
            capabilities=capabilities(old, method), classification_reason=reason)
        if old['framework'] == 'xunit':
            case['project'] = '/'.join(old['file'].split('/')[:3])+'/'+old['file'].split('/')[2]+'.csproj'
        audit.append(dict(existing_id=old['id'], existing_level=old['level'], source_file=old['file'],
            method=old['method'], row=old.get('row', 0), actual_object=method.get('calls') or re.findall(r'new\s+([A-Za-z][\w.]*)', code),
            actual_inputs=dict(parameters=dict(zip(old.get('parameters', []), old.get('args', []))), declarations=inputs),
            real_dependencies_and_doubles=dict(capabilities=case['capabilities'], fixture_source=fixtures,
                source_sha256=hashlib.sha256((ROOT/old['file']).read_bytes()).hexdigest()),
            actual_assertions=assertions, body=code, primary_use_case=primary, secondary_use_cases=secondary,
            proposed_level=level, decision='KEEP' if level == old['level'] else 'RECLASSIFY', reason=reason,
            missing_assertions_or_coverage=[], replacement_ids=[old['id']], assertion_change='None; original assertions preserved by classification'))
        cases.append(case)
    save(HERE/'catalog.json', {**original, 'classification_version': '2026-12-11', 'cases': cases})
    save(HERE/'audit/audit-matrix.json', audit)
    save(HERE/'audit/old-to-new-mapping.json', [dict(old_id=r['existing_id'], new_id=r['replacement_ids'][0],
        old_level=r['existing_level'], new_level=r['proposed_level'], decision=r['decision']) for r in audit])
    save(HERE/'audit/requirements-traceability.json', [dict(id=k, name=v,
        identity_status='User-supplied scenario identifier; not verified as an official use-case ID',
        requirement_sources=['Current task business scenarios', 'Repository implementation and existing regression plans'],
        cases_by_level={level: [c['id'] for c in cases if c['primary_use_case'] == k and c['level'] == level]
            for level in ['Unit', 'Integration', 'System', 'Acceptance']}) for k, v in USE_CASE_NAMES.items()])
    # Update only TestLevel; preserve Fact displays, Theory row IDs and assertions.
    updates = collections.defaultdict(dict)
    for case in cases:
        if case['framework'] == 'xunit':
            updates[case['file']][case['method']] = case
    for file, rows in updates.items():
        text = (ROOT/file).read_text(encoding='utf-8-sig')
        for name, case in rows.items():
            method = methods[(file, name)]
            original_code = method['code'].replace('\r\n', '\n')
            rewritten = re.sub(r'Trait\("TestLevel",\s*"[^"]+"\)', 'Trait("TestLevel", "'+case['level']+'")', original_code)
            if 'Trait("UseCase"' not in rewritten:
                rewritten = rewritten.replace('[Trait("SafetyScope", "true")]', '[Trait("SafetyScope", "true")]\n    [Trait("UseCase", "'+case['primary_use_case']+'")]')
            if text.count(original_code) != 1:
                raise RuntimeError('Unsafe source replacement: '+file+': '+name)
            text = text.replace(original_code, rewritten, 1)
        (ROOT/file).write_text(text, encoding='utf-8')
    print('Audit rows:', len(audit), 'Decisions:', dict(collections.Counter(r['decision'] for r in audit)))
    print('Levels:', dict(collections.Counter(c['level'] for c in cases)))

if __name__ == '__main__':
    main()
