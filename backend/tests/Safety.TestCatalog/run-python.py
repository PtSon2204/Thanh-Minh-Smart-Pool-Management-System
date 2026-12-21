"""Execute real tracking tests; emit one result for each registered Python ID."""
import argparse, json, sys, unittest
from pathlib import Path
root=Path(__file__).resolve().parents[3]
parser=argparse.ArgumentParser();parser.add_argument('--case');parser.add_argument('--output',required=True)
args=parser.parse_args()
cases=[c for c in json.loads((Path(__file__).parent/'catalog.json').read_text(encoding='utf-8'))['cases'] if c['framework']=='unittest' and (not args.case or c['id']==args.case)]
if not cases:raise SystemExit('No registered Python case selected')
sys.path.insert(0,str(root/'backend/tests/ai/unit'))
import test_tracking
by_method={c['method']:c['id'] for c in cases};results=[]
class Result(unittest.TextTestResult):
    def addSuccess(self,test):super().addSuccess(test);results.append({'id':by_method[test._testMethodName],'status':'Passed'})
    def addFailure(self,test,err):super().addFailure(test,err);results.append({'id':by_method[test._testMethodName],'status':'Failed','error':self._exc_info_to_string(err,test)})
    def addError(self,test,err):super().addError(test,err);results.append({'id':by_method[test._testMethodName],'status':'Failed','error':self._exc_info_to_string(err,test)})
    def addSkip(self,test,reason):super().addSkip(test,reason);results.append({'id':by_method[test._testMethodName],'status':'Skipped','reason':reason})
suite=unittest.TestSuite(test_tracking.TrackingContinuityTests(c['method']) for c in cases)
result=unittest.TextTestRunner(stream=sys.stdout,verbosity=2,resultclass=Result).run(suite)
path=Path(args.output);path.parent.mkdir(parents=True,exist_ok=True);path.write_text(json.dumps(results,indent=2),encoding='utf-8')
sys.exit(0 if result.wasSuccessful() else 1)
