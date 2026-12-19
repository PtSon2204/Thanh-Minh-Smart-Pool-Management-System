"""Redact URL userinfo from shared text, retaining content-addressed original evidence locally."""
import hashlib,json,re
from pathlib import Path
ROOT=Path(__file__).resolve().parents[4]
USERINFO=re.compile(r'(rtsps?://)[^/\s\\\"]+@',re.I)
def redact_exports(out):
 out=Path(out);private=ROOT/'artifacts/ai-nfr-private-originals';records=[]
 index=out/'redaction-log.json'
 if index.exists():records=json.loads(index.read_text(encoding='utf-8'))
 for p in out.rglob('*'):
  if not p.is_file() or p.suffix not in ('.json','.csv','.md','.log','.trx','.jsonl'):continue
  raw=p.read_bytes()
  try:text=raw.decode('utf-8-sig')
  except UnicodeDecodeError:continue
  redacted,count=USERINFO.subn(r'\1[userinfo-redacted]@',text)
  if not count:continue
  digest=hashlib.sha256(raw).hexdigest();private.mkdir(parents=True,exist_ok=True);original=private/(digest+p.suffix)
  if not original.exists():original.write_bytes(raw)
  p.write_text(redacted,encoding='utf-8')
  records.append(dict(sharedFile=p.relative_to(out).as_posix(),originalSha256=digest,sharedSha256=hashlib.sha256(p.read_bytes()).hexdigest(),originalFile=original.relative_to(ROOT).as_posix(),redactedFields=count,rule='RTSP URL userinfo only; test outcomes, durations and measurements unchanged. Includes negative-validator fixture URLs.'))
 index.write_text(json.dumps(records,indent=2),encoding='utf-8')
