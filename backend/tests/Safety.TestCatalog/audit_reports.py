"""Source/evidence-backed audit, traceability and workbook data. No fabricated results."""
import ast
import collections
import hashlib
import json
import re
import sys
import xml.etree.ElementTree as ET
from datetime import datetime, timezone
from pathlib import Path
from audit_workflow import ART, HERE, ROOT, load, save
from classify_audit import USE_CASE_NAMES

NS = {'t': 'http://microsoft.com/schemas/VisualStudio/TeamTest/2010'}
LEVELS = ('Unit', 'Integration', 'System', 'Acceptance')
OUT = HERE/'audit'

def matched(case_id, name):
    return bool(re.search(r'(?<![A-Z0-9-])'+re.escape(case_id)+r'(?![A-Z0-9-])', name))

def split_args(text):
    parts, start, depth, quoted, escaped = [], 0, 0, False, False
    for i, char in enumerate(text):
        if quoted:
            if char == '"' and not escaped: quoted = False
            escaped = char == '\\' and not escaped
        elif char == '"': quoted = True
        elif char in '([{': depth += 1
        elif char in ')]}': depth -= 1
        elif char == ',' and depth == 0:
            parts.append(text[start:i].strip()); start = i+1
    return parts+[text[start:].strip()]

def describe_assertion(assertion, parameters):
    text = re.sub(r'\s+', ' ', assertion).strip()
    for key, value in sorted(parameters.items(), key=lambda item: -len(item[0])):
        if key not in ('testCaseId', 'utcId'):
            text = re.sub(r'\b'+re.escape(key)+r'\b', lambda _: str(value), text)
    match = re.match(r'(?:Assert|assert)\.(\w+)(?:<([^>]+)>)?\((.*)\)$', text)
    if not match:
        return text
    name, generic, args = match.groups()
    args = split_args(args)
    if name in ('Equal', 'equal', 'deepEqual', 'strictEqual') and len(args) >= 2:
        # Node's order is actual, expected; xUnit's order is expected, actual.
        expected, actual = (args[1], args[0]) if name[0].islower() else (args[0], args[1])
        return actual+' equals '+expected+'.'
    if name in ('True', 'ok'): return args[0]+' is true.'
    if name == 'False': return args[0]+' is false.'
    if name == 'Null': return args[0]+' is null.'
    if name == 'NotNull': return args[0]+' is present.'
    if name == 'Empty': return args[0]+' contains no records.'
    if name == 'Single': return args[0]+' contains exactly one matching record.'
    if name in ('ThrowsAsync', 'Throws', 'ThrowsAnyAsync'): return 'Operation rejects with '+(generic or 'the specified exception')+'.'
    if name == 'InRange': return args[0]+' is between '+args[1]+' and '+args[2]+'.'
    return text

def source_data(case, source, node):
    if case['framework'] == 'xunit':
        method = source[(case['file'], case['method'])]
        parameters = dict(zip(case.get('parameters', []), case.get('args', [])))
        details=method.get('assertion_details',[dict(code=a,guards=[]) for a in method['assertions']])
        active_details=[]
        for detail in details:
            accepted=True;unresolved=[]
            for guard in detail['guards']:
                resolved=guard
                for name,value in sorted(parameters.items(),key=lambda x:-len(x[0])):
                    resolved=re.sub(r'\b'+re.escape(name)+r'\b',lambda _:str(value),resolved)
                resolved=re.sub(r'\bnull\b','None',resolved)
                resolved=re.sub(r'\btrue\b','True',resolved);resolved=re.sub(r'\bfalse\b','False',resolved)
                resolved=resolved.replace('&&',' and ').replace('||',' or ')
                resolved=re.sub(r'\bis not\b','!=',resolved);resolved=re.sub(r'\bis\b','==',resolved)
                resolved=re.sub(r'!(?!=)',' not ',resolved).strip()
                try:
                    tree=ast.parse(resolved,mode='eval')
                    allowed=(ast.Expression,ast.Constant,ast.Compare,ast.Eq,ast.NotEq,ast.Lt,ast.LtE,ast.Gt,ast.GtE,
                        ast.BoolOp,ast.And,ast.Or,ast.UnaryOp,ast.Not,ast.Is,ast.IsNot,ast.USub)
                    if not all(isinstance(n,allowed) for n in ast.walk(tree)):raise ValueError()
                    if any(isinstance(n,ast.BoolOp) and any(isinstance(v,ast.Constant) and not isinstance(v.value,bool) for v in n.values) for n in ast.walk(tree)):raise ValueError()
                    decision=eval(compile(tree,'<resolved theory guard>','eval'),{'__builtins__':{}})
                    if not isinstance(decision,bool):raise ValueError()
                    if not decision:accepted=False;break
                except (ValueError,SyntaxError,TypeError):unresolved.append(guard)
            if accepted:active_details.append(dict(code=detail['code'],guards=unresolved))
        assertions=[a['code'] for a in active_details]
        helpers, helper_assertions = [], []
        # Assertions in shared fixture methods remain part of the executable case.
        supports = load(ART/'current-source.json')['supports']
        for support in supports:
            name = support.get('name')
            if name and any(name in call for call in method.get('calls', [])):
                helpers.append(support['code'])
                helper_assertions += [dict(code=a, context='Shared helper '+name+'; branch/loop conditions remain in the linked source') for a in support.get('assertions', [])]
        code = method['code']
        browser = []
        browser_detail = {}
        if 'RunCoreSafetyScenarioAsync' in code or 'RunBrowserEdgeScenarioAsync' in code:
            browser_file = ART/'browser-source.json'
            if browser_file.exists():
                browser_detail = load(browser_file).get(case['method'], {})
                browser = browser_detail.get('assertions', [])
        declarations = [dict(name=x['name'], value=x['value']) for x in method['inputs']]
        if browser_detail:
            declarations.append(dict(name='browser scenario', value=browser_detail['scenario']))
            declarations += [dict(name='browser input', value=x['code']) for x in browser_detail.get('inputs', [])]
        return dict(parameters=parameters, declarations=declarations, assertions=assertions,
            expected=[describe_assertion(a, parameters) for a in assertions], requests=method['requests'], operations=method.get('operations',[]),
            code=code, assertion_details=active_details, helpers=helpers, helper_assertions=helper_assertions, browser_assertions=browser, browser_steps=browser_detail.get('steps', []), line=method['line'])
    if case['framework'] == 'node':
        row = node[case['id']]
        return dict(parameters={**row.get('data', {}),**row.get('expected',{})}, declarations=row['declarations'], assertions=row['assertions'],
            expected=[describe_assertion(a, {}) for a in row['assertions']], requests=[], operations=row['calls'], code=row['code'],
            helpers=row['helpers'], helper_assertions=[dict(code=a['code'], context=a['helper']+' called as '+a['call']) for a in row.get('helper_assertions',[])], browser_assertions=[], line=row['line'])
    text = (ROOT/case['file']).read_text(encoding='utf-8')
    method = next(n for n in ast.walk(ast.parse(text)) if isinstance(n, ast.FunctionDef) and n.name == case['method'])
    code = ast.get_source_segment(text, method)
    assertions = [ast.get_source_segment(text, n) for n in ast.walk(method) if isinstance(n, ast.Call)
        and isinstance(n.func, ast.Attribute) and n.func.attr.startswith('assert')]
    operations=[ast.get_source_segment(text,n) for n in ast.walk(method) if isinstance(n,ast.Call)
        and not (isinstance(n.func,ast.Attribute) and n.func.attr.startswith('assert'))]
    return dict(parameters={}, declarations=[dict(name='controlled detections', value=code)], assertions=assertions,
        expected=assertions, requests=[], operations=operations, code=code, helpers=[], browser_assertions=[], line=method.lineno)

def evidence(cases):
    current = collections.defaultdict(list)
    run_errors = []
    id_pattern = re.compile(r'(?<![A-Z0-9-])(?:'+'|'.join(re.escape(c['id']) for c in sorted(cases, key=lambda c:-len(c['id'])))+r')(?![A-Z0-9-])')
    for path in sorted(ART.glob('round-*/*/run-manifest.json')):
        manifest = load(path)
        if manifest.get('list_only'): continue
        selected = set(manifest['selected_ids'])
        stamp = manifest.get('finished_utc', manifest['started_utc'])
        round_number = manifest['round']
        run_errors.extend(dict(run=path.relative_to(ROOT).as_posix(), reason=x) for x in manifest['failures'])
        for trx in path.parent.glob('*.trx'):
            tree = ET.parse(trx)
            for row in tree.findall('.//t:UnitTestResult', NS):
                match = [case_id for case_id in id_pattern.findall(row.get('testName', '')) if case_id in selected]
                if len(match) != 1: continue
                result = row.get('outcome')
                message = ' '.join(n.text or '' for n in row.findall('.//t:Message', NS))
                current[match[0]].append(dict(status={'Passed':'Passed','Failed':'Failed','NotExecuted':'Skipped'}.get(result, 'Not Executed'),
                    round=round_number, timestamp=row.get('endTime', stamp), file=trx.relative_to(ROOT).as_posix(),
                    name=row.get('testName'), reason=message, manifest=path.relative_to(ROOT).as_posix(),
                    working_tree_sha256=manifest.get('working_tree_sha256', 'Not captured by initial runner attempt')))
        for file in path.parent.glob('*-node.jsonl'):
            for line in file.read_text(encoding='utf-8', errors='replace').splitlines():
                try: row = json.loads(line)
                except ValueError: continue
                if not isinstance(row, dict): continue
                match = [case_id for case_id in id_pattern.findall(row.get('name', '')) if case_id in selected]
                if len(match) != 1: continue
                current[match[0]].append(dict(status='Skipped' if row.get('skipped') else 'Passed' if row.get('type') == 'test:pass' else 'Failed',
                    round=round_number, timestamp=stamp, file=file.relative_to(ROOT).as_posix(), name=row['name'],
                    reason=row.get('error') or row.get('skipped') or '', manifest=path.relative_to(ROOT).as_posix()))
        file = path.parent/'python.json'
        if file.exists():
            for row in load(file):
                if row['id'] in selected:
                    current[row['id']].append(dict(status=row['status'], round=round_number, timestamp=stamp,
                        file=file.relative_to(ROOT).as_posix(), name=row['id'], reason=row.get('error') or row.get('reason', ''),
                        manifest=path.relative_to(ROOT).as_posix()))
    return current, run_errors

def historical_evidence(cases):
    history = collections.defaultdict(list)
    id_pattern = re.compile(r'(?<![A-Z0-9-])(?:'+'|'.join(re.escape(c['id']) for c in sorted(cases, key=lambda c:-len(c['id'])))+r')(?![A-Z0-9-])')
    paths = set((ROOT/'artifacts/safety-test-standardization').glob('round-*/*/*.trx'))
    paths.update((ART/'baseline').glob('*.trx'))
    paths.update((ROOT/'artifacts/alert-expiry-tests').glob('*.trx'))
    for path in sorted(paths):
        try: tree = ET.parse(path)
        except (ET.ParseError, OSError): continue
        for row in tree.findall('.//t:UnitTestResult', NS):
            ids = id_pattern.findall(row.get('testName', ''))
            if len(ids) != 1: continue
            history[ids[0]].append(dict(status={'Passed':'Passed','Failed':'Failed','NotExecuted':'Skipped'}.get(row.get('outcome'),'Not Executed'),
                timestamp=row.get('endTime',''), file=path.relative_to(ROOT).as_posix(), name=row.get('testName',''),
                reason=' '.join(n.text or '' for n in row.findall('.//t:Message', NS))))
    return history

ACCEPTANCE = {
 'SC68-AT-002': ('ADMIN','Apply saved confidence thresholds to ongoing monitoring','Controlled drowning detections have confidence .8; .9 initially rejects them',
    'Saving .7 through the administrator form causes the same monitoring engine to accept the .8 detections and display a WARNING for Camera A. Real model inference is substituted at the detection boundary.'),
 'SC65-AT-001': ('LIFEGUARD', 'Review an active WARNING and acknowledge receipt', 'WARNING remains active and has a stored snapshot',
    'The correct camera, location and stored snapshot are shown. Acknowledging the active warning yields Đã tiếp nhận after reload without a rescue incident. HTTPS image delivery is a declared fixture.'),
 'SC67-AT-001': ('LIFEGUARD', 'Locate and inspect the required historical incident', 'Two rescue incidents exist: Acceptance East and Acceptance West',
    'Searching Acceptance East returns the matching incident and description; an unmatched search shows no incident rows.'),
 'SC68-AT-001': ('ADMIN; LIFEGUARD read-only check', 'Save valid AI safety settings and understand rejected changes', 'The current threshold configuration is loaded',
    'Confidence .83 is saved; invalid warning ratio .95 shows an error and preserves accepted settings. Reload retains the values; LIFEGUARD sees a disabled save form.'),
 'RT-AT-002-01-01': ('LIFEGUARD', 'Understand escalating danger, automatic cancellation and a later confirmed emergency', 'Controlled WARNING/CRITICAL input; authorized operator session',
    'One warning escalates; risk clearance cancels it without a human handler; reload does not restore it; a new confirmed critical episode creates one incident and notification.'),
 'RT-AT-002-01-02': ('LIFEGUARD', 'Cancel rescue before confirmation', 'Rescue activation page is open',
    'Cancelling the confirmation sends no activation request, starts no alarm and creates no incident.'),
 'RT-AT-002-01-03': ('LIFEGUARD', 'Request immediate rescue and stop the local alarm', 'Rescue activation page is open',
    'Confirmation saves one Pending rescue incident and displays the alarm; Stop closes the local alarm and retains the saved incident.'),
 'RT-AT-001-01-01': ('ADMIN and LIFEGUARD', 'Receive danger alerts while unauthorized users do not', 'ADMIN/LIFEGUARD/CUSTOMER/SALES browser sessions are open',
    'Danger appears for operators and does not appear for CUSTOMER or SALES.'),
 'RT-AT-001-01-10': ('LIFEGUARD', 'Understand an unsaved rescue alert during a network outage', 'Activation request is deliberately blocked at the network boundary',
    'The local alarm and unsaved warning are visible; Stop closes the alarm; no server incident is claimed to have been saved.'),
}

def generate():
    catalog = load(HERE/'catalog.json')
    cases = catalog['cases']
    original = load(ART/'original-catalog.json')['cases']
    parsed = load(ART/'current-source.json')
    source = {(m['file'], m['name']): m for m in parsed['methods']}
    nodes = {r['id']: r for r in load(ROOT/'artifacts/safety-test-standardization/node-source.json')}
    results, run_errors = evidence(cases)
    history = historical_evidence(cases)
    audit = load(OUT/'audit-matrix.json')
    audited = {row['existing_id']:row for row in audit}
    case_by_id={c['id']:c for c in cases}
    for audit_row in audit:
        if audit_row['existing_id'] in case_by_id:
            audit_row['reason']=case_by_id[audit_row['existing_id']].get('classification_reason',audit_row['reason'])
    original_browser = load(ART/'original-browser-source.json') if (ART/'original-browser-source.json').exists() else {}
    for row in audit:
        if row['method'] in original_browser:
            browser = original_browser[row['method']]
            row['actual_assertions'] = browser['assertions']
            row['actual_inputs']['browser_scenario'] = browser['scenario']
            row['actual_inputs']['browser_calls'] = browser.get('inputs', [])
            row['original_browser_source'] = browser['file']
    changed = []
    original_file = ART/'original-source-enriched.json'
    original_methods = {(m['file'], m['name']):m for m in load(original_file if original_file.exists() else ART/'original-source.json')['methods']}
    for row in audit:
        original_method = original_methods.get((row['source_file'], row['method']))
        if original_method and row['method'] not in original_browser:
            row['actual_assertions'] = original_method['assertions']
    rows = []
    for case in cases:
        data = source_data(case, source, nodes)
        if case['id']=='CAM-ST-017-01':
            data['declarations'].append(dict(name='Existing native browser smoke-test configuration',value='backend/tests/system/camera/test-live-playback.mjs: three cameras; configured 20 FPS gate; SMARTPOOL_LIVE_PERF_SECONDS=30 for this audit. This is a technical regression configuration, not an approved business performance SLO.'))
            data['expected'].append('The existing native playback harness returns success only when all three cameras have finite FPS >= 20, RTP frames are observed, short stalls preserve frames, long stalls hide stale frames and no browser errors occur. Measurements and any in-place collection retry are retained separately.')
        attempts = sorted(results[case['id']], key=lambda r:r['timestamp'])
        latest = attempts[-1]['status'] if attempts else 'Not Executed'
        case_rounds = {str(r):[a for a in attempts if a['round'] == r] for r in (1,2,3)}
        row = dict(**case, source=data, attempts=attempts, historical_attempts=history[case['id']], latest=latest, execution_rounds=case_rounds)
        if case['id'] in ACCEPTANCE:
            actor, objective, precondition, outcome = ACCEPTANCE[case['id']]
            row['acceptance'] = dict(actor=actor, objective=objective, preconditions=precondition,
                outcome=outcome, criteria=outcome, signed_off_by='', human_signoff='Not signed off')
        rows.append(row)
        case['rounds'] = [case_rounds[str(r)][-1]['status'] if case_rounds[str(r)] else 'Not Executed' for r in (1,2,3)]
        case['current_result'] = latest
        key = (case['file'], case['method'])
        original_key = (case['file'], case.get('audit_original_method', case['method']))
        if original_key in original_methods and case['framework'] == 'xunit':
            before = original_methods[original_key]['assertions']
            after = source[key]['assertions']
            normalized = lambda a:re.sub(r'\s+', '', a)
            missing = [a for a in before if normalized(a) not in {normalized(x) for x in after}]
            added = [a for a in after if normalized(a) not in {normalized(x) for x in before}]
            if missing or added:
                reason = 'Automatic expiry lifecycle contract in the current user request; fresh clear evidence or fallback cancels pending alerts without attribution/incident.' if any('PENDING' in a for a in missing) else 'Additional assertions verify existing side effects; original assertions retained.'
                changed.append(dict(id=case['id'], removed=missing, added=added, decision='Requirement change' if missing else 'Strengthen', reason=reason,
                    before_sha256=hashlib.sha256('\n'.join(before).encode()).hexdigest(), after_sha256=hashlib.sha256('\n'.join(after).encode()).hexdigest()))
                if case['id'] in audited:
                    audited[case['id']]['decision']='REWRITE'
                    audited[case['id']]['reason'] += ' '+reason
                    audited[case['id']]['assertion_change']=changed[-1]
        if case['method'] in original_browser and case['id'] in audited:
            old_browser=original_browser[case['method']]['assertions']
            new_browser=data.get('browser_assertions', [])
            old_codes={re.sub(r'\s+','',a['code']) for a in old_browser}
            new_codes={re.sub(r'\s+','',a['code']) for a in new_browser}
            removed=[a for a in old_browser if re.sub(r'\s+','',a['code']) not in new_codes]
            added=[a for a in new_browser if re.sub(r'\s+','',a['code']) not in old_codes]
            if removed or added:
                change=dict(id=case['id'],kind='Browser / shared fixture', removed=removed,added=added,
                    decision='Requirement change / fixture correction',
                    reason='Reconcile the task-defined automatic cancellation lifecycle with the actual CameraAnalysisState; preserve active-risk PENDING, verify cancellation after clear/fallback, and retain separate active episodes for manual actions. Added snapshot/read-only/filter assertions strengthen observable outcomes.',
                    before_sha256=hashlib.sha256(json.dumps(old_browser,sort_keys=True).encode()).hexdigest(),
                    after_sha256=hashlib.sha256(json.dumps(new_browser,sort_keys=True).encode()).hexdigest())
                changed.append(change)
                audited[case['id']]['decision']='REWRITE'
                audited[case['id']]['assertion_change']=change
                audited[case['id']]['reason']+=' '+change['reason']
        if case['id'] not in audited:
            audit.append(dict(existing_id=case['id'], existing_level='New', source_file=case['file'], method=case['method'],
                row=case.get('row',0), actual_object=data['code'], actual_inputs=data['parameters'] or data['declarations'],
                real_dependencies_and_doubles=case.get('dependency', ''), actual_assertions=data['assertions'],
                primary_use_case=case['primary_use_case'], secondary_use_cases=case.get('secondary_use_cases', []),
                proposed_level=case['level'], decision='ADD', reason='Missing lifecycle or assembled business coverage required by the current task',
                missing_assertions_or_coverage=[], replacement_ids=[case['id']]))
    # Source-based primary/secondary traceability, not one executable per requirement row.
    trace = [dict(id=k, name=v, identity_status='Proposed acceptance scenario ID; official SRS/UC mapping unavailable',
        by_level={level:[r['id'] for r in rows if r['level']==level and r['primary_use_case']==k] for level in LEVELS},
        secondary=[r['id'] for r in rows if k in r.get('secondary_use_cases', [])]) for k,v in USE_CASE_NAMES.items()]
    summary = dict(generated_utc=datetime.now(timezone.utc).isoformat(), original_cases=len(original), current_cases=len(cases),
        additions=len([c for c in cases if c['id'] not in {o['id'] for o in original}]), removals=0,
        original_counts=dict(collections.Counter(c['level'] for c in original)),
        counts={level:dict(collections.Counter(r['latest'] for r in rows if r['level']==level)) for level in LEVELS},
        audit_decisions=dict(collections.Counter(a['decision'] for a in audit)), run_errors=run_errors)
    save(OUT/'audit-matrix.json', audit)
    save(OUT/'acceptance-review.json',[a for a in audit if a['existing_level']=='Acceptance'])
    save(HERE/'catalog.json', catalog)
    save(OUT/'assertion-changes.json', changed)
    save(OUT/'requirements-traceability.json', trace)
    save(OUT/'current-execution.json', summary)
    save(OUT/'report-data.json', dict(summary=summary, cases=rows, traceability=trace, use_cases=USE_CASE_NAMES, audit=audit))
    for level in LEVELS:
        level_rows = [r for r in rows if r['level']==level]
        text = [f'# Safety Monitoring {level} Test Report', '',
            'Current audit evidence is separate from historical runs. Human acceptance sign-off remains empty.', '',
            '| ID | Use case | Scenario | Current result | Evidence |', '|---|---|---|---|---|']
        for r in level_rows:
            text.append('| '+' | '.join([r['id'], r['primary_use_case'], r['method'], r['latest'], r['attempts'][-1]['file'] if r['attempts'] else 'Not Executed'])+' |')
        (OUT/(level.upper()+'_TEST_REPORT.md')).write_text('\n'.join(text)+'\n', encoding='utf-8')
    print(json.dumps(summary, ensure_ascii=False, indent=2))

def validate():
    cases = load(HERE/'catalog.json')['cases']
    source = load(ART/'current-source.json')
    methods = {(m['file'],m['name']):m for m in source['methods']}
    original = load(ART/'original-catalog.json')['cases']
    issues = []
    ids = [c['id'] for c in cases]
    if len(ids) != len(set(ids)): issues.append('Duplicate automated ID')
    if {c['id'] for c in original} - set(ids): issues.append('Original executable case missing without replacement')
    for case in cases:
        if case['framework'] != 'xunit': continue
        method = methods.get((case['file'],case['method']))
        if not method: issues.append('Missing source method '+case['id']); continue
        attrs = method['attributes']
        traits = collections.defaultdict(list)
        for a in attrs:
            if a['name']=='Trait':
                key,value=[json.loads(x) for x in a['args']]; traits[key].append(value)
        if traits['SafetyScope']!=['true'] or traits['TestLevel']!=[case['level']]: issues.append('Scope/level mismatch '+case['id'])
        if traits['UseCase']!=[case['primary_use_case']]: issues.append('Primary use-case mismatch '+case['id'])
        inline=[a['args'] for a in attrs if a['name']=='InlineData']
        if inline:
            if traits['TestCaseId']: issues.append('Theory method-level ID '+case['id'])
            if sum(json.loads(args[0])==case['id'] for args in inline)!=1: issues.append('Theory ID row mismatch '+case['id'])
        elif traits['TestCaseId']!=[case['id']]: issues.append('Fact ID mismatch '+case['id'])
    discovery=[]
    for manifest_path in sorted(ART.glob('round-*/*/run-manifest.json')):
        manifest=load(manifest_path)
        if not manifest.get('list_only'): continue
        selected=[c for c in cases if c['id'] in manifest['selected_ids']]
        files=list(manifest_path.parent.glob('*-list.txt'))
        listing='\n'.join(p.read_text(encoding='utf-8',errors='replace') for p in files)
        missing=[c['id'] for c in selected if not matched(c['id'],listing)]
        duplicate=[c['id'] for c in selected if len(re.findall(r'(?<![A-Z0-9-])'+re.escape(c['id'])+r'(?![A-Z0-9-])',listing))!=1]
        discovery.append(dict(manifest=manifest_path.relative_to(ROOT).as_posix(),expected=len(selected),missing=missing,non_unique=duplicate))
        if missing or duplicate: issues.append('Discovery count/selection mismatch: '+manifest_path.parent.name)
    if not discovery: issues.append('No current framework discovery evidence')
    save(OUT/'validation.json', dict(automated_cases=len(cases), original_cases=len(original), discovery=discovery, issues=issues))
    print('Validated',len(cases),'cases;',len(issues),'issues')
    for issue in issues: print(issue)
    return 1 if issues else 0

if __name__ == '__main__':
    if '--validate' in sys.argv: raise SystemExit(validate())
    generate()
