using System.Diagnostics;
using System.Text.Json;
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
    // this starts the production worker.py + V7_best.onnx, then fault-injects that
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
            // Scope the fault to this host's worker, including a virtualenv
            // launcher/interpreter pair. Other running backends are unrelated.
            var owned = await InspectOrFaultOwnedWorkerAsync(python, "inspect");
            var pid = owned.TargetPid;
            var oldSession = state.Get(cameraId).TrackingSession;
            Assert.False(string.IsNullOrWhiteSpace(oldSession));
            var faulted = await InspectOrFaultOwnedWorkerAsync(python, mode);
            Assert.Equal(pid, faulted.TargetPid);
            Assert.Contains(pid, faulted.ProcessIds);
            var newPid = 0;
            // The production catch path drops state, restarts the worker and starts a
            // fresh tracking session. For "hang" the old (suspended) worker is killed
            // by AiWorkerClient disposal when the inference times out.
            await EventuallyAsync(async () =>
            {
                var current = state.Get(cameraId);
                if (current.State != "Connected" || string.IsNullOrWhiteSpace(current.TrackingSession) || current.TrackingSession == oldSession)
                    return false;
                newPid = (await InspectOrFaultOwnedWorkerAsync(python, "inspect")).TargetPid;
                return newPid != pid;
            }, 90);
            Assert.NotEqual(pid, newPid);
            foreach (var faultedPid in faulted.ProcessIds)
            {
                try
                {
                    using var previous = Process.GetProcessById(faultedPid);
                    Assert.True(previous.HasExited, "No faulted launcher or interpreter may remain running.");
                }
                catch (ArgumentException) { /* The owned process has exited and been reaped. */ }
            }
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

    private sealed record OwnedInferenceWorker(int TargetPid, int[] ProcessIds);

    private static async Task<OwnedInferenceWorker> InspectOrFaultOwnedWorkerAsync(string python, string mode)
    {
        var start = new ProcessStartInfo(python)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var argument in new[] { Path.Combine(RepositoryRoot(), "backend/tests/system/ai-nfr/faults.py"),
            "--parent", Environment.ProcessId.ToString(), "--mode", mode }) start.ArgumentList.Add(argument);
        using var child = Process.Start(start)!;
        var output = child.StandardOutput.ReadToEndAsync();
        var errors = child.StandardError.ReadToEndAsync();
        try { await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20)); }
        catch { if (!child.HasExited) child.Kill(true); throw; }
        Assert.True(child.ExitCode == 0, await errors);
        var json = await output;
        Console.WriteLine($"Owned worker {mode}: {json}");
        using var result = JsonDocument.Parse(json);
        Assert.True(result.RootElement.GetProperty("ownershipVerified").GetBoolean());
        Assert.Equal(Environment.ProcessId, result.RootElement.GetProperty("parentPid").GetInt32());
        return new(result.RootElement.GetProperty("targetPid").GetInt32(),
            result.RootElement.GetProperty("processIds").EnumerateArray().Select(value => value.GetInt32()).ToArray());
    }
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
