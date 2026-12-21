"""Readable case specifications, separate from exact executable-source evidence.

Explicit reviewed business contracts override the structured assertion narration.
Raw source remains in Code and Mapping / Test Data lookup, never the primary script.
"""
import collections
import json
import re
import subprocess
from audit_workflow import HERE, ROOT, load, save
from audit_reports import split_args

HTTP={'OK':'200 OK','Created':'201 Created','BadRequest':'400 Bad Request','Unauthorized':'401 Unauthorized',
      'Forbidden':'403 Forbidden','NotFound':'404 Not Found','Conflict':'409 Conflict','NoContent':'204 No Content','Gone':'410 Gone'}

def words(text):
    text=re.sub(r'^test_AI_UT_\d+_\d+_|^UTC_IN\d+_', '',str(text))
    text=re.sub(r'([a-z0-9])([A-Z])',r'\1 \2',text).replace('_',' ')
    text=re.sub(r'\bAsync\b','',text)
    return re.sub(r'\s+',' ',text).strip()

def label(expression):
    text=re.sub(r'\s+',' ',str(expression)).strip()
    if re.fullmatch(r'"[^"\n]*"|[-+]?\d+(?:\.\d+)?|\.\d+|true|false|null',text):return text
    if re.match(r'^new(?:\s+\w+)?\[\]\s*\{',text):return '['+text[text.index('{')+1:text.rindex('}')].strip()+']'
    text=text.replace('Assert.Single(', 'the single matching item in ').replace('Assert.', '')
    observed=re.search(r'engine\.Observe\(([-.\d]+)',text)
    if observed:
        if '.Severity' in text:return 'risk severity at source second '+observed[1]
        if '.Episode' in text:return 'risk episode at source second '+observed[1]
        if '.Ratio' in text:return 'risk ratio at source second '+observed[1]
        return 'risk decisions at source second '+observed[1]
    for key,value in HTTP.items(): text=text.replace('HttpStatusCode.'+key,'HTTP '+value)
    properties=re.findall(r'GetProperty\("([^"]+)"\)',text)
    if properties:
        prefix='Response '+'.'.join(properties)
        if 'Count' in text or 'Length' in text: prefix+=' count'
        return prefix
    if 'Incidents' in text and ('Count' in text or 'Any' in text):return 'linked incident count' if 'Count' in text else 'matching incident existence'
    if 'Warnings' in text and ('Count' in text or 'Any' in text):return 'stored alert count' if 'Count' in text else 'matching alert existence'
    if 'events.Names' in text:return 'published event sequence'
    if 'HasExpired' in text:return 'alert expiry decision'
    if 'source.Capture' in text:return 'captured camera frame'
    if 'cameras.GetFrame' in text:return 'camera preview JPEG'
    if 'cameras.GetStatus' in text and '.State' in text:return 'camera connection state'
    if text=='decoder.Count':return 'decoder process start count'
    text=re.sub(r'\bawait\s+','',text)
    text=re.sub(r'\.(?:AsNoTracking|ToListAsync|ToArray|GetString|GetInt32|GetGuid|ToString|GetDouble|GetBoolean)\([^)]*\)','',text)
    text=text.replace('Array.Empty<object>()','an empty object collection').replace('Guid.Empty','the empty GUID')
    if re.search(r'\bnew\s*\(|=>|\bnew\s+\w+\(',text):
        quoted=re.findall(r'"([^"\n]*)"',text)
        if quoted:return 'the specified '+', '.join(quoted[:5])+' values'
        return 'the specified fixture result'
    text=text.replace('!.','.').replace('?.','.').replace('!','').replace('()','')
    text=words(text)
    return text[:250] if len(text)<250 else 'the corresponding returned or stored value'

def outcome(assertion, parameters):
    text=re.sub(r'\s+',' ',assertion).strip()
    for name,value in sorted(parameters.items(),key=lambda kv:-len(kv[0])):
        if name not in ('testCaseId','utcId'):text=re.sub(r'\b'+re.escape(name)+r'\b',lambda _:str(value),text)
    match=re.match(r'(?:Assert|assert)\.(\w+)(?:<([^>]+)>)?\((.*)\)$',text)
    if not match:
        if '.Verify' in text:
            target=re.search(r'=>\s*\w+\.(\w+)',text)
            operation={'WithAlertAsync':'alert transaction','WithCameraEpisodeAsync':'camera-episode transaction',
                'SendToGroupAsync':'notification publication','GetAsync':'repository read','UpdateAsync':'repository update'}.get(target[1] if target else '', 'declared collaborator operation')
            return 'No '+operation+' occurs.' if 'Never' in text else 'The '+operation+' uses the expected call count and matching arguments.'
        if 'assert_allclose' in text:return 'Returned coordinates match the stated measured coordinates within the explicitly specified absolute tolerance.'
        match=re.match(r'self\.assert(\w+)\((.*)\)$',text)
        if match:name,body=match.groups();generic=None;args=split_args(body)
        else:return ''
    else:
        name,generic,body=match.groups();args=split_args(body)
    if name in ('Equal','equal','deepEqual','strictEqual','deepStrictEqual') and len(args)>1:
        expected,actual=(args[1],args[0]) if name[0].islower() else args[:2]
        return f'{label(actual)} equals {label(expected)}.'
    if name in ('NotEqual','notEqual','notStrictEqual') and len(args)>1:return f'{label(args[1])} differs from {label(args[0])}.'
    if name in ('True','ok','False'):
        item=args[0]
        literal=re.search(r'(\w+(?:\.\w+)*)\s*(>=|<=|===|==|>|<)\s*([.\d]+)',item)
        if literal:
            lhs,operator,rhs=literal.groups();operator={'>=':'is at least','<=':'is at most','>':'is greater than','<':'is less than','==':'equals','===':'equals'}[operator]
            return f'{label(lhs)} {operator} {rhs}.' if name!='False' else f'{label(lhs)} does not satisfy the excluded boundary.'
        return f'{label(item)} is '+('false.' if name=='False' else 'true.')
    if name in ('Null','NotNull','Empty','NotEmpty','Single'):
        return f'{label(args[0])} '+{'Null':'is null.','NotNull':'is present.','Empty':'contains no records.','NotEmpty':'contains at least one record.','Single':'contains exactly one record.'}[name]
    if name in ('ThrowsAsync','ThrowsAnyAsync','Throws','throws','rejects'):
        return 'The operation is rejected with '+words(generic or (args[1] if len(args)>1 else 'the specified validation exception'))+'.'
    if name=='InRange' and len(args)>2:return f'{label(args[0])} is within the inclusive range {label(args[1])} to {label(args[2])}.'
    if name in ('Contains','In','NotIn','DoesNotContain'):
        return f'{label(args[1])} '+('excludes ' if name in ('DoesNotContain','NotIn') else 'includes ')+label(args[0])+'.'
    if name in ('All','Collection'):return 'Every returned item satisfies the specified per-item identity, bounds or state checks.'
    if name in ('Same','NotSame'):return 'The component '+('retains the same instance.' if name=='Same' else 'uses a separate instance.')
    if name in ('StartsWith','EndsWith'):return f'{label(args[1])} '+('starts with ' if name=='StartsWith' else 'ends with ')+label(args[0])+'.'
    if name in ('IsType','IsAssignableFrom'):return 'The returned object has the required '+words(generic or 'runtime')+' type.'
    if name in ('Fail','fail'):return 'The prohibited execution branch must not be reached.'
    return ''

def section(case):
    text=(case['file'].rsplit('/',1)[-1]+' '+case['method']).lower()
    if case['method'].startswith('AnalysisHttp'):return 'Camera analysis delivery and frame retention'
    for keys,name in [(['expiry','expire'],'Alert evidence and automatic cancellation'),(['threshold','riskoptions'],'AI threshold configuration'),
        (['snapshot','outbox'],'Snapshot integrity and durable delivery'),(['incident','history'],'Incident lifecycle and history'),
        (['riskdecision','riskboundary','riskengine'],'Risk decision boundaries'),(['rtp','jpeg','decode','webrtc','rtsp'],'Video transport and frame identity'),
        (['authorize','policy','access','subscription'],'Authorization and realtime routing'),(['box','overlay','buffer','interpol'],'Video and box alignment'),
        (['manual','rescue','activation'],'Manual rescue'),(['tracking','episode'],'Tracking and episode identity'),(['search','camera'],'Camera monitoring and search')]:
        if any(k in text for k in keys):return name
    return 'Safety lifecycle and operational regression'

def inputs(case):
    source=case['source'];items=[]
    for name,value in source['parameters'].items():
        if not re.search('testCaseId|utcId|expected|valid|accepted|should',name,re.I):items.append(f'{words(name)}: {value}')
    for declaration in source['declarations']:
        name=declaration['name'];value=str(declaration.get('value',declaration.get('expression','')))
        if re.search(r'expected|result|response|handler|service|browser input|browser scenario',name,re.I):continue
        if re.fullmatch(r'"[^"\n]*"|[-+]?\d+(?:\.\d+)?|\.\d+|true|false|null',value):items.append(f'{words(name)}: {value}')
        elif 'Guid.NewGuid' in value:
            generated=re.search(r'Range\((\d+),\s*(\d+)\)',value)
            items.append(f'{words(name)}: '+(f'{generated[2]} fresh GUIDs generated for this test' if generated else 'a fresh GUID generated for this test'))
        elif 'DateTime.UtcNow' in value or 'DateTimeOffset.UtcNow' in value:items.append(f'{words(name)}: execution-time UTC, not a fixed historical value')
        elif re.match(r'^\[|^new\[\]|^new\s*\[',value) and len(value)<500:items.append(f'{words(name)}: {value.replace(chr(10)," ")}')
        for key,literal in re.findall(r'(\w+)\s*=\s*("[^"\n]*"|\.\d+|\d+(?:\.\d+)?|true|false)',value):
            if not re.search('expected|result|UseShellExecute|CreateNoWindow|RedirectStandard',key,re.I):items.append(f'{key}: {literal}')
    for operation in source.get('operations',[]):
        for key,literal in re.findall(r'(\w+)\s*=\s*("[^"\n]*"|\.\d+|\d+(?:\.\d+)?|true|false)',operation):
            if not re.search('expected|result|UseShellExecute|CreateNoWindow|RedirectStandard',key,re.I):items.append(f'{key}: {literal}')
    source_times=list(dict.fromkeys(re.findall(r'\.Observe\(([-.\d]+)\s*,',source['code'])))
    if source_times:items.append('Source observation seconds: '+', '.join(source_times))
    code=source['code']
    access=re.search(r'(?m)^\s*public\s',code)
    if access:code=code[access.start():]
    if case['framework']=='unittest':code='\n'.join(code.splitlines()[1:])
    for role in re.findall(r'TokenAsync\([^\n]*?"(ADMIN|LIFEGUARD|SALES|CUSTOMER)"',code):items.append('JWT role: '+role+' (test-issued token)')
    if not items:
        arrange=re.split(r'\bAssert\.|\bassert\.|self\.assert',code,1)[0]
        arrange=arrange[arrange.find('{')+1:] if '{' in arrange else arrange
        literals=re.findall(r'"([^"\n]*)"|(?<![A-Za-z_])(-?\d+(?:\.\d+)?)',arrange)
        selected=[json.dumps(s,ensure_ascii=False) if s else n for s,n in literals if s or n]
        if selected:items.append('Explicit fixture values: '+', '.join(dict.fromkeys(selected))[:850])
    if not items:
        # Shared helper-only cases expose their actual browser inputs separately.
        for d in source['declarations']:
            if d['name']=='browser input':
                literals=re.findall(r"['\"]([^'\"\n]*)['\"]",str(d.get('value','')))
                if literals:items.append('Browser fixture values: '+', '.join(literals))
    return '\n'.join(dict.fromkeys(items)) or 'The new per-test fixture starts with empty component state; IDs are generated within that fixture.'

def prerequisites(case):
    group=section(case);source=case['source'];code=source['code']
    roles=list(dict.fromkeys(re.findall(r'TokenAsync\([^\n]*?"(ADMIN|LIFEGUARD|SALES|CUSTOMER)"',code)))
    auth=('Test-issued '+ '/'.join(roles)+' JWT; ' if roles else '')
    if case.get('acceptance'):return case['acceptance']['preconditions']+'; authorized browser session is supplied by the test fixture.'
    if 'labelled-video' in case['capabilities']:return 'Ground-truth manifest and checksum-matched local video/model; the declared interval is published on loopback RTSP.'
    if 'cloudinary' in case['capabilities'] or 'RealCloudinary' in case['method']:return 'Dedicated Cloudinary test account; scenario-owned snapshot jobs and isolated database.'
    if case['level']=='Unit':
        return {'Alert evidence and automatic cancellation':'Pending camera warning with a known track/episode; deterministic UTC observations.',
            'Risk decision boundaries':'An isolated risk engine with the stated thresholds and source timestamps.',
            'AI threshold configuration':'An isolated threshold/options instance; explicit configuration values.',
            'Video transport and frame identity':'Controlled packet/byte fixtures; no live transport is opened.',
            'Video and box alignment':'Controlled video-clock and normalized-box fixtures.',
            'Authorization and realtime routing':'Specified identity/role fixture and isolated policy or hub collaborators.',
            'Camera monitoring and search':'Specified camera/search input; repository and camera status are isolated where used.'}.get(group,
                'The '+group.lower()+' component starts with scenario-owned state and declared test doubles.')
    if 'native' in case['capabilities']:return auth+'Scenario-owned loopback media/process fixture; its endpoint is explicitly allowed.'
    return auth+{'Incident lifecycle and history':'Only the specified camera/incident records exist in the isolated test database.',
        'Alert evidence and automatic cancellation':'The specified pending warning and real expiry worker use the same analysis state.',
        'Snapshot integrity and durable delivery':'Scenario-owned durable jobs and storage; external upload scope is declared separately.',
        'AI threshold configuration':'An effective threshold configuration exists in the isolated application host.'}.get(group,
            'Scenario-owned application/transport fixtures are ready for '+group.lower()+'.')

def procedure(case):
    source=case['source'];code=source['code'];group=section(case)
    scenario=next((d['value'] for d in source['declarations'] if d['name']=='browser scenario'),None)
    if case['id']=='CAM-AT-001-01':scenario='overlay'
    if case['id']=='MSA-AL-AT-002-01':scenario='list'
    procedures=load(HERE/'acceptance-procedures.json')
    if scenario in procedures:return [re.sub(r'^\d+\.\s*','',x) for x in procedures[scenario]]
    if case['framework']=='unittest':return ['Create a new tracker with high=.25, low=.1, new-track=.25, buffer=30 and matching=.8.',
        'Feed the declared ordered detection rows and source times, including the stated missing/overlapping observations.',
        'Compare the returned identities and current measured boxes with the expected values.']
    if case['framework']=='node':
        return ['Prepare the stated frontend timeline, identity, box or search input in isolated state.',
            'Apply the declared updates/actions in order and sample the component at the stated clock positions.',
            'Compare the returned state, visible/actionable result and any declared collaborator calls with Expected Results.']
    if source['requests']:
        requests=[]
        for request in source['requests']:
            match=re.search(r'\.(Get|Post|Patch|Put|Delete)(?:AsJson|FromJson)?Async\((.*)',request,re.S)
            if match:
                method,tail=match.groups();path=split_args(tail)[0].rstrip(')')
                paths=re.findall(r'"(/[^"\n]*)"',path)
                target=paths[0] if paths else words(path).replace('$','')
                item=f'Send {method.upper()} {target} using the specified request values.'
                if item not in requests:requests.append(item)
        return (['Supply the declared test-issued JWT, or omit it for the unauthenticated request.'] if 'TokenAsync' in code else [])+[
            'Create the fixture records and failure/recovery state stated in Test Data.',*requests[:5],
            'Inspect response values and verify the relevant committed records and delivered events.']
    action={'Alert evidence and automatic cancellation':'Evaluate expiry or execute the pending-alert transition for the declared arrival/commit order.',
        'Risk decision boundaries':'Submit each declared detection set to the same engine at its specified source time.',
        'AI threshold configuration':'Apply the stated configuration/read/save sequence and evaluate the same component afterward.',
        'Video transport and frame identity':'Feed or receive the stated packet/frame sequence through the actual transport boundary.',
        'Snapshot integrity and durable delivery':'Stage, drain or recover the stated jobs, including the specified failure/restart boundary.',
        'Authorization and realtime routing':'Perform the declared authorization/subscription operation using the specified role and identity.'}.get(group,
            'Perform the declared '+group.lower()+' actions in their source-defined order.')
    return ['Prepare the explicit input and scenario-owned component/collaborators.',action,
        'Inspect the returned values, state changes and relevant side effects listed in Expected Results.']

OVERRIDES={
 'CFG-UT-004-01':dict(description='Verify that changing shared options affects an existing risk engine without resetting its episode.',
    test_data='Track=1; class=drowning; confidence=.95; box=[.1,.1,.3,.5]; source seconds=0,1,2,3. Start with default MinObservations=3. Copy new options into the same instance: MinObservations=1, WarningRatio=.9, CriticalRatio=.95, RecoveryRatio=0, CriticalHoldSeconds=0, RecoveryHoldSeconds=0, CooldownSeconds=0, WindowSeconds=5, MaxObservationGapSeconds=3.',
    preconditions='One engine references the same RiskOptions instance throughout the test.',
    procedure=['Observe drowning at source seconds 0 and 1 under the initial configuration.','Copy the specified options into the shared instance.','Observe at seconds 2 and 3 using the same engine and track.'],
    expected='No decisions occur at seconds 0 and 1. At second 2 exactly one CRITICAL decision is returned. The decision at second 3 retains the same episode.'),
 'MSA-AL-IT-021-01':dict(description='Verify camera-analysis HTTP states, the eight-frame identity limit and stale-frame rejection.',
    test_data='LIFEGUARD JWT; generated Camera A ID. Connection states: Disconnected, Connected. JPEG bytes=[FF,D8,01,FF,D9]. Nine frame IDs bounded-0..bounded-8; observedAt=execution UTC-100ms+index; RTP=9000+index; trackingSession=http-state-session. Final stale frame observedAt=execution UTC-7s; wrong-camera request uses a new GUID.',
    preconditions='Real HTTP/DI/CameraAnalysisState; camera connection status is controlled and native inference is disabled.',
    procedure=['Read analysis before configuration, while disconnected and while connected without frames.','Store nine recent frame identities and read current metadata.','Fetch bounded-8, then evicted bounded-0 and a wrong-camera frame.','Store the seven-second-old frame and request its metadata/image.'],
    expected='States are NotConfigured, CameraOffline, Offline, then Connected after frames arrive. Current frame=bounded-8, cameraId matches and RTP=9008. Its image returns HTTP 200 with the exact JPEG bytes and Cache-Control:no-store. Evicted, wrong-camera and stale image requests return HTTP 410. Stale metadata reports Offline.'),
 'CAM-ST-017-01':dict(description='Verify independent live monitoring of three discovered cameras, including name/location search and playback continuity.',
    test_data='ADMIN fixture JWT. Three loopback paths: rtsp://127.0.0.1:18554/safetyreport1, safetyreport2 and safetyreport3; video_test_4.mp4 for cameras 1/2 and video_test_5.mp4 for camera 3, all unlabelled. Names=Performance Camera 1..3; location=Isolated performance test. Queries: Isolated performance test and Performance Camera 2. Browser observation setting=30s; existing technical smoke gate=20 FPS, not an approved business SLO.',
    preconditions='Three dedicated loopback RTSP publishers, actual FFmpeg/ONNX workers and the native browser harness are available.',
    procedure=['Register the three cameras through the API.','Search by the shared location and by Performance Camera 2; compare returned IDs.','Wait for real analysis from all three cameras.','Open the real frontend playback harness, sample frame cadence and inject its declared short/long metadata stalls.','Inspect the browser/native observation reports and screenshots.'],
    expected='All three registrations return HTTP 201. Location search returns exactly the three new IDs; name search returns only camera 2. Every camera reaches connected analysis. The existing browser smoke verifies finite FPS at its configured gate, RTP/frame association, continuity through short stalls and hiding of stale geometry after long stalls. No browser errors occur. Measurements are configuration observations, not an approved performance verdict.'),
 'FE-UT-046-01':dict(description='Verify that constant-speed box motion follows the displayed RTP time despite irregular AI sampling.',
    test_data='RTP/box samples: 0:[.1,.2,.2,.4]; 9000:[.2,.2,.3,.4]; 27000:[.4,.2,.5,.4]; 36000:[.5,.2,.6,.4]. Sample times: 9000,12600,16200,19800,23400,27000; ratios: 0,.2,.4,.6,.8,1.',
    preconditions='Four neighboring normalized box observations on a 90 kHz RTP timeline.',
    procedure=['Prepare the four declared observations.','Interpolate at each of the six sample times using both neighboring observations.','Compare all four coordinates through the near() helper.'],
    expected='Left x = .2,.24,.28,.32,.36,.4; right x = .3,.34,.38,.42,.46,.5; y1=.2 and y2=.4 for every sample. Each coordinate has absolute error strictly less than 1e-9.'),
 'FE-UT-099-01':dict(description='Verify that speech announces only acknowledged CRITICAL incidents and uses the server-provided area.'),
 'SC67-ST-001':dict(description='Verify that an operator can search combined incident filters, page distinct matches and inspect the correct saved rescue.',
    test_data='JWT: LIFEGUARD. POST /api/safety-alerts/activate three times: zone="History East" twice and "History West" once; level="EMERGENCY"; description="History drill". GET filter: search=History East; sourceType=lifeguard; status=Pending; pageSize=1; pageNumber=1 then 2. Unmatched search="does-not-exist". IDs come from the saved records.',
    preconditions='An isolated host/database; a test-issued LIFEGUARD JWT is supplied.',
    procedure=['Create the three manual rescues through the activation API.','Request pages 1 and 2 using the combined East/source/status filter.','Fetch details using the first returned incident ID.','Search does-not-exist.','Remove the JWT and repeat the filtered request.'],
    expected='Each activation returns HTTP 200. Both filtered pages report totalCount=2 and one item; their IDs differ. Details match that ID, zone History East, description History drill and status Pending. The unmatched query returns totalCount=0 and no items. The request without JWT returns HTTP 401.'),
 'SC68-ST-001':dict(description='Verify that saved AI confidence thresholds change active evaluation, survive invalid updates and reload after host restart.',
    test_data='Test-issued ADMIN/LIFEGUARD JWTs. PUT /api/thresholds/safety-monitoring: use preceding GET body, first confidenceThreshold=.9, then .83; invalid attempt=1.01. Same engine receives track="threshold-track", class="drowning", confidence=.85, box=[.1,.1,.3,.5], source seconds=0..2 before save and 3..5 after save. Other threshold fields retain the preceding GET values.',
    preconditions='Existing isolated threshold configuration; one long-lived engine shares the production options instance. AI detection output is controlled.',
    procedure=['Save .9 using the ADMIN JWT and feed the first three .85 detections.','Save .83 through the API and subscribe an operator to realtime updates.','Feed three more .85 detections to the same engine.','Read and compare the persisted configuration; submit invalid 1.01.','Read as LIFEGUARD and attempt a forbidden write.','Restart the application host and retrieve the saved configuration.'],
    expected='At .9 the detections produce no decisions or alerts. Saving .83 returns HTTP 200 and increases the version; subsequent detections create one WARNING for the correct camera and publish alert_created with its ID. No Incident is created. Invalid 1.01 returns HTTP 400 and preserves every persisted field. LIFEGUARD can read but receives HTTP 403 on write. Restart retains confidence=.83, the version and origin=DATABASE.'),
 'CAM-ST-022-01':dict(description='Verify real RTSP decoding, ONNX inference and monitoring observations without claiming unexecuted alert branches.',
    test_data='Loopback paths safetyreport1 and safetyreport2 on port 18554; supplied video_test_4.mp4 (unlabelled); model/best.onnx. Observation interval=25 seconds. Effective thresholds are read and saved unchanged. Camera IDs and source sessions are generated by the isolated host; exact asset hashes and metrics are in Evidence.',
    preconditions='Real local simulator, FFmpeg and ONNX worker; ADMIN JWT supplied. No labelled normal/drowning acceptance criterion is assumed.',
    procedure=['Register the loopback cameras through the equipment API.','Read and re-save effective thresholds unchanged.','Receive real H.264 over WebRTC.','Poll real analysis for 25 seconds and record distinct frame, track, session and inference observations.','Only when qualifying persisted alerts exist, exercise the corresponding acknowledgement/cancel branch and record its execution status.'],
    expected='Camera registration returns HTTP 201; thresholds report origin=DATABASE; WebRTC receives video; at least three distinct AI frames are observed. Applicable second-camera metadata retains its camera ID. Missing alert branches are Not Covered. This smoke test does not establish WARNING/CRITICAL creation, remote snapshot delivery, browser popup success or model accuracy.'),
 'SC65-IT-EXP-002':dict(description='Verify that a committed manual acknowledgement cannot be overwritten by a stale expiry sweep.',
    test_data='Pending CRITICAL warning with uploaded snapshot URL; captured observedAt from its persisted DTO. Handler ID is a fixture-generated GUID. Action=ACKNOWLEDGED; expectedSeverity=CRITICAL; expiry subsequently uses the previously captured observedAt.',
    preconditions='A pending image-backed CRITICAL alert in the isolated PostgreSQL database; application services use the real repository.',
    procedure=['Capture the pending warning ID and observedAt as the delayed sweep state.','Commit manual acknowledgement through the application service and record handledAt.','Attempt automatic cancellation with the stale sweep state.','Read the warning, linked incident and captured notification sequence.'],
    expected='The warning remains ACKNOWLEDGED. Exactly one Incident links to it and matches incidentId. The original handler and handledAt remain unchanged. Exactly one alert_updated and one incident_created event are published.'),
 'SC64-IT-EXP-001':dict(description='Verify that the real expiry worker commits risk-clearance cancellation and rejects subsequent manual handling.',
    test_data='Image-backed CRITICAL alert for Camera A; actual CameraAnalysisState receives frameId="confirmed-clear", current UTC observedAt, no risk decisions and no active tracks. Follow-up request: PATCH /api/alerts/{generated ID}/acknowledge, expectedSeverity="CRITICAL"; test-issued LIFEGUARD JWT.',
    preconditions='Pending CRITICAL warning; real worker and analysis state; an authorized real SignalR client is connected.',
    procedure=['Persist the image-backed alert.','Publish a current clear frame into the actual state consumed by the expiry worker.','Receive alert_updated, then query the committed warning and incidents.','Attempt acknowledgement over HTTP and reload the alert.'],
    expected='The event identifies the same alert and status=CANCELLED. VerifiedBy/handledBy and incidentId are null; VerifiedAt and UpdatedAt are assigned consistently. No Incident exists. Later acknowledgement returns HTTP 409; the reloaded alert remains CANCELLED.'),
 'SC64-IT-EXP-005':dict(description='Verify that the real worker ignores a delayed clear frame and cancels only after a newer clear observation.',
    test_data='Start=execution UTC rounded to PostgreSQL microseconds; pending CRITICAL observedAt=start-2s. Actual state sequence: current-risk at start; delayed-clear at start-1s; newer-clear at start+1s. The injected clock advances by 1s; snapshots are controlled JPEG bytes.',
    preconditions='A real expiry worker consumes actual CameraAnalysisState; controlled application clock and isolated PostgreSQL.',
    procedure=['Accept matching risk and wait for observed worker sweeps.','Supply the older clear frame and wait for further sweeps.','Check the pending warning, connect an operator Hub client, advance the clock and supply the newer clear.','Receive the update and inspect committed state.'],
    expected='The delayed clear leaves PENDING and creates no Incident. The newer clear emits alert_updated for the same ID and commits CANCELLED; VerifiedAt=UpdatedAt=start+1s. VerifiedBy and incidentId remain null; there are no Incidents.'),
}

PYTHON_CONTRACTS=[
 ('Verify that a uniquely reacquired swimmer retains its identity after a two-second gap.',
  'Initial rows: [943.2,461.47,1105.1,618.73,.9,1] and [830,320,950,410,.9,0]. Feed only swimmer 2 for 11 updates; then feed swimmer 2 and [970.65,519.81,1099.1,634.28,.62,1].',
  'Two swimmers are returned; swimmer 1 retains its originally assigned ID. Its measured box matches [970.65,519.81,1099.1,634.28] using NumPy allclose with atol=1e-3 and its default relative tolerance.'),
 ('Verify that ambiguous reacquisition does not choose either of two lost swimmers.',
  'Initial rows: [10,10,50,50,.9,0] and [20,10,60,50,.9,0]; ten empty updates; candidate [15,10,55,50,.65,1] twice. The regular first-association boundary is forced unmatched to isolate the rescue decision.',
  'The candidate receives neither of the two original identities.'),
 ('Verify that a controlled two-swimmer detection trace preserves both established identities.',
  'backend/tests/ai/fixtures/two_swimmers_detections.json; replay every 1st, 2nd and 3rd stored frame using its recorded source time. This is a detection trace, not live model inference.',
  'The first replayed frame establishes exactly two IDs; every subsequent returned ID belongs to that original set for each sampling step.'),
 ('Verify that rapid updates do not expire a two-second occlusion by update count.',
  'Person [10,10,50,50,.9,0] at t=0; 120 empty updates at index/60 seconds; same person at t=2.1.',
  'Exactly the originally assigned ID is returned at t=2.1.'),
 ('Verify that source-time expiry prevents stale identity reuse during sparse inference.',
  'Person [10,10,50,50,.9,0] at t=0, t=6 and t=6.2.',
  'The final returned identities exclude the identity assigned at t=0.'),
 ('Verify that a missed frame and fast motion preserve identity while updating the measured box.',
  'Initial [10,10,30,30,.9,0]; one empty observation; then [24,10,44,30,.65,1].',
  'The original ID is retained; the current box matches [24,10,44,30] with NumPy atol=1e-5 and default relative tolerance.'),
 ('Verify that an off-centre head measurement retains the established body identity.',
  'Body [10,10,90,90,.9,0], followed by head [35,12,65,42,.65,1].',
  'Exactly the original body ID is returned.'),
 ('Verify that motion rescue does not choose ambiguously between nearby swimmers.',
  'Initial [10,10,30,30,.9,0] and [38,10,58,30,.9,0]; one empty frame; candidate [24,10,44,30,.65,1] twice.',
  'One candidate is returned and its ID differs from both original swimmers.'),
 ('Verify that stable identity uses each current measurement rather than an obsolete box.',
  'Initial [10,10,90,90,.9,0]; then [x,10,x+80,90,.9,0] for x=20,30,40.',
  'The ID remains equal to the original on every update; each box matches [x,10,x+80,90] with NumPy atol=1e-5 and default relative tolerance.'),
 ('Verify that a nested low-confidence duplicate neither creates a second identity nor replaces the body track.',
  'Body [10,10,90,90,.9,0]; five body+duplicate [30,30,67,67,.4,0] updates; then five [30,30,67,67,.65,0] updates.',
  'Every update returns exactly the originally established identity.'),
 ('Verify that a short gap relinks a unique nested observation without inventing a missing box.',
  'Body [10,10,90,90,.9,0]; one empty update; head [30,30,67,67,.65,1].',
  'The empty update returns zero boxes; the head retains the body ID and reports class index 1.'),
 ('Verify that a longer missing interval does not transfer an old identity through geometric fallback.',
  'Body [10,10,90,90,.9,0]; five empty updates; candidate [30,30,67,67,.65,0] twice.',
  'Each empty update returns zero boxes; the final candidate ID differs from the original body ID.'),
 ('Verify that ambiguous nested geometry does not choose between two established swimmers.',
  'Initial [10,10,90,90,.9,0] and [20,10,100,90,.9,0]; candidate [35,30,72,67,.65,0] twice.',
  'Two initial IDs are established; the final single candidate has neither original ID.'),
 ('Verify that two established nested tracks remain separate.',
  'Rows [10,10,90,90,.9,0] and [30,30,67,67,.8,0]; initialize and repeat five times.',
  'Exactly two IDs are established and the returned identity set remains identical for all five updates.'),
 ('Verify that a nearby additional swimmer can establish a separate track.',
  'Body [10,10,90,90,.9,0]; add [75,0,110,35,.7,0] for two updates.',
  'Two tracks are returned and the original body ID is retained.'),
 ('Verify that a higher-confidence nested detection is not suppressed as a duplicate.',
  'Body [10,10,90,90,.6,0]; add nested [30,30,67,67,.95,0] for two updates.',
  'Two tracks are returned and include the original body ID.'),
]
for number,(description,test_data,expected) in enumerate(PYTHON_CONTRACTS,1):
    OVERRIDES[f'AI-UT-{number:03}-01']=dict(description=description,test_data=test_data,expected=expected,
        preconditions='A new CameraTracker uses high=.25, low=.1, new-track=.25, buffer=30, matching=.8 and fuse_score=true; detections are controlled.')

BROWSER_DATA={
 'review-warning':'LIFEGUARD session; Camera A / Area A; episode=acceptance-review; WARNING, track=1, confidence=.9, ratio=.9, box=[.1,.1,.3,.5]; https://example.test/verified-snapshot.jpg is delivered using the declared local image fixture.',
 'popup-lifecycle':'LIFEGUARD session; Camera A / Area A; WARNING then CRITICAL for episode=episode; clear observation; later CRITICAL episode=browser-after-auto-cancel. Track=1, confidence=.9, ratio=.9, box=[.1,.1,.3,.5]. Speech and HTTPS image delivery are controlled.',
 'manual-cancel':'LIFEGUARD session; selected zone="Bể lớn"; level="EMERGENCY"; empty description. Open activation confirmation and choose Huỷ.',
 'manual-confirm':'LIFEGUARD session; selected zone="Bể lớn"; level="EMERGENCY"; empty description; browser-generated clientRequestId. Confirm activation, then press Stop.',
 'history':'LIFEGUARD session; two manual activation payloads: {zone:"Acceptance East",level:"EMERGENCY",description:"Acceptance history drill"} and the same with zone="Acceptance West". Search="Acceptance East", source="Camera AI" then "Cứu hộ viên"; unmatched query="does-not-exist".',
 'thresholds':'ADMIN session; save confidenceThreshold=.83; attempt warningRatio=.95; other fields retain the loaded configuration. Reload and switch to a supplied LIFEGUARD session.',
 'threshold-effect':'ADMIN session; initial confidenceThreshold=.9; controlled track=threshold-track, class=drowning, confidence=.8, box=[.1,.1,.3,.5] at seconds=0,1,2. Save .7 through the form; feed the same inputs at seconds=3,4,5.',
 'identity-switch':'Initial LIFEGUARD session; WARNING episode=browser-account-switch. Replace the supplied session with CUSTOMER, request /api/alerts, then inject CRITICAL episode=browser-after-account-switch.',
 'roles':'Supplied ADMIN/LIFEGUARD/CUSTOMER/SALES browser sessions; WARNING episode=role-matrix; generated Browser edge camera / Browser Edge Pool; track=1, confidence=.9, box=[.1,.1,.3,.5].',
 'stale-http':'ADMIN/LIFEGUARD sessions; episode=stale-http; WARNING response is held at the real HTTP boundary, followed by CRITICAL for the same episode; release the original response unchanged.',
 'expiry':'Episode=timer-renew; WARNING; matching camera-risk metadata renewed every 400ms for more than 11s; then another-camera update followed by unavailable evidence. Existing fallback=10s.',
 'co-view':'ADMIN and LIFEGUARD sessions; CRITICAL episode=old-modal; native loopback video; no compatible live risk pixels initially; matching metadata is renewed every 400ms during the second-viewer check.',
 'speech':'CRITICAL episode=speech-once; acknowledge it, reload the browser, rebroadcast incident_created and update snapshot to https://example.test/updated-image.jpg. Speech is observed through a stub.',
 'no-speech':'LIFEGUARD session with Speech API removed; CRITICAL episode=no-speech; reviewed severity=CRITICAL.',
 'reconnect':'LIFEGUARD session; Hub negotiation blocked while genuine HTTP polling remains active; WARNING then CRITICAL episode=reconnect; stale acknowledgement request expectedSeverity=WARNING.',
 'logout':'LIFEGUARD session; WARNING episode=logout-video; open native view; clear the supplied auth session, then restore the same fixture identity and JWT. No login form is exercised.',
 'manual-timeout':'LIFEGUARD session; default zone="Bể lớn", level=EMERGENCY, empty description; generated clientRequestId; HTTP/Hub echo; configured local alarm timeout=30s.',
 'manual-network':'LIFEGUARD session; entire browser context is set offline; default zone="Bể lớn", level=EMERGENCY, empty description. Confirm activation, observe the unsaved local alarm, Stop, then restore networking.',
 'overlay':'LIFEGUARD session; native Browser edge camera; controlled overlay-track / overlay-fixture, CRITICAL, confidence=.9, box=[.1,.1,.4,.5]. Metadata variants: matching captured RTP; observedAt-3s; RTP+9000000; new empty tracking session.',
 'list':'LIFEGUARD session; native Browser edge camera. CRITICAL episodes: list-dismissed, list-new-episode, list-other-track, list-manual-cancel and list-acknowledged. Analysis variants: present, cleared, new-episode and other-track; one generated alert ID per saved episode.',
}

EXPIRY_CONTRACTS={
 'MSA-AL-UT-024-01':('Warning at T-30s; matching risk at T, then Offline.', 'Matching risk keeps the old alert active. Offline at T+9.999s is not expired; T+10s is expired.'),
 'MSA-AL-UT-025-01':('Warning created/observed at T; valid clear frame at T.', 'The first valid clear observation expires the recent warning immediately.'),
 'MSA-AL-UT-026-01':('Warning created/observed at T-1s; clear frame observed at T-7s.', 'The stale clear frame does not cancel the recent warning at T.'),
 'MSA-AL-UT-026-02':('Warning created/observed at T-1s; clear frame at T references a different generated camera GUID.', 'Another camera cannot cancel the recent warning at T.'),
 'MSA-AL-UT-026-03':('Warning created/observed at T-1s; clear frame observed at T-2s.', 'The pre-alert clear frame does not cancel the recent warning at T.'),
 'MSA-AL-UT-027-01':('Warning at T-30s; current frame contains track="other", not the warning track.', 'Another track does not retain the expired alert; expiry is true.'),
 'MSA-AL-UT-028-01':('Warning at T-30s; ActiveRiskTrackIds=[track]; no matching current detection/risk.', 'A latched track without a current detection does not renew fallback; the alert is expired.'),
 'MSA-AL-UT-029-01':('Warning created/observed at T; current track="track" now has episode="new-episode".', 'The new episode cannot retain the old alert; expiry is true immediately.'),
 'MSA-AL-UT-030-01':('Warning created/observed at T; only current track="other" remains.', 'A valid fresh frame confirming loss of the warning track expires it immediately.'),
 'MSA-AL-UT-031-01':('Warning at T-30s; matching risk at T and T+9s; then Offline.', 'Both risk observations keep the alert active. Fallback is renewed from T+9s: not expired at T+18.999s; expired at T+19s.'),
 'MSA-AL-UT-032-01':('Warning at T-30s; matching risk at T; evaluate stale risk at T+10s, then a future frame at T+11s while now=T+10s.', 'The original risk is initially active. Neither stale nor future evidence renews fallback; expiry is true at T+10s.'),
}

def author(case):
    source=case['source'];method=case['method'];group=section(case)
    title=words(method)
    abbreviations={'http':'HTTP','api':'API','rtsp':'RTSP','rtp':'RTP','ffmpeg':'FFmpeg','webrtc':'WebRTC','ai':'AI',
        'jpeg':'JPEG','onnx':'ONNX','id':'ID','guid':'GUID','jwt':'JWT','admin':'ADMIN','lifeguard':'LIFEGUARD',
        'customer':'CUSTOMER','sales':'SALES','warning':'WARNING','critical':'CRITICAL','cancelled':'CANCELLED','acknowledged':'ACKNOWLEDGED'}
    sentence=' '.join(abbreviations.get(w.lower(),w.lower()) for w in title.split())
    description='Verify that '+sentence+'.'
    parts=method.split('_')
    subjects={'SearchCameras':'camera search','CameraSearch':'camera search','Observe':'the risk engine','IsValid':'threshold validation',
        'AuthorizeSafetyEndpoint':'the safety authorization policy','ValidateCameraSearch':'camera-search validation',
        'GetAlertDetails':'alert detail retrieval','GetIncidentDetails':'incident detail retrieval',
        'AcknowledgeAlert':'alert acknowledgement','CancelAlert':'alert cancellation','HandleAsync':'alert handling',
        'GetSafetyResource':'the safety API','GetSafetyThresholds':'threshold retrieval','SaveSafetyThresholds':'threshold updates'}
    if len(parts)>=3 and parts[0] in subjects:
        condition=words(' '.join(parts[1:-1])).lower();ending=words(parts[-1]).lower()
        description=f'Verify that {subjects[parts[0]]} {ending} when {condition}.'
    if case['framework']=='node':description='Verify that '+method.rstrip('.')+'.'
    if case.get('acceptance'):
        actor='an administrator' if case['acceptance']['actor'].startswith('ADMIN;') or case['acceptance']['actor']=='ADMIN' else 'authorized operators' if ' and ' in case['acceptance']['actor'] else 'a lifeguard'
        objective=case['acceptance']['objective']
        description=f'Verify that {actor} can {objective[0].lower()+objective[1:]}.'
    results=[]
    for detail in source.get('assertion_details',[dict(code=a,guards=[]) for a in source['assertions']]):
        narrated=outcome(detail['code'],source['parameters'])
        if narrated:results.append(('When '+ '; '.join(label(g) for g in detail['guards'])+': ' if detail['guards'] else '')+narrated)
    for a in source.get('browser_assertions',[]):
        result=outcome(a['code'],source['parameters'])
        if result:results.append(('If the declared helper condition applies: ' if a.get('guards') else '')+result)
    if case.get('acceptance'):results=[case['acceptance']['outcome']]
    if not any(results):
        results=[title.rstrip('.')+'.']
    result=dict(description=description,test_data=inputs(case),preconditions=prerequisites(case),procedure=procedure(case),
        expected='\n'.join(dict.fromkeys(x for x in results if x)),subgroup=group,
        basis='Structured assertion/fixture narration with explicit reviewed contracts; exact source and unresolved conditions remain separately traceable.')
    scenario=next((d['value'] for d in source['declarations'] if d['name']=='browser scenario'),None)
    if case['id']=='CAM-AT-001-01':scenario='overlay'
    if case['id']=='MSA-AL-AT-002-01':scenario='list'
    if scenario in BROWSER_DATA:result['test_data']=BROWSER_DATA[scenario]+' Camera/alert/incident IDs and observedAt values are generated during isolated execution.'
    if case['id'] in EXPIRY_CONTRACTS:
        timeline,expected=EXPIRY_CONTRACTS[case['id']]
        result.update(test_data='T=2026-12-10T07:00:00Z; generated camera/warning GUIDs; track=track; episode=episode; risk ratio=.9; decision timestamp=1; box=[.1,.1,.9,.9]. '+timeline,
            expected=expected,preconditions='An isolated AlertExpiryTracker; controlled UTC observations; no worker or database is executed.',
            procedure=['Create the warning with the stated identity and timestamps.','Evaluate the declared incoming observations in order.','Check expiry at the stated inclusive/exclusive time boundary.'])
    result.update(OVERRIDES.get(case['id'],{}))
    if case['id'].startswith('AUTH-ST-001-'):
        hevc=case['source']['parameters'].get('hevc','false')
        result.update(description='Verify that wrong RTSP credentials produce an authentication failure.',
            test_data=f'Codec parameter HEVC={hevc}; host=127.0.0.1; server-assigned loopback port; username="camera-test"; password="wrong" (synthetic fixture); connection timeout=4 seconds.',
            preconditions='A local RTSP fixture requires authentication; only its loopback endpoint is allowed.',
            procedure=['Start the credential-protected RTSP fixture for the specified codec.','Prepare the camera using camera-test/wrong.','Inspect the connection exception and failure code.'],
            expected='Preparation throws CameraConnectionException with code AuthenticationFailed; the source is not accepted.')
    if case['id'].startswith('SC64-UT-EXP-'):
        kind=source['parameters'].get('kind','')
        result['test_data']='Controlled time T=2026-12-10T07:00:00Z; warning created/observed at T-30s; fixture-generated camera/warning GUIDs; track="track"; episode="episode"; risk ratio=.9; decision timestamp=1; box=[.1,.1,.9,.9]. '+(f'Arrival variant: {kind}.' if kind else '')
        result['procedure']=['Create the pending warning and accept its matching risk at T.','Apply the named out-of-order, duplicate, recovery or reconnection observations.','Evaluate the active/expired state at the specified source-time boundary.']
        result['expected']={
            'SC64-UT-EXP-001':'A clear frame observed at T-1s cannot cancel matching risk already accepted at T.',
            'SC64-UT-EXP-002':'Older active risk at T-1s does not renew the deadline: active at T+9.999s; expired at T+10s.',
            'SC64-UT-EXP-003':'A duplicate active frame at T does not renew the deadline: active at T+9.999s; expired at T+10s.',
            'SC64-UT-EXP-004':'Conflicting clear data at the same timestamp T cannot replace the first accepted risk; fallback expires at T+10s.',
            'SC64-UT-EXP-005':'A different episode at equal timestamp T cannot replace the first accepted observation; fallback expires at T+10s.',
            'SC64-UT-EXP-006':'A valid clear frame at T+1s immediately expires the warning after risk at T.',
            'SC64-UT-EXP-007':'A latched observation at T+2s followed by delayed risk at T+1s does not renew fallback; expiry occurs at T+10s.',
            'SC64-UT-EXP-008':'Offline at T+1s does not immediately cancel. A new session-2:episode using the same track at T+2s expires the session-1 warning.'}[case['id']]
    if case['id'].startswith('SC64-ST-AI-'):
        normal=case['id'].endswith('001')
        result.update(description='Verify '+('real inference and tracking without an alert during a labelled normal interval.' if normal else 'real-model WARNING-to-CRITICAL escalation with one alert, a persisted image and operator popup.'),
            test_data='Operator-supplied '+('NORMAL' if normal else 'DROWNING')+' manifest: exact video/model filenames and SHA256, labelledBy, source interval and testDurationSeconds (1..300), loopback RTSP URL. Effective thresholds are recorded unchanged; no fixture labels or expected detections are inferred from filenames.',
            procedure=['Validate label provenance, video/model checksums and declared source interval.','Start the actual application/ONNX/RTSP pipeline and open the real frontend using a test-issued ADMIN session.','Register the declared source, observe inference/tracking for the configured interval and inspect the required outcomes.'],
            expected='At least three distinct real AI frames and at least one tracked swimmer; no persisted alert in the labelled normal interval.' if normal else 'A WARNING popup and alert_created(WARNING) occur before alert_escalated(CRITICAL) with the same alert ID. One image-backed CRITICAL row references the correct camera/episode. Selected live video plays; details display the actual persisted Cloudinary image, which decodes. No Incident or human handler is created. Absence of any required outcome fails this scenario.')
    return result

def generate():
    data=load(HERE/'audit/report-data.json')
    specs={case['id']:author(case) for case in data['cases']}
    tracked=set(subprocess.check_output(['git','ls-files'],cwd=ROOT,text=True).splitlines())
    commit=subprocess.check_output(['git','rev-parse','HEAD'],cwd=ROOT,text=True).strip()
    for case in data['cases']:
        specs[case['id']]['source_url']=('Base reference only; current working-tree source is in the evidence package: '
            f'https://github.com/PtSon2204/Thanh-Minh-Smart-Pool-Management-System/blob/{commit}/{case["file"]}#L{case["source"]["line"]}'
            if case['file'] in tracked else 'Not published: new working-tree file; exact source is supplied in Code and Mapping and the evidence package.')
    issues=[]
    for case_id,spec in specs.items():
        for key in ('description','test_data','preconditions','procedure','expected'):
            if not spec[key]:issues.append([case_id,key,'Empty'])
        for key in ('description','procedure','expected','preconditions'):
            text=' '.join(spec[key]) if isinstance(spec[key],list) else spec[key]
            if re.search(r'Assert\.|assert\.|Mock\.Setup|DisposeAsync',text):issues.append([case_id,key,'Executable syntax in primary narrative',text])
    save(HERE/'audit/readable-case-specifications.json',specs)
    save(HERE/'audit/narrative-validation.json',dict(cases=len(specs),explicitly_reviewed_contracts=len(OVERRIDES),issues=issues))
    print('Authored',len(specs),'readable specifications;',len(issues),'narrative checks requiring review.')

if __name__=='__main__':generate()
