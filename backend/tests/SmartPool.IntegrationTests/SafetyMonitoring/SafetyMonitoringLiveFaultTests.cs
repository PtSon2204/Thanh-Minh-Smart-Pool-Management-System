using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using SmartPool.Application.Features.ManageEquipments.Cameras;
using SmartPool.Application.Interfaces.Services;
using SmartPool.Infrastructure.Persistence.DbContext;
using SmartPool.Infrastructure.SafetyMonitoring;

namespace SmartPool.IntegrationTests.SafetyMonitoring;

public sealed partial class SafetyMonitoringTests
{
    [NativeSafetyFact(DisplayName = "MSA-AL-ST-003-01 | LiveSourceSessionChange_DiscardsInflightResult_ResetsTracker_AndRetainsAutomaticallyCancelledWarning"), Trait("PlanId", "CAM-08")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "MSA-AL-ST-003-01")]
    public async Task LiveSourceSessionChange_DiscardsInflightResult_ResetsTracker_AndRetainsAutomaticallyCancelledWarning()
    {
        var source = new FaultCameraSource();
        var control = await FaultControlAsync();
        source.Status[cameraId] = new("Connected", DateTimeOffset.UtcNow)
        {
            AnalysisSession = "source-a"
        };
        source.Frames[cameraId] = new([0xff, 0xd8, 0xff, 0xd9], DateTimeOffset.UtcNow, "old-source-frame");
        await File.WriteAllTextAsync(Path.Combine(control, cameraId + ".mode"), "pause");
        Guid pending;
        await using (var db = new SmartPoolDbContext(options))
            pending = (await Repo(db).RecordAsync(Event(), default)).Alert.Id;
        await using var app = await FaultHostAsync(source, control);
        try
        {
            await EventuallyAsync(() => Task.FromResult(File.Exists(Path.Combine(control, cameraId + ".entered"))));
            source.Status[cameraId] = new("Connected", DateTimeOffset.UtcNow)
            {
                AnalysisSession = "source-b"
            };
            source.Frames[cameraId] = new([0xff, 0xd8, 0xff, 0xd9], DateTimeOffset.UtcNow, "new-source-frame");
            await File.WriteAllTextAsync(Path.Combine(control, cameraId + ".mode"), "normal");
            var state = app.Services.GetRequiredService<CameraAnalysisState>();
            await EventuallyAsync(() => Task.FromResult(state.Get(cameraId).FrameId == "new-source-frame"));
            Assert.EndsWith(":source-b", state.Get(cameraId).TrackingSession);
            Assert.Equal("fresh-track", Assert.Single(state.Get(cameraId).Detections!).TrackId);
            Assert.Null(state.Frame(cameraId, "old-source-frame"));
            var requests = ReadFaultRequests(control);
            Assert.Equal(2, requests.Length);
            Assert.All(requests, x => Assert.True(x.GetProperty("resetTracker").GetBoolean()));
            await using var verify = new SmartPoolDbContext(options);
            Assert.Equal(pending, (await verify.Warnings.AsNoTracking().SingleAsync()).Id);
            // The controlled worker returned a fresh frame with no risk. The
            // actual expiry worker must preserve the row, cancel it and avoid
            // attributing a human decision. A process reset alone is not safety.
            await EventuallyAsync(async () => (await verify.Warnings.AsNoTracking().SingleAsync()).Status == "CANCELLED");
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

    [NativeSafetyTheory, InlineData("MSA-AL-ST-004-01", "crash"), InlineData("MSA-AL-ST-004-02", "hang"), Trait("PlanId", "CAM-09")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    public async Task LiveWorkerFault_RestartsProcessAndTracking_AndRetainsAutomaticallyCancelledAlert(string testCaseId, string mode)
    {
        _ = testCaseId;
        var source = new FaultCameraSource();
        var control = await FaultControlAsync();
        source.Status[cameraId] = new("Connected", DateTimeOffset.UtcNow)
        {
            AnalysisSession = "source-a"
        };
        source.Frames[cameraId] = new([0xff, 0xd8, 0xff, 0xd9], DateTimeOffset.UtcNow, "first-frame");
        await using (var db = new SmartPoolDbContext(options))
            await Repo(db).RecordAsync(Event(), default);
        await using var app = await FaultHostAsync(source, control);
        try
        {
            var state = app.Services.GetRequiredService<CameraAnalysisState>();
            await EventuallyAsync(() => Task.FromResult(state.Get(cameraId).FrameId == "first-frame"));
            var firstSession = state.Get(cameraId).TrackingSession;
            await File.WriteAllTextAsync(Path.Combine(control, cameraId + ".mode"), mode);
            source.Frames[cameraId] = new([0xff, 0xd8, 0xff, 0xd9], DateTimeOffset.UtcNow, "after-fault");
            await EventuallyAsync(() => Task.FromResult(state.Get(cameraId).FrameId == "after-fault" && state.Get(cameraId).TrackingSession != firstSession));
            var requests = ReadFaultRequests(control);
            Assert.Equal(2, requests.Select(x => x.GetProperty("pid").GetInt32()).Distinct().Count());
            Assert.True(requests[^1].GetProperty("resetTracker").GetBoolean());
            await using var verify = new SmartPoolDbContext(options);
            // Fresh normal analysis or the ten-second evidence fallback now
            // cancels the persisted alert independently of process recovery.
            await EventuallyAsync(async () => (await verify.Warnings.AsNoTracking().SingleAsync()).Status == "CANCELLED", 15);
            Assert.Null((await verify.Warnings.AsNoTracking().SingleAsync()).VerifiedBy);
            Assert.Empty(await verify.Incidents.ToListAsync());
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [NativeSafetyFact(DisplayName = "CAM-ST-021-01 | LiveCapacityAndReconnectGrace_RetainsWorkerWithinGrace_ThenReleasesSlotToNextCamera"), Trait("PlanId", "CAM-09")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "CAM-ST-021-01")]
    public async Task LiveCapacityAndReconnectGrace_RetainsWorkerWithinGrace_ThenReleasesSlotToNextCamera()
    {
        var source = new FaultCameraSource();
        var control = await FaultControlAsync();
        var second = Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff");
        await using (var db = new SmartPoolDbContext(options))
        {
            db.Equipments.Add(new() { Id = second, Name = "Capacity camera", Category = "Camera", Status = "Active" });
            await db.SaveChangesAsync();
        }

        foreach (var id in new[]
        {
            cameraId,
            second
        }

        )
        {
            source.Status[id] = new("Connected", DateTimeOffset.UtcNow)
            {
                AnalysisSession = "capacity"
            };
            source.Frames[id] = new([0xff, 0xd8, 0xff, 0xd9], DateTimeOffset.UtcNow, id.ToString());
        }

        await using var app = await FaultHostAsync(source, control);
        try
        {
            var state = app.Services.GetRequiredService<CameraAnalysisState>();
            await EventuallyAsync(() => Task.FromResult(state.Get(cameraId).State == "Connected"));
            await Task.Delay(1200);
            Assert.DoesNotContain(ReadFaultRequests(control), x => x.GetProperty("key").GetString() == second.ToString());
            source.Status[second] = new("Disconnected", null);
            source.Status[cameraId] = new("Reconnecting", DateTimeOffset.UtcNow)
            {
                AnalysisSession = "capacity"
            };
            await Task.Delay(1200);
            Assert.Single(File.ReadAllLines(Path.Combine(control, "starts.log")));
            source.Status[cameraId] = new("Reconnecting", DateTimeOffset.UtcNow.AddSeconds(-4))
            {
                AnalysisSession = "capacity"
            };
            source.Status[second] = new("Connected", DateTimeOffset.UtcNow)
            {
                AnalysisSession = "next"
            };
            source.Frames[second] = new([0xff, 0xd8, 0xff, 0xd9], DateTimeOffset.UtcNow, "next-slot");
            await EventuallyAsync(() => Task.FromResult(state.Get(second).FrameId == "next-slot"));
            Assert.NotEqual("Connected", state.Get(cameraId).State);
            Assert.Equal(2, File.ReadAllLines(Path.Combine(control, "starts.log")).Length);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    private async Task<string> FaultControlAsync()
    {
        var root = Path.Combine(RepositoryRoot(), "backend/.test-runtime/faults", database); Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(Path.Combine(root, "config.json"), JsonSerializer.Serialize(new { control_root = root })); return root;
    }
    private Task<Microsoft.AspNetCore.Builder.WebApplication> FaultHostAsync(FaultCameraSource source, string control) => ApiAsync(native: true, configureTestServices: services => {
        services.RemoveAll<ICameraService>(); services.AddSingleton<ICameraService>(source);
        services.RemoveAll<ICameraFrameSource>(); services.AddSingleton<ICameraFrameSource>(source);
        services.PostConfigure<MonitoringOptions>(settings => {
            settings.WorkerPath = Path.Combine(RepositoryRoot(), "backend/tests/support/safety-testing/ai-worker-fault-fixture.py");
            settings.ModelPath = Path.Combine(control, "config.json"); settings.WorkerTimeoutSeconds = 2;
            settings.MaxLiveCameras = 1; settings.LiveReconnectGraceSeconds = 3;
        });
    });
    private static JsonElement[] ReadFaultRequests(string root) => File.ReadAllLines(Path.Combine(root, "requests.log")).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => JsonSerializer.Deserialize<JsonElement>(x)).ToArray();
    private sealed class FaultCameraSource : ICameraService, ICameraFrameSource
    {
        public ConcurrentDictionary<Guid, CameraConnectionStatus> Status { get; } = new();
        public ConcurrentDictionary<Guid, CameraCapturedFrame> Frames { get; } = new();
        public CameraConnectionStatus GetStatus(Guid id) => Status.GetValueOrDefault(id) ?? new("Disconnected", null);
        public CameraCapturedFrame? Capture(Guid id) => Frames.GetValueOrDefault(id);
        public byte[]? GetFrame(Guid id) => Capture(id)?.Jpeg;
        public Task<string> GetIdentityAsync(CameraConnectionConfiguration configuration, CancellationToken ct) => throw new NotSupportedException();
        public Task<ICameraRegistration> PrepareAsync(CameraConnectionConfiguration configuration, CancellationToken ct) => throw new NotSupportedException();
    }
}

public sealed class NativeSafetyTheoryAttribute : TheoryAttribute
{
    public NativeSafetyTheoryAttribute() { if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SMARTPOOL_SAFETY_TEST_PYTHON"))) Skip = "Requires installed Python via native test runner."; }
}
