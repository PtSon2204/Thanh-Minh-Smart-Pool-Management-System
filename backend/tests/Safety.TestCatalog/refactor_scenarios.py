"""Reviewed scenario splits. Uses Roslyn spans, never regex to find C# method ends."""
import json, re, textwrap
from pathlib import Path

ROOT = Path(__file__).resolve().parents[3]
BASE = json.loads((ROOT / 'artifacts/safety-test-standardization/before.json').read_text(encoding='utf-8'))
changes = {}
mapping = []

def method(name, body, parameters='', attrs='[Fact]', async_=True):
    header = attrs.replace('\n', '\n    ')
    return header + '\n    public ' + ('async Task ' if async_ else 'void ') + name + '(' + parameters + ')\n    {\n' + textwrap.indent(textwrap.dedent(body).strip(), '        ') + '\n    }'

def change(old, blocks):
    candidates = [m for m in BASE['methods'] if m['name'] == old]
    assert len(candidates) == 1, old
    m = candidates[0]
    replacement = '\n\n    '.join(blocks)
    names = re.findall(r'public (?:async Task|void) (\w+)\(', replacement)
    changes.setdefault(m['file'], []).append((m, replacement))
    mapping.append({'original_method': old, 'source': m['file'], 'new_methods': names,
                    'reason': 'Separate independently arranged business/validation/authentication/authorization scenarios; dependent assertions retained.'})

def body(old):
    return next(m['body'][1:-1] for m in BASE['methods'] if m['name']==old)

# Alert detail: one success, one unknown resource, one authentication failure.
old = 'SafetyOperatorCanViewAlertDetailsAndUnknownAlertReturnsNotFound'
b = body(old)
happy = b[:b.index('        Assert.Equal(HttpStatusCode.NotFound,')] + '\n        await app.StopAsync();'
change(old, [method('GetAlertDetails_ExistingAlert_ReturnsOk', happy),
 method('GetAlertDetails_UnknownAlert_ReturnsNotFound', '''
 await using var app = await ApiAsync();
 using var client = new HttpClient { BaseAddress = new(app.Urls.Single()) };
 client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "ADMIN"));
 var response = await client.GetAsync($"/api/alerts/{Guid.NewGuid()}");
 Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
 await app.StopAsync();'''),
 method('GetAlertDetails_WithoutAuthentication_ReturnsUnauthorized', '''
 await using var app = await ApiAsync();
 Guid alertId;
 await using (var db = new SmartPoolDbContext(options))
     alertId = (await Repo(db).RecordAsync(Event("WARNING"), default)).Alert.Id;
 using var client = new HttpClient { BaseAddress = new(app.Urls.Single()) };
 var response = await client.GetAsync($"/api/alerts/{alertId}");
 Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
 await app.StopAsync();''')])

old = 'SafetyOperatorCanReadIncidentDetailsByIdAndUnknownIncidentReturnsNotFound'
b = body(old)
happy = b[:b.index('        Assert.Equal(HttpStatusCode.NotFound,')] + '\n        await app.StopAsync();'
change(old, [method('GetIncidentDetails_ExistingIncident_ReturnsOk', happy),
 method('GetIncidentDetails_UnknownIncident_ReturnsNotFound', '''
 await using var app = await ApiAsync();
 using var client = new HttpClient { BaseAddress = new(app.Urls.Single()) };
 client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "LIFEGUARD"));
 var response = await client.GetAsync($"/api/safety-alerts/incidents/{Guid.NewGuid()}");
 Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
 await app.StopAsync();'''),
 method('GetIncidentDetails_SalesRole_ReturnsForbidden', '''
 await using var app = await ApiAsync();
 var incidentId = Guid.NewGuid();
 await using (var db = new SmartPoolDbContext(options)) {
     db.Incidents.Add(new Incident { Id = incidentId, Title = "Rescue at main pool", Location = "Main Pool",
         SeverityLevel = "EMERGENCY", Status = "In Progress", ReportedBy = userId, IncidentTime = DateTime.UtcNow });
     await db.SaveChangesAsync();
 }
 using var client = new HttpClient { BaseAddress = new(app.Urls.Single()) };
 client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "SALES"));
 var response = await client.GetAsync($"/api/safety-alerts/incidents/{incidentId}");
 Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
 await app.StopAsync();''')])

old = 'SafetyOperatorCanViewFilteredIncidentHistory'
b = body(old)
happy = b[:b.index('        client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "SALES"));')] + '\n        await app.StopAsync();'
attrs = '[Theory]\n' + '\n'.join('[InlineData("'+r+'")]' for r in ['ADMIN','Admin','admin','LIFEGUARD','Lifeguard','lifeguard'])
change(old, [method('GetIncidentHistory_AllowedRole_ReturnsFilteredPage', happy, 'string role', attrs),
 method('GetIncidentHistory_SalesRole_ReturnsForbidden', '''
 await using var app = await ApiAsync();
 using var client = new HttpClient { BaseAddress = new(app.Urls.Single()) };
 client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "SALES"));
 Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/safety-alerts/incidents")).StatusCode);
 await app.StopAsync();''')])

old = 'LifeguardCanActivateRescueAlertAndInvalidOrUnauthorizedRequestsAreRejected'
b = body(old)
start = b.index('        var response = await client.PostAsJsonAsync')
happy = '''await using var app = await ApiAsync();
using var client = new HttpClient { BaseAddress = new(app.Urls.Single()) };
client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "LIFEGUARD"));
var request = new { zone = "Main Pool", level = "EMERGENCY", description = "Rescue required" };
''' + b[start:]
negative = []
for suffix, role, zone, status in [('WithoutAuthentication',None,'Main Pool','Unauthorized'),('SalesRole','SALES','Main Pool','Forbidden'),('BlankZone','LIFEGUARD',' ','BadRequest')]:
    negative.append(method('ActivateRescue_'+suffix+'_Returns'+status, f'''
    await using var app = await ApiAsync();
    using var client = new HttpClient {{ BaseAddress = new(app.Urls.Single()) }};
    {f'client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "{role}"));' if role else ''}
    var response = await client.PostAsJsonAsync("/api/safety-alerts/activate", new {{ zone = "{zone}", level = "EMERGENCY", description = "Rescue required" }});
    Assert.Equal(HttpStatusCode.{status}, response.StatusCode);
    await using var verify = new SmartPoolDbContext(options);
    Assert.Empty(await verify.Incidents.ToListAsync());
    await app.StopAsync();'''))
change(old, [method('ActivateRescue_LifeguardRequest_PersistsPendingIncident', happy)] + negative)

# Both actions need their own missing-body, stale-review and reviewed success cases.
for old, action in [('CancelFromStaleWarningPopup_RequiresReviewOfEscalatedCritical','cancel'), ('WarningPopupEscalatedBeforeClick_RequiresReviewInsteadOfCreatingAnIncident','acknowledge')]:
    blocks=[]
    for condition, severity, expected in [('MissingSeverity',None,'BadRequest'),('StaleWarningSeverity','WARNING','Conflict'),('ReviewedCriticalSeverity','CRITICAL','OK')]:
        act = f'client.PatchAsync($"/api/alerts/{{id}}/{action}", null)' if severity is None else f'client.PatchAsJsonAsync($"/api/alerts/{{id}}/{action}", new {{ expectedSeverity = "{severity}" }})'
        extra = ''
        if expected=='Conflict' and action=='acknowledge':
            extra='using var conflict = JsonDocument.Parse(await response.Content.ReadAsStringAsync());\nAssert.Equal("CRITICAL", conflict.RootElement.GetProperty("alert").GetProperty("severity").GetString());'
        extra += f'''
        await using var verify = new SmartPoolDbContext(options);
        var warning = await verify.Warnings.AsNoTracking().SingleAsync(x => x.Id == id);
        Assert.Equal("{('ACKNOWLEDGED' if action=='acknowledge' else 'CANCELLED') if expected=='OK' else 'PENDING'}", warning.Status);
        Assert.Equal("CRITICAL", warning.SeverityLevel);
        {('Assert.Equal(1, await verify.Incidents.CountAsync(x => x.WarningId == id));' if action=='acknowledge' else 'Assert.Empty(await verify.Incidents.ToListAsync());') if expected=='OK' else 'Assert.Null(warning.IncidentId); Assert.Empty(await verify.Incidents.ToListAsync());'}'''
        blocks.append(method(('AcknowledgeAlert' if action=='acknowledge' else 'CancelAlert')+'_'+condition+'_Returns'+expected, f'''
        await using var app = await ApiAsync();
        try {{
            using var client = new HttpClient {{ BaseAddress = new(app.Urls.Single()) }};
            client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "ADMIN"));
            Guid id;
            await using (var db = new SmartPoolDbContext(options)) {{
                var repo = Repo(db);
                id = (await repo.RecordAsync(Event("WARNING"), default)).Alert.Id;
                Assert.Equal(id, (await repo.RecordAsync(Event("CRITICAL"), default)).Alert.Id);
            }}
            var response = await {act};
            Assert.Equal(HttpStatusCode.{expected}, response.StatusCode);
            {extra}
        }} finally {{ await app.StopAsync(); }}'''))
    change(old,blocks)

old='AcknowledgeCriticalLive_PersistsInIncidentHistory_AndCannotCreateDuplicate'
b=body(old)
happy=re.sub(r'        Assert.Equal\(HttpStatusCode.Conflict,.*?\n','',b)
change(old,[method('AcknowledgeCritical_AllowedRole_PersistsLinkedIncidentHistory',happy,'string role','[Theory]\n[InlineData("ADMIN")]\n[InlineData("LIFEGUARD")]'),
method('AcknowledgeCritical_AlreadyAcknowledged_ReturnsConflictWithoutDuplicate', '''
await using var app = await ApiAsync();
using var client = new HttpClient { BaseAddress = new(app.Urls.Single()) };
client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, role));
Guid alertId;
await using (var db = new SmartPoolDbContext(options))
    alertId = (await Repo(db).RecordAsync(Event("CRITICAL"), default)).Alert.Id;
Assert.Equal(HttpStatusCode.OK, (await client.PatchAsJsonAsync($"/api/alerts/{alertId}/acknowledge", new { expectedSeverity = "CRITICAL" })).StatusCode);
var duplicate = await client.PatchAsJsonAsync($"/api/alerts/{alertId}/acknowledge", new { expectedSeverity = "CRITICAL" });
Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
await using var verify = new SmartPoolDbContext(options);
Assert.Equal(1, await verify.Incidents.CountAsync(row => row.WarningId == alertId && row.CameraId == cameraId));
var incident = await verify.Incidents.SingleAsync(row => row.WarningId == alertId);
Assert.Equal(incident.Id, (await verify.Warnings.AsNoTracking().SingleAsync(row => row.Id == alertId)).IncidentId);
await app.StopAsync();''','string role','[Theory]\n[InlineData("ADMIN")]\n[InlineData("LIFEGUARD")]')])

# Unit loops over independent inputs become independently discoverable theory rows.
change('InvalidFilterBounds_RejectBeforeReadingAlerts',[method('GetAlerts_InvalidFilter_RejectsBeforeReadingAlerts','''
var service = new Mock<ISafetyMonitoringService>(MockBehavior.Strict);
var handler = new GetAlertsHandler(service.Object, Mock.Of<ICurrentUser>());
var now = DateTimeOffset.UtcNow;
var query = invalidField switch {
    "time" => new GetAlertsQuery(FromTime: now, ToTime: now.AddSeconds(-1)),
    "severity" => new GetAlertsQuery(Severity: "NORMAL"),
    _ => new GetAlertsQuery(Area: new string('a', 201)) };
await Assert.ThrowsAsync<ArgumentException>(() => handler.Handle(query, default));
service.VerifyNoOtherCalls();''','string invalidField','[Theory]\n[InlineData("time")]\n[InlineData("severity")]\n[InlineData("area")]')])

old='SingleFrameAndLowConfidence_DoNotTrigger'
change(old,[method('Observe_SingleDrowningFrame_DoesNotTrigger','''
var engine = new RiskDecisionEngine(new());
Assert.Empty(engine.Observe(0, [Detection()]));''',async_=False),
method('Observe_SustainedLowConfidence_DoesNotTrigger','''
var engine = new RiskDecisionEngine(new());
for (var t = 1; t < 15; t++) Assert.Empty(engine.Observe(t, [Detection(confidence: .59)]));
Assert.Empty(engine.Observe(15, []));''',async_=False)])

old='HttpEndpoints_EnforceRoles_JwtAndQueryValidation'
b=body(old)
ui=b[b.index('        var uiScript ='):b.rindex('        await app.StopAsync();')]
change(old,[
method('GetSafetyResource_Anonymous_ReturnsUnauthorized','''
await using var app = await ApiAsync();
using var client = new HttpClient { BaseAddress = new(app.Urls.Single()) };
Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(path)).StatusCode);
await app.StopAsync();''','string path','[Theory]\n[InlineData("/api/cameras")]\n[InlineData("/api/alerts")]'),
method('GetSafetyResource_SalesRole_ReturnsForbidden','''
await using var app = await ApiAsync();
using var client = new HttpClient { BaseAddress = new(app.Urls.Single()) };
client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "SALES"));
Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(path)).StatusCode);
await app.StopAsync();''','string path','[Theory]\n[InlineData("/api/cameras")]\n[InlineData("/api/alerts")]'),
method('GetSafetyResource_AllowedRole_ReturnsOk','''
await using var app = await ApiAsync();
using var client = new HttpClient { BaseAddress = new(app.Urls.Single()) };
client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, role));
Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(path)).StatusCode);
await app.StopAsync();''','string role, string path','[Theory]\n'+ '\n'.join(f'[InlineData("{r}", "{p}")]' for r,p in [('LIFEGUARD','/api/alerts'),('LIFEGUARD','/api/cameras'),('ADMIN','/api/cameras'),('Admin','/api/alerts')])),
method('GetSafetyResource_InvalidQuery_ReturnsBadRequest','''
await using var app = await ApiAsync();
using var client = new HttpClient { BaseAddress = new(app.Urls.Single()) };
client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "ADMIN"));
Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(path)).StatusCode);
await app.StopAsync();''','string path','[Theory]\n[InlineData("/api/cameras?page=0")]\n[InlineData("/api/alerts?status=invalid")]'),
method('SafetyBrowser_ConfiguredLegacyHarness_EnforcesOperatorAccess','''
await using var app = await ApiAsync();
''' + ui + '\n await app.StopAsync();',attrs='[SafetyLegacyUiFact]')])

old='ThresholdsEndpoint_ReadsForOperators_WritesForAdmins_AndHotReloads'
b=body(old)
happy=b[b.index('        // Admin sửa được:'):b.index('        // Giá trị không hợp lệ')]
happy='''await using var app = await ApiAsync();
using var client = new HttpClient { BaseAddress = new(app.Urls.Single()) };
const string path = "/api/thresholds/safety-monitoring";
''' + happy + '\n await app.StopAsync();'
invalid=b[b.index('        var invalid ='):]
blocks=[method('SaveSafetyThresholds_AdminRequest_CommitsVersionAndHotReloads',happy)]
for condition,role,status in [('Anonymous',None,'Unauthorized'),('SalesRole','SALES','Forbidden'),('Lifeguard','LIFEGUARD','OK')]:
 blocks.append(method('GetSafetyThresholds_'+condition+'_Returns'+status,f'''
 await using var app = await ApiAsync();
 using var client = new HttpClient {{ BaseAddress = new(app.Urls.Single()) }};
 {f'client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "{role}"));' if role else ''}
 Assert.Equal(HttpStatusCode.{status}, (await client.GetAsync("/api/thresholds/safety-monitoring")).StatusCode);
 await app.StopAsync();'''))
blocks.append(method('SaveSafetyThresholds_Lifeguard_ReturnsForbidden','''
await using var app = await ApiAsync();
using var client = new HttpClient { BaseAddress = new(app.Urls.Single()) };
client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "LIFEGUARD"));
Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync("/api/thresholds/safety-monitoring", new {
 confidenceThreshold = 0.7, warningRatio = 0.5, criticalRatio = 0.9, recoveryRatio = 0.2,
 criticalHoldSeconds = 3, recoveryHoldSeconds = 5, cooldownSeconds = 15, windowSeconds = 5,
 maxObservationGapSeconds = 3, minObservations = 3 })).StatusCode);
await app.StopAsync();'''))
blocks.append(method('SaveSafetyThresholds_ConfidenceAboveOne_ReturnsBadRequest','''
await using var app = await ApiAsync();
using var client = new HttpClient { BaseAddress = new(app.Urls.Single()) };
client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "ADMIN"));
const string path = "/api/thresholds/safety-monitoring";
''' + invalid))
change(old,blocks)

old='RejectedAlertAction_DoesNotChangePendingWarning_AndMissingAlertReturns404'
b=body(old)
prefix=b[:b.index('            foreach (var action')]
verify=b[b.index('            await using var verify'):]
invalid=prefix+'''\n            Assert.Equal(HttpStatusCode.BadRequest, (await client.PatchAsJsonAsync($"/api/alerts/{id}/{action}", new { expectedSeverity = severity })).StatusCode);\n'''+verify
missing=prefix+'''\n            Assert.Equal(HttpStatusCode.NotFound, (await client.PatchAsJsonAsync($"/api/alerts/{Guid.NewGuid()}/{action}", new { expectedSeverity = "CRITICAL" })).StatusCode);\n'''+verify
change(old,[method('HandleAlert_InvalidExpectedSeverity_ReturnsBadRequestWithoutMutation',invalid,'string action, string? severity','[Theory, Trait("PlanId", "RISK-06")]\n'+'\n'.join(f'[InlineData("{a}", {s})]' for a in ['acknowledge','cancel'] for s in ['null','""','"INVALID"'])),
method('HandleAlert_UnknownAlert_ReturnsNotFoundWithoutMutation',missing,'string action','[Theory, Trait("PlanId", "RISK-06")]\n[InlineData("acknowledge")]\n[InlineData("cancel")]')])

old='LegacyImagelessAlert_RejectsAcknowledgement_ButAllowsCancellationWithoutIncident'
b=body(old)
start=b.index('            Assert.Equal(System.Net.HttpStatusCode.Conflict')
prefix=b[:start]
ending='\n        } finally { await app.StopAsync(); }\n'
ack=prefix+b[start:b.index('            Assert.Equal(System.Net.HttpStatusCode.OK')]+'''\n            await using var verify = new SmartPoolDbContext(options);
            Assert.Empty(await verify.Incidents.ToListAsync());'''+ending
cancel=prefix+b[b.index('            Assert.Equal(System.Net.HttpStatusCode.OK'):]
change(old,[method('AcknowledgeAlert_LegacyMissingImage_ReturnsConflictWithoutMutation',ack),method('CancelAlert_LegacyMissingImage_CancelsWithoutIncident',cancel)])

old='History_DelegatesValidatedFiltersAndPagingToTheDatabaseReader'
b=body(old)
good=b[:b.index('        await Assert.ThrowsAsync')]+'\n        reader.VerifyNoOtherCalls();'
change(old,[method('GetIncidentHistory_ValidatedQuery_DelegatesToReader',good),method('GetIncidentHistory_PageSizeAboveMaximum_RejectsBeforeReader','''
var reader = new Mock<ISafetyIncidentReader>(MockBehavior.Strict);
await Assert.ThrowsAsync<ArgumentException>(() => new GetSafetyIncidentsHandler(reader.Object).Handle(new() { PageSize = 101 }, default));
reader.VerifyNoOtherCalls();''')])

old='SimulatorRetry_IsFast_AndPhysicalCameraKeepsConfiguredDelay'
change(old,[method('GetReconnectDelay_Simulator_ClampsConfiguredDelay','''
var options = new CameraOptions { ReconnectDelaySeconds = 7, SimulatorReconnectDelayMilliseconds = milliseconds };
Assert.Equal(TimeSpan.FromMilliseconds(expected), options.GetReconnectDelay(true));''','int milliseconds, int expected','[Theory]\n[InlineData(250, 250)]\n[InlineData(0, 100)]\n[InlineData(60000, 2000)]',False),
method('GetReconnectDelay_PhysicalCamera_UsesConfiguredSeconds','''
var options = new CameraOptions { ReconnectDelaySeconds = 7 };
Assert.Equal(TimeSpan.FromSeconds(7), options.GetReconnectDelay(false));''',async_=False)])

old='Validator_RequiresCameraConfigurationAndRejectsConfigurationOnOtherGroups'
commands=[('MissingCameraConfiguration','new CreateEquipmentCommand { Name = "Camera", Category = "Camera" }',False),
('CameraConfigurationOnPump','new CreateEquipmentCommand { Name = "Pump", Category = "Pump", CameraConnection = new() }',False),
('LowercaseCameraCategory','new CreateEquipmentCommand { Name = "Camera", Category = "camera", CameraConnection = new() { StreamUrl = "rtsp://127.0.0.1:554/live" } }',True),
('CredentialsInStreamUrl','new CreateEquipmentCommand { Name = "Camera", Category = "Camera", CameraConnection = new() { StreamUrl = "rtsp://user:password@127.0.0.1:554/live" } }',False)]
change(old,[method('ValidateCamera_'+n+('_AcceptsRequest' if valid else '_RejectsRequest'),f'var validator = new CreateEquipmentValidator();\nAssert.{"True" if valid else "False"}(validator.Validate({cmd}).IsValid);',async_=False) for n,cmd,valid in commands])

old='AddressPolicy_DefaultDeniesAndDoesNotTrustUnpinnedHostnames'
b=body(old)
point=b.index('        await Assert.ThrowsAsync',b.index('        await Assert.ThrowsAsync')+1)
change(old,[method('ValidateAddress_NoAllowlist_RejectsLoopback',b[:point]),method('ValidateAddress_UnpinnedHostname_RejectsHostname',b[point:])])

old='IncidentReader_ExecutesLegacyProjectionFiltersCountsAndPaginationInPostgres'
b=body(old)
seed=b[:b.index('        var reader =')]
seed=seed.replace('        await using var db = new SmartPoolDbContext(options);','')
helper='''private async Task<(Guid ManualId, DateTime Time)> SeedIncidentReaderRowsAsync(SmartPoolDbContext db)
    {'''+seed+'''\n        return (manualId, time);
    }'''
setup='''await using var db = new SmartPoolDbContext(options);
var (manualId, time) = await SeedIncidentReaderRowsAsync(db);
var reader = new SafetyIncidentReader(db);
'''
boundaries=['        var all =','        var manual =','        var byCode =','        var camera =','        var second =','        var empty =']
names=['SearchIncidents_FirstPage_ReturnsSummaryBeforePagination','SearchIncidents_ManualResolvedProfile_ReturnsNormalizedProjection','SearchIncidents_IncidentCode_ReturnsMatchingIncident','SearchIncidents_CameraSeverityAndTimeRange_ReturnsMatchingIncident','SearchIncidents_SecondPage_ReturnsNextIncident','SearchIncidents_UnmatchedSearch_ReturnsEmptyPage']
blocks=[]
for i,(boundary,name) in enumerate(zip(boundaries,names)):
 segment=b[b.index(boundary):b.index(boundaries[i+1]) if i+1<len(boundaries) else len(b)]
 if i==2: segment='var row = (await reader.SearchAsync(new() { SourceType = "lifeguard", Search = "nguyễn an", Status = "resolved" }, default)).Items.Single();\n'+segment
 blocks.append(method(name,setup+segment))
blocks[-1]+='\n\n    '+helper
change(old,blocks)

old='CameraSearch_MatchesOnlyNameOrLocationIgnoringCaseAndWhitespace'
b=body(old)
prefix=b[:b.index('        foreach (var search')]
change(old,[method('SearchCameras_NameOrLocationQuery_ReturnsMatchingRows',prefix+'''
var result = await repository.ListAsync(new(Search: search), default);
Assert.Equal(expected, result.TotalCount);
Assert.Equal(expected, result.Items.Count());
if (expected == 1) Assert.Equal(cameraId, Assert.Single(result.Items).Id);
else Assert.Empty(result.Items);''','string search, int expected','[Theory]\n[InlineData(" CAM ERA a ", 1)]\n[InlineData(" ar ea A ", 1)]\n[InlineData("no matching camera", 0)]\n[InlineData("a.*", 0)]')])

old='AlertDetails_ShowHandlerProfileNameWithUsernameFallback'
b=body(old)
prefix=b[:b.index('        Assert.Null(alert.Alert.HandledByName);')]
change(old,[method('GetAlert_UnhandledWarning_HasNoHandlerName',prefix+'\nAssert.Null(alert.Alert.HandledByName);'),
method('GetAlert_HandledWarning_UsesProfileName',prefix+'''
var handled = await service.HandleAsync(alert.Alert.Id, "ACKNOWLEDGED", userId, true, default);
Assert.Equal(userId, handled.HandledBy);
Assert.Equal("Nguyễn Văn An", handled.HandledByName);'''),
method('GetAlert_HandlerProfileRemoved_FallsBackToUsername',prefix+'''
await service.HandleAsync(alert.Alert.Id, "ACKNOWLEDGED", userId, true, default);
await db.UserProfiles.Where(x => x.UserId == userId).ExecuteDeleteAsync();
Assert.Equal("monitoring-test", (await service.GetAsync(alert.Alert.Id, userId, true, default)).HandledByName);''')])

old='OutboxIsBoundedAndInvalidJpegIsNotAccepted'
b=body(old)
invalid=b[:b.index('        for (var i')]
capacity='var queue = Queue();\n'+b[b.index('        for (var i'):]
change(old,[method('StageSnapshot_InvalidSourceJpeg_RejectsWithoutStaging',invalid),method('StageSnapshot_FullOutbox_RejectsSeventeenthJob',capacity)])

old='LiveStaging_ReusesRenderedPixels_AndRecoveryPrioritisesLiveCritical'
b=body(old)
good=b[:b.index('        await Assert.ThrowsAsync<ArgumentException>')]
change(old,[method('RecoverSnapshots_StagedFrames_PrioritizesCriticalAndPreservesPixels',good),
method('StageSnapshot_InvalidRenderedJpeg_RejectsWithoutStaging','''
var queue = Queue();
byte[] source = [0xff, 0xd8, 1, 0xff, 0xd9];
await Assert.ThrowsAsync<ArgumentException>(() => queue.StageAsync(Command(), source, default, [1, 2, 3, 4]));''')])

old='Search_NormalizesWhitespaceAndChecksNormalizedLength'
change(old,[method('NormalizeCameraSearch_EmbeddedWhitespace_RemovesWhitespace','''
Assert.Equal("camera2", GetCameraListValidator.NormalizeSearch(" ca\\tmera \\n2 "));''',async_=False),
method('ValidateCameraSearch_NormalizedLengthAtLimit_AcceptsSearch','''
var validator = new GetCameraListValidator();
Assert.True(validator.Validate(new GetCameraListQuery(Search: string.Concat(Enumerable.Repeat("a ", 200)))).IsValid);''',async_=False),
method('ValidateCameraSearch_LengthAboveLimit_RejectsSearch','''
var validator = new GetCameraListValidator();
Assert.False(validator.Validate(new GetCameraListQuery(Search: new string('a', 201))).IsValid);''',async_=False)])

old='SafetyEndpoints_ApplyTheSameCaseInsensitiveOperatorBoundary'
b=body(old)
loop=b.index('        foreach (var action')
prefix=b[:loop]
inner=b[b.index('            var metadata ='):b.rfind('        }')]
attrs='[Theory]\n'+'\n'.join(f'[InlineData("{role}", {str(expected).lower()}, "{action}")]' for role,expected in [('ADMIN',True),('Admin',True),('admin',True),('LIFEGUARD',True),('Lifeguard',True),('lifeguard',True),('CUSTOMER',False),('SALES',False),('COACH',False)] for action in ['ActivateAlert','GetIncidents','GetIncidentById'])
change(old,[method('AuthorizeSafetyEndpoint_RoleAndAction_EnforcesOperatorBoundary',prefix+inner,'string role, bool expected, string action',attrs)])

old='Subscribe_AllowedRolesJoinOnlyRequestedCameraGroup'
b=body(old)
good=b[:b.index('        // ID rỗng')]
change(old,[method('SubscribeCamera_AllowedRole_JoinsRequestedGroup',good,'string role','[Theory]\n[InlineData("ADMIN")]\n[InlineData("LIFEGUARD")]'),
method('SubscribeCamera_EmptyCameraId_RejectsWithoutJoiningGroup','''
var (hub, groups) = Create(role);
await Assert.ThrowsAsync<HubException>(() => hub.SubscribeCameraAnalysis(Guid.Empty));
groups.Verify(x => x.AddToGroupAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
''','string role','[Theory]\n[InlineData("ADMIN")]\n[InlineData("LIFEGUARD")]')])

old='Subscribe_RejectsRolesWithoutCameraPermission'
b=body(old)
change(old,[method('SubscribeCamera_WithoutRole_RejectsWithoutJoiningGroup',b.replace('Create(role)','Create(null)')),
method('SubscribeCamera_SalesRole_RejectsWithoutJoiningGroup',b.replace('Create(role)','Create("SALES")'))])

old='ConnectedCamera_TakesPriorityOverOfflineWorkers_AndExpiredDisconnectsReleaseSlots'
b=body(old)
at=b.index('        Assert.Equal(new[] { connected }')
prefix=b[:at]
change(old,[method('SelectLiveCamera_ConnectedCandidate_TakesPriorityOverOfflineWorker',prefix+'''Assert.Equal(new[] { connected }, LiveCameraSelection.Select(candidates, running, 1, now, TimeSpan.FromSeconds(15)));''',async_=False),
method('SelectLiveCamera_DisconnectedWithinGrace_RetainsWorker',prefix+'''Assert.Equal(new[] { offline }, LiveCameraSelection.Select(candidates.Take(1), running, 1, now, TimeSpan.FromSeconds(15)));''',async_=False),
method('SelectLiveCamera_DisconnectedBeyondGrace_ReleasesSlot',prefix+'''Assert.Empty(LiveCameraSelection.Select(candidates.Take(1), running, 1, now.AddSeconds(16), TimeSpan.FromSeconds(15)));''',async_=False)])

old='CriticalLiveAcknowledgement_CreatesOneIncident_AndPublishesOnlyAfterCommit'
b=body(old)
happy=b[:b.index('        await Assert.ThrowsAsync<MonitoringConflictException>')]+'''\n        notifications.Verify(x => x.SendToGroupAsync("safety-operators", "incident_created", It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Once);'''
duplicate='''var user = Guid.NewGuid();
await Service.HandleAsync(warning.Id, "ACKNOWLEDGED", user, true, default, "CRITICAL");
'''+b[b.index('        await Assert.ThrowsAsync<MonitoringConflictException>'):]
change(old,[method('HandleCriticalAlert_FirstAcknowledgement_PublishesLinkedIncidentAfterCommit',happy),method('HandleCriticalAlert_RepeatedAcknowledgement_RejectsWithoutDuplicateIncident',duplicate)])

old='UTC_IN03_Filters_CriticalUrgentAndInProgress_FilterRecentListProperly'
b=body(old)
prefix=b[:b.index('        var criticalOnly')]
critical=b[b.index('        var criticalOnly'):b.index('        var inProgressOnly')]
progress=b[b.index('        var inProgressOnly'):]
change(old,[method('GetIncidentStatistics_CriticalUrgentFilter_ReturnsOnlyCriticalIncident',prefix+critical),method('GetIncidentStatistics_InProgressFilter_ReturnsOnlyInProgressIncident',prefix+progress)])

old='AlertFilters_ApiReturnsDatabaseOptionsAndHandlerName'
b=body(old)
prefix=b[:b.index('            using var filters')]
middle=b[b.index('            using var filters'):b.index('            using var list')]
end='\n        } finally { await app.StopAsync(); }'
change(old,[method('GetAlertFilterOptions_HandledWarning_ReturnsStoredOptions',prefix+middle+end),method('ListAlerts_HandledWarning_ReturnsHandlerProfile',prefix+b[b.index('            using var list'):])])

old='AlertFilters_UseDatabaseOptionsAndCombineBeforePagination'
b=body(old)
seed=b[:b.index('        var repository =')].replace('        await using var db = new SmartPoolDbContext(options);','')
helper='''private async Task<(RiskWriteResult First, DateTime Observed)> SeedAlertFilterRowsAsync(SmartPoolDbContext db)
    {'''+seed+'''\n        return (first, observed);
    }'''
setup='''await using var db = new SmartPoolDbContext(options);
var (first, observed) = await SeedAlertFilterRowsAsync(db);
var repository = new MonitoringRepository(db);
'''
opts=b[b.index('        var filters ='):b.index('        var query =')]
query=b[b.index('        var query ='):b.index('        var page =')]
page=b[b.index('        var page ='):b.index('        Assert.Empty((await repository.ListAsync(query with { Area')]
area='Assert.Empty((await repository.ListAsync(query with { Area = "Area B" }, userId, true, default)).Items);'
date='Assert.Empty((await repository.ListAsync(query with { FromTime = new DateTimeOffset(observed.AddMilliseconds(1)), ToTime = null }, userId, true, default)).Items);'
blocks=[method('GetAlertFilterOptions_MultipleCameras_ReturnsStoredValuesAndVietnamDate',setup+opts),method('ListAlerts_CombinedFilters_AppliesBeforePagination',setup+query+page),method('ListAlerts_MismatchedArea_ReturnsEmptyPage',setup+query+area),method('ListAlerts_FromTimeAfterObservation_ExcludesOlderAlert',setup+query+date)]
blocks[-1]+='\n\n    '+helper
change(old,blocks)

old='RealRtsp_BadCredentialsAndInvalidVideoDoNotProduceSuccessfulRegistration'
b=body(old)
first=b[:b.index('        server.RequireAuthentication = false;')]
second=b[:b.index('        server.RequireAuthentication = true;')]+b[b.index('        var options ='):b.index('        var authentication =')]+b[b.index('        server.RequireAuthentication = false;'):]
change(old,[method('PrepareRtsp_WrongCredentials_ReturnsAuthenticationFailure',first,'bool hevc','[CameraTheory]\n[InlineData(false)]\n[InlineData(true)]'),method('PrepareRtsp_InvalidVideo_DoesNotRegisterSource',second,'bool hevc','[CameraTheory]\n[InlineData(false)]\n[InlineData(true)]')])

# Preserve existing MSA parents when replacing their methods; all other parent
# PlanId and audit identifiers are subsequently retained by the catalog registry.
for file, edits in changes.items():
    path=ROOT/file
    with path.open(encoding='utf-8-sig',newline='') as f: source=f.read()
    for m,replacement in edits:
        if m['code'] not in source:
            assert all(n in source for n in re.findall(r'public (?:async Task|void) (\w+)\(',replacement)), m['name']
            continue
        assert source.count(m['code'])==1, m['name']
        source=source.replace(m['code'],replacement,1)
    with path.open('w',encoding='utf-8',newline='') as f: f.write(source)
out=ROOT/'backend/tests/Safety.TestCatalog/scenario-splits.json'
out.write_text(json.dumps(mapping,ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
print(f'Refactored {len(mapping)} bundled methods into {sum(len(m["new_methods"]) for m in mapping)} independently executable methods.')
