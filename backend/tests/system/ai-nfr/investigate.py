import hashlib,importlib.metadata,json,os,platform,re,shutil,subprocess,sys,zipfile,xml.etree.ElementTree as ET
from pathlib import Path
import psutil
ROOT=Path(__file__).resolve().parents[4]
def sha(p):return hashlib.sha256(Path(p).read_bytes()).hexdigest()
def command(args):
 try:return subprocess.check_output(args,cwd=ROOT,text=True,stderr=subprocess.DEVNULL,timeout=20).strip()
 except Exception:return None
def investigate(out):
 out=Path(out);out.mkdir(parents=True,exist_ok=True)
 model=ROOT/'model/V7_best.onnx';model_info={'path':'model/V7_best.onnx','sha256':sha(model),'sizeBytes':model.stat().st_size}
 import onnx,onnxruntime as ort
 m=onnx.load(str(model),load_external_data=False)
 model_info.update(producer=m.producer_name,producerVersion=m.producer_version,modelVersion=m.model_version,irVersion=m.ir_version,opsets=[dict(domain=x.domain,version=x.version) for x in m.opset_import],metadata={x.key:x.value for x in m.metadata_props if x.key not in ('data','train_args')},inputs=[dict(name=x.name,shape=[d.dim_value or d.dim_param for d in x.type.tensor_type.shape.dim]) for x in m.graph.input],outputs=[dict(name=x.name,shape=[d.dim_value or d.dim_param for d in x.type.tensor_type.shape.dim]) for x in m.graph.output])
 env=dict(recordedUtc=__import__('datetime').datetime.now(__import__('datetime').timezone.utc).isoformat(),gitBranch=command(['git','branch','--show-current']),gitCommit=command(['git','rev-parse','HEAD']),gitStatus=command(['git','status','--short']),os=platform.platform(),cpu=platform.processor(),physicalCores=psutil.cpu_count(logical=False),logicalCores=psutil.cpu_count(),ramBytes=psutil.virtual_memory().total,python=sys.version,runtimes={'dotnet':command(['dotnet','--version']),'node':command(['node','--version']),'ffmpeg':(command(['ffmpeg','-version']) or '').splitlines()[0]},packages={p:importlib.metadata.version(p) for p in ('onnxruntime','ultralytics','opencv-python','numpy','psutil','matplotlib')},availableOrtProviders=ort.get_available_providers(),inferenceProviderUsed='CPUExecutionProvider (explicit isolated test configuration)',model=model_info,randomSeed=20261214,database='Real localhost PostgreSQL; unique smartpool_test_<GUID> per fixture',databaseVersion=None,redis='Existing integration fixture uses unavailable loopback Redis fallback; not a Redis production-capacity test',cloudinary='No dedicated credentials used; owned loopback HTTP 503 fault',clock='perf_counter/Stopwatch for elapsed; local host UTC for correlation; no cross-machine clock accuracy claim')
 paths=list((ROOT/'backend/src/SmartPool.Infrastructure/SafetyMonitoring').glob('*.cs'))+list((ROOT/'backend/src/SmartPool.Application/Features/SafetyMonitoring').glob('*.cs'))+list((ROOT/'backend/ai').glob('*.py'))+list((ROOT/'frontend/thanh-minh-smart-pool/src/features/safety').rglob('*.js*'))+[ROOT/'tools/camera-simulator/README.md',ROOT/'backend/tests/Safety.TestCatalog/audit/requirement-gaps.json',ROOT/'backend/tests/Safety.TestCatalog/audit/requirements-coverage-matrix.json',ROOT/'backend/tests/Safety.TestCatalog/audit/current-execution.json']
 inventory=[dict(path=p.relative_to(ROOT).as_posix(),sha256=sha(p),lines=len(p.read_text(encoding='utf-8-sig').splitlines())) for p in paths if p.is_file()]
 (out/'source-inventory.json').write_text(json.dumps(inventory,indent=2),encoding='utf-8')
 srs=Path(os.getenv('SMARTPOOL_AI_NFR_SRS','C:/Users/Administrator/Downloads/Report-3_Software_Requirement_Specification.docx'))
 relevant=[]
 if srs.exists():
  z=zipfile.ZipFile(srs);paras=[''.join(x.itertext()) for x in ET.fromstring(z.read('word/document.xml')).findall('.//{http://schemas.openxmlformats.org/wordprocessingml/2006/main}p')]
  for i,t in enumerate(paras):
   if re.search(r'AI Safety and Reliability|AI-assisted Safety|confidence at least|human supervision|valid observations separately|IV. Non-Functional|data is preserved|HTTPS is used',t,re.I):relevant.append(dict(paragraph=i,text=t))
  env['srs']={'filename':srs.name,'sha256':sha(srs),'approval':'Document located; human sign-off not verified','paragraphNumbering':'Zero-based extracted word/document.xml paragraph index'}
 (out/'srs-excerpts.json').write_text(json.dumps(relevant,indent=2),encoding='utf-8')
 manifest={'schemaVersion':1,'datasetVersion':None,'annotationApproved':False,'identityMappingReviewed':False,'episodes':[],'videos':[],'limitation':'Existing footage provenance, held-out status, labels, swimmer identities and danger intervals are not established. Filename is not a label.'}
 for i,p in enumerate(sorted((ROOT/'tools/camera-simulator/videos').glob('*.mp4')),1):
  probe=json.loads(command(['ffprobe','-v','error','-select_streams','v:0','-show_entries','format=duration:stream=width,height,r_frame_rate','-of','json',str(p)]));s=probe['streams'][0];num,den=map(float,s['r_frame_rate'].split('/'))
  manifest['videos'].append(dict(datasetId=f'LOCAL-UNLABELLED-{i:02}',videoPath=p.relative_to(ROOT).as_posix(),sha256=sha(p),durationSeconds=float(probe['format']['duration']),width=s['width'],height=s['height'],fps=num/den,swimmers=None,groundTruthLabel=None,personIdentities=None,dangerStartSeconds=None,dangerEndSeconds=None,environmentalConditions=[],source='Existing repository-local simulator asset; original ownership/source not documented',annotationStatus='UNLABELLED',heldOutFromTraining=None,authorizedUse='Present in project simulator; external redistribution not authorized by this suite'))
 env['datasetManifestSha256']=None
 for name,obj in [('ai-nfr-test-environment.json',env),('ai-nfr-dataset-manifest.json',manifest)]: (out/name).write_text(json.dumps(obj,indent=2),encoding='utf-8')
 return env,manifest
