using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SmartPool.Application.Features.SafetyMonitoring;
using SmartPool.Domain.Entities;
using SmartPool.Infrastructure.Persistence.DbContext;
using SmartPool.Infrastructure.SafetyMonitoring;

namespace SmartPool.IntegrationTests.SafetyMonitoring;

public sealed partial class SafetyMonitoringTests
{
    private sealed class RetentionClock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
        public void Advance(int seconds) => Now = Now.AddSeconds(seconds);
    }

    private static void DisableSnapshotBackground(IServiceCollection services)
    {
        foreach (var item in services.Where(x => x.ServiceType == typeof(IHostedService)
            && x.ImplementationType == typeof(SnapshotUploadWorker)).ToArray()) services.Remove(item);
    }

    private static LocalSnapshotRetention RetentionFor(WebApplication app, TimeProvider clock) => new(
        app.Services.GetRequiredService<IServiceScopeFactory>(), app.Services.GetRequiredService<MonitoringFiles>(),
        app.Services.GetRequiredService<IOptions<MonitoringOptions>>(), clock, NullLogger.Instance);

    private async Task<(Guid Alert, Guid Asset, string Local, string Cloud)> SeedRetentionAsync(
        WebApplication app, string episode, bool archived = true)
    {
        var alert = Guid.NewGuid(); var asset = Guid.NewGuid();
        var local = LocalSnapshotUrl.For(alert, asset);
        var cloud = $"https://example.test/archive/{asset:N}.jpg";
        await using var db = new SmartPoolDbContext(options);
        await Repo(db).RecordAsync(Event("CRITICAL", episode: episode) with { AlertId = alert, ImageUrl = local }, default);
        var files = app.Services.GetRequiredService<MonitoringFiles>();
        await File.WriteAllBytesAsync(files.PathFor($"{asset:N}.jpg"), [0xff, 0xd8, 0xff, 0xd9]);
        await File.WriteAllTextAsync(files.PathFor($"{asset:N}-owner.txt"), alert.ToString("D"));
        if (archived) await Repo(db).ReplaceLocalSnapshotAsync(alert, local, cloud, default);
        return (alert, asset, local, cloud);
    }

    [Fact]
    public async Task LocalRetention_GraceSurvivesRestart_ThenOldUrlRedirectsOnlyToMatchingCloudAsset()
    {
        await using var app = await ApiAsync(configureTestServices: DisableSnapshotBackground);
        var item = await SeedRetentionAsync(app, "retention-restart");
        var files = app.Services.GetRequiredService<MonitoringFiles>(); var clock = new RetentionClock();
        File.SetLastWriteTimeUtc(files.PathFor($"{item.Asset:N}.jpg"), DateTime.UtcNow.AddDays(-2));
        var cleanup = RetentionFor(app, clock);
        Assert.Equal(0, await cleanup.SweepAsync(default));
        clock.Advance(299);
        Assert.Equal(0, await RetentionFor(app, clock).SweepAsync(default));
        Assert.True(File.Exists(files.PathFor($"{item.Asset:N}.jpg")));
        clock.Advance(2);
        Assert.Equal(1, await RetentionFor(app, clock).SweepAsync(default));
        Assert.False(File.Exists(files.PathFor($"{item.Asset:N}.jpg")));
        Assert.False(File.Exists(files.PathFor($"{item.Asset:N}-owner.txt")));
        Assert.False(File.Exists(files.PathFor($"{item.Asset:N}-retention.json")));
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = new(app.Urls.Single()) };
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(item.Local)).StatusCode);
        client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "ADMIN"));
        using var redirect = await client.GetAsync(item.Local);
        Assert.Equal(HttpStatusCode.Redirect, redirect.StatusCode);
        Assert.Equal(item.Cloud, redirect.Headers.Location!.AbsoluteUri);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(LocalSnapshotUrl.For(item.Alert, Guid.NewGuid()))).StatusCode);
        await app.StopAsync();
    }

    [Fact]
    public async Task LocalRetention_PreservesUnuploadedPhoto_ActiveOutbox_AndUnresolvedIncidentReference()
    {
        await using var app = await ApiAsync(configureTestServices: DisableSnapshotBackground);
        var local = await SeedRetentionAsync(app, "retention-local", archived: false);
        var pending = await SeedRetentionAsync(app, "retention-pending");
        var referenced = await SeedRetentionAsync(app, "retention-incident");
        var files = app.Services.GetRequiredService<MonitoringFiles>();
        await File.WriteAllTextAsync(files.PathFor($"{pending.Asset:N}-pending-alert.json"), "{}");
        await using (var db = new SmartPoolDbContext(options))
        {
            await db.Warnings.Where(x => x.Id == referenced.Alert).ExecuteUpdateAsync(set => set.SetProperty(x => x.ImageUrl, "https://example.test/other-photo.jpg"));
            db.Incidents.Add(new Incident { Id = Guid.NewGuid(), Title = "Keep referenced photo", SeverityLevel = "EMERGENCY",
                WarningId = referenced.Alert, ImageIncidents = referenced.Local, Status = "Pending" });
            await db.SaveChangesAsync();
        }
        var clock = new RetentionClock(); var cleanup = RetentionFor(app, clock);
        Assert.Equal(0, await cleanup.SweepAsync(default)); clock.Advance(3600);
        Assert.Equal(0, await cleanup.SweepAsync(default));
        foreach (var item in new[] { local, pending, referenced }) Assert.True(File.Exists(files.PathFor($"{item.Asset:N}.jpg")));
        await app.StopAsync();
    }

    [Fact]
    public async Task LocalRetention_RepairsLinkedIncidentPhoto_WithoutReplacingNewerCriticalImage()
    {
        await using var app = await ApiAsync(configureTestServices: DisableSnapshotBackground);
        var item = await SeedRetentionAsync(app, "retention-stale-upload");
        var newerCloud = $"https://example.test/{Guid.NewGuid():N}.jpg";
        await using (var db = new SmartPoolDbContext(options))
        {
            await db.Warnings.Where(x => x.Id == item.Alert).ExecuteUpdateAsync(set => set.SetProperty(x => x.ImageUrl, newerCloud));
            db.Incidents.Add(new Incident { Id = Guid.NewGuid(), Title = "Legacy incident link",
                SeverityLevel = "EMERGENCY", WarningId = item.Alert, ImageIncidents = item.Local, Status = "Pending" });
            await db.SaveChangesAsync();
        }
        var clock = new RetentionClock(); var cleanup = RetentionFor(app, clock);
        await cleanup.ScheduleAsync(item.Asset, item.Alert, item.Cloud, default);
        Assert.Equal(0, await cleanup.SweepAsync(default));
        await using (var db = new SmartPoolDbContext(options))
        {
            Assert.Equal(newerCloud, (await db.Warnings.SingleAsync()).ImageUrl);
            Assert.All(await db.Incidents.ToListAsync(), x => Assert.Equal(item.Cloud, x.ImageIncidents));
        }
        clock.Advance(301);
        Assert.Equal(1, await cleanup.SweepAsync(default));
        await app.StopAsync();
    }

    [Fact]
    public async Task LocalRetention_RechecksReferencesAddedDuringGrace()
    {
        await using var app = await ApiAsync(configureTestServices: DisableSnapshotBackground);
        var item = await SeedRetentionAsync(app, "retention-shared-original");
        var other = await SeedRetentionAsync(app, "retention-shared-other", archived: false);
        var clock = new RetentionClock(); var cleanup = RetentionFor(app, clock);
        await cleanup.SweepAsync(default);
        await using (var db = new SmartPoolDbContext(options))
            await db.Warnings.Where(x => x.Id == other.Alert).ExecuteUpdateAsync(set => set.SetProperty(x => x.ImageUrl, item.Local));
        clock.Advance(301);
        Assert.Equal(0, await cleanup.SweepAsync(default));
        Assert.True(File.Exists(app.Services.GetRequiredService<MonitoringFiles>().PathFor($"{item.Asset:N}.jpg")));
        await app.StopAsync();
    }

    [Fact]
    public async Task LocalRetention_RespectsUploadLease_AndDoesNotResetExistingDeadline()
    {
        await using var app = await ApiAsync(configureTestServices: DisableSnapshotBackground);
        var item = await SeedRetentionAsync(app, "retention-lease");
        var files = app.Services.GetRequiredService<MonitoringFiles>(); var clock = new RetentionClock(); var cleanup = RetentionFor(app, clock);
        await cleanup.ScheduleAsync(item.Asset, item.Alert, item.Cloud, default);
        clock.Advance(301);
        await cleanup.ScheduleAsync(item.Asset, item.Alert, item.Cloud, default);
        await using (var lease = new FileStream(files.PathFor($"{item.Asset:N}-pending-alert.json.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            Assert.Equal(0, await cleanup.SweepAsync(default));
        Assert.Equal(1, await cleanup.SweepAsync(default));
        await app.StopAsync();
    }

    [Fact]
    public async Task LocalRetention_CorruptDeadlineRetainsPhoto()
    {
        await using var app = await ApiAsync(configureTestServices: DisableSnapshotBackground);
        var item = await SeedRetentionAsync(app, "retention-corrupt");
        var files = app.Services.GetRequiredService<MonitoringFiles>();
        await File.WriteAllTextAsync(files.PathFor($"{item.Asset:N}-retention.json"), "{broken");
        Assert.Equal(0, await RetentionFor(app, new RetentionClock()).SweepAsync(default));
        Assert.True(File.Exists(files.PathFor($"{item.Asset:N}.jpg")));
        await app.StopAsync();
    }
}
