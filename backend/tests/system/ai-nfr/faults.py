"""Fault only an actual worker.py process directly owned by the supplied test host."""
import argparse,json,psutil,time
p=argparse.ArgumentParser();p.add_argument('--parent',type=int,required=True);p.add_argument('--mode',choices=['inspect','crash','hang'],required=True);a=p.parse_args()
parent=psutil.Process(a.parent)
assert parent.name().lower() in ('testhost.exe','dotnet.exe','testhost','dotnet'), 'Expected an isolated .NET test host'
workers=[c for c in parent.children() if any(x.replace('\\','/').endswith('/backend/ai/worker.py') for x in c.cmdline())]
assert len(workers)==1, 'Fault injection requires exactly one directly owned real worker'
w=workers[0];assert w.ppid()==a.parent
start=time.monotonic()
# Windows virtualenv can delegate from its launcher to an interpreter child.
# Both belong to this logical worker; unrelated Python processes are excluded.
tree=[w]+w.children(recursive=True)
process_ids=[process.pid for process in tree]
if a.mode=='crash':
    for process in reversed(tree):
        try:process.kill()
        except psutil.NoSuchProcess:pass
    _,alive=psutil.wait_procs(tree,timeout=10)
    assert not alive, 'The entire owned inference worker must exit'
elif a.mode=='hang':
    for process in reversed(tree):
        process.suspend() # Timeout must dispose the actual interpreter as well as its launcher.
print(json.dumps(dict(mode=a.mode,parentPid=a.parent,targetPid=w.pid,processIds=process_ids,ownershipVerified=True,injectionSeconds=time.monotonic()-start)))
