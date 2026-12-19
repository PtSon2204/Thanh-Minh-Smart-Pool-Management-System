"""Validate deliverable invariants and exact provenance, without authoring Excel."""
import argparse,collections,hashlib,json,re,xml.etree.ElementTree as ET,zipfile
from pathlib import Path
ROOT=Path(__file__).resolve().parents[4]
p=argparse.ArgumentParser();p.add_argument('output',type=Path);a=p.parse_args();out=a.output.resolve()
def read(name):return json.loads((out/name).read_text(encoding='utf-8-sig'))
catalog=read('ai-nfr-test-catalog.json');execution=read('ai-nfr-execution-results.json');summary=execution['summary'];results=execution['results'];mapping=read('excel-mapping.json')
assert len(catalog)==len(results)==49
ids=[c['id'] for c in catalog];assert len(set(ids))==49;assert {f'ST_NFR_AI_{i:02}' for i in range(1,43)}<=set(ids)
statuses=collections.Counter(r['status'] for r in results)
assert all(statuses[s]==v for s,v in summary['statusCounts'].items())
for r in results:
 assert r['status'] in ['Passed','Failed','Blocked','Skipped','Not Executed','Not Evaluated']
 if r['executed']:assert r['testDate'] and r['evidence']
 if r['status']=='Passed':assert r['acceptanceApproval']=='Approved'
 if r['status']=='Skipped':assert r['reason']
 for evidence in r['evidence']:assert (out/evidence).exists(),(r['id'],evidence)
assert summary['executed']==sum(r['executed'] for r in results)
metrics=read('report-data.json')['metrics']
for m in metrics:
 assert m['n']>0 and m['evidence'] and (out/m['evidence'].split('#')[0]).exists()
 assert m['min']<=m['median']<=m['max'] and m['p90']<=m['p95']<=m['p99']
 if m['n']>1:assert m['stddev']>=0
required=['ai-nfr-test-catalog.json','ai-nfr-execution-results.json','ai-nfr-metrics.csv','ai-nfr-dataset-manifest.json','ai-nfr-coverage-matrix.csv','ai-nfr-defects.json','ai-nfr-requirement-gaps.json','ai-nfr-test-environment.json','AI_NON_FUNCTIONAL_SYSTEM_TEST_REPORT.md','Report-5.3_System Test_NFRs_AI.xlsx']
assert all((out/x).is_file() for x in required)
ns={'m':'http://schemas.openxmlformats.org/spreadsheetml/2006/main'}
with zipfile.ZipFile(out/required[-1]) as z:
 assert z.testzip() is None
 strings=[''.join(e.itertext()) for e in ET.fromstring(z.read('xl/sharedStrings.xml')).findall('m:si',ns)] if 'xl/sharedStrings.xml' in z.namelist() else []
 def cells(sheet):
  values={}
  for c in ET.fromstring(z.read(sheet)).findall('m:sheetData/m:row/m:c',ns):
   assert c.get('t')!='e',c.get('r')
   v=c.find('m:v',ns);v=v.text if v is not None else ''
   if c.get('t')=='s':v=strings[int(v)]
   elif c.get('t')=='inlineStr':v=''.join(c.find('m:is',ns).itertext())
   values[c.get('r')]=v
  return values
 names=[x.get('name') for x in ET.fromstring(z.read('xl/workbook.xml')).findall('m:sheets/m:sheet',ns)]
 assert len(names)==14 and names[0]=='Test Cases'
 main=cells('xl/worksheets/sheet1.xml')
 headers=['Test Case ID','Test Case Description','Test Data','Test Case Procedure','Expected Results','Pre-conditions','Round 1','Test date','Tester','Round 2','Test date','Tester']
 assert [main.get(chr(65+i)+'4') for i in range(12)]==headers
 byId={x['id']:x for x in results}
 for m in mapping['caseRows']:
  n=m['row'];r=byId[m['id']];assert main['A'+str(n)]==m['id'] and main['G'+str(n)]==r['status']
  assert all(main.get(c+str(n),'')=='' for c in ['I','J','K','L'])
  if not r['executed']:assert main.get('H'+str(n),'')==''
 s=cells('xl/worksheets/sheet2.xml');assert int(float(s['B4']))==49 and int(float(s['B6']))==summary['executed']
 assert [int(float(s['B'+str(i)])) for i in range(7,13)]==[summary['statusCounts'][x] for x in ['Passed','Failed','Blocked','Skipped','Not Executed','Not Evaluated']]
 for i in range(1,15):cells(f'xl/worksheets/sheet{i}.xml')
 # Embedded images must exactly match a measured plot or actual browser PNG.
 hashes={hashlib.sha256(x.read_bytes()).hexdigest() for x in out.glob('*.png')}
 for name in z.namelist():
  if name.startswith('xl/media/'):assert hashlib.sha256(z.read(name)).hexdigest() in hashes
production=[]
for record in read('source-inventory.json'):
 target=ROOT/record['path']
 if record['path'].startswith(('backend/src/','backend/ai/','frontend/')):production.append(hashlib.sha256(target.read_bytes()).hexdigest()==record['sha256'])
assert all(production),'A production-source file changed after execution inventory; invalidate affected results'
model=read('ai-nfr-test-environment.json')['model']
modelPath=ROOT/model['path']
assert modelPath.is_file() and hashlib.sha256(modelPath.read_bytes()).hexdigest()==model['sha256'],'Execution model missing or changed; preserve historical results and run a new evaluation'
# No production secret or credential-bearing RTSP URI may be exported.
secrets=[];envFile=ROOT/'.env.safety-tests.local'
if envFile.exists():
 for line in envFile.read_text(encoding='utf-8-sig').splitlines():
  if 'ConnectionStrings__DefaultConnection' in line:
   m=re.search(r'Password=([^;\r\n\"\']+)',line,re.I)
   if m and len(m[1])>=4:secrets.append(m[1])
for f in out.iterdir():
 if f.is_file() and f.suffix in ('.json','.csv','.md','.log','.trx'):
  text=f.read_text(encoding='utf-8-sig',errors='replace')
  assert not re.search(r'rtsp[s]?://[^\s/\"]+:[^\s/@\"]+@',text),f.name
  assert not any(secret in text for secret in secrets),'Secret found in '+f.name
proof=dict(cases=49,baselineCases=42,uniqueIds=True,worksheets=14,mainColumns=12,statuses=summary['statusCounts'],executed=summary['executed'],excelTotalsMatch=True,metricEvidenceValid=True,imagesMatchOriginalMeasuredArtifacts=True,noFormulaErrors=True,productionSourceHashesUnchanged=True,executionModelMatchesCurrentFile=True,modelSha256=model['sha256'],noCredentialLeakDetected=True)
(out/'final-verification.json').write_text(json.dumps(proof,indent=2),encoding='utf-8');print(json.dumps(proof,indent=2))
