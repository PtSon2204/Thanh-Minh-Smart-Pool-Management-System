"""Validate current source/catalog; --legacy retains the historical validator."""
import sys
if '--legacy' not in sys.argv:
    from audit_reports import validate
    raise SystemExit(validate())
import collections, hashlib, json, re
from catalog import ROOT,HERE,ART,load,read,save,traits
catalog=load(HERE/'catalog.json'); cases=catalog['cases']; source=load(ART/'stamped.json'); before=load(HERE/'baseline.json')
methods={(m['file'],m['name']):m for m in source['methods']}
problems=[]; ids=[c['id'] for c in cases]
if len(ids)!=len(set(ids)):problems.append('Duplicate registry ID')
for c in cases:
    if c['framework']=='xunit' and c['args']:
        collisions=[other['id'] for other in cases if other['framework']=='xunit' and other['id']!=c['id'] and c['id'] in other['id']]
        if collisions:problems.append('Ambiguous DisplayName filter '+c['id']+': '+', '.join(collisions))
groups=collections.defaultdict(list)
for c in cases:
    if not (ROOT/c['file']).exists():problems.append('Missing source '+c['file'])
    if c['framework']=='xunit':groups[(c['file'],c['method'])].append(c)
for key,rows in groups.items():
    if key not in methods:problems.append('Missing test method '+str(key));continue
    m=methods[key];inline=[a['args'] for a in m['attributes'] if a['name']=='InlineData']
    if traits(m,'SafetyScope')!=['true'] or traits(m,'TestLevel')!=[rows[0]['level']]:problems.append('Invalid level/scope '+str(key))
    if inline:
        if traits(m,'TestCaseId'):problems.append('Method-level ID on data rows '+str(key))
        if m['parameters'][0]['name']!='testCaseId':problems.append('Missing row correlation parameter '+str(key))
        if len(inline)!=len(rows):problems.append('Row count mismatch '+str(key))
        for i,row in enumerate(rows):
            if json.loads(inline[i][0])!=row['id']:problems.append('Row ID mismatch '+row['id'])
    elif traits(m,'TestCaseId')!=[rows[0]['id']]:problems.append('Fact ID mismatch '+str(key))
if len(groups)!=len(source['methods']):problems.append('Unregistered source test methods')
headings=[]
for p in (HERE/'reports').glob('*_TEST_REPORT.md'):
    headings+=re.findall(r'^## ([A-Z0-9-]+) —',read(p),re.M)
if collections.Counter(headings)!=collections.Counter(ids):problems.append('Report/source row mismatch')
node=load(ART/'node-source.json')
if {r['id'] for r in node}!={c['id'] for c in cases if c['framework']=='node'}:problems.append('Node source rows mismatch')
discovery=[]
for level in ['Unit','Integration','System','Acceptance']:
    lists=sorted(ART.glob('round-*/*/'+level.lower()+'-list.txt'))
    if not lists:
        problems.append('Missing runner discovery for '+level);continue
    listing=read(lists[-1]); rows=[c for c in cases if c['framework']=='xunit' and c['level']==level]
    missing=[c['id'] for c in rows if not re.search(r'(?<![A-Z0-9-])'+re.escape(c['id'])+r'(?![A-Z0-9-])',listing)]
    if missing:problems.append('Missing discovered IDs: '+', '.join(missing))
    discovery.append({'level':level,'expected_rows':len(rows),'matched_rows':len(rows)-len(missing),'file':lists[-1].relative_to(ROOT).as_posix()})

splits=load(HERE/'scenario-splits.json');new_for_old={s['original_method']:s['new_methods'] for s in splits}
norm=lambda s:re.sub(r'\s+','',s)
def leaf_methods(name,seen=None):
    seen=set() if seen is None else seen
    if name in seen:raise ValueError('Cyclic split mapping: '+name)
    if name not in new_for_old:return [name]
    return [leaf for child in new_for_old[name] for leaf in leaf_methods(child,seen|{name})]
review=[]
for old in before['methods']:
    names=leaf_methods(old['name'])
    found=[m for m in source['methods'] if m['file']==old['file'] and m['name'] in names]
    # Browser journeys delegate to shared C#/JS harnesses. Their DB assertions
    # remain in the helper with a per-scenario branch and are reviewed separately.
    all_assertions=[a for m in found for a in m['assertions']]
    all_assertions += [a for h in source['supports'] if h.get('file')==old['file'] for a in h.get('assertions',[])]
    missing=[a for a in old['assertions'] if norm(a) not in {norm(a) for a in all_assertions}]
    if missing:review.append({'old_method':old['name'],'new_methods':names,'old_assertions_requiring_equivalence_review':missing,'new_assertions':all_assertions})
save(HERE/'reports/assertion-equivalence-review.json',review)
decisions={r['old_method']:r for r in load(HERE/'assertion-equivalence-decisions.json')['decisions']}
for row in review:
    proof='\n'.join(norm(a) for a in row['old_assertions_requiring_equivalence_review'])+'\n→\n'+'\n'.join(sorted(norm(a) for a in row['new_assertions']))
    decision=decisions.get(row['old_method'],{})
    if decision.get('sha256')!=hashlib.sha256(proof.encode()).hexdigest():
        problems.append('Unreviewed or changed assertion equivalence: '+row['old_method'])
result={'cases':len(cases),'xunit_methods':len(groups),'unique_ids':len(set(ids)),'report_cases':len(headings),'problems':problems,'assertion_groups_reviewed':len(review),'discovery':discovery}
save(HERE/'reports/validation.json',result)
print(json.dumps(result))
raise SystemExit(1 if problems else 0)
