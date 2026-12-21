using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using SmartPool.Application.Features.ManageEquipments.Cameras;
using SmartPool.Application.Features.SafetyMonitoring;
using SmartPool.Infrastructure.SafetyMonitoring;

namespace SmartPool.UnitTests.Features.SafetyMonitoring;

public sealed class SafetyHardeningTests
{
    [Fact(DisplayName = "CAM-UT-039-01 | SelectLiveCamera_ConnectedCandidate_TakesPriorityOverOfflineWorker")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "CAM-UT-039-01")]
    public void SelectLiveCamera_ConnectedCandidate_TakesPriorityOverOfflineWorker()
    {
        var now = DateTimeOffset.UtcNow;
        var offline = Guid.NewGuid();
        var connected = Guid.NewGuid();
        var browser = Guid.NewGuid();
        var running = new HashSet<Guid>
        {
            offline
        };
        (Guid, CameraConnectionStatus)[] candidates = [(offline, new("Disconnected", now.AddSeconds(-2))), (connected, new("Connected", now)), (browser, new("Disconnected", null))];
        Assert.Equal(new[] { connected }, LiveCameraSelection.Select(candidates, running, 1, now, TimeSpan.FromSeconds(15)));
    }

    [Fact(DisplayName = "CAM-UT-040-01 | SelectLiveCamera_DisconnectedWithinGrace_RetainsWorker")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "CAM-UT-040-01")]
    public void SelectLiveCamera_DisconnectedWithinGrace_RetainsWorker()
    {
        var now = DateTimeOffset.UtcNow;
        var offline = Guid.NewGuid();
        var connected = Guid.NewGuid();
        var browser = Guid.NewGuid();
        var running = new HashSet<Guid>
        {
            offline
        };
        (Guid, CameraConnectionStatus)[] candidates = [(offline, new("Disconnected", now.AddSeconds(-2))), (connected, new("Connected", now)), (browser, new("Disconnected", null))];
        Assert.Equal(new[] { offline }, LiveCameraSelection.Select(candidates.Take(1), running, 1, now, TimeSpan.FromSeconds(15)));
    }

    [Fact(DisplayName = "CAM-UT-041-01 | SelectLiveCamera_DisconnectedBeyondGrace_ReleasesSlot")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "CAM-UT-041-01")]
    public void SelectLiveCamera_DisconnectedBeyondGrace_ReleasesSlot()
    {
        var now = DateTimeOffset.UtcNow;
        var offline = Guid.NewGuid();
        var connected = Guid.NewGuid();
        var browser = Guid.NewGuid();
        var running = new HashSet<Guid>
        {
            offline
        };
        (Guid, CameraConnectionStatus)[] candidates = [(offline, new("Disconnected", now.AddSeconds(-2))), (connected, new("Connected", now)), (browser, new("Disconnected", null))];
        Assert.Empty(LiveCameraSelection.Select(candidates.Take(1), running, 1, now.AddSeconds(16), TimeSpan.FromSeconds(15)));
    }

    [Fact(DisplayName = "CAM-UT-042-01 | ConnectedWorkers_AreStableWhenOtherConnectedCamerasCompeteForCapacity")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "CAM-UT-042-01")]
    public void ConnectedWorkers_AreStableWhenOtherConnectedCamerasCompeteForCapacity()
    {
        var now = DateTimeOffset.UtcNow;
        var current = Guid.NewGuid();
        var other = Guid.NewGuid();
        (Guid, CameraConnectionStatus)[] candidates = [(other, new("Connected", now)), (current, new("Connected", now))];
        Assert.Equal(new[] { current }, LiveCameraSelection.Select(candidates, new HashSet<Guid> { current }, 1, now, TimeSpan.FromSeconds(15)));
    }

    [Fact(DisplayName = "SC-UT-014-01 | ThresholdSnapshots_NeverMixTwoConcurrentVersions")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-68")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "SC-UT-014-01")]
    public async Task ThresholdSnapshots_NeverMixTwoConcurrentVersions()
    {
        var first = new RiskOptions
        {
            ConfidenceThreshold = .6,
            MinObservations = 2,
            WindowSeconds = 3
        };
        var second = new RiskOptions
        {
            ConfidenceThreshold = .9,
            MinObservations = 5,
            WindowSeconds = 8
        };
        var shared = first.Clone();
        using var start = new Barrier(2);
        await Task.WhenAll(Task.Run(() =>
        {
            start.SignalAndWait();
            for (var i = 0; i < 20000; i++)
                shared.CopyFrom(i % 2 == 0 ? first : second);
        }), Task.Run(() =>
        {
            start.SignalAndWait();
            for (var i = 0; i < 20000; i++)
            {
                var snapshot = shared.Clone();
                Assert.True(snapshot.ConfidenceThreshold == .6 && snapshot.MinObservations == 2 && snapshot.WindowSeconds == 3 || snapshot.ConfidenceThreshold == .9 && snapshot.MinObservations == 5 && snapshot.WindowSeconds == 8);
            }
        }));
    }

    [Fact(DisplayName = "SC-UT-015-01 | StageAcceptedWarning_DiskFullThenAvailable_PreservesUntilDurable")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "SC-UT-015-01")]
    public async Task StageAcceptedWarning_DiskFullThenAvailable_PreservesUntilDurable()
    {
        var root = Path.Combine(Path.GetTempPath(), "smartpool-hardening-" + Guid.NewGuid().ToString("N"));
        var options = Options.Create(new MonitoringOptions { StoragePath = root, MaxPendingAlertSnapshots = 16 });
        var files = new MonitoringFiles(options, Mock.Of<IHostEnvironment>());
        var reachedCapacity = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var queueLog = new Mock<ILogger<AlertSnapshotQueue>>();
        queueLog.Setup(x => x.Log(It.IsAny<LogLevel>(), It.IsAny<EventId>(), It.Is<It.IsAnyType>((state, _) => state.ToString()!.Contains("Snapshot outbox is full")), It.IsAny<Exception?>(), It.IsAny<Func<It.IsAnyType, Exception?, string>>())).Callback(new InvocationAction(_ => reachedCapacity.TrySetResult()));
        var queue = new AlertSnapshotQueue(files, options, queueLog.Object);
        RecordRiskCommand Command(string episode, string severity = "WARNING") => new(Guid.NewGuid(), new("1", episode, severity, .9, 1, [.1, .1, .3, .3]), .9, DateTime.UtcNow);
        byte[] jpeg = [0xff, 0xd8, 0xff, 0xd9];
        using var worker = new AlertSnapshotStagingWorker(queue, NullLogger<AlertSnapshotStagingWorker>.Instance);
        try
        {
            for (var i = 0; i < 16; i++)
                await queue.StageAsync(Command("disk-" + i), jpeg, default);
            var pending = Command("accepted-warning");
            Assert.True(queue.TryStage(pending, jpeg));
            await worker.StartAsync(default);
            await reachedCapacity.Task.WaitAsync(TimeSpan.FromSeconds(4));
            foreach (var path in queue.PendingFiles().ToArray())
                queue.Complete((await queue.ReadAsync(path, default)).Id);
            await worker.StopAsync(default).WaitAsync(TimeSpan.FromSeconds(4));
            var saved = await queue.ReadAsync(Assert.Single(queue.PendingFiles()), default);
            Assert.Equal("accepted-warning", saved.Command.Decision.Episode);
        }
        finally
        {
            await worker.StopAsync(default);
            var resolved = Path.GetFullPath(root);
            var allowed = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) + Path.DirectorySeparatorChar;
            if (resolved.StartsWith(allowed, StringComparison.OrdinalIgnoreCase) && Directory.Exists(resolved))
                Directory.Delete(resolved, true);
        }
    }

    [Fact(DisplayName = "SC-UT-015-02 | StageSnapshots_WarningRamFull_ReservesCriticalCapacity")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "SC-UT-015-02")]
    public async Task StageSnapshots_WarningRamFull_ReservesCriticalCapacity()
    {
        var root = Path.Combine(Path.GetTempPath(), "smartpool-hardening-" + Guid.NewGuid().ToString("N"));
        var options = Options.Create(new MonitoringOptions { StoragePath = root, MaxPendingAlertSnapshots = 16 });
        var files = new MonitoringFiles(options, Mock.Of<IHostEnvironment>());
        RecordRiskCommand Command(string episode, string severity = "WARNING") => new(Guid.NewGuid(), new("1", episode, severity, .9, 1, [.1, .1, .3, .3]), .9, DateTime.UtcNow);
        byte[] jpeg = [0xff, 0xd8, 0xff, 0xd9];
        try
        {
            var ram = new AlertSnapshotQueue(files, options, NullLogger<AlertSnapshotQueue>.Instance);
            for (var i = 0; i < 16; i++)
                Assert.True(ram.TryStage(Command("ram-" + i), jpeg));
            Assert.False(ram.TryStage(Command("overflow"), jpeg));
            Assert.Equal(1, ram.RejectedSnapshots);
            Assert.True(ram.TryStage(Command("reserved-critical", "CRITICAL"), jpeg));
        }
        finally
        {
            var resolved = Path.GetFullPath(root);
            var allowed = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) + Path.DirectorySeparatorChar;
            if (resolved.StartsWith(allowed, StringComparison.OrdinalIgnoreCase) && Directory.Exists(resolved))
                Directory.Delete(resolved, true);
        }

        await Task.CompletedTask;
    }
}
