"""Package reviewed source and actual evidence without runtime binaries or credentials."""
import csv
import hashlib
import io
import json
import subprocess
from datetime import datetime, timezone
from zipfile import ZipFile, ZIP_DEFLATED
from audit_workflow import ART, HERE, ROOT, load, save

out=ROOT/'outputs/safety-audit-2026-12-11'
audit=load(HERE/'audit/audit-matrix.json')
fields=['existing_id','existing_level','source_file','method','row','actual_object','actual_inputs',
    'real_dependencies_and_doubles','actual_assertions','primary_use_case','secondary_use_cases',
    'proposed_level','decision','reason','missing_assertions_or_coverage','replacement_ids']
def csv_write(path, rows, fields):
    with path.open('w',encoding='utf-8-sig',newline='') as stream:
        writer=csv.DictWriter(stream,fieldnames=fields,extrasaction='ignore');writer.writeheader()
        for row in rows:
            writer.writerow({key:json.dumps(value,ensure_ascii=False) if isinstance(value,(list,dict)) else value for key,value in row.items()})
csv_write(HERE/'audit/audit-matrix.csv',audit,fields)
criteria=load(HERE/'audit/requirements-coverage-matrix.json')
csv_write(HERE/'audit/requirements-coverage-matrix.csv',criteria,list(criteria[0]))
summary=load(HERE/'audit/current-execution.json')
identity=dict(generated_utc=datetime.now(timezone.utc).isoformat(),commit=subprocess.check_output(['git','rev-parse','HEAD'],cwd=ROOT,text=True).strip(),
    branch=subprocess.check_output(['git','branch','--show-current'],cwd=ROOT,text=True).strip(),
    note='Working tree contains the audit changes. Per-run manifests identify the exact tested sources; this final manifest hashes the delivered source and evidence. No production fix applied.',
    summary=summary)
save(HERE/'audit/delivery-identity.json',identity)
documentation=f'''# Safety Monitoring audit delivery

676 original executable cases retained; 687 continuation baseline cases preserved; {summary['current_cases']} current cases.
Current actual outcomes by level: {json.dumps(summary['counts'])}.

Read backend/tests/Safety.TestCatalog/README.md and reports/REFACTOR_SUMMARY.md first.
The audit/ directory contains the complete per-case matrix (JSON and CSV), old-to-new IDs,
41-criterion requirements coverage matrix, assertion changes, all 17 original acceptance reviews,
production defect SAFETY-EXP-001, environment and requirement blockers.

SAFETY-EXP-001 is fixed by a separate AlertExpiryTracker patch. The original unchanged expectation
was reproduced failing before the fix and passed afterward. The accepted-observation watermark
rejects older/equal timestamp replays; only valid matching risk renews fallback.
Three remote Cloudinary cases and one unavailable legacy harness remain conditional external tests.
Two strict real-model scenarios require unavailable labelled video manifests; no pass is inferred.

artifacts/safety-audit-2026-12-11 contains immutable baseline sources, actual run manifests,
TRX/Node/Python output, browser logs/screenshots and separate native model observations.
Latest actual attempts determine the current result; earlier failures are retained.
Real-model measurements and branch execution statuses are recorded independently; a smoke pass
does not prove a WARNING/CRITICAL or popup branch ran. Controlled-detection business journeys
disclose their boundary. Strict real-model scenarios fail if required outcomes are absent.

SC-64 through SC-68 are proposed identifiers. Official SRS identity, approved performance SLOs,
dedicated Cloudinary credentials and human UAT sign-off remain unavailable.
All five scenarios have automated System and Acceptance coverage with detailed partial-scope gaps.
Automated acceptance does not constitute human approval.

The four Excel reports are supplied separately. Each has seven sheets; readable specifications,
Theory guard selection, helper tolerances, exact code, source mapping and execution evidence
are separated. Counts/results reconcile against catalog/evidence; formulas exclude section bands.
Run instructions and capability-aware single-case/level/retry selection are in README.md.
No runtime binaries, databases, operational .env files, model weights or videos are packaged.
Exact model/video identifiers and SHA256 hashes are recorded in audit/test-assets.json.

SHA256SUMS.json records every packaged file. Tested identities are in each run-manifest.json;
delivery-identity.json identifies the final commit plus working-tree source snapshot.
'''
files=set()
for directory in (HERE/'audit',HERE/'reports',ART):
    files.update(p for p in directory.rglob('*') if p.is_file() and '__pycache__' not in p.parts
        and ART/'completion-baseline/files' not in p.parents)
files.update(ROOT/item['file'] for item in load(HERE/'scope-inventory.json'))
files.update(p for p in HERE.iterdir() if p.is_file() and p.suffix in ('.cs','.py','.mjs','.json','.md','.csproj','.targets'))
files.add(ROOT/'backend/tests/run-safety-tests.ps1')
checks=[]
target=out/'SmartPool_Safety_Audit_Evidence.zip'
with ZipFile(target,'w',ZIP_DEFLATED,compresslevel=6) as archive:
    archive.writestr('DELIVERY.md',documentation)
    for file in sorted(files):
        relative=file.relative_to(ROOT).as_posix()
        content=file.read_bytes()
        checks.append(dict(file=relative,bytes=len(content),sha256=hashlib.sha256(content).hexdigest()))
        archive.writestr(relative,content)
    archive.writestr('SHA256SUMS.json',json.dumps(checks,indent=2))
with ZipFile(target) as archive:
    assert archive.testzip() is None
    for item in checks:
        assert hashlib.sha256(archive.read(item['file'])).hexdigest()==item['sha256']
save(out/'delivery-verification.json',dict(archive=target.name,files=len(checks),bytes=target.stat().st_size,
    sha256=hashlib.sha256(target.read_bytes()).hexdigest(),case_count=len(audit),original_count=sum(a['existing_level']!='New' for a in audit),
    outcomes=summary['counts'],checksums_verified=True))
print(target, len(checks), 'verified files;', target.stat().st_size, 'bytes')
