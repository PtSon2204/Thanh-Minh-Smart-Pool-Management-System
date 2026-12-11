"""Explicit requirement-change record; never infer equivalent assertions from a green run."""
from audit_workflow import HERE, ROOT, load, save

renames = {
    'LiveSourceSessionChange_DiscardsInflightResult_ResetsTracker_AndPreservesPendingWarning':
        'LiveSourceSessionChange_DiscardsInflightResult_ResetsTracker_AndRetainsAutomaticallyCancelledWarning',
    'LiveWorkerFault_RestartsProcessAndTracking_WithoutResolvingPendingAlert':
        'LiveWorkerFault_RestartsProcessAndTracking_AndRetainsAutomaticallyCancelledAlert',
    'LiveWorkerProcessFault_RestartsRealOnnxWorker_AndPreservesPendingAlert':
        'LiveWorkerProcessFault_RestartsRealOnnxWorker_AndRetainsAutomaticallyCancelledAlert',
}
catalog = load(HERE/'catalog.json')
for old, new in renames.items():
    rows = [c for c in catalog['cases'] if c['method'] == old]
    for file in {r['file'] for r in rows}:
        path = ROOT/file
        path.write_text(path.read_text(encoding='utf-8').replace(old, new), encoding='utf-8')
    for row in rows:
        row['method'] = new
        row['audit_original_method'] = old
save(HERE/'catalog.json', catalog)

procedures = {
 'popup-lifecycle': ['Given an authorized lifeguard and controlled WARNING/CRITICAL risk input, observe escalation in one popup.',
    'End the risk through the real CameraAnalysisState. Verify automatic CANCELLED without a handler/incident, Vietnamese status and no restored popup after reload.',
    'Create a distinct active CRITICAL episode, review and acknowledge it. Verify one incident and one rescue announcement.'],
 'review-warning': ['Given an active WARNING with a snapshot, open alert details as LIFEGUARD.',
    'Acknowledge receipt. Reload the alert list.', 'Verify Đã tiếp nhận and no rescue incident.'],
 'manual-cancel': ['Open manual rescue as LIFEGUARD.', 'Open the confirmation and cancel.', 'Verify no activation request, alarm or incident.'],
 'manual-confirm': ['Open manual rescue as LIFEGUARD.', 'Confirm activation and observe the alarm.', 'Stop the local alarm; verify one Pending incident remains saved.'],
 'identity-switch': ['Receive a live operator popup.', 'Switch to CUSTOMER and request the alerts API.', 'Verify denied access and no subsequent operator popup or announcement.'],
 'roles': ['Open ADMIN, LIFEGUARD, CUSTOMER and SALES sessions.', 'Produce one controlled danger event through the real backend.', 'Verify authorized operators receive the alert and unauthorized users do not.'],
 'stale-http': ['Hold a real WARNING list response.', 'Escalate the same episode through SignalR, then release the original response.', 'Verify CRITICAL remains current; cancel the active alert.'],
 'expiry': ['Maintain matching risk evidence for longer than ten seconds.', 'Make analysis unavailable without confirming recovery.', 'Verify the unchanged ten-second fallback persists CANCELLED without a human handler or incident.'],
 'co-view': ['Open the same critical alert in two operator sessions.', 'Open WebRTC video in one session and keep matching risk present.', 'Verify the other operator retains the alert; cancel and verify shared terminal state.'],
 'speech': ['Acknowledge one CRITICAL alert.', 'Reload and rebroadcast incident/snapshot updates.', 'Verify notification deduplication and one stored incident.'],
 'no-speech': ['Disable the browser Speech API boundary.', 'Acknowledge an active CRITICAL alert.', 'Verify database commit succeeds independently of speech support.'],
 'reconnect': ['Disconnect the Hub while retaining real HTTP polling.', 'Introduce a missed alert at the polling boundary, reconnect and escalate.', 'Verify recovery and stale-severity 409 without creating an incident.'],
 'logout': ['Open an operator WebRTC view.', 'Logout and verify native view/peer/Hub cleanup.', 'Login again and verify resubscription and current alert synchronization.'],
 'manual-timeout': ['Confirm one manual rescue.', 'Observe one alarm despite HTTP/Hub echo.', 'Verify the configured local timeout closes the alarm while the incident remains saved.'],
 'manual-network': ['Block only the activation request at the browser network boundary.', 'Confirm rescue; observe local alarm and the unsaved warning.', 'Stop the alarm and verify no server incident was claimed.'],
 'overlay': ['Open native video with a controlled RTP-matched risk.', 'Send stale, mismatched-RTP and new-session metadata.', 'Verify measured overlay pixels follow only compatible current metadata.'],
 'list': ['Dismiss the popup locally while matching risk remains active; verify list actions remain available.',
    'Confirm risk clearance through actual analysis state and verify automatic CANCELLED; test a new episode and another track without reviving previous alerts.',
    'Create separate active episodes for manual cancellation and acknowledgement; verify stored status and incident effects.'],
 'history': ['Given two saved rescue incidents, open history as LIFEGUARD.', 'Search Acceptance East and inspect the matching description.', 'Search an unmatched term and verify an empty result.'],
 'thresholds': ['Open current AI thresholds as ADMIN.', 'Save confidence .83; submit invalid warning ratio .95 and observe validation feedback.',
    'Reload and verify only the last approved settings persisted.'],
 'legacy': ['Provide the optional legacy harness explicitly through SMARTPOOL_SAFETY_UI_SCRIPT.',
    'Run it against the isolated API/JWT fixture.', 'Record its actual exit result, or Skipped when the harness is unavailable; it is supplementary integration coverage, not acceptance sign-off.'],
}
save(HERE/'acceptance-procedures.json', procedures)
save(HERE/'audit/requirement-gaps.json', [
    dict(id='REQ-GAP-001', issue='Official SRS/use-case acceptance documents are not present in the repository; connected Google Drive requires reauthentication.',
        consequence='SC-64 through SC-68 remain proposed scenario identifiers; no official UC identity or human approval is asserted.'),
    dict(id='REQ-GAP-002', issue='No approved numerical end-to-end latency, FPS, throughput or recovery SLO was found.',
        consequence='Existing technical test bounds are fixture/configuration guards, not approved business performance thresholds. Measurements are reported separately.'),
    dict(id='REQ-GAP-003', issue='Dedicated Cloudinary test-account credentials are not supplied.',
        consequence='Opt-in real Cloudinary tests report their actual skip; loopback upload contract tests do not claim remote storage verification.'),
    dict(id='REQ-GAP-004', issue='No authorized human UAT sign-off is available.', consequence='Signed Off By remains empty in every acceptance row.'),
    dict(id='REQ-GAP-005', issue='The production fallback is a constant ten seconds, not a configurable setting.',
        consequence='Tests use the ten-second source/task contract and do not invent a configuration UI.'),
    dict(id='REQ-GAP-006', issue='The external legacy UI harness is not supplied.',
        consequence='Keep its independently runnable supplementary Integration case as Skipped; repository-owned business browser journeys cover the five proposed use cases.'),
])
save(HERE/'audit/production-defects.json', [dict(id='SAFETY-EXP-001', status='Confirmed by failing regression',
    test_id='SC64-UT-EXP-001', source='backend/src/SmartPool.Application/Features/SafetyMonitoring/AlertExpiryTracker.cs',
    requirement='Older analysis must not override accepted newer risk evidence; stale expiry must not cancel a current alert.',
    reproduction=['Create a pending warning observed 30 seconds ago.', 'Accept matching current risk evidence at T.',
        'Pass a clear Connected frame observed at T-1 second, then evaluate at T.'],
    expected='The newer matching risk remains active.', actual='HasExpired returns true immediately.',
    proposed_fix='Before applying clear/episode transitions, reject frames older than the last accepted evidence timestamp; add a per-camera observation/version check before committing a delayed expiry sweep.',
    production_fix_applied=False)])
print('Updated lifecycle names, scenario procedures, explicit requirement gaps and production defect record.')
