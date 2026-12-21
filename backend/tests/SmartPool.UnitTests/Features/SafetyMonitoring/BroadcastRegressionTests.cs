using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using SmartPool.Application.Features.ManageEquipments.Cameras;
using SmartPool.Application.Features.SafetyMonitoring;
using SmartPool.Application.Interfaces.Services;
using SmartPool.Infrastructure.SafetyMonitoring;
using Xunit;

namespace SmartPool.UnitTests.Features.SafetyMonitoring;

public sealed class BroadcastRegressionTests
{
    [Fact(DisplayName = "RT-UT-001-01 | F05_HealthyCameraMetadata_ShouldNotWaitForSevenOtherSendTimeouts")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "RT-UT-001-01")]
    public async Task F05_HealthyCameraMetadata_ShouldNotWaitForSevenOtherSendTimeouts()
    {
        var cameras = new Mock<ICameraService>();
        cameras.Setup(x => x.GetStatus(It.IsAny<Guid>())).Returns(new CameraConnectionStatus("Connected", DateTimeOffset.UtcNow));
        var file = typeof(CameraAnalysisState).Assembly.Location;
        var state = new CameraAnalysisState(cameras.Object, Options.Create(new MonitoringOptions { Enabled = true, PythonPath = file, WorkerPath = file, ModelPath = file }));
        for (var i = 0; i < 8; i++)
            state.Set(Guid.NewGuid(), "frame-" + i, DateTimeOffset.UtcNow, [], [1]);
        // The production worker enumerates this same stable set. Put the healthy
        // destination last to reproduce the worst case without relying on GUID order.
        var healthy = state.Active()[^1].CameraId!.Value;
        var delivered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allSlowEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSlow = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slowGroups = new ConcurrentDictionary<string, byte>();
        var slowCompleted = 0;
        var notifications = new Mock<INotificationService>();
        notifications.Setup(x => x.SendToGroupAsync(It.IsAny<string>(), "camera_analysis", It.IsAny<object>(), It.IsAny<CancellationToken>())).Returns(async (string group, string name, object payload, CancellationToken ct) =>
        {
            if (group == $"camera-analysis_{healthy:N}")
                delivered.TrySetResult();
            else
            {
                if (slowGroups.TryAdd(group, 0) && slowGroups.Count == 7)
                    allSlowEntered.TrySetResult();
                // Keep all seven sends blocked even after their timeout tokens
                // cancel. A serial broadcaster cannot deliver the healthy frame.
                await releaseSlow.Task;
                Interlocked.Increment(ref slowCompleted);
            }
        });
        using var services = new ServiceCollection().AddSingleton(notifications.Object).BuildServiceProvider();
        using var worker = new CameraAnalysisBroadcastWorker(state, services.GetRequiredService<IServiceScopeFactory>(), NullLogger<CameraAnalysisBroadcastWorker>.Instance);
        try
        {
            await worker.StartAsync(default);
            // Test ordering, not OS/JIT startup latency on a shared CI runner.
            // The deadline only guards a deadlock; it does not release slow sends.
            await Task.WhenAll(delivered.Task, allSlowEntered.Task).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(7, slowGroups.Count);
            Assert.Equal(0, Volatile.Read(ref slowCompleted));
        }
        finally
        {
            releaseSlow.TrySetResult();
            await worker.StopAsync(default).WaitAsync(TimeSpan.FromSeconds(3));
        }
    }
}
