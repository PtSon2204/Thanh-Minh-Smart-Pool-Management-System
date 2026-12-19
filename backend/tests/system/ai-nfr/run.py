"""Own all simulator/test children; collect real evidence; report missing prerequisites explicitly."""
import argparse,csv,datetime,hashlib,json,os,re,shutil,socket,subprocess,sys,time,traceback
from pathlib import Path
import psutil
from investigate import ROOT,investigate
sys.path.insert(0, str(Path(__file__).resolve().parents[2] / 'component/ai-nfr'))
from benchmark import benchmark

def write(p,obj):Path(p).write_text(json.dumps(obj,indent=2),encoding='utf-8')
def test_environment(out):
 env=dict(os.environ)
 # The local test secret stays in the child environment, never in reports/arguments.
 p=ROOT/'.env.safety-tests.local'
 if p.exists():
  for line in p.read_text(encoding='utf-8-sig').splitlines():
   m=re.match(r'\s*(\w+)\s*=\s*(.*?)\s*$',line)
   if m and m[1] in ('ConnectionStrings__DefaultConnection','SMARTPOOL_TEST_ENV_PATH'):env[m[1]]=m[2].strip("\"'")
 env.update(SMARTPOOL_SAFETY_TEST_PYTHON=sys.executable,SMARTPOOL_CAMERA_TEST_FFMPEG=shutil.which('ffmpeg') or '',SMARTPOOL_SAFETY_TEST_FFPROBE=shutil.which('ffprobe') or '',SMARTPOOL_SAFETY_TEST_FONT='C:/Windows/Fonts/arial.ttf',SMARTPOOL_AI_NFR_OUTPUT=str(out),SMARTPOOL_CAMERA_TEST_WEBRTC_PORT_START='52000',SMARTPOOL_CAMERA_TEST_WEBRTC_PORT_END='52127',YOLO_AUTOINSTALL='false',ASPNETCORE_ENVIRONMENT='Testing')
 return env
def sample_resources(start):
 records=[]
 for p in [psutil.Process()]+psutil.Process().children(recursive=True):
  try:
   cmd=' '.join(p.cmdline()).replace('\\','/');name=p.name().lower()
   role='ai_worker' if '/backend/ai/worker.py' in cmd else 'decoder_or_publisher' if 'ffmpeg' in name else 'test_host' if name in ('testhost.exe','dotnet.exe') else 'browser' if 'chrome' in name else 'harness_or_simulator'
   cpu=p.cpu_times();records.append(dict(pid=p.pid,role=role,rssBytes=p.memory_info().rss,cpuSeconds=cpu.user+cpu.system,threads=p.num_threads(),connections=len(p.net_connections(kind='inet'))))
  except (psutil.Error,OSError):continue
 return dict(monotonicSeconds=time.monotonic()-start,utc=datetime.datetime.now(datetime.timezone.utc).isoformat(),processes=records,hostCpuPercent=psutil.cpu_percent(),hostRamUsedBytes=psutil.virtual_memory().used)
def safe_run(args,out,name,env,timeout=300):
 start=time.monotonic()
 with Path(out,name+'.log').open('w',encoding='utf-8') as log:
  process=subprocess.Popen(args,cwd=ROOT,env=env,stdout=log,stderr=subprocess.STDOUT)
  try:process.wait(timeout=timeout);return dict(name=name,exitCode=process.returncode,durationSeconds=time.monotonic()-start,log=name+'.log')
  except subprocess.TimeoutExpired:
   for child in reversed(psutil.Process(process.pid).children(recursive=True)):
    try:child.kill()
    except psutil.Error:pass
   process.kill();process.wait(timeout=10)
   return dict(name=name,exitCode=None,durationSeconds=time.monotonic()-start,error='watchdog timeout',log=name+'.log')
def main():
 p=argparse.ArgumentParser(description=__doc__);p.add_argument('--profile',choices=['smoke','stability','8h','24h'],default='smoke');p.add_argument('--output',type=Path);p.add_argument('--loads',default='1,2,4,8');p.add_argument('--case',action='append',default=[]);p.add_argument('--scenario',type=int,choices=range(1,7));p.add_argument('--model-only',action='store_true');p.add_argument('--report-only',action='store_true');p.add_argument('--reuse-regressions',action='store_true',help='Reuse explicitly preserved regression TRX, recorded with original timestamps; rerun only changed pipeline adapter');p.add_argument('--inherit-run',type=Path,help='Explicitly consolidate unaffected load-1/recovery evidence from an archived same-source run');p.add_argument('--dataset-manifest',type=Path);p.add_argument('--adapter',choices=['pipeline','lifecycle','both'],default='both');a=p.parse_args()
 stamp=datetime.datetime.now(datetime.timezone.utc).strftime('%Y%m%dT%H%M%SZ');out=(a.output or ROOT/'outputs/ai-nfr-testing'/stamp).resolve()
 assert out.is_relative_to(ROOT/'outputs'),'Outputs must stay under repository outputs/'
 out.mkdir(parents=True,exist_ok=True)
 if a.report_only:
  from report import generate;generate(out);return
 cfg=json.loads(Path(__file__).with_name('config.json').read_text());env,manifest=investigate(out)
 if a.dataset_manifest:
  manifest=json.loads(a.dataset_manifest.read_text());write(out/'ai-nfr-dataset-manifest.json',manifest)
 write(out/'thresholds-and-protocol.json',cfg)
 invocation=dict(profile=a.profile,loads=list(map(int,a.loads.split(','))),selectedCases=a.case,selectedScenario=a.scenario,startedUtc=datetime.datetime.now(datetime.timezone.utc).isoformat(),commands=[],errors=[],enduranceRequestedSeconds=cfg['profiles'][a.profile],modelOnly=a.model_only,regressionsReused=a.reuse_regressions,inheritedRun=str(a.inherit_run.resolve()) if a.inherit_run else None,adapter=a.adapter)
 write(out/'invocation.json',invocation);print('OUTPUT '+str(out),flush=True)
 envChild=test_environment(out);owned=[];resources=[];start=time.monotonic()
 try:
  try:benchmark(out,manifest,cfg['randomSeed']);print('Actual worker benchmark completed',flush=True)
  except Exception as error:invocation['errors'].append(dict(stage='component benchmark',error=type(error).__name__,message=str(error)));write(out/'component-error.json',dict(error=str(error)))
  if not a.model_only:
   build=safe_run(['dotnet','build','backend/tests/SmartPool.IntegrationTests/SmartPool.IntegrationTests.csproj','--no-restore','--verbosity','quiet'],out,'build',envChild,180);invocation['commands'].append(build)
   if build['exitCode']!=0:raise RuntimeError('Integration test project build failed; see build.log')
   binary=ROOT/'tools/camera-simulator/bin/mediamtx.exe';assert binary.is_file(),'Local MediaMTX binary missing'
   with socket.socket() as sock:sock.bind(('127.0.0.1',0));port=sock.getsockname()[1]
   config=(ROOT/'tools/camera-simulator/mediamtx.yml').read_text(encoding='utf-8');config=re.sub(r'rtspAddress:.*',f'rtspAddress: 127.0.0.1:{port}',config);config+='\nplayback: no\nmoq: no\n';Path(out,'mediamtx.yml').write_text(config,encoding='utf-8')
   mediaLog=Path(out,'mediamtx.log').open('w',encoding='utf-8');media=subprocess.Popen([str(binary),str(out/'mediamtx.yml')],cwd=ROOT,stdout=mediaLog,stderr=subprocess.STDOUT);owned.append(media)
   for _ in range(100):
    with socket.socket() as sock:
     if sock.connect_ex(('127.0.0.1',port))==0:break
    if media.poll() is not None:raise RuntimeError('Owned MediaMTX exited')
    time.sleep(.05)
   envChild.update(SMARTPOOL_AI_NFR_RTSP_BASE=f'rtsp://127.0.0.1:{port}/',SMARTPOOL_AI_NFR_LOADS=a.loads if a.profile=='smoke' else '1',SMARTPOOL_AI_NFR_SECONDS=str(cfg['profiles'][a.profile]))
   for name in ('simulator-request.json','simulator-ready.json','simulator-control.json','simulator-control-result.json'):
    Path(out,name).unlink(missing_ok=True)
   filter='AiNfr=true' if a.adapter=='both' else 'FullyQualifiedName~AiNfr_BackendLifecycle' if a.adapter=='lifecycle' else 'FullyQualifiedName~AiNfr_ActualLivePipeline'
   args=['dotnet','test','backend/tests/SmartPool.IntegrationTests/SmartPool.IntegrationTests.csproj','--no-build','--no-restore','--filter',filter,'--logger','trx;LogFileName='+('ai-nfr-lifecycle.trx' if a.adapter=='lifecycle' else 'ai-nfr-pipeline.trx'),'--results-directory',str(out),'--verbosity','quiet']
   runLogName='lifecycle.log' if a.adapter=='lifecycle' else 'pipeline.log'
   resourceName='lifecycle-resource-samples.json' if a.adapter=='lifecycle' else 'resource-samples.json'
   log=Path(out,runLogName).open('w',encoding='utf-8');test=subprocess.Popen(args,cwd=ROOT,env=envChild,stdout=log,stderr=subprocess.STDOUT);owned.append(test)
   publishers={};publisherArgs={};handledControl=None;lastSample=0;testStart=time.monotonic();deadline=testStart+max(600,cfg['profiles'][a.profile]+300)
   while test.poll() is None:
    req=out/'simulator-request.json'
    if req.exists():
     try:requested=json.loads(req.read_text())['count']
     except (ValueError,OSError):requested=0
     if requested and requested!=len(publishers):
      for i in range(1,requested+1):
       if i in publishers:continue
       video=ROOT/manifest['videos'][(i-1)%len(manifest['videos'])]['videoPath'];plog=Path(out,f'publisher-{i}.log').open('w',encoding='utf-8')
       argsF=[envChild['SMARTPOOL_CAMERA_TEST_FFMPEG'],'-hide_banner','-loglevel','error','-re','-stream_loop','-1','-i',str(video),'-an','-vf',f'scale={cfg["publishWidth"]}:{cfg["publishHeight"]},fps={cfg["publishFps"]}','-c:v','libx264','-profile:v','baseline','-pix_fmt','yuv420p','-preset','ultrafast','-tune','zerolatency','-threads','2','-g',str(cfg['publishFps']),'-bf','0','-f','rtsp','-rtsp_transport','tcp',f'rtsp://127.0.0.1:{port}/nfr{i}']
       pub=subprocess.Popen(argsF,cwd=ROOT,stdout=plog,stderr=subprocess.STDOUT);owned.append(pub);publishers[i]=pub;publisherArgs[i]=argsF
      time.sleep(1)
      if any(x.poll() is not None for x in publishers.values()):raise RuntimeError('Owned simulator publisher exited; inspect publisher logs')
      tmp=out/'simulator-ready.tmp';write(tmp,dict(count=len(publishers)));tmp.replace(out/'simulator-ready.json')
    controlFile=out/'simulator-control.json'
    if controlFile.exists():
     try:control=json.loads(controlFile.read_text())
     except (OSError,ValueError):control={}
     if control.get('requestId') and control['requestId']!=handledControl:
      i=control['camera'];assert i in publishers
      if control['action'] in ('stop','restart_fps') and publishers[i].poll() is None:
       # Chocolatey FFmpeg is a shim. Terminating only the shim leaves its owned encoder alive.
       parent=psutil.Process(publishers[i].pid)
       for child in reversed(parent.children(recursive=True)):
        try:child.terminate();child.wait(timeout=5)
        except psutil.NoSuchProcess:pass
       if publishers[i].poll() is None:publishers[i].terminate();publishers[i].wait(timeout=10)
      if control['action'] in ('start','restart_fps'):
       argsF=list(publisherArgs[i])
       if control['action']=='restart_fps':
        assert control['fps'] in (5,15,25);argsF[argsF.index('-vf')+1]=f'scale={cfg["publishWidth"]}:{cfg["publishHeight"]},fps={control["fps"]}'
       plog=Path(out,f'publisher-{i}-faults.log').open('a',encoding='utf-8');publishers[i]=subprocess.Popen(argsF,cwd=ROOT,stdout=plog,stderr=subprocess.STDOUT);owned.append(publishers[i]);publisherArgs[i]=argsF
      handledControl=control['requestId'];tmp=out/'simulator-control-result.tmp';write(tmp,dict(requestId=handledControl,success=True,ownedPublisher=True));tmp.replace(out/'simulator-control-result.json')
    if time.monotonic()-lastSample>=(1 if a.profile=='smoke' else 10):
     sample=sample_resources(start);resources.append(sample);lastSample=time.monotonic()
     if a.profile=='smoke':write(out/resourceName,resources)
     else:
      with Path(out,'endurance-resource-samples.jsonl').open('a',encoding='utf-8') as journal:journal.write(json.dumps(sample)+'\n')
    if time.monotonic()>deadline:raise TimeoutError('Pipeline execution watchdog expired; endurance not complete')
    time.sleep(.2)
   invocation['commands'].append(dict(name='application_lifecycle' if a.adapter=='lifecycle' else 'integrated_pipeline',exitCode=test.returncode,durationSeconds=time.monotonic()-testStart,log=runLogName))
   log.close();print('Integrated pipeline exit '+str(test.returncode),flush=True)
   # Existing regressions retain their own classifications, not counted as 42 new System Tests.
   if not a.reuse_regressions:
    invocation['commands'].append(safe_run(['dotnet','test','backend/tests/SmartPool.UnitTests/SmartPool.UnitTests.csproj','--no-restore','--filter','SafetyScope=true','--logger','trx;LogFileName=unit-regression.trx','--results-directory',str(out),'--collect:XPlat Code Coverage','--settings','backend/tests/system/ai-nfr/coverage.runsettings','--verbosity','quiet'],out,'unit-regression',envChild,240))
    regression='FullyQualifiedName~SafetySystem_EngineEscalation|FullyQualifiedName~DurableSnapshot_SurvivesHostRestart_AndReplay|FullyQualifiedName~SignalR_OperatorGroups|FullyQualifiedName~LiveSourceSessionChange_DiscardsInflightResult'
    invocation['commands'].append(safe_run(['dotnet','test','backend/tests/SmartPool.IntegrationTests/SmartPool.IntegrationTests.csproj','--no-build','--no-restore','--filter',regression,'--logger','trx;LogFileName=integration-regression.trx','--results-directory',str(out),'--verbosity','quiet'],out,'integration-regression',envChild,240))
   else:assert Path(out,'unit-regression.trx').exists() and Path(out,'integration-regression.trx').exists(),'No preserved regression evidence to reuse'
 except Exception as error:
  invocation['errors'].append(dict(stage='runner',type=type(error).__name__,message=str(error)));print(type(error).__name__+': '+str(error),flush=True)
 finally:
  # Ownership is retained through Popen objects; never enumerate-and-kill by process name.
  for process in reversed(owned):
   if process.poll() is None:
    try:
     parent=psutil.Process(process.pid);children=parent.children(recursive=True)
     for child in reversed(children):
      try:child.kill()
      except psutil.Error:pass
     process.kill();process.wait(timeout=15)
    except (psutil.Error,subprocess.TimeoutExpired):pass
  invocation['completedUtc']=datetime.datetime.now(datetime.timezone.utc).isoformat();invocation['actualRunnerDurationSeconds']=time.monotonic()-start;write(out/'invocation.json',invocation);write(out/('lifecycle-resource-samples.json' if a.adapter=='lifecycle' else 'resource-samples.json'),resources)
 from report import generate;generate(out)
 print('REPORTS '+str(out),flush=True)
if __name__=='__main__':main()
