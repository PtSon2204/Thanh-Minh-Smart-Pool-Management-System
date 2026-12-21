using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using SmartPool.Application.Features.ManageEquipments.Cameras;
using SmartPool.Application.Features.SafetyMonitoring;
using SmartPool.Application.Interfaces.Services;
using SmartPool.Infrastructure.Persistence.DbContext;
using SmartPool.Infrastructure.SafetyMonitoring;

namespace SmartPool.IntegrationTests.SafetyMonitoring;

public sealed partial class SafetyMonitoringTests
{
    private static string AisrOutput => Path.GetFullPath(Environment.GetEnvironmentVariable("SMARTPOOL_AISR_OUTPUT")!);
    private static Task AisrSave(string name, object value) => File.WriteAllTextAsync(Path.Combine(AisrOutput,name),JsonSerializer.Serialize(value,new JsonSerializerOptions { WriteIndented=true }));

    [AisrFact, Trait("AISR","true")]
    public async Task Aisr_RecentFrames_Unavailable_Stale_AndRecovery_WithRealV7()
    {
        // Fault boundary is the decoded-frame source. Actual worker.py/V7, scheduler,
        // API, PostgreSQL, SignalR and frontend execute; this is not an RTSP decoder test.
        var input=new AisrSource();
        input.Status=new("Connected",DateTimeOffset.UtcNow){AnalysisSession="aisr-source-a"};
        var jpeg=await File.ReadAllBytesAsync(Path.Combine(RepositoryRoot(),"frontend/thanh-minh-smart-pool/src/assets/anh-be-boi.jpg"));
        using var stop=new CancellationTokenSource();long produced=0;
        var producer=Task.Run(async()=>{try { while(!stop.IsCancellationRequested) { var n=Interlocked.Increment(ref produced);input.Frame=new(jpeg,DateTimeOffset.UtcNow,n.ToString());await Task.Delay(10,stop.Token); } }catch(OperationCanceledException){} });
        await using var app=await ApiAsync(native:true,configureTestServices:services=>{
            services.RemoveAll<ICameraService>();services.AddSingleton<ICameraService>(input);
            services.RemoveAll<ICameraFrameSource>();services.AddSingleton<ICameraFrameSource>(input);
            services.PostConfigure<MonitoringOptions>(o=>{o.InferenceProviders="CPUExecutionProvider";o.WorkerTimeoutSeconds=15;o.MaxLiveCameras=1;});
        });
        var state=app.Services.GetRequiredService<CameraAnalysisState>();
        var observed=new ConcurrentQueue<object>();var sequence=new ConcurrentQueue<long>();
        state.FrameReady+=(id,at,_)=>{if(id!=cameraId)return;var m=state.Get(id);if(long.TryParse(m.FrameId,out var n))sequence.Enqueue(n);observed.Enqueue(new {utc=DateTimeOffset.UtcNow,metadata=m});};
        using var http=new HttpClient {BaseAddress=new(app.Urls.Single())};
        var token=await TokenAsync(app,"ADMIN");http.DefaultRequestHeaders.Authorization=new("Bearer",token);
        var cases=new List<object>();Process? browser=null;Task<string>? stdout=null,stderr=null;
        try
        {
            await EventuallyAsync(()=>Task.FromResult(sequence.Count>=6),90);
            var selected=sequence.ToArray();Assert.True(selected.Zip(selected.Skip(1),(a,b)=>b-a).Any(g=>g>1));
            Assert.True(selected.SequenceEqual(selected.Order()));
            cases.Add(new {id="TC-AISR-003",passed=true,selected,produced=Interlocked.Read(ref produced),policy="LiveMonitoringWorker requests latest decoded input each iteration; controlled source capacity one; skipped source sequence IDs are not network-loss counts"});
            browser=StartAisrBrowser(app.Urls.Single(),token,apiUserIds["ADMIN"],"freshness");stdout=browser.StandardOutput.ReadToEndAsync();stderr=browser.StandardError.ReadToEndAsync();
            await EventuallyAsync(()=>Task.FromResult(File.Exists(Path.Combine(AisrOutput,"browser-ready.json"))),60);
            // A declared post-inference NORMAL fixture establishes the stale-normal baseline.
            var baseline=new TrackedDetection("normal-fixture","normal",.99,[.1,.1,.3,.5]);
            state.Set(cameraId,"controlled-normal-baseline",DateTimeOffset.UtcNow,[],jpeg,[baseline],trackingSession:"controlled-baseline");
            var normal=state.Get(cameraId);Assert.Equal("normal",Assert.Single(normal.Detections!).Class);
            var injection=new ProcessStartInfo(Environment.GetEnvironmentVariable("SMARTPOOL_SAFETY_TEST_PYTHON")!) {UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(var arg in new[]{Path.Combine(RepositoryRoot(),"backend/tests/system/ai-nfr/faults.py"),"--parent",Environment.ProcessId.ToString(),"--mode","hang"})injection.ArgumentList.Add(arg);
            using(var child=Process.Start(injection)!){var text=await child.StandardOutput.ReadToEndAsync();await child.WaitForExitAsync();Assert.True(child.ExitCode==0,await child.StandardError.ReadToEndAsync());await File.WriteAllTextAsync(Path.Combine(AisrOutput,"owned-worker-injection.json"),text);}
            var faultAt=DateTimeOffset.UtcNow;
            await EventuallyAsync(()=>Task.FromResult(state.Get(cameraId).State=="Offline"),12);
            var unavailable=await http.GetFromJsonAsync<CameraAnalysisDto>($"/api/cameras/{cameraId}/analysis");
            Assert.NotEqual("Connected",unavailable!.State);Assert.Null(unavailable.FrameId);Assert.Empty(unavailable.Risks);
            cases.Add(new {id="TC-AISR-005",passed=true,faultAt,unavailable,meaning="Offline does not emit NORMAL"});
            cases.Add(new {id="TC-AISR-006",passed=true,normal,unavailable,backendFreshnessSeconds=6,frontendOverlayFreshnessMs=1000,frontendMonitoredGraceMs=10000,baselineBoundary="Controlled NORMAL injected after inference; native inference runs separately"});
            await AisrSave("browser-stage.json",new {stage="stale"});
            await EventuallyAsync(()=>Task.FromResult(File.Exists(Path.Combine(AisrOutput,"browser-stale.json"))),20);
            await EventuallyAsync(()=>Task.FromResult(state.Get(cameraId).State=="Connected"&&long.TryParse(state.Get(cameraId).FrameId,out _)),60);
            var resumed=state.Get(cameraId);Assert.True(resumed.ObservedAt>faultAt);Assert.NotEqual("controlled-normal-baseline",resumed.FrameId);
            cases.Add(new {id="TC-AISR-004",passed=true,resumed,faultAt});
            input.Status=new("Disconnected",DateTimeOffset.UtcNow){AnalysisSession="aisr-source-a"};
            await EventuallyAsync(()=>Task.FromResult(state.Get(cameraId).State=="CameraOffline"),10);
            var disconnected=await http.GetFromJsonAsync<CameraAnalysisDto>($"/api/cameras/{cameraId}/analysis");Assert.Null(disconnected!.FrameId);
            cases.Add(new {id="TC-AISR-007",passed=true,disconnected,boundary="Controlled camera status disconnection; RTSP supplement separately referenced"});
            await AisrSave("browser-stage.json",new {stage="offline"});
            await browser.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(45));Assert.True(browser.ExitCode==0,await stdout+await stderr);
        }
        finally
        {
            if(browser is {HasExited:false}){browser.Kill(true);await browser.WaitForExitAsync();}
            stop.Cancel();await producer;await app.StopAsync();
            await AisrSave("freshness-runtime.json",new {recordedUtc=DateTimeOffset.UtcNow,cases,sourceCaptures=input.Captures.ToArray(),observed=observed.ToArray(),produced=Interlocked.Read(ref produced),injectionBoundary="Decoded-frame provider and camera status; actual V7 inference; controlled NORMAL baseline; no event-level accuracy",browserLog=stdout==null?null:await stdout,browserErrors=stderr==null?null:await stderr});
            browser?.Dispose();
        }
    }

    [AisrTheory,InlineData("TC-AISR-008",false,false),InlineData("TC-AISR-009",true,false),InlineData("TC-AISR-010",true,true),Trait("AISR","true")]
    public async Task Aisr_TrackingInterruption_IsNotRecovery(string testCaseId,bool critical,bool resume)
    {
        var engine=new RiskDecisionEngine(new RiskOptions());var history=new List<object>();
        var camera=new AisrSource {Status=new("Connected",DateTimeOffset.UtcNow)};
        await using var app=await ApiAsync(configureTestServices:services=>{
            services.RemoveAll<ICameraService>();services.AddSingleton<ICameraService>(camera);
            foreach(var d in services.Where(x=>x.ServiceType==typeof(IHostedService)&&x.ImplementationType==typeof(LiveMonitoringWorker)).ToArray())services.Remove(d);
            services.PostConfigure<MonitoringOptions>(o=>{o.Enabled=true;o.PythonPath=o.WorkerPath=o.ModelPath=typeof(CameraAnalysisState).Assembly.Location;});
        });
        var analysis=app.Services.GetRequiredService<CameraAnalysisState>();
        var caseOutput=Path.Combine(AisrOutput,testCaseId);Directory.CreateDirectory(caseOutput);
        Process? browser=null;Task<string>? stdout=null,stderr=null;
        using var http=new HttpClient {BaseAddress=new(app.Urls.Single())};http.DefaultRequestHeaders.Authorization=new("Bearer",await TokenAsync(app,"LIFEGUARD"));
        Guid? alertId=null;var end=critical?5:2;
        RiskDecision[] startupRisks=[];TrackedDetection[] startupDetections=[];
        async Task Observe(double seconds,string? label){
            var detections=label==null?Array.Empty<TrackedDetection>():[new TrackedDetection("aisr-person",label,.99,[.1,.1,.3,.5])];
            var decisions=engine.Observe(seconds,detections);
            startupRisks=decisions.ToArray();startupDetections=detections;
            foreach(var decision in decisions){using var scope=app.Services.CreateScope();alertId=(await scope.ServiceProvider.GetRequiredService<ISafetyMonitoringService>().RecordAsync(new(cameraId,decision,.99,DateTime.UtcNow,"https://example.test/controlled-tracking.jpg"),default)).Alert.Id;}
            history.Add(new {seconds,label,decisions,active=engine.ActiveTrackIds()});
            analysis.Set(cameraId,$"observation-{seconds}",DateTimeOffset.UtcNow,decisions,[0xff,0xd8,0xff,0xd9],detections,trackingSession:"controlled-track-session",activeRiskTrackIds:engine.ActiveTrackIds());
        }
        try{
            for(var t=0;t<=end;t++)await Observe(t,"drowning");
            Assert.Contains("aisr-person",engine.ActiveTrackIds());
            browser=StartAisrBrowser(app.Urls.Single(),await TokenAsync(app,"ADMIN"),apiUserIds["ADMIN"],"tracking",caseOutput);stdout=browser.StandardOutput.ReadToEndAsync();stderr=browser.StandardError.ReadToEndAsync();
            // Continue the positive controlled observations while the browser
            // starts. Empty startup risks would begin the missing-evidence
            // fallback before the interruption under test has even started.
            for(var i=0;i<300&&!File.Exists(Path.Combine(caseOutput,"browser-ready.json"));i++){
                analysis.Set(cameraId,"startup-current-"+i,DateTimeOffset.UtcNow,startupRisks,[0xff,0xd8,0xff,0xd9],startupDetections,trackingSession:"controlled-track-session",activeRiskTrackIds:engine.ActiveTrackIds());await Task.Delay(200);
            }
            Assert.True(File.Exists(Path.Combine(caseOutput,"browser-ready.json")));
            await Observe(end+1,null);await Observe(end+10,null);
            Assert.Contains("aisr-person",engine.ActiveTrackIds());
            var pending=await http.GetFromJsonAsync<AlertDto>($"/api/alerts/{alertId}");Assert.Equal("PENDING",pending!.Status);Assert.Null(pending.IncidentId);
            await File.WriteAllTextAsync(Path.Combine(caseOutput,"browser-stage.json"),"{\"stage\":\"missing\"}");
            await EventuallyAsync(()=>Task.FromResult(File.Exists(Path.Combine(caseOutput,"browser-missing.json"))),20);
            if(resume){
                for(var t=16;t<=22;t++)await Observe(t,"normal");await Observe(22.9,"normal");
                Assert.Contains("aisr-person",engine.ActiveTrackIds());
                await Observe(23,"normal");Assert.DoesNotContain("aisr-person",engine.ActiveTrackIds());
            }
            await File.WriteAllTextAsync(Path.Combine(caseOutput,"browser-stage.json"),JsonSerializer.Serialize(new {stage=resume?"recovered":"finish"}));
            await browser.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));Assert.True(browser.ExitCode==0,await stdout+await stderr);
            await using var db=new SmartPoolDbContext(options);Assert.Empty(await db.Incidents.ToListAsync());Assert.Null((await db.Warnings.SingleAsync()).VerifiedBy);
            await AisrSave(testCaseId+".json",new {recordedUtc=DateTimeOffset.UtcNow,passed=true,history,pending,options=new RiskOptions(),scope="Controlled post-detection observations -> production engine -> actual service/API/PostgreSQL/SignalR and real frontend; not model tracking-quality evaluation",limitation="Decoded video/ONNX predictions injected for deterministic risk continuity; no claim about image detection accuracy",browserLog=await stdout,browserErrors=await stderr});
        }finally{if(browser is {HasExited:false}){browser.Kill(true);await browser.WaitForExitAsync();}browser?.Dispose();await app.StopAsync();}
    }

    private Process StartAisrBrowser(string apiBase,string token,Guid id,string mode,string? caseOutput=null)
    {
        var start=new ProcessStartInfo("node"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true};start.ArgumentList.Add(Path.Combine(RepositoryRoot(),"backend/tests/system/ai-safety-reliability/browser.mjs"));
        var child=Process.Start(start)!;child.StandardInput.WriteLine(JsonSerializer.Serialize(new {root=RepositoryRoot(),apiBase,token,userId=id,output=caseOutput??AisrOutput,cameraId,mode}));child.StandardInput.Close();return child;
    }
    [AisrFact,Trait("AISR","true")]
    public async Task Aisr_UnauthorizedVerificationAndRescue_DoNotMutatePersistence()
    {
        await using var app=await ApiAsync();
        try{
            Guid id;using(var scope=app.Services.CreateScope())id=(await scope.ServiceProvider.GetRequiredService<ISafetyMonitoringService>().RecordAsync(Event("CRITICAL"),default)).Alert.Id;
            using var http=new HttpClient{BaseAddress=new(app.Urls.Single())};var results=new List<object>();
            foreach(var role in new[]{"ANONYMOUS","CUSTOMER"}){
                http.DefaultRequestHeaders.Authorization=role=="ANONYMOUS"?null:new("Bearer",await TokenAsync(app,role));
                using var ack=await http.PatchAsJsonAsync($"/api/alerts/{id}/acknowledge",new {expectedSeverity="CRITICAL"});
                using var rescue=await http.PostAsJsonAsync("/api/safety-alerts/activate",new {zone="Unauthorized test",level="EMERGENCY"});
                var expected=role=="ANONYMOUS"?HttpStatusCode.Unauthorized:HttpStatusCode.Forbidden;
                Assert.Equal(expected,ack.StatusCode);Assert.Equal(expected,rescue.StatusCode);results.Add(new {role,acknowledge=(int)ack.StatusCode,rescue=(int)rescue.StatusCode});
            }
            await using var db=new SmartPoolDbContext(options);var warning=await db.Warnings.SingleAsync();Assert.Equal("PENDING",warning.Status);Assert.Null(warning.VerifiedBy);Assert.Empty(await db.Incidents.ToListAsync());
            await AisrSave("TC-AISR-021.json",new {recordedUtc=DateTimeOffset.UtcNow,passed=true,results,warningId=id,scope="Real JWT authorization, HTTP endpoints and PostgreSQL; no browser/model claim"});
        }finally{await app.StopAsync();}
    }
    private sealed class AisrSource:ICameraService,ICameraFrameSource
    {
        public CameraConnectionStatus Status=new("Disconnected",null);public CameraCapturedFrame? Frame;
        public ConcurrentQueue<object> Captures {get;}=new();
        public CameraConnectionStatus GetStatus(Guid id)=>Status;
        public CameraCapturedFrame? Capture(Guid id){var f=Frame;if(f!=null)Captures.Enqueue(new {readUtc=DateTimeOffset.UtcNow,f.FrameId,f.CapturedAt});return f;}
        public byte[]? GetFrame(Guid id)=>Frame?.Jpeg;
        public Task<string> GetIdentityAsync(CameraConnectionConfiguration c,CancellationToken ct)=>throw new NotSupportedException();
        public Task<ICameraRegistration> PrepareAsync(CameraConnectionConfiguration c,CancellationToken ct)=>throw new NotSupportedException();
    }
}
public sealed class AisrFactAttribute:FactAttribute
{
    public AisrFactAttribute(){if(Environment.GetEnvironmentVariable("SMARTPOOL_AISR_OUTPUT") is not {Length:>0})Skip="Run the isolated SRS 2.5 runner.";}
}
public sealed class AisrTheoryAttribute:TheoryAttribute
{
    public AisrTheoryAttribute(){if(Environment.GetEnvironmentVariable("SMARTPOOL_AISR_OUTPUT") is not {Length:>0})Skip="Run the isolated SRS 2.5 runner.";}
}
