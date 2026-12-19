"""Generate the importable Postman collection/environment and isolated SQL fixtures."""
import json
from pathlib import Path

HERE = Path(__file__).resolve().parent
CAMERA = '6d500000-0000-4000-8000-000000000001'
IDS = {name: f'6d510000-0000-4000-8000-{i:012d}' for i, name in enumerate(
    ['readAlertId', 'warningAckId', 'criticalAckId', 'cancelAlertId',
     'missingSeverityId', 'invalidSeverityId', 'staleSeverityId'], 1)}
values = {
    'baseUrl': 'http://localhost:5014',
    'adminToken': '', 'lifeguardToken': '', 'salesToken': '',
    'adminIdentifier': '', 'adminPassword': '',
    'lifeguardIdentifier': '', 'lifeguardPassword': '',
    'salesIdentifier': '', 'salesPassword': '',
    'cameraId': CAMERA, 'cameraArea': 'Postman Safety Area',
    'missingAlertId': '6d51ffff-ffff-4fff-8fff-ffffffffffff', **IDS,
    'allowThresholdWrite': 'false',
    'thresholdPayload': '', 'thresholdVersionBefore': '', 'thresholdVersionAfter': '', 'criticalIncidentId': '',
}
environment = {'id': '6d520000-0000-4000-8000-000000000001',
    'name': 'SmartPool Safety - LOCAL TEST ONLY', '_postman_variable_scope': 'environment',
    'values': [{'key': k, 'value': v, 'enabled': True,
                'type': 'secret' if 'Token' in k or 'Password' in k else 'default'}
               for k, v in values.items()]}


def event(kind, code):
    return {'listen': kind, 'script': {'type': 'text/javascript', 'exec': code.strip().splitlines()}}


def request(name, path, status=200, token='adminToken', method='GET', body=None,
            tests='', pre='', description=''):
    script = f'pm.test("HTTP {status}", () => pm.response.to.have.status({status}));\n' + tests
    req = {'method': method, 'header': [], 'url': '{{baseUrl}}' + path,
           'description': description,
           'auth': {'type': 'bearer', 'bearer': [{'key': 'token', 'value': '{{' + token + '}}', 'type': 'string'}]}
           if token else {'type': 'noauth'}}
    if body is not None:
        req['header'].append({'key': 'Content-Type', 'value': 'application/json'})
        req['body'] = {'mode': 'raw', 'raw': body if isinstance(body, str) else json.dumps(body),
                       'options': {'raw': {'language': 'json'}}}
    events = [event('test', script)]
    if pre:
        events.insert(0, event('prerequest', pre))
    return {'name': name, 'request': req, 'event': events}


def page_tests():
    return '''const data = pm.response.json();
pm.test("Paged response contract", () => {
  pm.expect(data.items).to.be.an('array');
  pm.expect(data.totalCount).to.be.a('number');
  pm.expect(data.pageIndex).to.eql(1);
});'''


def readback(variable, assertions, token='lifeguardToken'):
    return f'''
pm.sendRequest({{
  url: pm.environment.get('baseUrl') + '/api/alerts/' + pm.environment.get('{variable}'),
  method: 'GET', header: {{Authorization: 'Bearer ' + pm.environment.get('{token}')}}
}}, (err, res) => {{
  pm.test('Read committed alert through REST', () => {{
    pm.expect(err).to.equal(null);
    pm.expect(res.code).to.eql(200);
    const saved = res.json();
    {assertions}
  }});
}});'''


folders = []
setup = []
for role in ['admin', 'lifeguard', 'sales']:
    setup.append(request(f'SETUP - Login {role.upper()}', '/api/auth/login', token=None,
        method='POST', body={'identifier': '{{' + role + 'Identifier}}', 'password': '{{' + role + 'Password}}'},
        pre=f'''if (!pm.environment.get('{role}Identifier') || !pm.environment.get('{role}Password')) {{
  throw new Error('Set local {role}Identifier/{role}Password, or paste {role}Token and skip SETUP folder.');
}}''', tests=f'''const data = pm.response.json();
pm.test('Correct role and usable token', () => {{
  pm.expect(data.accessToken).to.be.a('string').and.not.empty;
  const roles = (data.roles || []).concat(data.role || '').map(x => x.toUpperCase());
  pm.expect(roles).to.include('{role.upper()}');
  pm.expect(data.mustChangePassword).not.to.eql(true);
}});
if (data.accessToken && !data.mustChangePassword) pm.environment.set('{role}Token', data.accessToken);'''))
folders.append({'name': '00 - SETUP (optional login, not counted in 25 cases)', 'item': setup})

access = []
for i, (path, token, status) in enumerate([
    ('/api/cameras', None, 401), ('/api/alerts', None, 401),
    ('/api/cameras', 'salesToken', 403), ('/api/alerts', 'salesToken', 403)], 1):
    access.append(request(f'PM-SAF-{i:03} - {status} {path}', path, status, token))
folders.append({'name': '01 - Authorization (4 cases)', 'item': access})

camera = [
    request('PM-SAF-005 - Camera list', '/api/cameras?Page=1&PageSize=16', tests=page_tests()+'''
pm.test('Camera DTO does not expose connection secrets', () => {
  data.items.forEach(item => {
    ['password', 'metadata', 'rtspUrl', 'protectedConfiguration'].forEach(key =>
      pm.expect(item).not.to.have.property(key));
  });
});'''),
    request('PM-SAF-006 - Filter seeded camera', '/api/cameras?CameraId={{cameraId}}&Area={{cameraArea}}&Status=Active&Page=1&PageSize=4',
            tests=page_tests()+'''
pm.test('Exactly the seeded camera', () => {
  pm.expect(data.totalCount).to.eql(1);
  pm.expect(data.items).to.have.lengthOf(1);
  pm.expect(data.items[0].id).to.eql(pm.environment.get('cameraId'));
  pm.expect(data.items[0].location).to.eql(pm.environment.get('cameraArea'));
  pm.expect(data.items[0].status).to.eql('Active');
});'''),
    request('PM-SAF-007 - Camera areas', '/api/cameras/areas', tests='''
pm.test('Seed area is returned', () => {
  pm.expect(pm.response.json()).to.be.an('array').that.includes(pm.environment.get('cameraArea'));
});'''),
    request('PM-SAF-008 - Camera analysis contract', '/api/cameras/{{cameraId}}/analysis', tests='''
pm.test('Analysis response has state and risk array', () => {
  const data = pm.response.json();
  pm.expect(data.state).to.be.a('string').and.not.empty;
  pm.expect(data.risks).to.be.an('array');
});''', description='Contract only. A disconnected fixture camera is allowed; this case does not prove AI inference or RTSP playback.')]
folders.append({'name': '02 - Cameras (4 cases)', 'item': camera})

alerts = [
    request('PM-SAF-009 - Alert list', '/api/alerts?Page=1&PageSize=20', tests=page_tests()),
    request('PM-SAF-010 - Seeded alert detail', '/api/alerts/{{readAlertId}}', tests='''
const data = pm.response.json();
pm.test('Seeded warning contract', () => {
  pm.expect(data.id).to.eql(pm.environment.get('readAlertId'));
  pm.expect(data.cameraId).to.eql(pm.environment.get('cameraId'));
  pm.expect(data.severity).to.eql('WARNING');
  pm.expect(data.status).to.eql('PENDING');
  pm.expect(data.imageUrl).to.match(/^https:\/\//);
  pm.expect(data.snapshotStatus).to.eql('COMPLETED');
  pm.expect(data.incidentId).to.eql(null);
});'''),
    request('PM-SAF-011 - Alert filter options', '/api/alerts/filters', tests='''
pm.test('Filter contract and fixture values', () => {
  const data = pm.response.json();
  ['areas', 'severities', 'statuses', 'cameras', 'dates'].forEach(key => pm.expect(data[key]).to.be.an('array'));
  pm.expect(data.areas).to.include(pm.environment.get('cameraArea'));
  pm.expect(data.severities).to.include('WARNING');
  pm.expect(data.cameras.map(c => c.id)).to.include(pm.environment.get('cameraId'));
});'''),
    request('PM-SAF-012 - Combined alert filters', '/api/alerts?CameraId={{cameraId}}&Area={{cameraArea}}&Severity=WARNING&Status=PENDING&Page=1&PageSize=100', tests=page_tests()+'''
pm.test('Every row matches, and seeded read alert is present', () => {
  pm.expect(data.items.map(x => x.id)).to.include(pm.environment.get('readAlertId'));
  data.items.forEach(x => {
    pm.expect(x.cameraId).to.eql(pm.environment.get('cameraId'));
    pm.expect(x.location).to.eql(pm.environment.get('cameraArea'));
    pm.expect(x.severity).to.eql('WARNING');
    pm.expect(x.status).to.eql('PENDING');
  });
});'''),
    request('PM-SAF-013 - Unknown alert returns 404', '/api/alerts/{{missingAlertId}}', 404)]
folders.append({'name': '03 - Alert queries (5 cases)', 'item': alerts})

actions = []
for n, var, severity, action, status in [
    (14, 'warningAckId', 'WARNING', 'acknowledge', 'ACKNOWLEDGED'),
    (15, 'criticalAckId', 'CRITICAL', 'acknowledge', 'ACKNOWLEDGED'),
    (16, 'cancelAlertId', 'CRITICAL', 'cancel', 'CANCELLED')]:
    incident = "pm.expect(saved.incidentId).to.be.a('string').and.not.empty;" if n == 15 else "pm.expect(saved.incidentId).to.eql(null);"
    actions.append(request(f'PM-SAF-{n:03} - {action} {severity}', '/api/alerts/{{'+var+'}}/'+action,
        token='lifeguardToken', method='PATCH', body={'expectedSeverity': severity}, tests=f'''
const data = pm.response.json();
pm.test('Action response', () => {{
  pm.expect(data.id).to.eql(pm.environment.get('{var}'));
  pm.expect(data.status).to.eql('{status}');
  pm.expect(data.handledBy).to.be.a('string').and.not.empty;
  pm.expect(data.handledAt).to.be.a('string').and.not.empty;
}});
''' + readback(var, f"pm.expect(saved.status).to.eql('{status}'); pm.expect(saved.severity).to.eql('{severity}'); pm.expect(saved.handledBy).to.eql(data.handledBy); {incident}")))
    if n == 15:
        actions[-1]['event'][-1]['script']['exec'].append("pm.environment.set('criticalIncidentId', data.incidentId || '');")
for n, var, body, expected in [
    (17, 'missingSeverityId', {}, 400),
    (18, 'invalidSeverityId', {'expectedSeverity': 'INVALID'}, 400),
    (19, 'staleSeverityId', {'expectedSeverity': 'WARNING'}, 409),
    (20, 'criticalAckId', {'expectedSeverity': 'CRITICAL'}, 409)]:
    label = {17: 'Missing expectedSeverity', 18: 'Invalid expectedSeverity', 19: 'Stale expectedSeverity', 20: 'Repeated acknowledgement'}[n]
    assertions = "pm.expect(saved.status).to.eql('ACKNOWLEDGED'); pm.expect(saved.incidentId).to.be.a('string').and.not.empty; pm.expect(saved.incidentId).to.eql(pm.environment.get('criticalIncidentId'));" if n == 20 else "pm.expect(saved.status).to.eql('PENDING'); pm.expect(saved.incidentId).to.eql(null); pm.expect(saved.handledBy).to.eql(null);"
    tests = readback(var, assertions)
    if n == 19:
        tests += "\npm.test('Conflict includes current critical alert', () => { const a = pm.response.json().alert; pm.expect(a.id).to.eql(pm.environment.get('staleSeverityId')); pm.expect(a.severity).to.eql('CRITICAL'); });"
    actions.append(request(f'PM-SAF-{n:03} - {label}', '/api/alerts/{{'+var+'}}/acknowledge', expected,
                           'lifeguardToken', 'PATCH', body, tests))
folders.append({'name': '04 - Alert actions (7 cases, run in order)', 'item': actions})

keys = ['confidenceThreshold', 'warningRatio', 'criticalRatio', 'recoveryRatio',
        'criticalHoldSeconds', 'recoveryHoldSeconds', 'cooldownSeconds',
        'windowSeconds', 'maxObservationGapSeconds', 'minObservations']
capture = '''const data = pm.response.json();
pm.test('Effective thresholds contract', () => {
  pm.expect(data.version).to.be.a('number');
  pm.expect(data.recoveryRatio).to.be.below(data.warningRatio);
  pm.expect(data.warningRatio).to.be.below(data.criticalRatio);
});
const payload = {};
''' + f'{json.dumps(keys)}.forEach(key => payload[key] = data[key]);' + '''
pm.environment.set('thresholdPayload', JSON.stringify(payload));
pm.environment.set('thresholdVersionBefore', String(data.version));'''
thresholds = [
    request('PM-SAF-021 - ADMIN reads thresholds', '/api/thresholds/safety-monitoring', tests=capture),
    request('PM-SAF-022 - LIFEGUARD reads thresholds', '/api/thresholds/safety-monitoring', token='lifeguardToken', tests='''
pm.test('Same effective version', () => {
  pm.expect(pm.response.json().version).to.eql(Number(pm.environment.get('thresholdVersionBefore')));
});'''),
    request('PM-SAF-023 - ADMIN saves current thresholds', '/api/thresholds/safety-monitoring', method='PUT',
        body='{{thresholdPayload}}', pre='''
if (pm.environment.get('allowThresholdWrite') !== 'true') {
  pm.execution.skipRequest();
  throw new Error('Set allowThresholdWrite=true only on isolated test DB.');
}
if (!pm.environment.get('thresholdPayload')) throw new Error('Run PM-SAF-021 first.');''', tests='''
const data = pm.response.json();
pm.test('Version incremented, values preserved', () => {
  pm.expect(data.version).to.eql(Number(pm.environment.get('thresholdVersionBefore')) + 1);
  pm.expect(data.origin).to.eql('DATABASE');
  pm.expect(data.updatedBy).to.be.a('string').and.not.empty;
  const payload = JSON.parse(pm.environment.get('thresholdPayload'));
  Object.keys(payload).forEach(key => pm.expect(data[key]).to.eql(payload[key]));
});
pm.environment.set('thresholdVersionAfter', String(data.version));
pm.sendRequest({url: pm.environment.get('baseUrl') + '/api/thresholds/safety-monitoring',
  header: {Authorization: 'Bearer ' + pm.environment.get('adminToken')}}, (err, res) => {
  pm.test('Saved thresholds readable', () => {
    pm.expect(err).to.equal(null); pm.expect(res.code).to.eql(200);
    pm.expect(res.json().version).to.eql(data.version);
    const payload = JSON.parse(pm.environment.get('thresholdPayload'));
    Object.keys(payload).forEach(key => pm.expect(res.json()[key]).to.eql(payload[key]));
  });
});''', description='Writes the CURRENT values back, preserving numeric thresholds but incrementing version/audit metadata. Does not prove hot reload of live AI.'),
]
unchanged = '''
pm.sendRequest({url: pm.environment.get('baseUrl') + '/api/thresholds/safety-monitoring',
  header: {Authorization: 'Bearer ' + pm.environment.get('adminToken')}}, (err, res) => {
  pm.test('Rejected write preserves saved version and values', () => {
    pm.expect(err).to.equal(null); pm.expect(res.code).to.eql(200);
    const data = res.json();
    pm.expect(data.version).to.eql(Number(pm.environment.get('thresholdVersionAfter')));
    const payload = JSON.parse(pm.environment.get('thresholdPayload'));
    Object.keys(payload).forEach(key => pm.expect(data[key]).to.eql(payload[key]));
  });
});'''
thresholds += [
    request('PM-SAF-024 - LIFEGUARD cannot save thresholds', '/api/thresholds/safety-monitoring', 403,
            'lifeguardToken', 'PUT', '{{thresholdPayload}}', unchanged),
    request('PM-SAF-025 - Invalid thresholds rejected', '/api/thresholds/safety-monitoring', 400,
            method='PUT', body='{{invalidThresholdPayload}}', tests=unchanged,
            pre="const p = JSON.parse(pm.environment.get('thresholdPayload')); p.recoveryRatio = p.warningRatio; pm.variables.set('invalidThresholdPayload', JSON.stringify(p));")]
folders.append({'name': '05 - Thresholds (5 cases, run in order)', 'item': thresholds})

collection = {'info': {'name': 'SmartPool - Safety Monitoring - 25 API cases',
    '_postman_id': '6d520000-0000-4000-8000-000000000002',
    'schema': 'https://schema.getpostman.com/json/collection/v2.1.0/collection.json',
    'description': '25 numbered API cases plus 3 optional login helpers. Run folders 01-05 in order on an isolated local test database after fixture SQL. See README.md. No AI/model/SignalR/concurrency claims.'},
    'item': folders,
    'event': [event('prerequest', '''
const base = pm.environment.get('baseUrl') || '';
if (!/^https?:\/\/(localhost|127\.0\.0\.1)(:\d+)?$/.test(base)) {
  pm.execution.skipRequest();
  throw new Error('This fixture collection requires a localhost/127.0.0.1 baseUrl, without a path or trailing slash.');
}
const match = pm.info.requestName.match(/^PM-SAF-(\d{3})/);
if (match) {
  const n = Number(match[1]);
  if (n >= 23 && pm.environment.get('allowThresholdWrite') !== 'true') {
    pm.execution.skipRequest();
    throw new Error('Threshold writes require allowThresholdWrite=true on isolated test DB.');
  }
  const key = n <= 2 ? null : n <= 4 ? 'salesToken' :
    ((n >= 14 && n <= 20) || n === 22 || n === 24) ? 'lifeguardToken' : 'adminToken';
  if (key && !(pm.environment.get(key) || '').trim()) {
    pm.execution.skipRequest();
    throw new Error('Missing bearer token. Run optional login helper or fill role token in selected environment.');
  }
}''')]}

for filename, data in [('safety-monitoring.postman_collection.json', collection),
                       ('safety-monitoring.local.postman_environment.json', environment)]:
    (HERE / filename).write_text(json.dumps(data, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')

guard = """DO $$ BEGIN
  IF current_database() <> 'smartpool_test'
     AND current_database() !~ '^smartpool_test_[a-f0-9]{32}$' THEN
    RAISE EXCEPTION 'Use isolated smartpool_test database only';
  END IF;
END $$;
"""
sql = '-- Run AFTER migrations on isolated test DB. Fails on existing fixture IDs; reset explicitly before rerun.\nBEGIN;\n' + guard
sql += f"""
INSERT INTO smart_pool.equipments
  (id, name, category, location, status, is_deleted, created_at, updated_at)
VALUES ('{CAMERA}', 'Postman Safety Camera', 'Camera', 'Postman Safety Area', 'Active', false, NOW(), NOW())
ON CONFLICT (id) DO NOTHING;
"""
for name, ident in IDS.items():
    severity = 'CRITICAL' if name in ['criticalAckId', 'cancelAlertId', 'staleSeverityId'] else 'WARNING'
    sql += f"""
INSERT INTO smart_pool.warnings
  (id, cam_id, warning_time, image_url, severity_level, confidence, status,
   created_at, updated_at, risk_episode, track_id, snapshot_status, snapshot_attempts, box)
VALUES ('{ident}', '{CAMERA}', NOW(), 'https://example.test/postman-safety-fixture.jpg',
  '{severity}', 0.90, 'PENDING', NOW(), NOW(), NULL, 'PM-{name}', 'COMPLETED', 0,
  ARRAY[0.1,0.1,0.3,0.5]::double precision[]);
"""
sql += "COMMIT;\n"
(HERE / 'seed-safety-fixtures.sql').write_text(sql, encoding='utf-8')
idlist = ', '.join(f"'{ident}'::uuid" for ident in IDS.values())
reset = '-- Removes only these seven fixture warnings and their linked incidents. Run explicitly before reseeding.\nBEGIN;\n' + guard
reset += f"""
UPDATE smart_pool.warnings SET incident_id = NULL WHERE id IN ({idlist});
DELETE FROM smart_pool.incidents WHERE warning_id IN ({idlist});
DELETE FROM smart_pool.warnings WHERE id IN ({idlist});
COMMIT;
"""
(HERE / 'reset-safety-fixtures.sql').write_text(reset, encoding='utf-8')
verify = '-- Read-only evidence after folders 01-05.\n' + guard
verify += f"""
SELECT w.id, w.severity_level, w.status, w.verified_by, w.verified_at,
       w.incident_id, count(i.id) AS incident_count
FROM smart_pool.warnings w LEFT JOIN smart_pool.incidents i ON i.warning_id = w.id
WHERE w.id IN ({idlist})
GROUP BY w.id ORDER BY w.id;

SELECT i.id, i.warning_id, i.camera_id, i.location, i.severity_level, i.status,
       i.reported_by, i.image_incidents, i.incident_time,
       (i.image_incidents = w.image_url) AS image_matches,
       (i.incident_time = w.warning_time) AS time_matches,
       (i.reported_by = w.verified_by) AS handler_matches
FROM smart_pool.incidents i JOIN smart_pool.warnings w ON w.id = i.warning_id
WHERE w.id IN ({idlist});
"""
(HERE / 'verify-safety-fixtures.sql').write_text(verify, encoding='utf-8')
print('Generated collection: 25 cases + 3 login helpers; environment; seed/reset/verify SQL.')
