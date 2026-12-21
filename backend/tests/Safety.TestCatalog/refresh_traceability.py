"""Refresh reviewed operation-based mappings without replaying historical refactors."""
import re
from audit_workflow import ART, HERE, ROOT, load, save
from classify_audit import purpose

catalog = load(HERE/'catalog.json')
source = load(ART/'current-source.json')
methods = {(m['file'],m['name']):m for m in source['methods']}
audit = load(HERE/'audit/audit-matrix.json')
audit_by_id = {r['existing_id']:r for r in audit}
updates = {}
for case in catalog['cases']:
    if case['framework'] != 'xunit': continue
    method = methods[(case['file'],case['method'])]
    # Explicit source UseCase on added business tests is authoritative.
    primary, secondary = (case['primary_use_case'], case.get('secondary_use_cases', [])) if not case.get('legacy_ids') else purpose(case, method['code'])
    case.update(primary_use_case=primary, secondary_use_cases=secondary)
    if case['method'] == 'SafetyBrowser_ConfiguredLegacyHarness_EnforcesOperatorAccess':
        case['level']='Integration'
        case['classification_reason']='Supplementary external process/API contract; unavailable harness cannot establish business acceptance.'
    original=method['code'].replace('\r\n','\n')
    rewritten=re.sub(r'Trait\("UseCase",\s*"[^"]+"\)', 'Trait("UseCase", "'+primary+'")', original)
    rewritten=re.sub(r'Trait\("TestLevel",\s*"[^"]+"\)', 'Trait("TestLevel", "'+case['level']+'")', rewritten)
    updates[(case['file'],case['method'])]=(original, rewritten)
    if case['id'] in audit_by_id:
        row=audit_by_id[case['id']]
        row.update(primary_use_case=primary, secondary_use_cases=secondary, proposed_level=case['level'])
for (file,name),(before,after) in updates.items():
    if before==after: continue
    path=ROOT/file
    text=path.read_text(encoding='utf-8')
    if text.count(before)!=1: raise RuntimeError('Unsafe mapping edit: '+name)
    path.write_text(text.replace(before,after,1),encoding='utf-8')
save(HERE/'catalog.json',catalog)
save(HERE/'audit/audit-matrix.json',audit)
print('Refreshed operation-based use-case mappings and the supplementary legacy Integration classification.')
