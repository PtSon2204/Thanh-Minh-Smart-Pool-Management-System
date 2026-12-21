"""Actual production worker binary protocol benchmark; explicitly component-level."""
import concurrent.futures,json,os,subprocess,sys,time
from pathlib import Path
import cv2,numpy as np
sys.path.insert(0, str(Path(__file__).resolve().parents[2] / 'system/ai-nfr'))
from metrics import summary
ROOT=Path(__file__).resolve().parents[4]
def benchmark(out,manifest,seed=20261214):
 rng=np.random.default_rng(seed);records=[];frame=cv2.VideoCapture(str(ROOT/manifest['videos'][0]['videoPath']));images=[]
 for i in range(8):
  frame.set(cv2.CAP_PROP_POS_MSEC,i*500);ok,image=frame.read();assert ok;images.append(image)
 frame.release()
 env=dict(os.environ,OMP_NUM_THREADS='1',MKL_NUM_THREADS='1',SAFETY_ORT_PROVIDER='CPUExecutionProvider',YOLO_AUTOINSTALL='false')
 worker=subprocess.Popen([sys.executable,'-u',str(ROOT/'backend/ai/worker.py'),str(ROOT/'model/V7_best.onnx'),'C:/Windows/Fonts/arial.ttf'],stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.DEVNULL,env=env)
 pool=concurrent.futures.ThreadPoolExecutor(1)
 def line():
  result=json.loads(pool.submit(worker.stdout.readline).result(timeout=60));assert 'error' not in result,result;return result
 try:
  ready=line();assert ready.get('ready')
  variants={'original':images,'low_light':[np.uint8(image*.25) for image in images],'low_resolution':[cv2.resize(image,(320,180)) for image in images],'seeded_noise':[np.clip(image.astype(float)+rng.normal(0,20,image.shape),0,255).astype(np.uint8) for image in images]}
  for condition,frames in variants.items():
   bodies=[]
   for img in frames:
    ok,jpeg=cv2.imencode('.jpg',img);assert ok;bodies.append(jpeg.tobytes())
   for repeat in range(2):
    for index,body in enumerate(bodies):
     img=frames[index]
     start=time.perf_counter();header=dict(op='infer',key='nfr-component',resetTracker=index==0,jpegLength=len(body),observedAt=index*.5)
     worker.stdin.write(json.dumps(header).encode()+b'\n'+body);worker.stdin.flush();response=line();elapsed=(time.perf_counter()-start)*1000
     detections=response['detections'];assert all(len(d['box'])==4 and all(np.isfinite(v) and 0<=v<=1 for v in d['box']) for d in detections)
     records.append(dict(condition=condition,repeat=repeat,index=index,warmup=index<2,workerRoundTripMs=elapsed,detections=detections,width=img.shape[1],height=img.shape[0],inputObservedAt=index*.5))
 finally:
  worker.kill();worker.wait(timeout=10);pool.shutdown(wait=True)
 consistency=[]
 def signature(r):return sorted((d['class'],round(d['confidence'],6),tuple(round(v,6) for v in d['box'])) for d in r['detections'])
 for condition in variants:
  first=[r for r in records if r['condition']==condition and r['repeat']==0 and not r['warmup']];second=[r for r in records if r['condition']==condition and r['repeat']==1 and not r['warmup']]
  consistency.append(dict(condition=condition,comparedFrames=len(first),samePredictedClassConfidenceBox=sum(signature(a)==signature(b) for a,b in zip(first,second)),ignoreProcessGlobalTrackIdOffsets=True))
 report=dict(level='Component-level actual model/worker; not a System Test and not accuracy evidence',provider='CPUExecutionProvider',threads=1,source=manifest['videos'][0]['datasetId'],videoSampleSeconds=[i*.5 for i in range(8)],steadyWorkerRoundTripMs=summary(r['workerRoundTripMs'] for r in records if not r['warmup']),records=records,repeatConsistency=consistency,perturbations='Synthetic visual robustness smoke inputs only; no fabricated semantic labels')
 Path(out,'component-benchmark.json').write_text(json.dumps(report,indent=2),encoding='utf-8');return report
