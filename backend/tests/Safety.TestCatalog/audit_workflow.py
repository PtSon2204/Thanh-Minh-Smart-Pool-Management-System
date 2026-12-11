"""Current audit inputs, immutable baseline and source review packets.

This scanner exposes source evidence; classification decisions are supplied
explicitly in audit-decisions.json after reviewing each component and fixture.
"""
import collections
import hashlib
import json
import subprocess
import sys
from datetime import datetime, timezone
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
ART = ROOT / 'artifacts/safety-audit-2026-12-11'
OUT = HERE / 'audit'

def load(path):
    return json.loads(path.read_text(encoding='utf-8-sig'))

def save(path, value):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(value, ensure_ascii=False, indent=2)+'\n', encoding='utf-8')

def snapshot():
    ART.mkdir(parents=True, exist_ok=True)
    for name in ('catalog.json', 'baseline.json', 'scope-inventory.json', 'scenario-splits.json', 'acceptance-procedures.json'):
        target = ART / ('original-' + name)
        if not target.exists():
            target.write_bytes((HERE / name).read_bytes())
    source = load(ART / 'original-source.json')
    files = set(source['files'])
    cat = load(ART / 'original-catalog.json')
    files.update(c['file'] for c in cat['cases'])
    files.update(p.relative_to(ROOT).as_posix() for p in (ROOT / 'backend/tests/SmartPool.IntegrationTests/SafetyMonitoring/Browser').glob('*.mjs'))
    files.add('backend/tests/run-safety-tests.ps1')
    entries = []
    for file in sorted(files):
        data = (ROOT / file).read_bytes()
        target = ART / 'baseline-source' / file
        if not target.exists():
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(data)
        entries.append(dict(file=file, sha256=hashlib.sha256(data).hexdigest(), lines=len(data.splitlines())))
    identity = ART / 'baseline-identity.json'
    if not identity.exists():
        save(identity, dict(timestamp_utc=datetime.now(timezone.utc).isoformat(),
            commit=subprocess.check_output(['git', 'rev-parse', 'HEAD'], cwd=ROOT, text=True).strip(),
            status=subprocess.check_output(['git', 'status', '--porcelain'], cwd=ROOT, text=True),
            files=entries))
    print('Original cases:', len(cat['cases']), dict(collections.Counter(c['level'] for c in cat['cases'])))
    print('Original xUnit methods:', len(source['methods']), 'Source files:', len(files))
    for file in source['files']:
        methods = [m for m in source['methods'] if m['file'] == file]
        print(file, len(methods), 'methods')

def packet(index):
    source = load(ART / 'original-source.json')
    file = source['files'][index]
    print('FILE', index, file)
    print((ROOT / file).read_text(encoding='utf-8-sig'))

if __name__ == '__main__':
    if len(sys.argv) > 1 and sys.argv[1] == 'packet':
        packet(int(sys.argv[2]))
    else:
        snapshot()
