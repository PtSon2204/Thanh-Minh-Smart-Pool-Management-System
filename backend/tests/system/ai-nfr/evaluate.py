"""Score reviewed episode observations; never infer labels from a filename or prediction."""
import argparse,json
from pathlib import Path
from metrics import evaluate_episodes
p=argparse.ArgumentParser(description=__doc__);p.add_argument('--manifest',type=Path,required=True);p.add_argument('--predictions',type=Path,required=True);p.add_argument('--output',type=Path,required=True);a=p.parse_args()
manifest=json.loads(a.manifest.read_text(encoding='utf-8'));predictions=json.loads(a.predictions.read_text(encoding='utf-8'))
result=evaluate_episodes(manifest,predictions)
result['acceptance']='Not Evaluated: calculation does not approve proposed acceptance targets'
result['evidenceLevel']='Determined by the prediction provenance; this evaluator is not an integrated pipeline adapter'
a.output.parent.mkdir(parents=True,exist_ok=True);a.output.write_text(json.dumps(result,indent=2),encoding='utf-8')
print(json.dumps(result,indent=2))
