"""Separate different outcome purposes and replace the staging sleep with an observed barrier."""
import copy,json,re
from pathlib import Path
ROOT=Path(__file__).resolve().parents[3];HERE=Path(__file__).parent
inv=json.loads((ROOT/'artifacts/safety-test-standardization/stamped.json').read_text(encoding='utf-8'))
catalog=json.loads((HERE/'catalog.json').read_text(encoding='utf-8'));splits=json.loads((HERE/'scenario-splits.json').read_text(encoding='utf-8'))
def read(p):
 with p.open(encoding='utf-8-sig',newline='') as f:return f.read()
def write(p,s):
 with p.open('w',encoding='utf-8',newline='') as f:f.write(s)
def partition(old,parameter,names):
 m=next(m for m in inv['methods'] if m['name']==old)
 rows=[c for c in catalog['cases'] if c['file']==m['file'] and c['method']==old]
 index=rows[0]['parameters'].index(parameter)
 blocks=[]
 for value,name in names.items():
  selected=[c for c in rows if c['args'][index]==value]
  attrs=[]
  for a in m['attributes']:
   if a['name']=='InlineData':continue
   attrs.append('['+a['name']+('('+', '.join(a['args'])+')' if a['args'] else '')+']')
  attrs+=['[InlineData('+json.dumps(c['id'])+', '+', '.join(c['args'])+')]' for c in selected]
  parameters=', '.join(p['type']+' '+p['name'] for p in m['parameters'])
  blocks.append('\n    '.join(attrs)+'\n    public '+('async Task' if 'async Task' in m['code'] else 'void')+' '+name+'('+parameters+')\n    '+m['body'])
  for c in selected:c['method']=name
 src=read(ROOT/m['file']);assert m['code'] in src;write(ROOT/m['file'],src.replace(m['code'],'\n\n    '.join(blocks),1))
 splits.append(dict(original_method=old,source=m['file'],new_methods=list(names.values()),reason='Different success/validation/configuration/authorization purposes use distinct methods; each existing data row ID retained.'))

partition('Handle_FilterLimits_ValidatesBeforeDelegatingIdentityAndToken','valid',{'true':'GetAlerts_ValidPagingAndStatus_DelegatesIdentityAndCancellation','false':'GetAlerts_InvalidPagingOrStatus_RejectsBeforeService'})
partition('DecodeAsync_GuardBoundary_RejectsOrRequiresConfigurationWithoutProcess','returnsNull',{'true':'DecodeFrame_InvalidInput_ReturnsNullWithoutProcess','false':'DecodeFrame_ValidInputWithoutFfmpeg_ReportsMissingConfiguration'})
partition('AuthorizeSafetyEndpoint_RoleAndAction_EnforcesOperatorBoundary','expected',{'true':'AuthorizeSafetyEndpoint_OperatorRole_AllowsAction','false':'AuthorizeSafetyEndpoint_NonOperatorRole_DeniesAction'})
partition('Search_RequiresTwoLettersOrDigitsIgnoringWhitespace','valid',{'true':'ValidateCameraSearch_AllowedNameOrLocation_AcceptsInput','false':'ValidateCameraSearch_ShortOrPunctuationInput_RejectsInput'})
partition('RecordAsync_ExistingEpisode_AppliesLifecycleMatrix','action',{'"ignore"':'RecordRisk_ExistingEpisodeNotRearmed_DoesNotWriteOrPublish','"escalate"':'RecordRisk_PendingWarningBecomesCritical_UpdatesSameWarning','"create"':'RecordRisk_ProcessedEpisodeRearmed_CreatesFollowupWarning'})

old='CameraCreate_PublishesOnlyAfterStorageAndDisposesUncommittedRegistration';m=next(m for m in inv['methods'] if m['name']==old)
rows=[c for c in catalog['cases'] if c['method']==old]
conditional=next(s['code'] for s in m['statements'] if s['kind']=='IfStatement' and s['code'].startswith('if (storageFails)'))
left,right=re.split(r'}\s*else\s*{',conditional,maxsplit=1)
branches={'true':left[left.index('{')+1:],'false':right[:right.rfind('}')]}
names={'false':'CreateCamera_PersistedRegistration_ConfirmsAndPublishes','true':'CreateCamera_StorageFailure_DisposesWithoutPublishing'}
blocks=[]
for c in rows:
 value=c['args'][0];name=names[value]
 body=m['body'].replace('_ = testCaseId;','').replace(conditional,branches[value])
 body=body[:1]+f'\n        const bool storageFails = {value};'+body[1:]
 blocks.append(f'[Fact(DisplayName = "{c["id"]} | {name}")]\n    [Trait("SafetyScope", "true")]\n    [Trait("TestLevel", "Unit")]\n    [Trait("TestCaseId", "{c["id"]}")]\n    public async Task {name}()\n    '+body)
 c.update(method=name,args=[],parameters=[],input_data={'storageFails':value})
src=read(ROOT/m['file']);assert m['code'] in src;write(ROOT/m['file'],src.replace(m['code'],'\n\n    '.join(blocks),1))
splits.append(dict(original_method=old,source=m['file'],new_methods=list(names.values()),reason='Persistence success and transaction failure are independent scenarios; the real callback/Confirm/Publish/Dispose assertions are preserved.'))

old='FullDiskOutbox_RetainsAcceptedWarningUntilCapacityReturns_AndReservesCriticalRam';m=next(m for m in inv['methods'] if m['name']==old)
row=next(c for c in catalog['cases'] if c['method']==old);first='StageAcceptedWarning_DiskFullThenAvailable_PreservesUntilDurable';second='StageSnapshots_WarningRamFull_ReservesCriticalCapacity'
body=m['body'];begin=body.index('            var ram =');end=body.index('        }',begin)
ram=body[begin:end];body=body[:begin]+body[end:]
body=body.replace('var queue = new AlertSnapshotQueue(files, options, NullLogger<AlertSnapshotQueue>.Instance);','''var reachedCapacity = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var queueLog = new Mock<ILogger<AlertSnapshotQueue>>();
        queueLog.Setup(x => x.Log(It.IsAny<LogLevel>(), It.IsAny<EventId>(),
            It.Is<It.IsAnyType>((state, _) => state.ToString()!.Contains("Snapshot outbox is full")),
            It.IsAny<Exception?>(), It.IsAny<Func<It.IsAnyType, Exception?, string>>()))
            .Callback(new InvocationAction(_ => reachedCapacity.TrySetResult()));
        var queue = new AlertSnapshotQueue(files, options, queueLog.Object);''')
body=body.replace('await Task.Delay(250); // A failed first disk attempt must not discard the accepted frame.','await reachedCapacity.Task.WaitAsync(TimeSpan.FromSeconds(4));')
def fact(ident,name,body):return f'[Fact(DisplayName = "{ident} | {name}")]\n    [Trait("SafetyScope", "true")]\n    [Trait("TestLevel", "Unit")]\n    [Trait("TestCaseId", "{ident}")]\n    public async Task {name}()\n    '+body
setup=m['body'][1:m['body'].index('        var queue =')]
command=m['body'][m['body'].index('        RecordRiskCommand Command'):m['body'].index('        using var worker')]
ram_body='{'+setup+command+'\n        try {\n'+ram+'''\n        } finally {
            var resolved = Path.GetFullPath(root);
            var allowed = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) + Path.DirectorySeparatorChar;
            if (resolved.StartsWith(allowed, StringComparison.OrdinalIgnoreCase) && Directory.Exists(resolved)) Directory.Delete(resolved, true);
        }
        await Task.CompletedTask;
    }'''
new=copy.deepcopy(row);new.update(id=row['id'].removesuffix('-01')+'-02',method=second,original_ids=row['original_ids']+[row['id']]);catalog['cases'].append(new);row['method']=first
src=read(ROOT/m['file']);assert m['code'] in src;src=src.replace(m['code'],fact(row['id'],first,body)+'\n\n    '+fact(new['id'],second,ram_body),1)
src='using Microsoft.Extensions.Logging;\n'+src;write(ROOT/m['file'],src)
splits.append(dict(original_method=old,source=m['file'],new_methods=[first,second],reason='Durable retry after disk pressure is separate from the critical RAM reserve. A logged capacity barrier replaces an arbitrary 250ms sleep.'))

# Preserve legacy per-row audit codes (L01/R01/Q01/D01/O01) as mapping parents.
for c in catalog['cases']:
 if c['parameters'] and c['parameters'][0]=='utcId':
  code=json.loads(c['args'][0]);c['original_ids']=list(dict.fromkeys([code]+c['original_ids']))
 if c['method']=='GetReconnectDelay_SimulatorDefaults_Uses250Milliseconds':
  c['original_method']='SimulatorRetry_IsFast_AndPhysicalCameraKeepsConfiguredDelay'
  target=next(s for s in splits if s['original_method']==c['original_method'])
  if c['method'] not in target['new_methods']:target['new_methods'].append(c['method'])
  c['original_ids']=['SmartPool.UnitTests.Features.ManageEquipments.CameraEquipmentTests.'+c['original_method']]
(HERE/'catalog.json').write_text(json.dumps(catalog,ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
(HERE/'scenario-splits.json').write_text(json.dumps(splits,ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
print('Separated purpose-specific unit methods; added one independent RAM reserve case.')
