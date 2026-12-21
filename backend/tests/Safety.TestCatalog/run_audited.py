"""Catalog-driven, cross-project runner. Never infer a level from a project or native dependency."""
import argparse
import hashlib
import json
import os
import re
import shutil
import socket
import subprocess
import sys
import xml.etree.ElementTree as ET
from datetime import datetime, timezone
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
LEVELS = ('Unit', 'Integration', 'System', 'Acceptance')
NS = {'t': 'http://microsoft.com/schemas/VisualStudio/TeamTest/2010'}

def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--level', choices=('All',)+LEVELS, default='All')
    parser.add_argument('--case-id')
    parser.add_argument('--retry-from-trx')
    parser.add_argument('--round', type=int, choices=(1, 2, 3), default=1)
    parser.add_argument('--list-tests', action='store_true')
    args = parser.parse_args()
    cases = json.loads((HERE/'catalog.json').read_text(encoding='utf-8'))['cases']
    selected = [c for c in cases if args.level == 'All' or c['level'] == args.level]
    if args.case_id and args.retry_from_trx:
        parser.error('Choose CaseId or RetryFromTrx, not both.')
    if args.case_id:
        selected = [c for c in selected if c['id'] == args.case_id]
        if len(selected) != 1:
            parser.error('CaseId must identify exactly one case in the selected level.')
    if args.retry_from_trx:
        failed = ET.parse(args.retry_from_trx).findall('.//t:UnitTestResult[@outcome="Failed"]', NS)
        selected = [c for c in selected if any(matches(c['id'], row.get('testName', '')) for row in failed)]
        if not selected:
            parser.error('No failed cases in the supplied TRX match the selected level.')
        if len(selected) != len(failed):
            parser.error('Each failed TRX row must map to one catalog case.')
    stamp = datetime.now(timezone.utc).strftime('%Y%m%dT%H%M%S%fZ')
    output = ROOT/f'artifacts/safety-audit-2026-12-11/round-{args.round}'/stamp
    output.mkdir(parents=True)
    env = os.environ.copy()
    # Native setup is capability-driven and runs BEFORE Integration as well.
    capabilities = {d for c in selected for d in c.get('capabilities', [])}
    if 'native' in capabilities:
        for variable, executable in (
            ('SMARTPOOL_SAFETY_TEST_PYTHON', 'python'), ('SMARTPOOL_CAMERA_TEST_FFMPEG', 'ffmpeg'),
            ('SMARTPOOL_SAFETY_TEST_FFPROBE', 'ffprobe')):
            env.setdefault(variable, shutil.which(executable) or '')
        env.setdefault('SMARTPOOL_SAFETY_TEST_FONT', 'C:/Windows/Fonts/arial.ttf')
    if 'webrtc' in capabilities and not env.get('SMARTPOOL_CAMERA_TEST_WEBRTC_PORT_START'):
        for start in (55000, 56000, 57000, 58000):
            sockets = []
            try:
                for port in range(start, start+128):
                    sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
                    sockets.append(sock)
                    sock.setsockopt(socket.SOL_SOCKET, socket.SO_EXCLUSIVEADDRUSE, 1) if os.name == 'nt' else None
                    sock.bind(('127.0.0.1', port))
                env['SMARTPOOL_CAMERA_TEST_WEBRTC_PORT_START'] = str(start)
                env['SMARTPOOL_CAMERA_TEST_WEBRTC_PORT_END'] = str(start+127)
                break
            except OSError:
                pass
            finally:
                for sock in sockets:
                    sock.close()
    if 'browser' in capabilities:
        env['SMARTPOOL_SAFETY_REPORT_BROWSER'] = '1'
        env['SMARTPOOL_SAFETY_REPORT_ARTIFACTS'] = str(output/'browser')
    env['SMARTPOOL_AUDIT_RUN'] = str(output)
    manifest = dict(started_utc=datetime.now(timezone.utc).isoformat(), round=args.round,
        commit=subprocess.check_output(['git', 'rev-parse', 'HEAD'], cwd=ROOT, text=True).strip(),
        catalog_sha256=hashlib.sha256((HERE/'catalog.json').read_bytes()).hexdigest(),
        selected_ids=[c['id'] for c in selected], capabilities=sorted(capabilities), attempts=[],
        environment={k: env[k] for k in env if k.startswith('SMARTPOOL_') and not re.search('SECRET|KEY|TOKEN|PASSWORD', k)},
        list_only=args.list_tests)
    fingerprint = hashlib.sha256()
    source_hashes = []
    for directory in ('backend/src', 'backend/tests', 'backend/ai', 'frontend/thanh-minh-smart-pool/src', 'frontend/thanh-minh-smart-pool/tests'):
        for parent, directories, files in os.walk(ROOT/directory):
            directories[:] = sorted(d for d in directories if d not in ('bin', 'obj', 'node_modules', 'App_Data', '__pycache__'))
            for filename in sorted(files):
                path = Path(parent)/filename
                if path.suffix not in ('.cs', '.py', '.js', '.jsx', '.mjs', '.csproj', '.json', '.ps1'):
                    continue
                relative = path.relative_to(ROOT).as_posix()
                digest = hashlib.sha256(path.read_bytes()).hexdigest()
                source_hashes.append(dict(file=relative, sha256=digest))
                fingerprint.update((relative+':'+digest+'\n').encode())
    manifest['working_tree_sha256'] = fingerprint.hexdigest()
    executable = hashlib.sha256()
    for item in source_hashes:
        if '/Safety.TestCatalog/' in item['file'] and not item['file'].endswith('/run_audited.py'):
            continue
        if '/reports/' in item['file'] or '/TestResults/' in item['file']:
            continue
        executable.update((item['file']+':'+item['sha256']+'\n').encode())
    manifest['executable_source_sha256'] = executable.hexdigest()
    manifest['snapshot_note'] = 'Executable/production snapshot excludes catalog/report authoring outputs. Complete working-tree source hashes remain separately recorded.'
    manifest['source_hashes_file'] = (output/'source-hashes.json').relative_to(ROOT).as_posix()
    (output/'source-hashes.json').write_text(json.dumps(source_hashes, indent=2), encoding='utf-8')
    manifest['versions'] = {'python': sys.version}
    for label, command in [('node', ['node', '--version']), ('dotnet', ['dotnet', '--list-sdks'])]:
        manifest['versions'][label] = subprocess.check_output(command, cwd=ROOT, text=True).strip()
    failures = []

    def execute(command, log, cwd=ROOT):
        print('Running:', Path(command[0]).name, log.stem, 'Evidence:', log, flush=True)
        with log.open('w', encoding='utf-8') as stream:
            result = subprocess.run(list(map(str, command)), cwd=cwd, env=env, stdout=stream, stderr=subprocess.STDOUT)
        manifest['attempts'].append(dict(command=list(map(str, command)), log=log.relative_to(ROOT).as_posix(), exit_code=result.returncode))
        if result.returncode:
            failures.append(log.name)
            print(log.read_text(encoding='utf-8', errors='replace')[-3500:], flush=True)
        return result.returncode

    for level in LEVELS:
        rows = [c for c in selected if c['level'] == level]
        for project in sorted({project_for(c) for c in rows if c['framework'] == 'xunit'}):
            group = [c for c in rows if c['framework'] == 'xunit' and project_for(c) == project]
            # Normal level execution uses traits; individual/retry selection uses exact IDs.
            filter_value = 'SafetyScope=true&TestLevel='+level
            if args.case_id or args.retry_from_trx:
                filter_value = '|'.join(('DisplayName~'+c['id']) if c['args'] else ('TestCaseId='+c['id']) for c in group)
            name = level.lower()+'-'+Path(project).parent.name
            command = ['dotnet', 'test', project, '--no-restore', '-p:BaseOutputPath=bin/safety-audit/'+stamp+'/',
                '-p:CustomAfterMicrosoftCommonTargets='+str(HERE/'test-output-exclusions.targets'), '--filter', filter_value]
            if args.list_tests:
                command += ['--list-tests', '--verbosity', 'quiet']
            else:
                command += ['--logger', f'trx;LogFileName={name}.trx', '--results-directory', str(output), '--verbosity', 'minimal']
            execute(command, output/(name+('-list.txt' if args.list_tests else '.log')))
            if not args.list_tests:
                trx = output/(name+'.trx')
                actual = ET.parse(trx).findall('.//t:UnitTestResult', NS) if trx.exists() else []
                if len(actual) != len(group) or any(sum(matches(c['id'], r.get('testName', '')) for r in actual) != 1 for c in group):
                    failures.append(name+': discovery/result mismatch')
        node_rows = [c for c in rows if c['framework'] == 'node']
        if node_rows:
            if args.list_tests:
                (output/(level.lower()+'-node-list.txt')).write_text('\n'.join(c['id']+' '+c['method'] for c in node_rows), encoding='utf-8')
            else:
                pattern = r'^\[(?:'+'|'.join(re.escape(c['id']) for c in node_rows)+r')\]'
                command = ['node', '--test', '--test-name-pattern', pattern,
                    '--test-reporter='+(HERE/'node-reporter.mjs').as_uri()]+[str(ROOT/f) for f in sorted({c['file'] for c in node_rows})]
                execute(command, output/(level.lower()+'-node.jsonl'), ROOT/'frontend/thanh-minh-smart-pool')
                node_results = []
                for line in (output/(level.lower()+'-node.jsonl')).read_text(encoding='utf-8', errors='replace').splitlines():
                    try:
                        row = json.loads(line)
                        if isinstance(row, dict) and 'name' in row:
                            node_results.append(row)
                    except ValueError:
                        continue
                if any(sum(matches(c['id'], r['name']) for r in node_results) != 1 for c in node_rows):
                    failures.append(level+': Node exact case/result mismatch')
        python_rows = [c for c in rows if c['framework'] == 'unittest']
        if python_rows:
            if args.list_tests:
                (output/(level.lower()+'-python-list.txt')).write_text('\n'.join(c['id']+' '+c['method'] for c in python_rows), encoding='utf-8')
            else:
                command = [sys.executable, str(HERE/'run-python.py'), '--output', str(output/'python.json')]
                if args.case_id:
                    command += ['--case', args.case_id]
                execute(command, output/'python.log')
                result_file = output/'python.json'
                python_results = json.loads(result_file.read_text(encoding='utf-8')) if result_file.exists() else []
                if sorted(r['id'] for r in python_results) != sorted(c['id'] for c in python_rows):
                    failures.append(level+': Python exact case/result mismatch')
    manifest['finished_utc'] = datetime.now(timezone.utc).isoformat()
    manifest['failures'] = failures
    (output/'run-manifest.json').write_text(json.dumps(manifest, indent=2), encoding='utf-8')
    print('Evidence:', output, 'Failures:', failures, flush=True)
    return 1 if failures else 0

def matches(case_id, name):
    return bool(re.search(r'(?<![A-Z0-9-])'+re.escape(case_id)+r'(?![A-Z0-9-])', name))

def project_for(case):
    if case.get('project'):
        return case['project']
    return '/'.join(case['file'].split('/')[:3])+'/'+case['file'].split('/')[2]+'.csproj'

if __name__ == '__main__':
    raise SystemExit(main())
