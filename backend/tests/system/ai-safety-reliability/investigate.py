"""Verify local SRS and original V7 artifacts; never infer labels from filenames."""
import collections,csv,datetime,hashlib,io,json,math,os,platform,subprocess,sys,zipfile,xml.etree.ElementTree as ET
from pathlib import Path
ROOT=Path(__file__).resolve().parents[4]
DOWNLOADS=Path(os.environ.get('SMARTPOOL_AISR_RESOURCES','C:/Users/Administrator/Downloads'))
def sha(p):return hashlib.sha256(Path(p).read_bytes()).hexdigest()
def save(out,name,value):(out/name).write_text(json.dumps(value,indent=2,ensure_ascii=False),encoding='utf-8')
def rows(b):return list(csv.DictReader(io.StringIO(b.decode('utf-8-sig'))))
def investigate(out):
 out=Path(out).resolve();(out/'evidence').mkdir(parents=True,exist_ok=True)
 sources={};model=ROOT/'model/V7_best.onnx'
 env={'recordedUtc':datetime.datetime.now(datetime.timezone.utc).isoformat(),'branch':subprocess.check_output(['git','branch','--show-current'],cwd=ROOT,text=True).strip(),'commit':subprocess.check_output(['git','rev-parse','HEAD'],cwd=ROOT,text=True).strip(),'workingTree':subprocess.check_output(['git','status','--short'],cwd=ROOT,text=True),'model':{'path':model.relative_to(ROOT).as_posix(),'sha256':sha(model),'bytes':model.stat().st_size},'os':platform.platform(),'python':sys.version,'acceptance':'SRS 2.5 qualitative safety and reporting contracts; no arbitrary numeric quality/performance gates','faults':'Owned local test processes and temporary smartpool_test_<GUID> databases only'}
 for name in ['Report-3_Software_Requirement_Specification.docx','Training AI_Report.docx']:
  p=DOWNLOADS/name;sources[name]={'sha256':sha(p),'bytes':p.stat().st_size}
  with zipfile.ZipFile(p) as z:
   paras=[''.join(x.itertext()) for x in ET.fromstring(z.read('word/document.xml')).findall('.//{http://schemas.openxmlformats.org/wordprocessingml/2006/main}p')]
  save(out,'evidence/'+('srs-paragraphs.json' if name.startswith('Report-3') else 'training-report-paragraphs.json'),[{'index':i,'text':s} for i,s in enumerate(paras) if s.strip()])
  if name.startswith('Report-3'):
   matches=[{'index':i,'text':s} for i,s in enumerate(paras) if 'human supervision rather than autonomously confirm drowning' in s]
   env['srs25Matches']=matches
 training=DOWNLOADS/'SmartPool_V7_20261213_095618_635879_Evidence.zip'
 risk=DOWNLOADS/'SmartPool_V7_Risk_20261213_130215_750842_Evidence.zip'
 for p in [training,risk]:sources[p.name]={'sha256':sha(p),'bytes':p.stat().st_size}
 with zipfile.ZipFile(training) as z:
  names=['checkpoint.json','dataset_audit.json','dataset_manifest.csv','dataset_summary.csv','validator_metrics.csv','v7_final_summary.csv','fixed_per_image.csv','onnx_export.json','onnx_parity.csv','training_config.json','final_summary.json','exact_image_leakage.csv']
  for n in names:(out/'evidence'/n).write_bytes(z.read('evidence/'+n))
  export=json.loads(z.read('evidence/onnx_export.json'));assert export['sha256']==env['model']['sha256'] and export['parity_pass']
  env['model'].update(architecture='YOLO11s V7',inputs=export['input'],outputs=export['output'],providerUsed='CPUExecutionProvider in current native tests',historicalCheckpoint=json.loads(z.read('evidence/checkpoint.json'))['sha256'])
  (out/'evidence'/'training-evaluation-config.json').write_bytes(z.read('config.json'))
  manifest=rows(z.read('evidence/dataset_manifest.csv'));perimage=rows(z.read('evidence/fixed_per_image.csv'));fixed=rows(z.read('evidence/v7_final_summary.csv'));validator=rows(z.read('evidence/validator_metrics.csv'))
 metrics=[]
 for config in ['worker','selected_val']:
  subset=[x for x in perimage if x['split']=='test' and x['config']==config];assert len(subset)==634
  for cls,label in [(0,'Drowning'),(1,'Normal')]:
   gt=sum(int(x[f'gt{cls}']) for x in subset);tp=sum(int(x[f'tp{cls}']) for x in subset);pred=sum(int(x[f'pred{cls}']) for x in subset)
   reference=next(x for x in fixed if x['split']=='test' and x['config']==config and x['cls']==label)
   assert (tp,pred-tp,gt-tp)==tuple(int(reference[k]) for k in ['tp','fp','fn'])
   assert abs(tp/pred-float(reference['precision']))<1e-12 and abs(tp/gt-float(reference['recall']))<1e-12
   metrics.append({'scope':'Historical fixed-threshold detector; independently reaggregated per-image original records','model':'V7 PT checkpoint with checksum-bound ONNX export/parity record','split':'test (source-group independence unverified)','class':label,'configuration':config,'confidence':float(reference['confidence']),'nmsIou':float(reference['nms']),'evaluationIou':.5,'gt':gt,'tp':tp,'fp':pred-tp,'fn':gt-tp,'precision':tp/pred,'recall':tp/gt,'AP50':None,'AP50_95':None,'evidence':'evidence/fixed_per_image.csv; evidence/v7_final_summary.csv'})
 for x in validator:
  if x['split']=='test' and x['cls']!='overall':metrics.append({'scope':'Historical Ultralytics validator; AP across confidence curve, not fixed-threshold recall','model':'V7 PT with ONNX export/parity record','split':'test (source-group independence unverified)','class':x['cls'].title(),'configuration':'validator','confidence':None,'nmsIou':None,'evaluationIou':'0.50:0.05:0.95','gt':80 if x['cls']=='drowning' else 834,'tp':None,'fp':None,'fn':None,'precision':float(x['precision']),'recall':float(x['recall']),'AP50':float(x['map50']),'AP50_95':float(x['map50_95']),'evidence':'evidence/validator_metrics.csv; evidence/training_config.json'})
 trainingNotebook=DOWNLOADS/'SmartPool_V7_Training_Threshold_Optimization_ErrorReview.ipynb'
 nb=json.loads(trainingNotebook.read_text(encoding='utf-8'));trainingCode='\n'.join(''.join(c.get('source',[])) for c in nb['cells'])
 assert 'conf=.001,iou=.70,max_det=300' in trainingCode and 'linear_sum_assignment(cost)' in trainingCode and 'g[:,0,None]==p[None,:,0]' in trainingCode
 sources[trainingNotebook.name]={'sha256':sha(trainingNotebook),'bytes':trainingNotebook.stat().st_size}
 evaluationRules={'notebook':trainingNotebook.name,'sha256':sha(trainingNotebook),'validator':{'candidateConfidence':.001,'nmsIou':.70,'maxDetections':300,'batch':1,'rect':False,'imageResolution':640,'precisionRecallMeaning':'Ultralytics internal operating point, not fixed threshold .001','AP':'IoU .50 and mean of .50:.05:.95'},'fixedDetector':{'NMS':'OpenCV class-agnostic NMS, top_k=300','matching':'Class-aware IoU >= .50, one-to-one linear_sum_assignment with cardinality priority then IoU; misclassification is class FP+FN','zeroDenominators':'Not a fabricated zero rate'},'scope':'Original notebook code review; not a new notebook or inference execution'}
 save(out,'evidence/model-evaluation-rules.json',evaluationRules)
 for metric in metrics:
  if metric['configuration']=='validator':metric.update(confidence=.001,nmsIou=.70,confidenceMeaning='Validator candidate floor; P/R are the internal operating point, AP integrates the confidence curve')
  else:metric['confidenceMeaning']='Fixed detector confidence cutoff; class-aware one-to-one Hungarian matching at IoU >= .50'
 # Recheck original split hashes against the available labelled-image archive.
 dataset=DOWNLOADS/'drowning detection realtime.v6i.yolov11.zip';sources[dataset.name]={'sha256':sha(dataset),'bytes':dataset.stat().st_size}
 hashes=collections.defaultdict(set);missing=[];mismatch=[];classCounts=collections.Counter();verified=0
 with zipfile.ZipFile(dataset) as z:
  index={n:n for n in z.namelist()}
  for r in manifest:
   base=Path(r['image']).name;split='valid' if r['split']=='val' else r['split'];key=f"{split}/images/{base}";lab=f"{split}/labels/{Path(base).stem}.txt"
   if key not in index or lab not in index:missing.append(r['image']);continue
   image=z.read(key);label=z.read(lab);digest=hashlib.sha256(image).hexdigest();hashes[digest].add(r['split'])
   if digest!=r['sha256'] or hashlib.sha256(label).hexdigest()!=r['label_sha256']:mismatch.append(r['image'])
   else:verified+=1
   if r['split']=='test':
    for l in label.decode().splitlines():
     if l.strip():classCounts[l.split()[0]]+=1
 splitAudit={'verifiedImageAndLabelPairs':verified,'manifestPairs':len(manifest),'missing':missing,'mismatches':mismatch,'crossSplitExactHashCount':sum(len(v)>1 for v in hashes.values()),'testGroundTruthInstances':dict(classCounts),'sourceGroupIndependence':'Not verified: no complete source-video/person grouping; absence of exact byte duplicates does not prove independent holdout','evidence':'evidence/dataset_manifest.csv; original local dataset archive'}
 save(out,'evidence/dataset-integrity.json',splitAudit)
 with zipfile.ZipFile(risk) as z:
  for n in ['selection.json','event_metrics.csv','threshold_summary.csv','video_manifest.csv','per_video_summary.csv','inference_manifest.json','config.json']:(out/'evidence'/('risk-'+n)).write_bytes(z.read(n))
  selection=json.loads(z.read('selection.json'));eventRows=rows(z.read('event_metrics.csv'));inference=json.loads(z.read('inference_manifest.json'))
  assert inference['sha256']==env['model']['sha256'];assert selection['status']=='NO_EVENT_GT' and selection['selected_threshold'] is None;assert not eventRows
  observations=[json.loads(l) for l in z.read('observations.jsonl').decode().splitlines() if l.strip()];episodes=rows(z.read('alert_episodes.csv'));thresholds=rows(z.read('threshold_summary.csv'))
  for row in thresholds:
   th=float(row['threshold']);valid=[]
   for frame in observations:
    best={}
    for x in frame['detections']:
     if x['trackId'] not in best or x['confidence']>best[x['trackId']]['confidence']:best[x['trackId']]=x
    for x in best.values():
     box=x['box']
     if x['class'] in ('normal','drowning') and math.isfinite(x['confidence']) and th<=x['confidence']<=1 and len(box)==4 and all(math.isfinite(v) and 0<=v<=1 for v in box) and box[2]>box[0] and box[3]>box[1] and x['trackId'].strip():valid.append(x)
   assert len(valid)==int(row['valid_observations'])
   assert sum(len(x['detections']) for x in observations)==int(row['tracked_observations'])
   assert sum(float(x['threshold'])==th and x['level']=='ANY' for x in episodes)==int(row['any_alert_episodes'])
   assert sum(float(x['threshold'])==th and x['level']=='CRITICAL' for x in episodes)==int(row['critical_episodes'])
  riskAudit={'passed':True,'rawCountsReaggregated':True,'modelChecksumMatches':True,'selectionStatus':selection['status'],'selectedThreshold':None,'eventMetricRows':len(eventRows),'thresholdRows':thresholds,'videoRows':len(rows(z.read('video_manifest.csv'))),'historicalSourceCommit':inference['source_commit'],'currentSourceCommit':env['commit'],'limitation':'Archived threshold replay is historical; no event-level ground truth and no optimal threshold claim. Numeric prediction/episode counts are descriptive.'}
 save(out,'evidence/risk-report-audit.json',riskAudit)
 notebook=DOWNLOADS/'SmartPool_V7_Risk_Confidence_Evaluation.ipynb';nb=json.loads(notebook.read_text(encoding='utf-8'));nbtext='\n'.join(''.join(x.get('source',[]))+'\n'+'\n'.join(''.join(o.get('text',[])) for o in x.get('outputs',[])) for x in nb['cells']);sources[notebook.name]={'sha256':sha(notebook),'bytes':notebook.stat().st_size}
 save(out,'evidence/notebook-review.json',{'sha256':sha(notebook),'containsNoEventGt':'NO_EVENT_GT' in nbtext,'containsUnlabelledWarning':any(x in nbtext.lower() for x in ['unlabelled','unreviewed','ground truth']),'reviewScope':'Original code and saved outputs; not a fresh notebook execution'})
 videos=[]
 for p in sorted((DOWNLOADS/'video test').iterdir()):
  if p.suffix.lower() in ('.mov','.mp4','.avi','.mkv'):videos.append({'id':f'LOCAL-VIDEO-{len(videos)+1:02}','filename':p.name,'bytes':p.stat().st_size,'sha256':sha(p),'groundTruth':None,'annotationStatus':'Unlabelled; filename is not ground truth'})
 save(out,'evidence/video-inventory.json',videos)
 originalVideos=rows((out/'evidence/risk-video_manifest.csv').read_bytes());localVideoHash={v['filename']:v['sha256'] for v in videos}
 videoAudit={'originalVideoCount':len(originalVideos),'localVideoCount':len(videos),'allChecksumsMatch':all(localVideoHash.get(v['video'])==v['sha256'] for v in originalVideos),'annotationStatus':'No event-level ground truth; filenames are not labels'}
 save(out,'evidence/video-artifact-linkage.json',videoAudit)
 env['resources']=sources;env['runtimePolicies']={'backendFreshnessSeconds':6,'latestDecodedInputAgeSeconds':2,'frontendOverlayMs':1000,'frontendMonitoringGraceMs':10000,'riskDefaultsEvidence':'backend/src/SmartPool.Application/Features/SafetyMonitoring/RiskOptions.cs','note':'Implementation policy values, not additional business NFR thresholds'}
 for metric in metrics:
  metric.update(imageResolution=640,evaluationSoftware='Ultralytics 8.4.203 / PyTorch 2.11.0+cu130 (historical artifact; not current runtime)')
  metric['evidence']='; '.join((out/x).relative_to(ROOT).as_posix() for x in metric['evidence'].split('; '))+'; '+(out/'evidence/model-evaluation-rules.json').relative_to(ROOT).as_posix()
 save(out,'test-environment.json',env);save(out,'evidence/model-artifact-verification.json',{'modelSha256':env['model']['sha256'],'exportChecksumMatches':True,'recordedParityPassed':True,'fixedCountsReaggregated':True,'metrics':metrics,'datasetAudit':splitAudit,'historicalLimits':'No fresh inference executed by this audit. Validator operating-point P/R differs from fixed-threshold P/R. Drowning risk-filtered 85.71%/67.50% has no matching raw aggregate in these inspected CSVs and is not asserted as verified.'})
 keys=list(dict.fromkeys(k for r in metrics for k in r))
 with (out/'model-evaluation-metrics.csv').open('w',encoding='utf-8-sig',newline='') as f:w=csv.DictWriter(f,fieldnames=keys);w.writeheader();w.writerows(metrics)
 return env
