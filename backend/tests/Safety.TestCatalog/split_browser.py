"""Split independent browser journeys, retaining each journey's real HTTP/Hub/DB assertions."""
import copy, json, re
from pathlib import Path
ROOT=Path(__file__).resolve().parents[3]; HERE=Path(__file__).parent
inventory=json.loads((ROOT/'artifacts/safety-test-standardization/stamped.json').read_text(encoding='utf-8'))
catalog=json.loads((HERE/'catalog.json').read_text(encoding='utf-8'))
records=[]
def read(path):
    with path.open(encoding='utf-8-sig',newline='') as f:return f.read()
def write(path,text):
    with path.open('w',encoding='utf-8',newline='') as f:f.write(text)
def wrappers(old, journeys, call):
    parent=next(c for c in catalog['cases'] if c['method']==old)
    blocks=[]
    for i,(mode,name,plans) in enumerate(journeys,1):
        ident=parent['id']+f'-{i:02}'
        attrs=f'[SafetyReportBrowserFact(DisplayName = "{ident} | {name}")]\n    [Trait("SafetyScope", "true")]\n    [Trait("TestLevel", "Acceptance")]\n    [Trait("TestCaseId", "{ident}")]'
        attrs+=''.join(f'\n    [Trait("PlanId", "{p}")]' for p in plans)
        blocks.append(attrs+f'\n    public async Task {name}() => await {call(mode)};')
        row=copy.deepcopy(parent);row.update(id=ident,method=name,browser_scenario=mode,original_ids=list(dict.fromkeys(parent['original_ids']+[parent['id']])))
        catalog['cases'].append(row)
    catalog['cases'].remove(parent)
    records.append(dict(original_method=old,source=parent['file'],new_methods=[j[1] for j in journeys],reason='Independent acceptance journeys; dependent steps within each browser journey remain together.'))
    return '\n\n    '.join(blocks)

old='RealBrowser_UsesRealHttpHubAndDatabase_ForPopupLifecycleAcknowledgementAndManualRescue'
m=next(m for m in inventory['methods'] if m['name']==old)
journeys=[('popup-lifecycle','SafetyOperator_ReviewsEscalatedLiveAlert_CreatesOneIncidentAndAnnouncement',['UI-01','UI-02','UI-03','UI-06']),
('manual-cancel','Lifeguard_CancelsManualRescueConfirmation_SendsNoActivation',['MAN-04']),
('manual-confirm','Lifeguard_ConfirmsAndStopsManualRescue_KeepsIncidentPending',['MAN-04']),
('identity-switch','SafetyOperator_SwitchesToCustomer_CannotReceiveOrReadAiAlerts',['UI-05'])]
body=m['body']
body=body.replace('var output = Path.GetFullPath(', 'var output = Path.Combine(Path.GetFullPath(',1)
needle='"artifacts/safety-monitoring-tests/browser"));'
assert needle in body;body=body.replace(needle,'"artifacts/safety-monitoring-tests/browser")), "core-" + scenario);',1)
body=body.replace('output, cameraId }','output, cameraId, scenario }',1)
start=body.index('            var warning = await verify.Warnings')
end=body.index('        }\n        finally',start) if '        }\n        finally' in body[start:] else body.index('        }\r\n        finally',start)
body=body[:start]+'''            if (scenario == "popup-lifecycle") {
                var warning = await verify.Warnings.AsNoTracking().SingleAsync(x => x.Status == "ACKNOWLEDGED");
                Assert.Equal("ACKNOWLEDGED", warning.Status);
                Assert.Equal(1, await verify.Incidents.CountAsync());
                Assert.Equal(1, await verify.Incidents.CountAsync(x => x.WarningId == warning.Id));
            } else if (scenario == "manual-confirm") {
                var manual = await verify.Incidents.AsNoTracking().SingleAsync(x => x.WarningId == null);
                Assert.Equal("Pending", manual.Status);
                Assert.Equal(1, await verify.Incidents.CountAsync());
            } else {
                Assert.Empty(await verify.Incidents.ToListAsync());
                if (scenario == "manual-cancel") Assert.Empty(await verify.Warnings.ToListAsync());
                else Assert.All(await verify.Warnings.ToListAsync(), warning => Assert.Equal("PENDING", warning.Status));
            }
''' + body[end:]
replacement=wrappers(old,journeys,lambda mode:f'RunCoreSafetyScenarioAsync("{mode}")')+'\n\n    private async Task RunCoreSafetyScenarioAsync(string scenario)\n    '+body
file=ROOT/m['file'];src=read(file);assert m['code'] in src;write(file,src.replace(m['code'],replacement,1))

js=ROOT/'backend/tests/SmartPool.IntegrationTests/SafetyMonitoring/Browser/safety-browser-acceptance.mjs';src=read(js)
src=src.replace('userId, root, output, cameraId }','userId, root, output, cameraId, scenario = "full" }',1)
ai=src.index('  const warning ='); cancel=src.index("  await page.getByRole('button', { name: 'KÍCH HOẠT NGAY'",ai)
confirm=src.index("  await page.getByRole('button', { name: 'KÍCH HOẠT NGAY'",cancel+5)
identity=src.index("  await request('/test/safety/risk/WARNING?episode=browser-account-switch')")
finish=src.index('  await page.screenshot',identity)
ai_code=src[ai:cancel]
cancel_code=src[cancel:confirm]+"  checks.push('MAN-04: cancellation sends no activation and creates no incident');\n"
confirm_code=src[confirm:identity]
identity_code=src[identity:finish].replace("  await request('/test/safety/risk/WARNING?episode=browser-account-switch');","  const spokenBeforeSwitch = await page.evaluate(() => window.__spoken.length);\n  await request('/test/safety/risk/WARNING?episode=browser-account-switch');")
identity_code=identity_code.replace("window.__spoken.length), 1, 'customer must not announce", "window.__spoken.length), spokenBeforeSwitch, 'customer must not announce")
src=src[:ai]+''.join(f'  if (scenario === "full" || scenario === "{mode}") {{\n'+code+'  }\n' for mode,code in [('popup-lifecycle',ai_code),('manual-cancel',cancel_code),('manual-confirm',confirm_code),('identity-switch',identity_code)])+src[finish:]
write(js,src)

old='RealBrowser_EdgeCases_UseHttpHubDatabaseAndLiveWebRtc_ForTimersRacesRolesAndCleanup'
m=next(m for m in inventory['methods'] if m['name']==old)
journeys=[('roles','LiveRisk_OperatorAndNonOperatorSessions_ReceiveOnlyAuthorizedPopups',['UI-01']),
('stale-http','LiveRisk_DelayedWarningResponse_PreservesCriticalEscalation',['UI-01']),
('expiry','LiveRisk_RefreshedThenSilent_UsesTenSecondFallbackExpiry',['UI-02']),
('co-view','LiveRisk_AnotherOperatorViewsCamera_PreservesSharedAlertAndLivePixels',['UI-03','UI-04']),
('speech','AcknowledgedIncident_RebroadcastAfterRemount_DoesNotRepeatSpeech',['UI-06']),
('no-speech','AcknowledgeIncident_WithoutSpeechApi_StillCommits',['UI-06']),
('reconnect','LiveRisk_HubUnavailable_RecoversByPollingAndRequiresSeverityReview',['RT-02']),
('logout','CameraView_LogoutThenLogin_ReleasesViewAndResubscribes',['UI-05']),
('manual-timeout','ManualRescue_HttpAndHubEcho_StartsOneAlarmAndTimesOut',['MAN-04']),
('manual-network','ManualRescue_NetworkUnavailable_ShowsUnsavedAlarmAndAllowsStop',['MAN-04'])]
file=ROOT/m['file'];src=read(file);assert m['code'] in src
src=src.replace(m['code'],wrappers(old,journeys,lambda mode:f'RunBrowserEdgeScenarioAsync(false, scenario: "{mode}")'),1)
src=src.replace('bool listActionsOnly = false)','bool listActionsOnly = false, string? scenario = null)',1)
src=src.replace('listActionsOnly ? "list-browser" : overlayOnly ? "overlay-browser" : "edge-browser"','listActionsOnly ? "list-browser" : overlayOnly ? "overlay-browser" : scenario ?? "edge-browser"',1)
src=src.replace('overlayOnly, listActionsOnly }','overlayOnly, listActionsOnly, scenario }',1)
src=src.replace('(overlayOnly || listActionsOnly ? 0 : 1)','(scenario == "manual-timeout" ? 1 : 0)',1)
src=src.replace('if (!overlayOnly && !listActionsOnly)','if (scenario == "manual-timeout")',1)
write(file,src)

js=ROOT/'backend/tests/SmartPool.IntegrationTests/SafetyMonitoring/Browser/safety-browser-edges.mjs';src=read(js)
src=src.replace('listActionsOnly=false}=JSON.parse(input)','listActionsOnly=false,scenario="full"}=JSON.parse(input)',1)
start=src.index(" const customer=await newPage('CUSTOMER')")
finish=src.index('\n }\n assert.deepEqual(errors',start)
markers=[" const customer=", " // Delay an actual HTTP", " const timed=", " const old=", " const ack=", " const noSpeech=", " await guard.route('**/hubs/notifications/**'", " // Native view cleanup", " // Local echo must", " await guard.context().setOffline(true)"]
positions=[src.index(marker,start) for marker in markers]+[finish]
chunks=[src[positions[i]:positions[i+1]] for i in range(len(markers))]
chunks[-2]+=" checks.push('MAN-04: real HTTP/Hub echo starts audio once and the 30-second timer clears the overlay');\n"
chunks[-1]=chunks[-1].replace("MAN-04: real local HTTP/Hub echo starts audio once; 30s timeout clears overlay; actual network outage keeps local alarm, reports unsaved state and Stop works","MAN-04: network outage keeps a local alarm, reports unsaved state and Stop works")
src=src[:start]+''.join(f' if(scenario==="full"||scenario==="{mode}"){{\n'+code+' }\n' for (mode,_,_),code in zip(journeys,chunks))+src[finish:]
write(js,src)

ids=[c['id'] for c in catalog['cases']];assert len(ids)==len(set(ids))
(HERE/'catalog.json').write_text(json.dumps(catalog,ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
previous=json.loads((HERE/'scenario-splits.json').read_text(encoding='utf-8'))
(HERE/'scenario-splits.json').write_text(json.dumps(previous+records,ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
print('Separated two composite browser methods into fourteen independent journeys.')
