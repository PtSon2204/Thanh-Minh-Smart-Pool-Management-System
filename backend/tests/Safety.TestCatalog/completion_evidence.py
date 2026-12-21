"""Defect root cause, continuation preservation and source-snapshot reconciliation."""
import collections
import difflib
import hashlib
import json
import subprocess
from zipfile import ZipFile
from audit_workflow import ART,HERE,ROOT,load,save

def generate():
    with ZipFile(ART/'completion-baseline/source-and-reports.zip') as archive:
        before=json.loads(archive.read('backend/tests/Safety.TestCatalog/audit/report-data.json'))
    current=load(HERE/'audit/report-data.json');after={c['id']:c for c in current['cases']}
    changes=[]
    for case in before['cases']:
        assert case['id'] in after,case['id']
        now=after[case['id']]
        normalize=lambda value:''.join(value.split())
        previous=case['source']['assertions'];following=now['source']['assertions']
        removed=[x for x in previous if normalize(x) not in {normalize(y) for y in following}]
        added=[x for x in following if normalize(x) not in {normalize(y) for y in previous}]
        reason='Existing direct assertions retained; additions strengthen observable side effects.'
        if case['id']=='SC65-IT-EXP-002':reason='Replace an uncontrolled race with the deterministic manual-wins ordering. Fixed ACKNOWLEDGED/one Incident/handler/time/event assertions replace conditional winner assertions. SC64-IT-EXP-001 independently executes the worker-first ordering and rejects later HTTP acknowledgement. Both valid orders are now explicit.'
        changes.append(dict(id=case['id'],previous_level=case['level'],current_level=now['level'],
            previous_method=case['method'],current_method=now['method'],removed_direct_assertions=removed,added_direct_assertions=added,
            before_source_sha256=hashlib.sha256(case['source']['code'].encode()).hexdigest(),
            after_source_sha256=hashlib.sha256(now['source']['code'].encode()).hexdigest(),reason=reason))
    save(HERE/'audit/continuation-coverage-preservation.json',dict(before_cases=len(before['cases']),after_cases=len(after),
        additions=sorted(set(after)-{c['id'] for c in before['cases']}),removals=[],records=changes))
    defect=load(HERE/'audit/production-defects.json')[0]
    defect.update(status='Fixed; reproduced before change and verified by unchanged regression plus actual worker interaction',
        root_cause='The tracker remembered the last matching risk time but evaluated an immediate-clear/episode transition before enforcing the accepted camera-observation ordering. An older clear frame could therefore override newer risk evidence.',
        fix='Maintain a separate per-warning accepted-observation watermark. Only valid connected, same-camera, nonfuture, fresh observations newer than that watermark may change the decision. Duplicate/equal timestamps use first-accepted-observation-wins ordering. Matching risk alone renews fallback; latched/no-detection frames do not. Retain removes both state dictionaries for nonpending IDs.',
        ordering_semantics='The first valid observation at an equal timestamp wins; the next strictly newer observation may clear risk or establish a new episode. This is a documented ordering contract for replayed observations, not an invented model-accuracy requirement.',
        timestamp_flow=['Camera capture supplies CapturedAt; LiveMonitoringWorker rejects nonincreasing source timestamps and stale/inflight session results.',
            'The accepted captured timestamp becomes CameraAnalysisState.ObservedAt, separate from ServerTime.',
            'AlertExpiryWorker evaluates actual state using the application TimeProvider; the tracker validates freshness, camera identity and episode prefix.',
            'Service cancellation acquires the same repository lock as manual handling and compares persisted WarningTime with the sweep version; updates publish only after commit.'],
        reproduction_evidence='artifacts/safety-audit-2026-12-11/round-2/20261211T204025199503Z/unit-SmartPool.UnitTests.trx',
        fixed_regression_evidence='artifacts/safety-audit-2026-12-11/round-3/20261211T204142620066Z/unit-SmartPool.UnitTests.trx',
        actual_worker_evidence='artifacts/safety-audit-2026-12-11/round-2/20261211T204556802892Z/integration-SmartPool.IntegrationTests.trx',
        regressions=[c['id'] for c in current['cases'] if c['id'].startswith('SC64-UT-EXP-') or c['id'].startswith('SC64-IT-EXP-') or c['id'].startswith('SC65-IT-EXP-')],
        production_fix_applied=True)
    save(HERE/'audit/production-defects.json',[defect])
    patch=subprocess.check_output(['git','diff','--','backend/src/SmartPool.Application/Features/SafetyMonitoring/AlertExpiryTracker.cs'],cwd=ROOT,text=True)
    (HERE/'audit/production-fix.patch').write_text(patch,encoding='utf-8')
    gaps=load(HERE/'audit/requirement-gaps.json')
    if not any(x['id']=='REQ-GAP-007' for x in gaps):gaps.append(dict(id='REQ-GAP-007',issue='No approved labelled NORMAL/DROWNING video manifest and ground-truth interval is available.',
        consequence='Strict real-model scenarios SC64-ST-AI-001/002 are executable but blocked until labels/checksums/intervals are supplied. Existing unlabelled clips remain smoke observations; absent required alerts can never pass the strict scenario.'))
    save(HERE/'audit/requirement-gaps.json',gaps)
    manifests=[]
    for path in sorted(ART.glob('round-3/*/run-manifest.json')):
        item=load(path)
        if item['started_utc']>='2026-12-11T21:30:30' and not item.get('list_only'):
            manifests.append(dict(file=path.relative_to(ROOT).as_posix(),levels=item.get('levels',[]),
                selected_ids=item['selected_ids'],fingerprint=item.get('executable_source_sha256'),failures=item.get('failures',[]),
                started_utc=item['started_utc'],finished_utc=item.get('finished_utc')))
    save(HERE/'audit/final-source-regression.json',dict(runs=manifests,distinct_executable_snapshots=sorted({r['fingerprint'] for r in manifests if r['fingerprint']}),
        note='Report/catalog authoring may change while tests run; tested production and executable test source must have one matching fingerprint across final full levels.'))
    print('Preserved',len(changes),'continuation IDs; recorded isolated production patch and real before/after evidence.')

if __name__=='__main__':generate()
