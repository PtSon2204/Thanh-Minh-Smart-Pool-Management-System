"""Verify bilingual deliverables against actual SRS evidence and original counts."""
import collections,csv,hashlib,json,re,sys,xml.etree.ElementTree as ET,zipfile
from pathlib import Path
ROOT=Path(__file__).resolve().parents[4];out=(ROOT/(sys.argv[1] if len(sys.argv)>1 else 'outputs/ai-safety-reliability/current')).resolve();assert out.is_relative_to(ROOT/'outputs')
def read(p):return json.loads(Path(p).read_text(encoding='utf-8-sig'))
d=read(out/'report-data.json');rows=d['results'];s=d['summary'];mapping=read(out/'excel-mapping.json')
assert len(rows)==21 and len({r['id'] for r in rows})==21
assert {f'TC-AISR-{n:03}' for n in range(1,21)}<={r['id'] for r in rows}
assert {f'AISR-R{n:02}' for n in range(1,9)}=={x['requirementId'] for x in d['traceability']}
counts=collections.Counter(r['status'] for r in rows);assert all(counts[k]==v for k,v in s['statuses'].items())
for r in rows:
 assert r['given'] and r['when'] and r['expected'] and r['verificationMethod'] and r['vi']['expected']
 assert r['status'] in ['Pass','Fail','Blocked','Not Executed','Not Evaluated']
 if r['status']=='Pass':
  assert r['evidence'] and r['actual']
  for e in r['evidence']:assert (ROOT/e).exists(),(r['id'],e)
 if 13<=int(r['id'][-3:])<=17:assert r['status']=='Not Evaluated'
assert s['verifiedRequirementCoverage']['numerator']==sum(all(r['status']=='Pass' for r in rows if q['id'] in r['requirements']) for q in d['requirements'])
assert s['passRate']['denominator']==counts['Pass']+counts['Fail']
for r in rows:
 if r['status']=='Fail':assert any(t['status']=='Failed' for t in d['runtimeTests']) or r['defectId']
fresh=read(out/'freshness-runtime.json')
for n in range(3,8):
 if next(r for r in rows if r['id']==f'TC-AISR-{n:03}')['status']=='Pass':assert any(c['id']==f'TC-AISR-{n:03}' and c['passed'] for c in fresh['cases'])
if any(r['status']=='Pass' and r['id'] in ['TC-AISR-005','TC-AISR-006','TC-AISR-007'] for r in rows):assert read(out/'freshness-browser.json')['passed']
for n in [8,9,10]:
 if next(r for r in rows if r['id']==f'TC-AISR-{n:03}')['status']=='Pass':assert read(out/f'TC-AISR-{n:03}.json')['passed'] and read(out/f'TC-AISR-{n:03}/tracking-browser.json')['passed']
auth=read(out/'TC-AISR-021.json')
if rows[-1]['status']=='Pass':assert auth['passed'] and {x['acknowledge'] for x in auth['results']}=={401,403} and {x['rescue'] for x in auth['results']}=={401,403}
model=read(out/'evidence/model-artifact-verification.json');audit=model['datasetAudit'];assert audit['verifiedImageAndLabelPairs']==audit['manifestPairs']==6739 and not audit['missing'] and not audit['mismatches'] and audit['crossSplitExactHashCount']==0
assert audit['testGroundTruthInstances']=={'1':834,'0':80};assert 'Not verified' in audit['sourceGroupIndependence']
assert hashlib.sha256((ROOT/d['environment']['model']['path']).read_bytes()).hexdigest()==d['environment']['model']['sha256']==model['modelSha256']
assert len(d['metrics'])==6
for r in d['metrics']:
 if r['configuration']!='validator':assert r['gt']==r['tp']+r['fn'] and abs(r['precision']-r['tp']/(r['tp']+r['fp']))<1e-12 and abs(r['recall']-r['tp']/r['gt'])<1e-12
 else:assert r['AP50'] is not None and r['AP50_95'] is not None and r['tp'] is None and r['fn'] is None
risk=read(out/'evidence/risk-report-audit.json');assert risk['passed'] and risk['rawCountsReaggregated'] and risk['selectionStatus']=='NO_EVENT_GT' and risk['selectedThreshold'] is None and risk['eventMetricRows']==0
assert read(out/'evidence/notebook-review.json')['containsNoEventGt']
assert read(out/'evidence/video-artifact-linkage.json')['allChecksumsMatch']
assert any('rather than replace lifeguards' in x['text'] for x in read(out/'evidence/training-report-paragraphs.json'))
from aisr_report import ORIGINAL
srsText='\n'.join(x['text'] for x in read(out/'evidence/srs-paragraphs.json'));assert all(x in srsText for x in ORIGINAL)
ns={'s':'http://schemas.openxmlformats.org/spreadsheetml/2006/main'};headers=['Test Case ID','Scenario Name','Role / Session','Given','When','Then (Expected)','Priority','Status','Defect ID','Notes']
for lang in ['EN','VI']:
 m=mapping[lang]
 with zipfile.ZipFile(out/m['file']) as z:
  wb=ET.fromstring(z.read('xl/workbook.xml'));assert len(wb.findall('s:sheets/s:sheet',ns))==9
  shared=[]
  if 'xl/sharedStrings.xml' in z.namelist():shared=[''.join(x.itertext()) for x in ET.fromstring(z.read('xl/sharedStrings.xml')).findall('s:si',ns)]
  def cells(i):
   values={}
   for c in ET.fromstring(z.read(f'xl/worksheets/sheet{i}.xml')).findall('.//s:sheetData/s:row/s:c',ns):
    v=c.find('s:v',ns);value=v.text if v is not None else ''
    if c.get('t')=='s':value=shared[int(value)]
    elif c.get('t')=='inlineStr':value=''.join(c.find('s:is',ns).itertext())
    assert c.get('t')!='e',(lang,i,c.get('r'),value);values[c.get('r')]=value
   return values
  main=cells(1);assert [main[chr(65+i)+'1'] for i in range(10)]==headers
  for i,r in enumerate(rows,2):assert main[f'A{i}']==r['id'] and main[f'H{i}']==r['status']
  for i,r in enumerate(rows,2):
   if not r['defectId']:assert main.get(f'I{i}','')==''
  summary=cells(2);assert [int(float(summary[f'B{i}'])) for i in range(7,12)]==[s['statuses'][x] for x in ['Pass','Fail','Blocked','Not Executed','Not Evaluated']]
  assert abs(float(summary['D13'])-s['verifiedRequirementCoverage']['numerator']/8)<1e-12
  for i in range(1,10):cells(i)
  validImages={hashlib.sha256(p.read_bytes()).hexdigest() for p in out.rglob('*.png') if 'previews' not in p.parts}
  for name in z.namelist():
   if name.startswith('xl/media/'):assert hashlib.sha256(z.read(name)).hexdigest() in validImages
assert mapping['EN']['caseRows']==mapping['VI']['caseRows'] and mapping['EN']['statusCounts']==mapping['VI']['statusCounts']
for e in d['evidence']:
 p=ROOT/e['file'];assert p.is_file() and hashlib.sha256(p.read_bytes()).hexdigest()==e['sha256'],'Evidence hash changed: '+e['file']
# Public text must not contain JWTs or credential-bearing RTSP URLs.
secrets=[]
for line in (ROOT/'.env.safety-tests.local').read_text(encoding='utf-8-sig').splitlines():
 m=re.search(r'Password=([^;\r\n\"\']+)',line,re.I)
 if m and len(m[1])>=6:secrets.append(m[1])
for p in out.parent.rglob('*'):
 if p.is_file() and p.suffix in ['.json','.csv','.md','.log','.trx']:
  text=p.read_text(encoding='utf-8-sig',errors='replace')
  assert not re.search(r'rtsp[s]?://[^\s/\"]+:[^\s/@\"]+@',text),p.name
  assert not re.search(r'eyJ[A-Za-z0-9_-]{20,}\.[A-Za-z0-9_-]{20,}\.[A-Za-z0-9_-]{20,}',text),p.name
  assert not any(secret in text for secret in secrets),'A used connection secret appears in '+p.name
proof={'baselineIds':20,'additionalAuthorizationCase':1,'total':21,'requirementGroups':8,'allPassEvidenceChecked':True,'runtimeVerificationPresent':True,'modelMetricsReaggregated':True,'heldOutIndependenceNotOverclaimed':True,'noEventAccuracyClaim':True,'trackingAndFreshnessEvidenceChecked':True,'bilingualStatusesEquivalent':True,'mainColumns':10,'sheetsPerWorkbook':9,'excelTotalsMatch':True,'embeddedScreenshotsMatchOriginals':True,'formulaErrors':0,'noCredentialBearingRtspOrJwtFound':True,'summary':s}
(out/'final-verification.json').write_text(json.dumps(proof,indent=2),encoding='utf-8');print(json.dumps(proof,indent=2))
