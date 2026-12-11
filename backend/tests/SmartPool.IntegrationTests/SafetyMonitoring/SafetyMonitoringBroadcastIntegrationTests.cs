using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using SmartPool.Application.Features.SafetyMonitoring;
using SmartPool.Application.Interfaces.Services;
using SmartPool.Infrastructure.Persistence.DbContext;
using SmartPool.Infrastructure.SafetyMonitoring;
using SmartPool.Infrastructure.Services;

namespace SmartPool.IntegrationTests.SafetyMonitoring;

public sealed partial class SafetyMonitoringTests
{
    [Fact(DisplayName = "RT-IT-001-01 | AnalysisBroadcaster_CoalescesBurst_RetriesFailedLatestFrame_AndDeliversOnceThroughRealHub"), Trait("PlanId", "CAM-10")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "RT-IT-001-01")]
    public async Task AnalysisBroadcaster_CoalescesBurst_RetriesFailedLatestFrame_AndDeliversOnceThroughRealHub()
    {
        var gate = new AnalysisPublishFault();
        var camera = new ControlledCameraStatus
        {
            State = "Connected"
        };
        await using var app = await ApiAsync(configureTestServices: services =>
        {
            services.RemoveAll<ICameraService>();
            services.AddSingleton<ICameraService>(camera);
            foreach (var descriptor in services.Where(x => x.ServiceType == typeof(IHostedService) && x.ImplementationType == typeof(LiveMonitoringWorker)).ToArray())
                services.Remove(descriptor);
            services.RemoveAll<INotificationService>();
            services.AddScoped<SignalRNotificationService>();
            services.AddScoped<INotificationService>(sp => new AnalysisPublishProxy(sp.GetRequiredService<SignalRNotificationService>(), gate));
        });
        try
        {
            await using var client = await HubProbe.ConnectAsync(app.Urls.Single(), await TokenAsync(app, "ADMIN"));
            Assert.False((await client.InvokeAsync("SubscribeCameraAnalysis", cameraId)).TryGetProperty("error", out _));
            var monitoring = app.Services.GetRequiredService<IOptions<MonitoringOptions>>().Value;
            monitoring.Enabled = true;
            // Only satisfy state configuration checks; the native worker is removed above.
            monitoring.PythonPath = monitoring.WorkerPath = monitoring.ModelPath = typeof(CameraAnalysisState).Assembly.Location;
            var state = app.Services.GetRequiredService<CameraAnalysisState>();
            state.Set(cameraId, "burst-0", DateTimeOffset.UtcNow, [], [0xff, 0xd8, 0xff, 0xd9]);
            await gate.FirstAttempt.Task.WaitAsync(TimeSpan.FromSeconds(5));
            for (var i = 1; i <= 50; i++)
                state.Set(cameraId, $"burst-{i}", DateTimeOffset.UtcNow, [], [0xff, 0xd8, 0xff, 0xd9]);
            gate.Release.TrySetResult();
            var received = await client.EventAsync("camera_analysis");
            Assert.Equal(cameraId, received.GetProperty("cameraId").GetGuid());
            Assert.Equal("burst-50", received.GetProperty("frameId").GetString());
            // Observe several 75ms broadcast cycles after the successful send.
            await Task.Delay(350);
            Assert.Equal(new[] { "burst-0", "burst-50", "burst-50" }, gate.AttemptedFrames.ToArray());
            Assert.Single(client.Events, x => x.Target == "camera_analysis");
            Assert.Equal("burst-50", state.Get(cameraId).FrameId);
            await using var db = new SmartPoolDbContext(options);
            Assert.Empty(await db.Warnings.ToListAsync());
            Assert.Empty(await db.Incidents.ToListAsync());
        }
        finally
        {
            gate.Release.TrySetResult();
            await app.StopAsync();
        }
    }

    private sealed class AnalysisPublishFault
    {
        public TaskCompletionSource FirstAttempt { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ConcurrentQueue<string> AttemptedFrames { get; } = new();
        public int Attempts;
    }

    private sealed class AnalysisPublishProxy(SignalRNotificationService inner, AnalysisPublishFault gate) : INotificationService
    {
        public Task SendToUserAsync(string userId, string eventName, object payload, CancellationToken ct = default) => inner.SendToUserAsync(userId, eventName, payload, ct);
        public Task SendToAllAsync(string eventName, object payload, CancellationToken ct = default) => inner.SendToAllAsync(eventName, payload, ct);
        public async Task SendToGroupAsync(string group, string eventName, object payload, CancellationToken ct = default)
        {
            if (eventName == "camera_analysis" && payload is CameraAnalysisDto frame) {
                gate.AttemptedFrames.Enqueue(frame.FrameId!);
                var attempt = Interlocked.Increment(ref gate.Attempts);
                if (attempt == 1) { gate.FirstAttempt.TrySetResult(); await gate.Release.Task.WaitAsync(ct); }
                if (attempt <= 2) throw new IOException("Controlled test-only metadata publication failure");
            }
            await inner.SendToGroupAsync(group, eventName, payload, ct);
        }
    }
}
