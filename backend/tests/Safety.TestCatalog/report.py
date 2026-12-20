"""Generate audited current reports; --legacy retains the historical generator."""
import sys
if '--legacy' not in sys.argv:
    from audit_reports import generate
    generate()
    raise SystemExit(0)
import collections, hashlib, json, re, xml.etree.ElementTree as ET
from pathlib import Path
from catalog import ROOT, HERE, ART, read, load, save, traits

catalog=load(HERE/'catalog.json'); cases=catalog['cases']; by_id={c['id']:c for c in cases}
source=load(ART/'stamped.json'); methods={(m['file'],m['name']):m for m in source['methods']}
splits=load(HERE/'scenario-splits.json')
node_sources={r['id']:r for r in load(ART/'node-source.json')}
evidence=collections.defaultdict(lambda:collections.defaultdict(list)); unknown=[]
matcher=re.compile('|'.join(re.escape(k) for k in sorted(by_id,key=len,reverse=True)))
ns={'t':'http://microsoft.com/schemas/VisualStudio/TeamTest/2010'}
for round_number in [1,2,3]:
    folder=ART/f'round-{round_number}'
    if not folder.exists():continue
    for path in folder.rglob('*.trx'):
        for row in ET.parse(path).findall('.//t:UnitTestResult',ns):
            name=row.get('testName',''); match=matcher.search(name)
            if not match:
                unknown.append({'file':path.relative_to(ROOT).as_posix(),'name':name,'outcome':row.get('outcome')});continue
            reason=' '.join((n.text or '') for n in row.findall('.//t:Message',ns))
            outcome={'Passed':'Passed','Failed':'Failed','NotExecuted':'Skipped'}.get(row.get('outcome'),'Not Executed')
            evidence[match.group()][round_number].append(dict(status=outcome,file=path.relative_to(ROOT).as_posix(),name=name,reason=reason))
    for path in folder.rglob('node.jsonl'):
        for line in read(path).splitlines():
            if not line.startswith('{'):continue
            row=json.loads(line); match=matcher.search(row.get('name',''))
            if not match:unknown.append({'file':path.relative_to(ROOT).as_posix(),'name':row.get('name'), 'outcome':row['type']});continue
            if row.get('skipped') and 'pattern' in str(row['skipped']):continue
            evidence[match.group()][round_number].append(dict(status='Skipped' if row.get('skipped') else 'Failed' if row['type']=='test:fail' else 'Passed',file=path.relative_to(ROOT).as_posix(),name=row['name'],reason=row.get('error') or row.get('skipped') or ''))
    for path in folder.rglob('python.json'):
        for row in load(path):
            evidence[row['id']][round_number].append(dict(status=row['status'],file=path.relative_to(ROOT).as_posix(),name=by_id[row['id']]['method'],reason=row.get('reason',row.get('error',''))))

def round_status(ident,number):
    attempts=evidence[ident][number]
    if not attempts:return 'Not Executed'
    return next(s for s in ['Failed','Blocked','Skipped','Passed','Not Executed'] if any(a['status']==s for a in attempts))
def latest(ident):
    return next((round_status(ident,n) for n in [3,2,1] if evidence[ident][n]),'Not Executed')

def defect(ident):
    failures=[a for attempts in evidence[ident].values() for a in attempts if a['status']=='Failed']
    if not failures:return '—'
    if all('55439' in a['reason'] and ('connect' in a['reason'].lower() or 'refused' in a['reason'].lower()) for a in failures):return 'ENV-PG-01'
    return 'REF-EXEC-'+ident
def escape(value):return str(value).replace('|','\\|').replace('\n','<br>')
def command(c):
    if c['framework']=='xunit':
        project='backend/tests/SmartPool.'+('UnitTests/SmartPool.UnitTests' if c['level']=='Unit' else 'IntegrationTests/SmartPool.IntegrationTests')+'.csproj'
        predicate=f'DisplayName~{c["id"]}' if c['args'] else f'TestCaseId={c["id"]}'
        return f'dotnet test {project} --no-restore --filter "{predicate}" --logger "trx;LogFileName={c["id"]}.trx" --results-directory artifacts/safety-case-runs'
    if c['framework']=='node':return f'node --test --test-name-pattern "^\\[{c["id"]}\\]" "{c["file"]}"'
    return f'python backend/tests/Safety.TestCatalog/run-python.py --case {c["id"]} --output artifacts/safety-case-runs/{c["id"]}.json'

def context(m):
    selected=[]; visited=set(); queue=[(m['file'],m['name'],m.get('calls',[]),m['class'],m['ns'])]
    while queue:
        file,name,calls,cls,ns_=queue.pop()
        for helper in source['supports']:
            if 'name' not in helper:continue
            if helper.get('class')!=cls or helper.get('ns')!=ns_:continue
            if helper['name'] not in {call.split('.')[-1].split('<')[0] for call in calls}:continue
            key=helper['file']+':'+helper['name']
            if key in visited:continue
            visited.add(key);selected.append(helper)
            queue.append((helper['file'],helper['name'],helper.get('calls',[]),cls,ns_))
    return selected

def inputs(c,m):
    values=dict(zip(c['parameters'],c['args']));expected={}
    no_assert=m['body'] or ''
    for assertion in m['assertions']:no_assert=no_assert.replace(assertion,'')
    for key in list(values):
        if key in ['testCaseId','utcId']:values.pop(key);continue
        if key in c.get('expected_parameters',[]) or re.match(r'expected|valid$|accepted$|retained$|emitted$|incidentSeverity$|returnsNull$',key,re.I) or not re.search(r'\b'+re.escape(key)+r'\b',no_assert):expected[key]=values.pop(key)
    data='\n'.join(f'{k}: {v}' for k,v in values.items())
    declarations=m.get('inputs',[])
    if declarations:data+='\n'+'\n'.join(f'{d["name"]} = {d["value"]}' for d in declarations)
    if m.get('requests'):data+='\nAPI input (exact call):\n'+'\n'.join(m['requests'])
    if c.get('browser_scenario'):data+='\nscenario: '+json.dumps(c['browser_scenario'])
    if not data.strip():
        calls=[s['code'] for s in m.get('statements') or [] if 'Assert.' not in s['code'] and '.Verify' not in s['code'] and 'testCaseId' not in s['code']]
        data='\n'.join(calls) or (m['body'] or '')
    return data.strip(),expected

def fixture_appendix(level):
    # Shared setup is printed once, with actual constructors/seed/helpers; cases
    # link to it rather than substituting vague phrases for data.
    level_methods=[methods[(c['file'],c['method'])] for c in cases if c['level']==level and c['framework']=='xunit']
    helpers={}
    for m in level_methods:
        for h in context(m):helpers[(h['file'],h['name'])]=h['code']
        for h in source['supports']:
            if h['file']==m['file'] and h.get('kind') in ['FieldDeclaration','ConstructorDeclaration','PropertyDeclaration']:helpers[(h['file'],h.get('kind','')+hashlib.sha256(h['code'].encode()).hexdigest()[:8])]=h['code']
    if level in ['Integration','System','Acceptance']:
        for h in source['supports']:
            if h.get('name') in ['InitializeAsync','Event','Repo','ApiAsync','TokenAsync'] and h.get('class')=='SafetyMonitoringTests':helpers[(h['file'],h['name'])]=h['code']
    if level in ['System','Acceptance']:
        for h in source['supports']:
            if 'LocalRtspCamera.cs' in h['file'] and (h.get('name') in ['StartAsync','GetRequiredFfmpeg','ResolveFfmpeg'] or h.get('kind') in ['ConstructorDeclaration','PropertyDeclaration']):helpers[(h['file'],h.get('name',h.get('kind',''))+hashlib.sha256(h['code'].encode()).hexdigest()[:8])]=h['code']
    return helpers

directory=HERE/'reports';directory.mkdir(exist_ok=True)
filenames={'Unit':'UNIT_TEST_REPORT.md','Integration':'INTEGRATION_TEST_REPORT.md','System':'SYSTEM_TEST_REPORT.md','Acceptance':'ACCEPTANCE_TEST_REPORT.md'}
actors={
 'roles':'ADMIN, LIFEGUARD, CUSTOMER, SALES','identity-switch':'LIFEGUARD → CUSTOMER',
 'popup-lifecycle':'LIFEGUARD','manual-cancel':'LIFEGUARD','manual-confirm':'LIFEGUARD'}
business_outcomes={
 'popup-lifecycle':'Cảnh báo WARNING nâng lên CRITICAL cùng ID; camera hết rủi ro chỉ đóng popup; tải lại và xác nhận tạo một Incident, đọc một lần.',
 'manual-cancel':'Cứu hộ viên hủy màn xác nhận; không có POST kích hoạt, không có Incident.',
 'manual-confirm':'Cứu hộ viên xác nhận tạo đúng một Incident; Stop chỉ dừng cảnh báo cục bộ, Incident vẫn Pending.',
 'identity-switch':'Chuyển từ LIFEGUARD sang CUSTOMER đóng popup; GET alerts trả 403; sự kiện AI mới không mở popup hoặc phát thêm lời đọc.',
 'roles':'Cùng một sự kiện AI đến ADMIN và LIFEGUARD; CUSTOMER và SALES không nhận popup.',
 'stale-http':'HTTP WARNING đến trễ không ghi đè CRITICAL đã nhận qua Hub.',
 'expiry':'Rủi ro đúng track/episode duy trì popup trên 10 giây; khi stream im lặng, popup hết hạn nhưng Warning vẫn PENDING.',
 'co-view':'Một người xem modal không đóng cảnh báo của người còn lại; video WebRTC thật, không tái dựng box chỉ từ Warning cũ.',
 'speech':'ACK tạo một Incident và một lời đọc; remount, rebroadcast và cập nhật ảnh không đọc lặp.',
 'no-speech':'Trình duyệt không có Speech API vẫn ACK thành công và commit Incident.',
 'reconnect':'Khi Hub mất kết nối, HTTP polling đọc cảnh báo thật; reconnect và severity review không cho ACK mức WARNING cũ.',
 'logout':'Logout DELETE view thành công, đóng peer/popup; login tạo kết nối Hub mới và đăng ký lại camera.',
 'manual-timeout':'HTTP/Hub echo chỉ khởi động một alarm; overlay tự đóng tại giới hạn 30 giây.',
 'manual-network':'Mất mạng vẫn phát alarm cục bộ và hiển thị chưa lưu; Stop đóng overlay mà không tạo Incident ở server.'}
acceptance_procedures=load(HERE/'acceptance-procedures.json')
def scenario_key(c):
    return c.get('browser_scenario') or {'CAM-AT-001-01':'overlay','MSA-AL-AT-002-01':'list','MSA-AL-AT-001-01':'legacy'}.get(c['id'],c['method'])
for level,filename in filenames.items():
    selected=[c for c in cases if c['level']==level]
    counts=collections.Counter(latest(c['id']) for c in selected)
    lines=[f'# {level} Test Report — Safety Monitoring','',
      'Ngày rà soát: 10/12/2026. Mỗi mục dưới đây là một test có implementation và có thể chạy độc lập. '
      'Round 1–3 chỉ lấy từ TRX/JSON mới trong `artifacts/safety-test-standardization/round-*`; không kế thừa Passed từ báo cáo cũ.',
      '',f'Number of TCs: {len(selected)}. Latest outcomes: {dict(counts)}. Tester / Signed Off By: chưa được cung cấp.',
      '', 'Shared pre-conditions: chạy từ repository root; .NET 8 và package đã restore; '
      +('unit không cần PostgreSQL; Node/Python dùng dependency đã cài. ' if level=='Unit' else '`ConnectionStrings__DefaultConnection` chỉ trỏ `localhost/smartpool_test` hoặc database GUID do fixture sinh. ')+
      'Không nạp `.env` vận hành. Native cases dùng dependency đã cài; URL RTSP/port do `LocalRtspCamera.StartAsync` hoặc simulator loopback được cấu hình sinh ra. '
      'GUID dùng `Guid.NewGuid()`, thời gian dùng biểu thức trong code; JWT sinh bởi `TokenAsync`/`IAccessTokenService`, không ghi token thật vào báo cáo.',
      '', '## Case index','', '| Test Case ID | Module | Test Method | Latest result |','|---|---|---|---|']
    lines += [f'| {c["id"]} | {c["module"]} | `{escape(c["method"])}` | {latest(c["id"])} |' for c in selected]
    for c in selected:
        lines += ['',f'## {c["id"]} — {c["method"]}','',f'**Test Case ID:** {c["id"]}',f'**Module:** {c["module"]}']
        if c['framework']=='xunit':
            m=methods[(c['file'],c['method'])];data,expected=inputs(c,m)
            functions=traits(m,'Function') or m.get('requests') or [call for call in m.get('calls',[]) if not call.startswith(('Assert.','Mock.','Guid.','It.','Options.'))][:8]
            snippets=m['code']
            helpers=context(m)
            helper_refs=', '.join('`'+h['file']+' :: '+h['name']+'`' for h in helpers)
            assertions='\n'.join(m['assertions'])
            if not assertions:assertions='\n'.join(a for h in helpers for a in h.get('assertions',[]))
            if c.get('browser_scenario'):assertions+='\nBusiness scenario: '+c['browser_scenario']+'; browser assertions are in the selected harness branch.'
            if c.get('browser_scenario'):functions=['Automated browser journey: '+c['browser_scenario']]
            steps=acceptance_procedures[scenario_key(c)] if level=='Acceptance' else [
                'Tạo dữ liệu riêng bằng constructor/Arrange trong code snippet và các helper bên dưới.',
                'Thực thi đúng request/call trong phần Act của method với dòng dữ liệu đã nêu.',
                'Đối chiếu response, exception, state, DB hoặc event bằng các assertion dưới đây; dispose fixture/context/process theo source.']
            lines += ['**Function:** '+', '.join('`'+str(f)+'`' for f in functions),
                '**Test Case Description:** '+(business_outcomes.get(scenario_key(c),steps[0]) if level=='Acceptance' else c['method'].replace('_',' — ')),
                '**Test Data (named inputs / exact source declarations):**','```csharp',data,'```',
                '**Pre-conditions:** '+c.get('dependency','')+'; setup/helper source được in ở [Fixture and helper data](#fixture-and-helper-data).',
                '**Test Case Procedure:**']+[f'{i}. {step}' for i,step in enumerate(steps,1)]+['**Expected Results (source assertions, not test data):**']
            if expected:lines += ['Expected row values: `'+json.dumps(expected,ensure_ascii=False)+'`.']
            lines += ['```csharp',assertions or '(Assertions nằm trong helper/harness được gọi bên dưới.)','```']
            if m.get('requests'):lines += ['Request sequence:']+[f'{i}. `{r}`' for i,r in enumerate(m['requests'],1)]
            if helper_refs:lines += ['Helper source: '+helper_refs]
        else:
            src=read(ROOT/c['file']);snippets=src
            # Actual source, including concrete tables/helpers, is retained; no
            # test input or model outcome is guessed from a test name.
            if c['framework']=='unittest':
                tree=__import__('ast').parse(src);node=next(n for n in __import__('ast').walk(tree) if isinstance(n,__import__('ast').FunctionDef) and n.name==c['method'])
                snippets='\n'.join(src.splitlines()[node.lineno-1:node.end_lineno])
            if c['framework']=='node':
                inspected=node_sources[c['id']];snippets=inspected['code']
                declarations=json.dumps(inspected['data'],ensure_ascii=False,indent=2)+'\n'+'\n'.join(f'{d["name"]} = {d["expression"]}' for d in inspected['declarations'])
                declarations+='\nActual invocation inputs:\n'+'\n'.join(call for call in inspected['calls'] if not call.startswith(('assert.','test(')))
                expected_source=json.dumps(inspected['expected'],ensure_ascii=False)+'\n'+'\n'.join(inspected['assertions'])
            else:
                declarations='\n'.join(__import__('ast').get_source_segment(src,n) or '' for n in __import__('ast').walk(node) if isinstance(n,(__import__('ast').Assign,__import__('ast').AnnAssign)))
                expected_source='\n'.join(__import__('ast').get_source_segment(src,n) or '' for n in __import__('ast').walk(node) if isinstance(n,__import__('ast').Call) and 'assert' in (__import__('ast').get_source_segment(src,n.func) or '').lower())
            lines += ['**Function:** `'+c['method']+'`',
                '**Test Case Description:** '+c['method'],
                '**Test Data:** runtime scenario name `'+c['method']+'`; exact named declarations and table values:',
                '```'+('python' if c['framework']=='unittest' else 'javascript'),declarations or src,'```',
                '**Pre-conditions:** '+('Python numpy/ultralytics, local worker and no model inference for tracking unit tests.' if c['framework']=='unittest' else 'Node and frontend dependencies; VM/React/clock stubs are declared in the source file.'),
                '**Test Case Procedure:**','1. Khởi tạo riêng các giá trị trong callback/Arrange.',
                '2. Chạy đúng named scenario bằng command phía dưới.',
                '3. Kiểm tra các assertion trong code snippet; không dùng kết quả của test khác.',
                '**Expected Results:**','```'+('python' if c['framework']=='unittest' else 'javascript'),expected_source,'```']
        display_method=('['+c['id']+'] ' if c['framework']=='node' else c.get('class_name','')+('.' if c.get('class_name') else ''))+c['method']
        lines += ['**Test Method:** `'+display_method+'`',
            '**Source File:** `'+c['file']+'`','**Code Snippet:**','```'+('csharp' if c['framework']=='xunit' else 'python' if c['framework']=='unittest' else 'javascript'),snippets,'```',
            '**Run Command:**','```powershell',command(c),'```']
        for n in [1,2,3]:
            attempts=evidence[c['id']][n]
            lines += [f'**Round {n}:** {round_status(c["id"],n)}'+(' — '+ '; '.join('`'+a['file']+'`'+(' '+a['reason'] if a['reason'] else '') for a in attempts) if attempts else ' — chưa có kết quả thực thi cho ID này.')]
        lines += ['**Defect ID:** '+defect(c['id']),
            '**Note:** Original IDs: '+', '.join('`'+s+'`' for s in c['original_ids'])+'. '
            +('Dòng theory có ID riêng trong InlineData; dùng DisplayName filter, không gán nhiều TestCaseId trait ở cấp method.' if c['framework']=='xunit' and c['args'] else 'Không suy diễn Passed khi thiếu execution evidence.')]
        if level=='Acceptance':
            scenario=scenario_key(c)
            bf=traits(m,'PlanId')
            legacy=any(a['name']=='SafetyLegacyUiFact' for a in m['attributes'])
            outcome='External UI harness được cấu hình qua SMARTPOOL_SAFETY_UI_SCRIPT phải chạy và trả exit code 0; không suy diễn hành vi UI khi script chưa được cung cấp.' if legacy else business_outcomes.get(scenario,'Camera hiển thị đúng geometry theo RTP hoặc thao tác danh sách chỉ khả dụng với đúng episode đang rủi ro; các assertion của harness xác minh DB và trạng thái UI.')
            lines += ['**BF-ID:** chưa có mã BF riêng trong template nguồn; liên kết parent plan: '+(', '.join(bf) or 'xem Original IDs trong Note'), '**Actor/Role:** '+actors.get(scenario,'ADMIN / LIFEGUARD theo các session được cấp trong harness'),
                '**Scenario:** '+scenario,'**Expected Business Outcome:** '+outcome,
                '**Priority:** P0','**Feedback:** chưa có phản hồi nghiệm thu thủ công.','**Signed Off By:** để trống — đây là automated acceptance, không phải chữ ký nghiệm thu.']
    lines += ['','## Fixture and helper data','', 'Source below is the actual constructor/seed/helper implementation. Referenced expressions such as generated IDs, dates, endpoints and temporary paths are evaluated per test, never shared between test results.']
    for (file,name),code in fixture_appendix(level).items():lines+=['',f'### {file} :: {name}','```csharp',code,'```']
    for relative in ['backend/src/SmartPool.Application/Features/SafetyMonitoring/RiskOptions.cs','backend/src/SmartPool.Infrastructure/SafetyMonitoring/MonitoringOptions.cs','backend/src/SmartPool.Infrastructure/Cameras/CameraOptions.cs','backend/src/SmartPool.Infrastructure/Cameras/CameraWebRtcOptions.cs']:
        lines+=['',f'### Constructor/property defaults — {relative}', 'Các giá trị khởi tạo trong source dưới đây áp dụng khi case không override thuộc tính; override trong Test Data của case được ưu tiên.','```csharp',read(ROOT/relative),'```']
    if level=='Unit':
        for file in sorted({r['file'] for r in node_sources.values()}):
            inspected=next(r for r in node_sources.values() if r['file']==file)
            lines+=['',f'### {file} — actual module constants / helper functions','```javascript','\n'.join(inspected['helpers']),'```']
        py_src=read(ROOT/'backend/tests/ai/unit/test_tracking.py');py_tree=__import__('ast').parse(py_src)
        lines+=['','### backend/tests/ai/unit/test_tracking.py — actual tracking constructor and observe inputs','```python','\n\n'.join(__import__('ast').get_source_segment(py_src,n) for n in py_tree.body if isinstance(n,__import__('ast').FunctionDef)),'```']
    if level=='Acceptance':
        lines+=['','## Browser harness source and exact UI inputs','The scenario field selects one independent branch. These are the actual selectors, payloads, runtime session setup and UI assertions used by the automated cases above. Detection input and speech/audio observation controls are declared in the harness, while HTTP/Hub/database remain real.']
        for relative in ['backend/tests/SmartPool.IntegrationTests/SafetyMonitoring/Browser/safety-browser-acceptance.mjs','backend/tests/SmartPool.IntegrationTests/SafetyMonitoring/Browser/safety-browser-edges.mjs']:
            lines+=['',f'### {relative}','```javascript',read(ROOT/relative),'```']
    rendered=('\n\n'.join(lines)+'\n').replace('\r\n','\n').replace('\r','')
    rendered=re.sub(r'(\|[^\n]*\|)\n\n(?=\|)',r'\1\n',rendered)
    (directory/filename).write_text('\n'.join(line.rstrip() for line in rendered.split('\n')),encoding='utf-8',newline='\n')

mapping=['# Old → New Test Case Mapping','', '| Original Test ID | Original Test Method | New Test ID | Scenario | Source File |','|---|---|---|---|---|']
for c in cases:
    for old in c['original_ids']:mapping.append(f'| {escape(old)} | `{escape(c["original_method"])}` | {c["id"]} | {escape(c["method"])} | `{c["file"]}` |')
(directory/'TEST_CASE_MAPPING.md').write_text('\n'.join(mapping)+'\n',encoding='utf-8')
baseline_names={m['name'] for m in load(HERE/'baseline.json')['methods']}
split_names={s['original_method']:s['new_methods'] for s in splits}
def leaves(name):return [leaf for child in split_names[name] for leaf in leaves(child)] if name in split_names else [name]
baseline_split={name:leaves(name) for name in split_names if name in baseline_names}
summary=dict(before_xunit_methods=catalog['baseline_methods'],after_xunit_methods=len(source['methods']),
    before_cases=catalog['baseline_xunit_rows']+catalog['baseline_node_rows']+16,after_cases=len(cases),
    split_methods=len(baseline_split),split_children=len({name for names in baseline_split.values() for name in names}),split_steps=len(splits),
    counts={lev:dict(collections.Counter(latest(c['id']) for c in cases if c['level']==lev)) for lev in filenames},unmapped_results=unknown,
    cases=[dict(id=c['id'],level=c['level'],framework=c['framework'],latest=latest(c['id']),rounds={str(n):evidence[c['id']][n] for n in [1,2,3]}) for c in cases])
save(directory/'execution-summary.json',summary)
print(json.dumps({k:v for k,v in summary.items() if k not in ['cases','unmapped_results']},ensure_ascii=False))
