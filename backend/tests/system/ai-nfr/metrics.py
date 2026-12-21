"""Metric calculation. Null means unmeasurable, never an assumed zero."""
import math,statistics
def summary(values):
 a=sorted(float(x) for x in values if x is not None and math.isfinite(float(x)))
 if not a:return dict(n=0,min=None,max=None,mean=None,median=None,p90=None,p95=None,p99=None,stddev=None)
 def q(p):
  k=(len(a)-1)*p;lo=math.floor(k);return a[lo]+(a[min(lo+1,len(a)-1)]-a[lo])*(k-lo)
 return dict(n=len(a),min=a[0],max=a[-1],mean=statistics.mean(a),median=statistics.median(a),p90=q(.9),p95=q(.95),p99=q(.99),stddev=statistics.stdev(a) if len(a)>1 else 0)
def divide(a,b):return a/b if b else None
def wilson(successes,n):
 if not n:return None
 z=1.959963984540054;p=successes/n;d=1+z*z/n;c=(p+z*z/(2*n))/d;h=z*math.sqrt(p*(1-p)/n+z*z/(4*n*n))/d
 return [max(0,c-h),min(1,c+h)]
def confusion(tp,tn,fp,fn):
 n=tp+tn+fp+fn
 return dict(TP=tp,TN=tn,FP=fp,FN=fn,n=n,accuracy=divide(tp+tn,n),precision=divide(tp,tp+fp),recall=divide(tp,tp+fn),f1=divide(2*tp,2*tp+fp+fn),falsePositiveRate=divide(fp,fp+tn),falseNegativeRate=divide(fn,fn+tp),accuracyWilson95=wilson(tp+tn,n),precisionWilson95=wilson(tp,tp+fp),recallWilson95=wilson(tp,tp+fn),falsePositiveWilson95=wilson(fp,fp+tn),falseNegativeWilson95=wilson(fn,fn+tp))
def evaluate_episodes(manifest,predictions):
 """Predictions need reviewed person IDs, not an invented tracker-to-person association."""
 if not manifest.get('identityMappingReviewed'):raise ValueError('Reviewed identity mapping required')
 episodes=manifest.get('episodes',[])
 if not episodes or not manifest.get('annotationApproved'):raise ValueError('Approved episode annotations required')
 if any(e['label'] not in ('NORMAL','DROWNING') or e['endSeconds']<=e['startSeconds'] for e in episodes):raise ValueError('Invalid episode intervals')
 unique={}
 for p in predictions:
  if p.get('injected'):raise ValueError('Injected observations cannot evaluate model accuracy')
  unique.setdefault((p['datasetId'],p['cameraId'],p['trackId'],p['episodeId']),p)
 # Reject overlapping annotations for the same person; otherwise a prediction could score twice.
 intervals={}
 for e in episodes:intervals.setdefault((e['datasetId'],e['personId']),[]).append((e['startSeconds'],e['endSeconds']))
 for values in intervals.values():
  ordered=sorted(values)
  if any(b[0]<a[1] for a,b in zip(ordered,ordered[1:])):raise ValueError('Overlapping person annotations')
 matched=set();tp=tn=fp=fn=duplicates=falseAlarms=0;conditions={};exposures={};missingCamera=False
 for e in episodes:
  matches=[(k,p) for k,p in unique.items() if k not in matched and p['datasetId']==e['datasetId'] and (not e.get('cameraId') or p['cameraId']==e['cameraId']) and p['personId']==e['personId'] and e['startSeconds']<=p['onsetSeconds']<e['endSeconds']]
  if e['label']=='DROWNING':
   tp+=bool(matches);fn+=not matches;duplicates+=max(0,len(matches)-1)
  else:
   fp+=bool(matches);tn+=not matches;falseAlarms+=len(matches)
   if e.get('cameraId'):exposures.setdefault((e['datasetId'],e['cameraId']),[]).append((e['startSeconds'],e['endSeconds']))
   else:missingCamera=True
  matched.update(k for k,_ in matches)
  item=conditions.setdefault(e.get('condition','unspecified'),dict(positiveEpisodes=0,detected=0))
  if e['label']=='DROWNING':item['positiveEpisodes']+=1;item['detected']+=bool(matches)
 # Predictions outside annotated exposure are unscored, not automatically FP.
 for v in conditions.values():v['detectionRate']=divide(v['detected'],v['positiveEpisodes']);v['wilson95']=wilson(v['detected'],v['positiveEpisodes'])
 # Camera-hours must be approved camera-level NORMAL exposure, not summed person-time.
 exposure=0
 for e in manifest.get('normalCameraExposure',[]):
  if e['endSeconds']<=e['startSeconds']:raise ValueError('Invalid normal camera exposure')
  exposures.setdefault((e['datasetId'],e['cameraId']),[]).append((e['startSeconds'],e['endSeconds']))
 if not manifest.get('normalCameraExposure'):cameraHours=None
 else:
  for key in {(x['datasetId'],x['cameraId']) for x in manifest['normalCameraExposure']}:
   times=sorted((x['startSeconds'],x['endSeconds']) for x in manifest['normalCameraExposure'] if (x['datasetId'],x['cameraId'])==key)
   lo,hi=times[0]
   for a,b in times[1:]:
    if a<=hi:hi=max(hi,b)
    else:exposure+=hi-lo;lo,hi=a,b
   exposure+=hi-lo
  cameraHours=exposure/3600
  # A false camera alarm is still false even if its person identity cannot be assigned.
  falseAlarms=sum(any(p['datasetId']==e['datasetId'] and p['cameraId']==e['cameraId'] and e['startSeconds']<=p['onsetSeconds']<e['endSeconds'] for e in manifest['normalCameraExposure']) for p in unique.values())
 return {**confusion(tp,tn,fp,fn),'duplicateEpisodes':duplicates,'unscoredPredictedEpisodes':len(unique)-len(matched),'normalCameraHours':cameraHours,'falseAlarmEpisodes':falseAlarms,'falseAlarmsPerCameraHour':divide(falseAlarms,cameraHours) if cameraHours else None,'conditions':conditions,'unit':'reviewed person episode'}
