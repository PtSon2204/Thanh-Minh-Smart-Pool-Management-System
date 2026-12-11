using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SmartPool.Domain.Entities;
using SmartPool.Infrastructure.Persistence.DbContext;
using SmartPool.Infrastructure.Persistence.Repositories.SafetyMonitoring;
using SmartPool.Infrastructure.SafetyMonitoring;
using SmartPool.Application.Features.SafetyMonitoring;

namespace SmartPool.IntegrationTests.SafetyMonitoring;

public sealed partial class SafetyMonitoringTests
{
    [Fact(DisplayName = "SC-IT-004-01 | SnapshotRamLanes_RejectSeventeenthEach_ThenDrainAndCommitOnlyAcceptedFrames"), Trait("PlanId", "IMG-03")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "SC-IT-004-01")]
    public async Task SnapshotRamLanes_RejectSeventeenthEach_ThenDrainAndCommitOnlyAcceptedFrames()
    {
        var settings = Options.Create(new MonitoringOptions { StoragePath = Path.Combine(RepositoryRoot(), "backend/.test-runtime/jobs", database), MaxPendingAlertSnapshots = 64 });
        // No host consumes these lanes until both bounded queues are saturated.
        var files = new MonitoringFiles(settings, new SnapshotTestEnvironment());
        var queue = new AlertSnapshotQueue(files, settings, NullLogger<AlertSnapshotQueue>.Instance);
        byte[] jpeg = [0xff, 0xd8, 0xff, 0xd9];
        foreach (var severity in new[]
        {
            "WARNING",
            "CRITICAL"
        }

        )
        {
            for (var i = 0; i < 16; i++)
                Assert.True(queue.TryStage(Event(severity, episode: $"{severity}-{i}"), jpeg));
            Assert.False(queue.TryStage(Event(severity, episode: $"rejected-{severity}"), jpeg));
        }

        Assert.Equal(2, queue.RejectedSnapshots);
        Assert.False(Directory.Exists(files.Root));
        await using (var db = new SmartPoolDbContext(options))
            Assert.Empty(await db.Warnings.ToListAsync());
        using (var staging = new AlertSnapshotStagingWorker(queue, NullLogger<AlertSnapshotStagingWorker>.Instance))
        {
            await staging.StartAsync(default);
            await staging.StopAsync(default);
        }

        Assert.Equal(32, queue.PendingFiles().Count());
        foreach (var path in queue.PendingFiles())
        {
            var job = await queue.ReadAsync(path, default);
            Assert.DoesNotContain("rejected-", job.Command.Decision.Episode);
            Assert.Null(job.Command.ImageUrl);
            Assert.Equal(jpeg, await File.ReadAllBytesAsync(files.PathFor($"{job.Id:N}-source.jpg")));
            // Controlled durable upload result; this is not a Cloudinary assertion.
            await queue.SaveAsync(job with { Command = job.Command with { ImageUrl = "https://example.test/ram-lanes.jpg" } }, default);
        }

        await using var app = await ApiAsync();
        try
        {
            await EventuallyAsync(async () =>
            {
                await using var db = new SmartPoolDbContext(options);
                return await db.Warnings.CountAsync() == 32;
            });
            await EventuallyAsync(() => Task.FromResult(!queue.PendingFiles().Any()));
            await using var verify = new SmartPoolDbContext(options);
            var warnings = await verify.Warnings.AsNoTracking().ToListAsync();
            Assert.Equal(16, warnings.Count(x => x.SeverityLevel == "WARNING"));
            Assert.Equal(16, warnings.Count(x => x.SeverityLevel == "CRITICAL"));
            Assert.All(warnings, x =>
            {
                Assert.Equal("COMPLETED", x.SnapshotStatus);
                Assert.Equal("https://example.test/ram-lanes.jpg", x.ImageUrl);
            });
            Assert.Empty(await verify.Incidents.ToListAsync());
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact(DisplayName = "SC-IT-005-01 | TwoSnapshotHosts_RespectExclusiveFileLease_ThenPersistOneWarning"), Trait("PlanId", "IMG-05")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "SC-IT-005-01")]
    public async Task TwoSnapshotHosts_RespectExclusiveFileLease_ThenPersistOneWarning()
    {
        var settings = Options.Create(new MonitoringOptions { StoragePath = Path.Combine(RepositoryRoot(), "backend/.test-runtime/jobs", database) });
        var files = new MonitoringFiles(settings, new SnapshotTestEnvironment());
        var queue = new AlertSnapshotQueue(files, settings, NullLogger<AlertSnapshotQueue>.Instance);
        Assert.True(await queue.StageAsync(Event(episode: "two-hosts"), [0xff, 0xd8, 0xff, 0xd9], default));
        var pending = Assert.Single(queue.PendingFiles());
        var job = await queue.ReadAsync(pending, default);
        await queue.SaveAsync(job with { Command = job.Command with { ImageUrl = "https://example.test/leased.jpg" } }, default);
        await using var lease = new FileStream(pending + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        await using var first = await ApiAsync();
        await using var second = await ApiAsync();
        try
        {
            await Task.Delay(500);
            await using (var db = new SmartPoolDbContext(options))
                Assert.Empty(await db.Warnings.ToListAsync());
            Assert.True(File.Exists(pending));
            await lease.DisposeAsync();
            await EventuallyAsync(async () =>
            {
                await using var db = new SmartPoolDbContext(options);
                return await db.Warnings.CountAsync() == 1;
            });
            await EventuallyAsync(() => Task.FromResult(!File.Exists(pending)));
            await using var verify = new SmartPoolDbContext(options);
            Assert.Equal("https://example.test/leased.jpg", (await verify.Warnings.AsNoTracking().SingleAsync()).ImageUrl);
            Assert.Empty(await verify.Incidents.ToListAsync());
        }
        finally
        {
            await second.StopAsync();
            await first.StopAsync();
        }
    }

    [Fact(DisplayName = "SC-IT-006-01 | LegacySnapshotRecovery_ExpiresStaleLeases_PreservesFreshOnes_AndStopsAfterThreeAttempts"), Trait("PlanId", "IMG-07")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "SC-IT-006-01")]
    public async Task LegacySnapshotRecovery_ExpiresStaleLeases_PreservesFreshOnes_AndStopsAfterThreeAttempts()
    {
        var now = DateTime.UtcNow;
        Warning Row(string snapshot, int attempts, bool stale) => new()
        {
            Id = Guid.NewGuid(),
            CamId = cameraId,
            WarningTime = now,
            CreatedAt = now,
            UpdatedAt = stale ? now.AddMinutes(-3) : now,
            SeverityLevel = "CRITICAL",
            Status = "PENDING",
            ImageUrl = "",
            SnapshotStatus = snapshot,
            SnapshotAttempts = attempts
        };
        var missing = Row("CAPTURING", 0, true);
        var available = Row("CAPTURING", 0, true);
        var retry = Row("UPLOADING", 2, true);
        var exhausted = Row("UPLOADING", 3, true);
        var freshUpload = Row("UPLOADING", 1, false);
        var freshCapture = Row("CAPTURING", 0, false);
        await using (var db = new SmartPoolDbContext(options))
        {
            db.Warnings.AddRange(missing, available, retry, exhausted, freshUpload, freshCapture);
            await db.SaveChangesAsync();
        }

        var files = new MonitoringFiles(Options.Create(new MonitoringOptions { StoragePath = Path.Combine(RepositoryRoot(), "backend/.test-runtime/jobs", database) }), new SnapshotTestEnvironment());
        await File.WriteAllBytesAsync(files.PathFor($"{available.Id:N}-source.jpg"), [0xff, 0xd8, 0xff, 0xd9]);
        await File.WriteAllTextAsync(files.PathFor($"{available.Id:N}-boxes.json"), "[]");
        // Missing renderer fails before any Cloudinary request; production retry scheduling remains unchanged.
        await using var app = await ApiAsync(snapshotPython: Path.Combine(RepositoryRoot(), "backend/.test-runtime/missing-renderer.exe"));
        try
        {
            await EventuallyAsync(async () =>
            {
                await using var db = new SmartPoolDbContext(options);
                return await db.Warnings.CountAsync(x => x.SnapshotStatus == "FAILED") == 4;
            }, seconds: 40);
            await using var verify = new SmartPoolDbContext(options);
            var rows = await verify.Warnings.AsNoTracking().ToDictionaryAsync(x => x.Id);
            Assert.Equal(0, rows[missing.Id].SnapshotAttempts);
            Assert.Equal(3, rows[available.Id].SnapshotAttempts);
            Assert.Equal(3, rows[retry.Id].SnapshotAttempts);
            Assert.Equal(3, rows[exhausted.Id].SnapshotAttempts);
            Assert.Equal("UPLOADING", rows[freshUpload.Id].SnapshotStatus);
            Assert.Equal(1, rows[freshUpload.Id].SnapshotAttempts);
            Assert.Equal("CAPTURING", rows[freshCapture.Id].SnapshotStatus);
            Assert.Equal(0, rows[freshCapture.Id].SnapshotAttempts);
            Assert.All(rows.Values, row =>
            {
                Assert.Equal("PENDING", row.Status);
                Assert.Empty(row.ImageUrl);
            });
            Assert.Empty(await verify.Incidents.ToListAsync());
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact(DisplayName = "SC-IT-007-01 | IncidentReader_ConcurrentInsertBetweenSummaryAndPage_UsesOneRepeatableReadSnapshot"), Trait("PlanId", "HIS-02")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-67")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "SC-IT-007-01")]
    public async Task IncidentReader_ConcurrentInsertBetweenSummaryAndPage_UsesOneRepeatableReadSnapshot()
    {
        var originalId = Guid.NewGuid();
        var insertedId = Guid.NewGuid();
        var time = DateTime.UtcNow;
        await using (var seed = new SmartPoolDbContext(options))
        {
            seed.Incidents.Add(new Incident { Id = originalId, Title = "Existing", CameraId = cameraId, Status = "Pending", SeverityLevel = "EMERGENCY", IncidentTime = time });
            await seed.SaveChangesAsync();
        }

        var barrier = new SummaryReadBarrier();
        var isolated = new DbContextOptionsBuilder<SmartPoolDbContext>(options).AddInterceptors(barrier).Options;
        await using var readerDb = new SmartPoolDbContext(isolated);
        var search = new SafetyIncidentReader(readerDb).SearchAsync(new() { PageSize = 10 }, default);
        try
        {
            Assert.Equal(IsolationLevel.RepeatableRead, await barrier.Reached.Task.WaitAsync(TimeSpan.FromSeconds(10)));
            await using var writer = new SmartPoolDbContext(options);
            writer.Incidents.Add(new Incident { Id = insertedId, Title = "Concurrent", CameraId = cameraId, Status = "Pending", SeverityLevel = "EMERGENCY", IncidentTime = time.AddSeconds(1) });
            await writer.SaveChangesAsync();
        }
        finally
        {
            barrier.Resume.TrySetResult();
        }

        var snapshot = await search;
        Assert.Equal(1, snapshot.TotalCount);
        Assert.Equal(1, snapshot.PendingCount);
        Assert.Equal(1, snapshot.CameraCount);
        Assert.Equal(originalId, Assert.Single(snapshot.Items).Id);
        await using var fresh = new SmartPoolDbContext(options);
        var after = await new SafetyIncidentReader(fresh).SearchAsync(new() { PageSize = 10 }, default);
        Assert.Equal(2, after.TotalCount);
        Assert.Equal(2, after.Items.Count);
        Assert.Equal(insertedId, after.Items[0].Id);
    }

    private sealed class SummaryReadBarrier : DbCommandInterceptor
    {
        public TaskCompletionSource<IsolationLevel> Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("count(*)", StringComparison.OrdinalIgnoreCase) && command.CommandText.Contains("incidents", StringComparison.OrdinalIgnoreCase)) {
                Reached.TrySetResult(command.Transaction!.IsolationLevel);
                await Resume.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
            }
            return result;
        }
    }

    private sealed class SnapshotTestEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Testing";
        public string ApplicationName { get; set; } = "SafetyIntegration";
        public string ContentRootPath { get; set; } = RepositoryRoot();
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }
}
