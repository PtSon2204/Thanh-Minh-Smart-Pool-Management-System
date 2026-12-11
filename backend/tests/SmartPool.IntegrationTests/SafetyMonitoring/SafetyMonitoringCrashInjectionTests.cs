using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using SmartPool.Infrastructure.Cameras;
using SmartPool.Infrastructure.Persistence.DbContext;
using SmartPool.Infrastructure.SafetyMonitoring;
using SmartPool.IntegrationTests.ManageEquipments;

namespace SmartPool.IntegrationTests.SafetyMonitoring;

public sealed partial class SafetyMonitoringTests
{
    // Production crash/timeout injection against the REAL inference process.
    // Unlike the fault-fixture tests (controlled ICameraService + fixture worker),
    // this starts the production worker.py + best.onnx, then fault-injects that
    // OS process itself and verifies the production restart path in LiveMonitoringWorker.
    [LiveCrashTheory, InlineData("MSA-AL-ST-002-01", "crash"), InlineData("MSA-AL-ST-002-02", "hang"), Trait("PlanId", "CAM-08"), Trait("PlanId", "CAM-09")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    public async Task LiveWorkerProcessFault_RestartsRealOnnxWorker_AndRetainsAutomaticallyCancelledAlert(string testCaseId, string mode)
    {
        _ = testCaseId;
        var ffmpeg = Environment.GetEnvironmentVariable("SMARTPOOL_CAMERA_TEST_FFMPEG")!;
        var python = Environment.GetEnvironmentVariable("SMARTPOOL_SAFETY_TEST_PYTHON")!;
        await using var rtsp = await LocalRtspCamera.StartAsync(ffmpeg);
        // The row must survive restart. Normal footage or ten seconds without
        // matching evidence automatically cancels it; a crash is not a human ACK.
        await using (var db = new SmartPoolDbContext(options))
            await Repo(db).RecordAsync(Event(), default);
        var pythonName = Path.GetFileNameWithoutExtension(python);
        var pythonPids = () => Process.GetProcesses().Where(p => p.ProcessName == pythonName).Select(p => p.Id).ToHashSet();
        var baseline = pythonPids();
        // Bounded worker timeout: the "hang" row detects a suspended worker without
        // waiting out the 60-second production default. Ready uses the same bound.
        await using var app = await ApiAsync(native: true, configureTestServices: services => services.PostConfigure<MonitoringOptions>(settings => settings.WorkerTimeoutSeconds = 30));
        try
        {
            var settings = app.Services.GetRequiredService<IOptions<CameraOptions>>().Value;
            settings.AllowedEndpoints.Add(new() { Host = "127.0.0.1", Port = rtsp.Port });
            var cameras = app.Services.GetRequiredService<CameraService>();
            await using var registration = await cameras.PrepareAsync(new() { StreamUrl = rtsp.Url }, default);
            registration.Publish(cameraId);
            registration.Confirm();
            var state = app.Services.GetRequiredService<CameraAnalysisState>();
            await EventuallyAsync(() => Task.FromResult(state.Get(cameraId).State == "Connected"));
            // Exactly one real inference worker is now running against this camera.
            await EventuallyAsync(() =>
            {
                var extra = pythonPids().Except(baseline).ToArray();
                return Task.FromResult(extra.Length == 1 && state.Get(cameraId).TrackingSession is { Length: > 0 });
            });
            var pid = Assert.Single(pythonPids().Except(baseline));
            var oldSession = state.Get(cameraId).TrackingSession;
            using var worker = Process.GetProcessById(pid);
            if (mode == "hang")
            {
                // NTSTATUS 0 == STATUS_SUCCESS: the real worker is frozen mid-inference.
                var status = NtSuspendProcess(worker.Handle);
                Assert.True(status == 0, $"NtSuspendProcess failed (NTSTATUS {status:X8}); a stopped CPU is required for the hang row.");
            }
            else
                worker.Kill(true); // Hard crash of the real inference process.
            var newPid = 0;
            // The production catch path drops state, restarts the worker and starts a
            // fresh tracking session. For "hang" the old (suspended) worker is killed
            // by AiWorkerClient disposal when the inference times out.
            await EventuallyAsync(() =>
            {
                var extra = pythonPids().Except(baseline).ToArray();
                var candidate = extra.Length == 1 && extra[0] != pid ? extra[0] : 0;
                newPid = candidate;
                return Task.FromResult(candidate > 0 && state.Get(cameraId).State == "Connected" && state.Get(cameraId).TrackingSession is { Length: > 0 } s && s != oldSession);
            }, 90);
            Assert.NotEqual(pid, newPid);
            Assert.False(pythonPids().Contains(pid), "The faulted inference process must not remain running.");
            Assert.True(state.Get(cameraId).FrameId is { Length: > 0 }, "Analysis must resume producing frames after restart.");
            await using var verify = new SmartPoolDbContext(options);
            await EventuallyAsync(async () => (await verify.Warnings.AsNoTracking().SingleAsync()).Status == "CANCELLED", 15);
            var cancelled = await verify.Warnings.AsNoTracking().SingleAsync();
            Assert.Null(cancelled.VerifiedBy);
            Assert.NotNull(cancelled.VerifiedAt);
            Assert.Empty(await verify.Incidents.ToListAsync());
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [DllImport("ntdll.dll")]
    private static extern int NtSuspendProcess(IntPtr processHandle);
}

public sealed class LiveCrashTheoryAttribute : TheoryAttribute
{
    public LiveCrashTheoryAttribute()
    {
        if (!File.Exists(Environment.GetEnvironmentVariable("SMARTPOOL_SAFETY_TEST_PYTHON")) ||
            !File.Exists(Environment.GetEnvironmentVariable("SMARTPOOL_SAFETY_TEST_FFPROBE")) ||
            !File.Exists(Environment.GetEnvironmentVariable("SMARTPOOL_CAMERA_TEST_FFMPEG")))
            Skip = "Requires local ONNX/Python and FFmpeg/FFprobe; set SMARTPOOL_SAFETY_TEST_* and SMARTPOOL_CAMERA_TEST_FFMPEG.";
    }
}
