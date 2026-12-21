"""Source-backed case registry, traceability and four reports. No historical pass inference."""
import argparse, ast, collections, hashlib, json, re
from pathlib import Path

ROOT = Path(__file__).resolve().parents[3]
HERE = Path(__file__).resolve().parent
ART = ROOT/'artifacts/safety-test-standardization'
def read(path):
    data=Path(path).read_bytes()
    return data.decode('utf-16' if data.startswith(b'\xff\xfe') else 'utf-8-sig')
def load(path): return json.loads(read(path))
def save(path,obj): Path(path).write_text(json.dumps(obj,ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
def quoted(value):
    try:return json.loads(value)
    except (ValueError,TypeError): return value
def traits(m,key): return [quoted(a['args'][1]) for a in m['attributes'] if a['name']=='Trait' and quoted(a['args'][0])==key]
def module(m):
    s=m['file']+' '+m['name']
    if re.search('Snapshot|Outbox|Cloudinary',s):return 'SC'
    if re.search('Threshold|RiskOptions',s):return 'CFG'
    if re.search('SignalR|Broadcast|Hub',s):return 'RT'
    if re.search('Authorization|Authorize|Authentication',s):return 'AUTH'
    if re.search('Camera|Rtsp|Rtp|WebRtc|Decoder|AddressPolicy',s):return 'CAM'
    if re.search('DecisionEngine|RiskBoundary|RiskRatio|Observe_',s):return 'RISK'
    if re.search('Rescue|Activation|Activate',s):return 'MSA-ACT'
    if re.search('Incident|History',s):return 'MSA-HI'
    return 'MSA-AL'
def level(m):
    if 'UnitTests' in m['file']:return 'Unit'
    names=[a['name'] for a in m['attributes']]
    if any(n in ['SafetyReportBrowserFact','SafetyLegacyUiFact'] for n in names):return 'Acceptance'
    if '/ManageEquipments/' in m['file'] or any(n in ['CameraFact','CameraTheory','NativeSafetyFact','NativeSafetyTheory','LiveCrashTheory','SimulatorLiveFact','LiveBrowserPlaybackFact'] for n in names) or m['name'].startswith(('RealSignalR_','RealHub_','SafetySystem_')):return 'System'
    return 'Integration'

def initialize():
    before=load(ART/'before.json'); current=load(ART/'refactored.json')
    splits=load(HERE/'scenario-splits.json')
    origins={n:s['original_method'] for s in splits for n in s['new_methods']}
    originals={m['name']:m for m in before['methods']}
    parents=collections.defaultdict(list)
    old_report=ROOT/'docs/testing/safety-monitoring/test-cases.json'
    if old_report.exists():
        for c in load(old_report)['cases']:
            for m in c['methods']:parents[m['method']].append(c['id'])
    counters=collections.Counter(); sequences=collections.Counter(); cases=[]
    for m in current['methods']:
        origin=origins.get(m['name'],m['name']); old=originals.get(origin,m)
        old_ids=traits(old,'TestCaseId')
        old_parents=list(dict.fromkeys(old_ids+traits(old,'PlanId')+parents[origin]))
        mod=module(m); lev=level(m); abbrev={'Unit':'UT','Integration':'IT','System':'ST','Acceptance':'AT'}[lev]
        if old_ids:base=old_ids[0]
        else:
            counters[mod+'-'+abbrev]+=1
            base=f'{mod}-{abbrev}-{counters[mod+"-"+abbrev]:03}'
        rows=[a['args'] for a in m['attributes'] if a['name']=='InlineData'] or [[]]
        for index,args in enumerate(rows):
            sequences[base]+=1
            ident=f'{base}-{sequences[base]:02}'
            cases.append(dict(id=ident,framework='xunit',level=lev,module=mod,file=m['file'],
                method=m['name'],class_name=m['ns']+'.'+m['class'],row=index,args=args,
                parameters=[p['name'] for p in m['parameters']],original_method=origin,
                original_ids=old_parents or [old['ns']+'.'+old['class']+'.'+origin],
                dependency='Real PostgreSQL; '+('native media/AI when used by source' if lev=='System' else 'Chrome and real HTTP/Hub; controlled detections/audio when stated' if lev=='Acceptance' else 'real API/JWT when used by source' if lev=='Integration' else 'external dependencies mocked at component boundaries'),
                rounds=['Not Executed']*3))
    node_rows=[json.loads(s) for s in read(ART/'node-expanded.jsonl').splitlines() if s.startswith('{')]
    for i,row in enumerate(sorted(node_rows,key=lambda r:(r['file'],r['line'],r['name'])),1):
        file=Path(row['file']).relative_to(ROOT).as_posix()
        cases.append(dict(id=f'FE-UT-{i:03}-01',framework='node',level='Unit',module='Frontend Safety',
            file=file,method=row['name'],line=row['line'],args=[],parameters=[],original_method=row['name'],
            original_ids=[file+':'+row['name']],rounds=['Not Executed']*3))
    py=ROOT/'backend/tests/ai/unit/test_tracking.py'; tree=ast.parse(read(py))
    for i,n in enumerate((n for n in ast.walk(tree) if isinstance(n,ast.FunctionDef) and n.name.startswith('test_')),1):
        ident=f'AI-UT-{i:03}-01'; new='test_'+ident.replace('-','_')+'_'+n.name.removeprefix('test_')
        cases.append(dict(id=ident,framework='unittest',level='Unit',module='AI Tracking',file=py.relative_to(ROOT).as_posix(),
            method=new,original_method=n.name,class_name='TrackingContinuityTests',line=n.lineno,args=[],parameters=[],
            original_ids=[n.name],rounds=['Not Executed']*3))
    ids=[c['id'] for c in cases]; assert len(ids)==len(set(ids)), 'Duplicate TestCaseId'
    catalog=dict(schema_version=1,baseline_methods=len(before['methods']),baseline_xunit_rows=sum(max(1,sum(a['name']=='InlineData' for a in m['attributes'])) for m in before['methods']),
        baseline_node_rows=len([s for s in read(ART/'node-before.jsonl').splitlines() if s.startswith('{')]),cases=cases)
    save(HERE/'catalog.json',catalog)
    print('Registered:',dict(collections.Counter((c['framework'],c['level']) for c in cases)))

def stamp_other():
    catalog=load(HERE/'catalog.json')
    for file in sorted(set(c['file'] for c in catalog['cases'] if c['framework']=='node')):
        path=ROOT/file; src=read(path)
        helper=ROOT/'frontend/thanh-minh-smart-pool/tests/support/safetyCase.mjs'
        import os
        relative=os.path.relpath(helper,path.parent).replace('\\','/')
        if not relative.startswith('.'):relative='./'+relative
        if "from 'node:test'" in src:
            src=src.replace("import test from 'node:test'",f"import {{ safetyTest }} from '{relative}'\nconst test = safetyTest(import.meta.url)",1)
            path.write_text(src,encoding='utf-8')
    py=ROOT/'backend/tests/ai/unit/test_tracking.py'; src=read(py)
    for c in catalog['cases']:
        if c['framework']=='unittest':src=src.replace('def '+c['original_method']+'(', 'def '+c['method']+'(')
    py.write_text(src,encoding='utf-8')

def scan_scope():
    paths=set()
    for base in ['backend/src','backend/ai','backend/tests/ai','frontend/thanh-minh-smart-pool/src','frontend/thanh-minh-smart-pool/tests','docs','backend/tests/support/safety-testing']:
        for p in (ROOT/base).rglob('*'):
            if not p.is_file() or p.suffix not in ['.cs','.py','.js','.jsx','.mjs','.md','.json']:continue
            if any(x in p.parts for x in ['node_modules','obj','bin','__pycache__']):continue
            rel=p.relative_to(ROOT).as_posix()
            if re.search(r'camera|safety|monitoring|incident|risk|notification|authorization|signalr|backend/ai/',rel,re.I):paths.add(p)
    for p in [ROOT/'SAFETY-MONITORING-CODE-MAP.md',ROOT/'SAFETY-MONITORING-REFACTOR.md',ROOT/'SAFETY-MONITORING-TEST-SCENARIOS.md']:
        if p.exists():paths.add(p)
    entries=[]
    for p in sorted(paths):
        raw=p.read_bytes(); text=raw.decode('utf-8-sig',errors='replace')
        entries.append(dict(file=p.relative_to(ROOT).as_posix(),sha256=hashlib.sha256(raw).hexdigest(),lines=len(text.splitlines()),
            functions=re.findall(r'(?:public|internal|private|export)\s+(?:static\s+|async\s+|sealed\s+)*(?:\w+(?:<[^\n]+?>)?\s+)?(\w+)\s*\(',text)))
    save(HERE/'scope-inventory.json',entries)
    print(f'Read and indexed {len(entries)} implementation/document sources.')

if __name__=='__main__':
    action=argparse.ArgumentParser();action.add_argument('action',choices=['initialize','stamp-other','scope']);cmd=action.parse_args().action
    {'initialize':initialize,'stamp-other':stamp_other,'scope':scan_scope}[cmd]()
