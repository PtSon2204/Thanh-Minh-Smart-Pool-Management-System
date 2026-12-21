using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using SmartPool.Application.Features.SafetyMonitoring;
using SmartPool.Application.Interfaces.Services;
using SmartPool.Infrastructure.SafetyMonitoring;

namespace SmartPool.UnitTests.Features.SafetyMonitoring;

public sealed class LiveAlertSnapshotTests
{
    [Fact]
    public async Task MixedSeverityLiveFrame_StagesEachAlertWithOnlyItsOwnSnapshotDecision()
    {
        var root = Path.Combine(Path.GetTempPath(), "smartpool-single-alert-" + Guid.NewGuid().ToString("N"));
        try
        {
            var options = Options.Create(new MonitoringOptions { StoragePath = root });
            var files = new MonitoringFiles(options, Mock.Of<IHostEnvironment>());
            var queue = new AlertSnapshotQueue(files, options, NullLogger<AlertSnapshotQueue>.Instance);
            using var live = new LiveMonitoringWorker(null!, null!, null!, null!, options,
                Options.Create(new RiskOptions()), queue, NullLogger<LiveMonitoringWorker>.Instance);
            var observed = DateTimeOffset.UtcNow;
            byte[] source = [0xff, 0xd8, 1, 0xff, 0xd9];
            RiskDecision[] decisions = [
                new("warning-person", "warning-episode", "WARNING", .5, 100, [.1, .2, .3, .4]),
                new("critical-person", "critical-episode", "CRITICAL", .9, 100, [.6, .2, .8, .4])
            ];
            var detections = decisions.Select(x => new TrackedDetection(x.TrackId, "drowning", .95, x.Box)).ToArray();
            // Exercise the actual LIVE producer boundary with two people in one frame.
            var stage = typeof(LiveMonitoringWorker).GetMethod("StageSnapshots", BindingFlags.Instance | BindingFlags.NonPublic)!;
            stage.Invoke(live, [Guid.NewGuid(), new CameraCapturedFrame(source, observed, "mixed-frame"),
                detections, decisions, DateTimeOffset.MinValue, CancellationToken.None]);
            using var staging = new AlertSnapshotStagingWorker(queue, NullLogger<AlertSnapshotStagingWorker>.Instance);
            await staging.StartAsync(default);
            await staging.StopAsync(default);
            var jobs = await Task.WhenAll(queue.PendingFiles().Select(path => queue.ReadAsync(path, default)));
            Assert.Equal(2, jobs.Length);
            foreach (var job in jobs)
            {
                var expected = Assert.Single(decisions, x => x.TrackId == job.Command.Decision.TrackId);
                Assert.Equal(expected.Severity, job.Command.Decision.Severity);
                Assert.Equal(observed.UtcDateTime, job.Command.ObservedAt);
                Assert.Equal(source, await File.ReadAllBytesAsync(files.PathFor($"{job.Id:N}-source.jpg")));
                var boxes = JsonSerializer.Deserialize<RiskDecision[]>(
                    await File.ReadAllTextAsync(files.PathFor($"{job.Id:N}-boxes.json")), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
                var box = Assert.Single(boxes);
                Assert.Equal(expected.TrackId, box.TrackId);
                Assert.Equal(expected.Episode, box.Episode);
                Assert.Equal(expected.Severity, box.Severity);
                Assert.Equal(expected.Box, box.Box);
                Assert.False(File.Exists(files.PathFor($"{job.Id:N}.jpg")),
                    "A per-person alert must not reuse the annotated multi-person preview; render its own saved decision.");
            }
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}
