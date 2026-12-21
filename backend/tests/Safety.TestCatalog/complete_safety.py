"""Continuation baseline and review evidence for the requested defect fix."""
import hashlib
import json
import os
import shutil
import subprocess
from zipfile import ZipFile, ZIP_DEFLATED
from datetime import datetime, timezone
from audit_workflow import ROOT, HERE, ART, save

BASE=ART/'completion-baseline'
if not (BASE/'identity.json').exists():
    BASE.mkdir(exist_ok=True)
    paths=set()
    for folder in (HERE,ROOT/'backend/tests/SmartPool.UnitTests',ROOT/'backend/tests/SmartPool.IntegrationTests'):
        for directory, children, names in os.walk(folder):
            children[:]=[x for x in children if x not in ('bin','obj','TestResults','__pycache__','historical-reports')]
            paths.update(__import__('pathlib').Path(directory)/name for name in names)
    paths.update((ROOT/'outputs/safety-audit-2026-12-11').glob('*'))
    paths.update([ROOT/'backend/src/SmartPool.Application/Features/SafetyMonitoring/AlertExpiryTracker.cs',
        ROOT/'backend/src/SmartPool.Infrastructure/SafetyMonitoring/AlertExpiryWorker.cs'])
    with ZipFile(BASE/'source-and-reports.zip','w',ZIP_DEFLATED) as archive:
        for file in paths: archive.write(file,file.relative_to(ROOT).as_posix())
    save(BASE/'identity.json',dict(captured_utc=datetime.now(timezone.utc).isoformat(),commit=subprocess.check_output(['git','rev-parse','HEAD'],cwd=ROOT,text=True).strip(),
        original_boundary=676,continuation_boundary=687,files=[dict(path=p.relative_to(ROOT).as_posix(),sha256=hashlib.sha256(p.read_bytes()).hexdigest()) for p in sorted(paths)]))
print('Preserved continuation baseline:',BASE)
