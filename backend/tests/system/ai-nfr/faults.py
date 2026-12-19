"""Fault only an actual worker.py process directly owned by the supplied test host."""
import argparse,json,psutil,time
p=argparse.ArgumentParser();p.add_argument('--parent',type=int,required=True);p.add_argument('--mode',choices=['crash','hang'],required=True);a=p.parse_args()
parent=psutil.Process(a.parent)
assert parent.name().lower() in ('testhost.exe','dotnet.exe'), 'Expected an isolated .NET test host'
workers=[c for c in parent.children() if any(x.replace('\\','/').endswith('/backend/ai/worker.py') for x in c.cmdline())]
assert len(workers)==1, 'Fault injection requires exactly one directly owned real worker'
w=workers[0];assert w.ppid()==a.parent
start=time.monotonic()
if a.mode=='crash':w.kill();w.wait(timeout=10)
else:w.suspend() # Production timeout must dispose the hung child; never suspend a shared process.
print(json.dumps(dict(mode=a.mode,parentPid=a.parent,targetPid=w.pid,ownershipVerified=True,injectionSeconds=time.monotonic()-start)))
