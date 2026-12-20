using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SmartPool.Application.Features.SafetyMonitoring;
using SmartPool.Infrastructure.Persistence.DbContext;
using SmartPool.Infrastructure.SafetyMonitoring;

namespace SmartPool.IntegrationTests.SafetyMonitoring;

public sealed partial class SafetyMonitoringTests
{
    [Fact]
    public async Task RestartAfterLocalAlertCommit_ResumesUploadWithoutDeletingPhotoOrDuplicatingAlert()
    {
        string pending;
        Guid id;
        // AddHostedService registers IHostedService, not SnapshotUploadWorker.
        // Keep publication paused until the simulated crash boundary is on disk.
        await using (var first = await ApiAsync(configureTestServices: DisableSnapshotBackground))
        {
            Assert.DoesNotContain(first.Services.GetServices<IHostedService>(), service => service is SnapshotUploadWorker);
            var queue = first.Services.GetRequiredService<AlertSnapshotQueue>();
            var files = first.Services.GetRequiredService<MonitoringFiles>();
            var jpeg = await File.ReadAllBytesAsync(Path.Combine(RepositoryRoot(), "frontend/thanh-minh-smart-pool/src/assets/anh-be-boi.jpg"));
            await queue.StageAsync(Event(episode: "local-commit-crash"), jpeg, default, renderedJpeg: jpeg);
            pending = Assert.Single(queue.PendingFiles());
            var job = await queue.ReadAsync(pending, default);
            id = job.Id;
            var command = job.Command with { ImageUrl = LocalSnapshotUrl.For(id, id) };
            await File.WriteAllTextAsync(files.PathFor($"{id:N}-owner.txt"), id.ToString("D"));
            await queue.SaveAsync(job with { Command = command }, default);
            await using var db = new SmartPoolDbContext(options);
            await Repo(db).RecordAsync(command, default);
            // Simulated crash boundary: committed row, but AlertRecorded is still false on disk.
            Assert.False((await queue.ReadAsync(pending, default)).AlertRecorded);
            await first.StopAsync();
        }
        var calls = 0;
        await using var remote = UploadEndpoint(async context =>
        {
            await context.Request.ReadFormAsync();
            Interlocked.Increment(ref calls);
            await context.Response.WriteAsJsonAsync(new { secure_url = "https://example.test/recovered-local.jpg" });
        });
        await remote.StartAsync();
        await using var restarted = await ApiAsync(configureTestServices: services => ConfigureUploadEndpoint(services, remote));
        try
        {
            await EventuallyAsync(() => Task.FromResult(!File.Exists(pending)));
            await using var db = new SmartPoolDbContext(options);
            var alert = await db.Warnings.AsNoTracking().SingleAsync();
            Assert.Equal(id, alert.Id);
            Assert.Equal("https://example.test/recovered-local.jpg", alert.ImageUrl);
            Assert.Equal(1, Volatile.Read(ref calls));
            Assert.True(File.Exists(restarted.Services.GetRequiredService<MonitoringFiles>().PathFor($"{id:N}.jpg")));
            Assert.True(File.Exists(restarted.Services.GetRequiredService<MonitoringFiles>().PathFor($"{id:N}-retention.json")));
        }
        finally { await restarted.StopAsync(); await remote.StopAsync(); }
    }

    [Fact]
    public async Task WarningUploadCompletesAfterCritical_DoesNotDowngradeOrReplaceCriticalPhoto()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        await using var remote = UploadEndpoint(async context =>
        {
            await context.Request.ReadFormAsync();
            var first = Interlocked.Increment(ref calls) == 1;
            if (first) { entered.TrySetResult(); await release.Task.WaitAsync(context.RequestAborted); }
            await context.Response.WriteAsJsonAsync(new { secure_url = first
                ? "https://example.test/old-warning.jpg" : "https://example.test/new-critical.jpg" });
        });
        await remote.StartAsync();
        await using var app = await ApiAsync(configureTestServices: services => ConfigureUploadEndpoint(services, remote));
        try
        {
            var queue = app.Services.GetRequiredService<AlertSnapshotQueue>();
            var jpeg = await File.ReadAllBytesAsync(Path.Combine(RepositoryRoot(), "frontend/thanh-minh-smart-pool/src/assets/anh-be-boi.jpg"));
            await queue.StageAsync(Event(episode: "overlapping-uploads"), jpeg, default, renderedJpeg: jpeg);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await using var first = new SmartPoolDbContext(options);
            var id = (await first.Warnings.SingleAsync()).Id;
            await queue.StageAsync(Event("CRITICAL", episode: "overlapping-uploads"), jpeg, default, renderedJpeg: jpeg);
            await EventuallyAsync(async () =>
            {
                await using var db = new SmartPoolDbContext(options);
                return await db.Warnings.AnyAsync(x => x.Id == id && x.SeverityLevel == "CRITICAL"
                    && x.ImageUrl == "https://example.test/new-critical.jpg");
            });
            Assert.False(release.Task.IsCompleted);
            release.TrySetResult();
            await EventuallyAsync(() => Task.FromResult(!queue.PendingFiles().Any()));
            await using var verify = new SmartPoolDbContext(options);
            var saved = await verify.Warnings.AsNoTracking().SingleAsync();
            Assert.Equal(id, saved.Id);
            Assert.Equal("CRITICAL", saved.SeverityLevel);
            Assert.Equal("https://example.test/new-critical.jpg", saved.ImageUrl);
            Assert.Equal(2, Volatile.Read(ref calls));
        }
        finally { release.TrySetResult(); await app.StopAsync(); await remote.StopAsync(); }
    }

    [Fact]
    public async Task BlockedCloudUpload_PublishesRenderedPhotoLocally_WithAuthenticatedOwnerBoundAccess()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var remote = UploadEndpoint(async context =>
        {
            await context.Request.ReadFormAsync();
            entered.TrySetResult();
            await release.Task.WaitAsync(context.RequestAborted);
            await context.Response.WriteAsJsonAsync(new { secure_url = "https://example.test/background.jpg" });
        });
        await remote.StartAsync();
        await using var app = await ApiAsync(configureTestServices: services => ConfigureUploadEndpoint(services, remote));
        try
        {
            var queue = app.Services.GetRequiredService<AlertSnapshotQueue>();
            var jpeg = await File.ReadAllBytesAsync(Path.Combine(RepositoryRoot(), "frontend/thanh-minh-smart-pool/src/assets/anh-be-boi.jpg"));
            Assert.True(await queue.StageAsync(Event(episode: "local-before-upload"), jpeg, default, renderedJpeg: jpeg));
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await using var db = new SmartPoolDbContext(options);
            var alert = await db.Warnings.AsNoTracking().SingleAsync();
            Assert.True(LocalSnapshotUrl.IsValid(alert.ImageUrl));
            Assert.False(release.Task.IsCompleted);
            using var client = new HttpClient { BaseAddress = new(app.Urls.Single()) };
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(alert.ImageUrl)).StatusCode);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await TokenAsync(app, "SALES"));
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(alert.ImageUrl)).StatusCode);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await TokenAsync(app, "ADMIN"));
            using var response = await client.GetAsync(alert.ImageUrl);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("image/jpeg", response.Content.Headers.ContentType?.MediaType);
            Assert.Equal(jpeg, await response.Content.ReadAsByteArrayAsync());
            var asset = alert.ImageUrl!.Split('/')[5];
            Assert.Equal(HttpStatusCode.NotFound,
                (await client.GetAsync(LocalSnapshotUrl.For(alert.Id, Guid.NewGuid()))).StatusCode);
            // Existing alert B cannot be used as a handle for alert A's snapshot.
            var other = await Repo(db).RecordAsync(Event(episode: "other-alert"), default);
            Assert.Equal(HttpStatusCode.NotFound,
                (await client.GetAsync(LocalSnapshotUrl.For(other.Alert.Id, Guid.Parse(asset)))).StatusCode);
            release.TrySetResult();
            await EventuallyAsync(async () =>
            {
                await using var verify = new SmartPoolDbContext(options);
                return await verify.Warnings.AnyAsync(x => x.Id == alert.Id && x.ImageUrl == "https://example.test/background.jpg");
            });
            // Already delivered local URLs survive the remote URL switch.
            Assert.Equal(jpeg, await client.GetByteArrayAsync(alert.ImageUrl));
            Assert.Equal(2, await db.Warnings.CountAsync());
        }
        finally
        {
            release.TrySetResult();
            await app.StopAsync();
            await remote.StopAsync();
        }
    }
}
