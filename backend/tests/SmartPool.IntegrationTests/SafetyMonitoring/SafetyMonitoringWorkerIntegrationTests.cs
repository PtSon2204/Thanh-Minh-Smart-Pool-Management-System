using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SmartPool.Application.Features.SafetyMonitoring;
using SmartPool.Infrastructure.Persistence.DbContext;
using SmartPool.Infrastructure.SafetyMonitoring;

namespace SmartPool.IntegrationTests.SafetyMonitoring;

public sealed partial class SafetyMonitoringTests
{
    [Fact(DisplayName = "MSA-AL-IT-032-01 | StagingWorker_RetainsAcceptedWarningDuringDiskPressure_AndUsesCriticalReserve"), Trait("PlanId", "IMG-03")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "MSA-AL-IT-032-01")]
    public async Task StagingWorker_RetainsAcceptedWarningDuringDiskPressure_AndUsesCriticalReserve()
    {
        await using var app = await ApiAsync();
        try
        {
            var settings = Options.Create(new MonitoringOptions { StoragePath = Path.Combine(RepositoryRoot(), "backend/.test-runtime/jobs", database, "pressure"), MaxPendingAlertSnapshots = 16 });
            var files = new MonitoringFiles(settings, app.Services.GetRequiredService<IHostEnvironment>());
            var queue = new AlertSnapshotQueue(files, settings, NullLogger<AlertSnapshotQueue>.Instance);
            byte[] jpeg = [0xff, 0xd8, 0xff, 0xd9];
            for (var index = 0; index < 16; index++)
                Assert.True(await queue.StageAsync(Event(episode: $"disk-{index}"), jpeg, default));
            Assert.False(await queue.StageAsync(Event(episode: "disk-overflow"), jpeg, default));
            Assert.True(queue.TryStage(Event(episode: "retained-warning"), jpeg));
            Assert.True(queue.TryStage(Event("CRITICAL", episode: "reserved-critical"), jpeg));
            using var worker = new AlertSnapshotStagingWorker(queue, NullLogger<AlertSnapshotStagingWorker>.Instance);
            await worker.StartAsync(default);
            try
            {
                await EventuallyAsync(() => Task.FromResult(queue.PendingFiles().Count() == 17));
                var jobs = new List<PendingAlertSnapshot>();
                foreach (var path in queue.PendingFiles())
                    jobs.Add(await queue.ReadAsync(path, default));
                Assert.Contains(jobs, x => x.Command.Decision.Severity == "CRITICAL");
                Assert.DoesNotContain(jobs, x => x.Command.Decision.Episode == "retained-warning");
                // Both lanes share disk capacity; release two rows so count falls below 16.
                foreach (var job in jobs.Where(x => x.Command.Decision.Severity == "WARNING").Take(2))
                    queue.Complete(job.Id);
                await EventuallyAsync(async () =>
                {
                    foreach (var path in queue.PendingFiles())
                        if ((await queue.ReadAsync(path, default)).Command.Decision.Episode == "retained-warning")
                            return true;
                    return false;
                });
                await using var verify = new SmartPoolDbContext(options);
                Assert.Empty(await verify.Warnings.ToListAsync());
            }
            finally
            {
                await worker.StopAsync(default);
            }
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact(DisplayName = "SC-IT-015-01 | SnapshotConsumers_ProcessIndependentDurableJobs_DespiteMalformedNeighbor_WithoutDuplicates"), Trait("PlanId", "IMG-05")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "SC-IT-015-01")]
    public async Task SnapshotConsumers_ProcessIndependentDurableJobs_DespiteMalformedNeighbor_WithoutDuplicates()
    {
        AlertSnapshotQueue queue;
        await using (var first = await ApiAsync(snapshotPython: Path.Combine(RepositoryRoot(), "backend/.test-runtime/missing-renderer.exe")))
        {
            queue = first.Services.GetRequiredService<AlertSnapshotQueue>();
            await first.StopAsync();
            for (var index = 0; index < 8; index++)
            {
                Assert.True(await queue.StageAsync(Event(episode: $"concurrent-snapshot-{index}"), [0xff, 0xd8, 0xff, 0xd9], default));
            }

            foreach (var path in queue.PendingFiles())
            {
                var job = await queue.ReadAsync(path, default);
                await queue.SaveAsync(job with { Command = job.Command with { ImageUrl = "https://example.test/concurrent.jpg" }, NextAttemptAt = DateTimeOffset.MinValue }, default);
            }
        }

        var invalid = Path.Combine(RepositoryRoot(), "backend/.test-runtime/jobs", database, $"{Guid.NewGuid():N}-pending-alert.json");
        await File.WriteAllTextAsync(invalid, "{malformed-json");
        await using var second = await ApiAsync();
        try
        {
            await EventuallyAsync(async () =>
            {
                await using var db = new SmartPoolDbContext(options);
                return await db.Warnings.CountAsync() == 8;
            });
            await EventuallyAsync(() => Task.FromResult(second.Services.GetRequiredService<AlertSnapshotQueue>().PendingFiles().Count() == 1));
            await using var verify = new SmartPoolDbContext(options);
            var rows = await verify.Warnings.AsNoTracking().ToArrayAsync();
            Assert.Equal(8, rows.Select(x => x.Id).Distinct().Count());
            Assert.All(rows, row =>
            {
                Assert.Equal(cameraId, row.CamId);
                Assert.Equal("https://example.test/concurrent.jpg", row.ImageUrl);
                Assert.Equal("COMPLETED", row.SnapshotStatus);
            });
            Assert.True(File.Exists(invalid));
            Assert.Empty(await verify.Incidents.ToListAsync());
        }
        finally
        {
            await second.StopAsync();
        }
    }

    [Fact(DisplayName = "CFG-IT-009-01 | SavedThresholds_ApplyToExistingEngine_WithoutResettingEpisodeOrObservationWindow"), Trait("PlanId", "CFG-02")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-68")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "CFG-IT-009-01")]
    public async Task SavedThresholds_ApplyToExistingEngine_WithoutResettingEpisodeOrObservationWindow()
    {
        await using var app = await ApiAsync();
        try
        {
            var options = app.Services.GetRequiredService<IOptions<RiskOptions>>().Value;
            var thresholds = app.Services.GetRequiredService<IRiskThresholds>();
            var engine = new RiskDecisionEngine(options);
            TrackedDetection[] detections = [new("hot-track", "drowning", .9, [.1, .1, .3, .5])];
            Assert.Empty(engine.Observe(0, detections));
            Assert.Empty(engine.Observe(1, detections));
            var before = Assert.Single(engine.Observe(2, detections));
            Assert.Equal("WARNING", before.Severity);
            var input = new RiskOptions
            {
                CriticalHoldSeconds = 1
            };
            var saved = await thresholds.SaveAsync(input.ToDto(0, "DATABASE"), userId, default);
            var after = Assert.Single(engine.Observe(3, detections));
            Assert.Equal(before.Episode, after.Episode);
            Assert.Equal("CRITICAL", after.Severity);
            await using var verify = new SmartPoolDbContext(this.options);
            var row = await verify.SafetyMonitoringThresholds.AsNoTracking().SingleAsync();
            Assert.Equal(saved.Version, row.Version);
            Assert.Equal(1, row.CriticalHoldSeconds);
            // Inject a database write failure in this isolated test schema. The
            // proposed thresholds pass application validation but cannot commit.
            await verify.Database.ExecuteSqlRawAsync("ALTER TABLE smart_pool.safety_monitoring_thresholds ADD CONSTRAINT test_confidence_ceiling CHECK (confidence_threshold <= 0.9)");
            await Assert.ThrowsAsync<DbUpdateException>(() => thresholds.SaveAsync(new RiskOptions { ConfidenceThreshold = .95 }.ToDto(0, "DATABASE"), userId, default));
            Assert.Equal(.6, thresholds.Current.ConfidenceThreshold);
            Assert.Equal(1, thresholds.Current.CriticalHoldSeconds);
            await using var unchanged = new SmartPoolDbContext(this.options);
            Assert.Equal(saved.Version, (await unchanged.SafetyMonitoringThresholds.AsNoTracking().SingleAsync()).Version);
        }
        finally
        {
            await app.StopAsync();
        }
    }
}
