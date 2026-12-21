using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SmartPool.Infrastructure.Persistence.DbContext;
using SmartPool.Infrastructure.SafetyMonitoring;

namespace SmartPool.IntegrationTests.SafetyMonitoring;

public sealed partial class SafetyMonitoringTests
{
    [Fact(DisplayName = "SC-IT-008-01 | DurableSnapshot_SurvivesHostRestart_AndReplayDoesNotDuplicateCommittedWarning"), Trait("PlanId", "IMG-04")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "SC-IT-008-01")]
    public async Task DurableSnapshot_SurvivesHostRestart_AndReplayDoesNotDuplicateCommittedWarning()
    {
        string pendingPath;
        Guid jobId;
        AlertSnapshotQueue durableQueue;
        // A real host stages a durable job while its renderer is deliberately unavailable.
        await using (var first = await ApiAsync(snapshotPython: Path.Combine(RepositoryRoot(), "backend/.test-runtime/missing-renderer.exe")))
        {
            var queue = first.Services.GetRequiredService<AlertSnapshotQueue>();
            durableQueue = queue;
            Assert.True(await queue.StageAsync(Event()with { ImageUrl = null }, [0xff, 0xd8, 0xff, 0xd9], default));
            pendingPath = Assert.Single(queue.PendingFiles());
            jobId = (await queue.ReadAsync(pendingPath, default)).Id;
            await first.StopAsync();
        }

        Assert.True(File.Exists(pendingPath));
        // Update the durable result while all consumers are stopped. Editing a live
        // pending job can race an in-flight failure handler saving its old state.
        var recovered = await durableQueue.ReadAsync(pendingPath, default);
        await durableQueue.SaveAsync(recovered with { Command = recovered.Command with { ImageUrl = "https://example.test/restart.jpg" }, NextAttemptAt = DateTimeOffset.MinValue }, default);
        await using (var second = await ApiAsync(snapshotPython: Path.Combine(RepositoryRoot(), "backend/.test-runtime/missing-renderer.exe")))
        {
            try
            {
                var queue = second.Services.GetRequiredService<AlertSnapshotQueue>();
                var job = recovered;
                Assert.Equal(jobId, job.Id);
                // Controlled durable upload result, not a real Cloudinary request.
                await EventuallyAsync(async () =>
                {
                    await using var db = new SmartPoolDbContext(options);
                    return await db.Warnings.AnyAsync();
                });
                await EventuallyAsync(() => Task.FromResult(!File.Exists(pendingPath)));
                await queue.SaveAsync(job with { Command = job.Command with { ImageUrl = "https://example.test/restart.jpg" }, NextAttemptAt = DateTimeOffset.MinValue }, default);
                await EventuallyAsync(() => Task.FromResult(!File.Exists(pendingPath)));
                await using var verify = new SmartPoolDbContext(options);
                var warning = await verify.Warnings.AsNoTracking().SingleAsync();
                Assert.Equal("https://example.test/restart.jpg", warning.ImageUrl);
                Assert.Equal("COMPLETED", warning.SnapshotStatus);
                Assert.Equal("PENDING", warning.Status);
                Assert.Empty(await verify.Incidents.ToListAsync());
            }
            finally
            {
                await second.StopAsync();
            }
        }
    }

    [CloudinarySafetyFact(DisplayName = "SC-IT-009-01 | DurableSnapshot_RealCloudinary_SurvivesHostRestart_ReplaysOnce"), Trait("PlanId", "IMG-04")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "SC-IT-009-01")]
    public async Task DurableSnapshot_RealCloudinary_SurvivesHostRestart_ReplaysOnce()
    {
        var image = await File.ReadAllBytesAsync(Path.Combine(RepositoryRoot(), "frontend/thanh-minh-smart-pool/src/assets/anh-be-boi.jpg"));
        var python = Environment.GetEnvironmentVariable("SMARTPOOL_SAFETY_TEST_PYTHON")!;
        var renderer = Path.Combine(RepositoryRoot(), "backend/ai/worker.py");
        string pendingPath;
        Guid jobId;
        await using (var first = await ApiAsync(realCloudinary: true, snapshotPython: python, configureTestServices: services =>
        {
            // Host 1 must NOT consume the durable job: keep the outbox entry on disk
            // so the restart boundary is what actually re-drives the real upload.
            // RemoveAll(Type) also matches the implementation type of hosted-service
            // factory registrations, which is how SnapshotUploadWorker is added.
            services.RemoveAll(typeof(SmartPool.Infrastructure.SafetyMonitoring.SnapshotUploadWorker));
        }))
        {
            var queue = first.Services.GetRequiredService<AlertSnapshotQueue>();
            Assert.True(await queue.StageAsync(Event()with { ImageUrl = null }, image, default));
            pendingPath = Assert.Single(queue.PendingFiles());
            jobId = (await queue.ReadAsync(pendingPath, default)).Id;
            await first.StopAsync();
        }

        Assert.True(File.Exists(pendingPath));
        await using (var second = await ApiAsync(realCloudinary: true, snapshotPython: python))
        {
            try
            {
                await EventuallyAsync(async () =>
                {
                    await using var db = new SmartPoolDbContext(options);
                    return await db.Warnings.AnyAsync(x => x.Id == jobId);
                }, 180);
                await EventuallyAsync(() => Task.FromResult(!File.Exists(pendingPath)), 180);
                await using var verify = new SmartPoolDbContext(options);
                var warning = await verify.Warnings.AsNoTracking().SingleAsync(x => x.Id == jobId);
                Assert.Equal("COMPLETED", warning.SnapshotStatus);
                Assert.StartsWith("https://res.cloudinary.com/", warning.ImageUrl);
                Assert.Equal(1, await verify.Warnings.CountAsync(x => x.CamId == cameraId));
                using (var delivery = new HttpClient
                {
                    Timeout = TimeSpan.FromSeconds(30)
                }

                )
                {
                    var probe = await delivery.GetAsync(warning.ImageUrl);
                    Assert.Equal(System.Net.HttpStatusCode.OK, probe.StatusCode);
                    Assert.StartsWith("image/", probe.Content.Headers.ContentType?.MediaType);
                }
            }
            finally
            {
                await second.StopAsync();
            }
        }
    }

    [CloudinarySafetyFact(DisplayName = "SC-IT-010-01 | TwoSnapshotHosts_RealCloudinary_ExclusiveLease_RendersOneWarning"), Trait("PlanId", "IMG-05")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "SC-IT-010-01")]
    public async Task TwoSnapshotHosts_RealCloudinary_ExclusiveLease_RendersOneWarning()
    {
        var image = await File.ReadAllBytesAsync(Path.Combine(RepositoryRoot(), "frontend/thanh-minh-smart-pool/src/assets/anh-be-boi.jpg"));
        var python = Environment.GetEnvironmentVariable("SMARTPOOL_SAFETY_TEST_PYTHON")!;
        await using var first = await ApiAsync(realCloudinary: true, snapshotPython: python);
        await using var second = await ApiAsync(realCloudinary: true, snapshotPython: python);
        try
        {
            var queue = first.Services.GetRequiredService<AlertSnapshotQueue>();
            Assert.True(await queue.StageAsync(Event("CRITICAL")with { ImageUrl = null }, image, default));
            var pending = Assert.Single(queue.PendingFiles());
            await EventuallyAsync(async () =>
            {
                await using var db = new SmartPoolDbContext(options);
                return await db.Warnings.AnyAsync();
            }, 180);
            await EventuallyAsync(() => Task.FromResult(!File.Exists(pending)), 180);
            await using var verify = new SmartPoolDbContext(options);
            var warning = Assert.Single(await verify.Warnings.AsNoTracking().ToListAsync());
            Assert.Equal("COMPLETED", warning.SnapshotStatus);
            Assert.StartsWith("https://res.cloudinary.com/", warning.ImageUrl);
            Assert.Equal(1, await verify.Warnings.CountAsync());
        }
        finally
        {
            await second.StopAsync();
            await first.StopAsync();
        }
    }

    [Fact(DisplayName = "MSA-AL-IT-029-01 | AcknowledgeAlert_LegacyMissingImage_ReturnsConflictWithoutMutation")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-65")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "MSA-AL-IT-029-01")]
    public async Task AcknowledgeAlert_LegacyMissingImage_ReturnsConflictWithoutMutation()
    {
        await using var app = await ApiAsync();
        try
        {
            Guid id;
            await using (var db = new SmartPoolDbContext(options))
            {
                id = (await Repo(db).RecordAsync(Event("CRITICAL"), default)).Alert.Id;
                await db.Warnings.Where(x => x.Id == id).ExecuteUpdateAsync(set => set.SetProperty(x => x.ImageUrl, "").SetProperty(x => x.SnapshotStatus, "FAILED"));
            }

            using var client = new HttpClient
            {
                BaseAddress = new(app.Urls.Single())
            };
            client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "LIFEGUARD"));
            var payload = new
            {
                expectedSeverity = "CRITICAL"
            };
            Assert.Equal(System.Net.HttpStatusCode.Conflict, (await System.Net.Http.Json.HttpClientJsonExtensions.PatchAsJsonAsync(client, $"/api/alerts/{id}/acknowledge", payload)).StatusCode);
            await using (var check = new SmartPoolDbContext(options))
                Assert.Equal("PENDING", (await check.Warnings.AsNoTracking().SingleAsync()).Status);
            await using var verify = new SmartPoolDbContext(options);
            Assert.Empty(await verify.Incidents.ToListAsync());
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact(DisplayName = "MSA-HI-IT-014-01 | CancelAlert_LegacyMissingImage_CancelsWithoutIncident")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-65")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "MSA-HI-IT-014-01")]
    public async Task CancelAlert_LegacyMissingImage_CancelsWithoutIncident()
    {
        await using var app = await ApiAsync();
        try
        {
            Guid id;
            await using (var db = new SmartPoolDbContext(options))
            {
                id = (await Repo(db).RecordAsync(Event("CRITICAL"), default)).Alert.Id;
                await db.Warnings.Where(x => x.Id == id).ExecuteUpdateAsync(set => set.SetProperty(x => x.ImageUrl, "").SetProperty(x => x.SnapshotStatus, "FAILED"));
            }

            using var client = new HttpClient
            {
                BaseAddress = new(app.Urls.Single())
            };
            client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "LIFEGUARD"));
            var payload = new
            {
                expectedSeverity = "CRITICAL"
            };
            Assert.Equal(System.Net.HttpStatusCode.OK, (await System.Net.Http.Json.HttpClientJsonExtensions.PatchAsJsonAsync(client, $"/api/alerts/{id}/cancel", payload)).StatusCode);
            await using var verify = new SmartPoolDbContext(options);
            Assert.Equal("CANCELLED", (await verify.Warnings.AsNoTracking().SingleAsync()).Status);
            Assert.Empty(await verify.Incidents.ToListAsync());
        }
        finally
        {
            await app.StopAsync();
        }
    }

    private static async Task EventuallyAsync(Func<Task<bool>> condition, int seconds = 20) {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        while (!await condition()) await Task.Delay(50, timeout.Token);
    }
}
