using CloudinaryDotNet;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SmartPool.Infrastructure.Persistence.DbContext;
using SmartPool.Infrastructure.SafetyMonitoring;
using SmartPool.Application.Features.SafetyMonitoring;

namespace SmartPool.IntegrationTests.SafetyMonitoring;

public sealed partial class SafetyMonitoringTests
{
    [Fact(DisplayName = "SC-IT-013-01 | RemoteImageUpdate_DbCommitFailure_PreservesLocalAlert_AndRestartDoesNotUploadAgain"), Trait("PlanId", "IMG-04")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "SC-IT-013-01")]
    public async Task UploadedSnapshot_DbCommitFailure_PreservesDurableUrl_AndRestartDoesNotUploadAgain()
    {
        var calls = 0;
        await using var remote = UploadEndpoint(async context =>
        {
            var form = await context.Request.ReadFormAsync();
            Assert.Single(form.Files);
            Assert.True(form.Files[0].Length > 4);
            Interlocked.Increment(ref calls);
            await context.Response.WriteAsJsonAsync(new { secure_url = "https://example.test/remote-commit.jpg", public_id = form["public_id"].ToString() });
        });
        await remote.StartAsync();
        AlertSnapshotQueue queue;
        string pending;
        await using (var app = await ApiAsync(configureTestServices: services => ConfigureUploadEndpoint(services, remote)))
        {
            try
            {
                await using (var db = new SmartPoolDbContext(options))
                    await db.Database.ExecuteSqlRawAsync("ALTER TABLE smart_pool.warnings ADD CONSTRAINT test_reject_remote_image CHECK (image_url <> 'https://example.test/remote-commit.jpg')");
                queue = app.Services.GetRequiredService<AlertSnapshotQueue>();
                var jpeg = await File.ReadAllBytesAsync(Path.Combine(RepositoryRoot(), "frontend/thanh-minh-smart-pool/src/assets/anh-be-boi.jpg"));
                Assert.True(await queue.StageAsync(Event(episode: "commit-failure"), jpeg, default, renderedJpeg: jpeg));
                pending = Assert.Single(queue.PendingFiles());
                await EventuallyAsync(async () => (await queue.ReadAsync(pending, default)).Attempts >= 1);
                var durable = await queue.ReadAsync(pending, default);
                Assert.Equal("https://example.test/remote-commit.jpg", durable.UploadedUrl);
                Assert.True(durable.AlertRecorded);
                Assert.True(LocalSnapshotUrl.IsValid(durable.Command.ImageUrl));
                Assert.Equal(1, Volatile.Read(ref calls));
                await using var verify = new SmartPoolDbContext(options);
                Assert.Equal(durable.Command.ImageUrl, (await verify.Warnings.SingleAsync()).ImageUrl);
                Assert.Empty(await verify.Incidents.ToListAsync());
            }
            finally
            {
                await app.StopAsync();
            }
        }

        await using (var db = new SmartPoolDbContext(options))
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE smart_pool.warnings DROP CONSTRAINT test_reject_remote_image");
        var recovered = await queue.ReadAsync(pending, default);
        await queue.SaveAsync(recovered with { NextAttemptAt = DateTimeOffset.MinValue }, default);
        await using var restarted = await ApiAsync(configureTestServices: services => ConfigureUploadEndpoint(services, remote));
        try
        {
            await EventuallyAsync(() => Task.FromResult(!File.Exists(pending)));
            await using var verify = new SmartPoolDbContext(options);
            var warning = await verify.Warnings.AsNoTracking().SingleAsync();
            Assert.Equal("https://example.test/remote-commit.jpg", warning.ImageUrl);
            Assert.Equal("COMPLETED", warning.SnapshotStatus);
            Assert.Equal(1, Volatile.Read(ref calls));
            Assert.Empty(await verify.Incidents.ToListAsync());
        }
        finally
        {
            await restarted.StopAsync();
            await remote.StopAsync();
        }
    }

    [Fact(DisplayName = "SC-IT-014-01 | SnapshotUpload_ThirtySecondTimeout_DefersDurableJob_WhileAnotherEpisodeCommits"), Trait("PlanId", "IMG-05")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "SC-IT-014-01")]
    public async Task SnapshotUpload_ThirtySecondTimeout_DefersDurableJob_WhileAnotherEpisodeCommits()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var aborted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var remote = UploadEndpoint(async context =>
        {
            await context.Request.ReadFormAsync();
            entered.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, context.RequestAborted);
            }
            catch (OperationCanceledException)when (context.RequestAborted.IsCancellationRequested)
            {
                aborted.TrySetResult();
            }
        });
        await remote.StartAsync();
        await using var app = await ApiAsync(configureTestServices: services => ConfigureUploadEndpoint(services, remote));
        try
        {
            var queue = app.Services.GetRequiredService<AlertSnapshotQueue>();
            var jpeg = await File.ReadAllBytesAsync(Path.Combine(RepositoryRoot(), "frontend/thanh-minh-smart-pool/src/assets/anh-be-boi.jpg"));
            Assert.True(await queue.StageAsync(Event(episode: "timeout-upload"), jpeg, default, renderedJpeg: jpeg));
            var pending = Assert.Single(queue.PendingFiles());
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            // A completed-upload sibling must progress while the first SDK HTTP request is stalled.
            var siblingId = Guid.NewGuid();
            await queue.SaveAsync(new(siblingId, Event(episode: "fast-upload")with { AlertId = siblingId, ImageUrl = "https://example.test/fast-upload.jpg" }), default);
            await EventuallyAsync(async () =>
            {
                await using var db = new SmartPoolDbContext(options);
                return await db.Warnings.AnyAsync(x => x.ImageUrl == "https://example.test/fast-upload.jpg");
            });
            await aborted.Task.WaitAsync(TimeSpan.FromSeconds(40));
            await EventuallyAsync(async () => (await queue.ReadAsync(pending, default)).Attempts >= 1);
            var deferred = await queue.ReadAsync(pending, default);
            Assert.True(deferred.AlertRecorded);
            Assert.True(LocalSnapshotUrl.IsValid(deferred.Command.ImageUrl));
            Assert.True(deferred.NextAttemptAt > DateTimeOffset.UtcNow);
            Assert.True(File.Exists(pending));
            await using var verify = new SmartPoolDbContext(options);
            var warnings = await verify.Warnings.AsNoTracking().ToListAsync();
            Assert.Equal(2, warnings.Count);
            Assert.Contains(warnings, x => x.ImageUrl == deferred.Command.ImageUrl);
            Assert.Contains(warnings, x => x.ImageUrl == "https://example.test/fast-upload.jpg");
            Assert.Empty(await verify.Incidents.ToListAsync());
        }
        finally
        {
            await app.StopAsync();
            await remote.StopAsync();
        }
    }

    private static WebApplication UploadEndpoint(RequestDelegate handler)
    {
        var builder = WebApplication.CreateBuilder(); builder.Logging.ClearProviders(); builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build(); app.MapPost("/{**path}", handler); return app;
    }
    private static void ConfigureUploadEndpoint(IServiceCollection services, WebApplication remote)
    {
        var cloud = new Cloudinary(new Account("test", "test", "test"));
        cloud.Api.ApiBaseAddress = remote.Urls.Single();
        services.AddSingleton(cloud);
    }
}
