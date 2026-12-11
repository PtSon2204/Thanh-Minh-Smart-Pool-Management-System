"""Register added scenarios from explicit source traits; never generate IDs from names."""
import json
from audit_workflow import ART, HERE, ROOT, load, save

source = load(ART/'current-source.json')
catalog = load(HERE/'catalog.json')
by_id = {c['id']: c for c in catalog['cases']}
for method in source['methods']:
    traits = {}
    for attribute in method['attributes']:
        if attribute['name'] == 'Trait':
            key, value = [json.loads(a) for a in attribute['args']]
            traits.setdefault(key, []).append(value)
    if traits.get('SafetyScope') != ['true']:
        continue
    inline = [a['args'] for a in method['attributes'] if a['name'] == 'InlineData']
    rows = inline or [[]]
    for index, args in enumerate(rows):
        case_id = json.loads(args[0]) if args else traits['TestCaseId'][0]
        if case_id in by_id:
            by_id[case_id]['method'] = method['name']
            by_id[case_id]['level'] = traits['TestLevel'][0]
            continue
        primary = traits.get('UseCase', ['SC-64'])[0]
        case = dict(id=case_id, framework='xunit', level=traits['TestLevel'][0], module='MSA-AL',
            file=method['file'], method=method['name'], class_name=method['ns']+'.'+method['class'], row=index,
            args=args, parameters=[p['name'] for p in method['parameters']], original_method=method['name'],
            original_ids=[], legacy_ids=[], rounds=['Not Executed']*3, primary_use_case=primary,
            secondary_use_cases=[], requirement_status='User task lifecycle contract; official SRS identity unverified',
            dependency='Actual CameraAnalysisState and PostgreSQL with controlled inference; real notification transport where asserted'
                if traits['TestLevel'][0] != 'Unit' else 'Deterministic metadata/clock; no external service',
            capabilities=['postgresql'] if traits['TestLevel'][0] != 'Unit' else [],
            classification_reason='New missing business or expiry interaction coverage with explicitly declared test object',
            known_defects=traits.get('KnownDefect', []))
        if any(a['name'] == 'SafetyReportBrowserFact' for a in method['attributes']):
            case['capabilities'].append('browser')
        catalog['cases'].append(case)
        by_id[case_id] = case
        print('Registered', case_id, case['level'], method['name'])
save(HERE/'catalog.json', catalog)
