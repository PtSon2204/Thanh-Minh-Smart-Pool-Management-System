using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using System.Net;
using System.Net.Http.Json;
using SmartPool.Application.Features.SafetyMonitoring;
using SmartPool.Application.Interfaces.Services;
using SmartPool.Infrastructure.Persistence.DbContext;
using SmartPool.Infrastructure.SafetyMonitoring;

namespace SmartPool.IntegrationTests.SafetyMonitoring;

public sealed partial class SafetyMonitoringTests
{
    private Task<WebApplication> ExpiryHostAsync(TimeProvider? clock = null) => ApiAsync(configureTestServices: services =>
    {
        if (clock is not null) { services.RemoveAll<TimeProvider>(); services.AddSingleton(clock); }
        services.RemoveAll<ICameraService>();
        services.AddSingleton<ICameraService>(new ControlledCameraStatus { State = "Connected" });
        foreach (var descriptor in services.Where(x => x.ServiceType == typeof(IHostedService)
            && x.ImplementationType == typeof(LiveMonitoringWorker)).ToArray()) services.Remove(descriptor);
        services.PostConfigure<MonitoringOptions>(settings =>
        {
            settings.Enabled = true;
            settings.PythonPath = settings.WorkerPath = settings.ModelPath = typeof(CameraAnalysisState).Assembly.Location;
        });
    });

    private sealed class ExpiryClock(DateTimeOffset initial) : TimeProvider
    {
        private long ticks = initial.UtcTicks;
        private int reads;
        public int Reads => Volatile.Read(ref reads);
        public override DateTimeOffset GetUtcNow() { Interlocked.Increment(ref reads); return new(Interlocked.Read(ref ticks), TimeSpan.Zero); }
        public void Advance(TimeSpan elapsed) => Interlocked.Add(ref ticks, elapsed.Ticks);
    }

    [Fact(DisplayName = "SC64-IT-EXP-005 | ExpiryWorker_RejectsDelayedClear_ThenCommitsNewerClearAndNotifies")]
    [Trait("SafetyScope", "true"), Trait("TestLevel", "Integration"), Trait("TestCaseId", "SC64-IT-EXP-005"), Trait("UseCase", "SC-64")]
    public async Task ExpiryWorker_RejectsDelayedClear_ThenCommitsNewerClearAndNotifies()
    {
        var start = new DateTimeOffset(DateTime.UtcNow.Ticks / 10 * 10, TimeSpan.Zero);
        var clock = new ExpiryClock(start);
        await using var app = await ExpiryHostAsync(clock);
        try
        {
            var state = app.Services.GetRequiredService<CameraAnalysisState>();
            var command = Event("CRITICAL") with { ObservedAt = start.UtcDateTime.AddSeconds(-2) };
            state.Set(cameraId, "current-risk", start, [command.Decision], [0xff, 0xd8, 0xff, 0xd9]);
            Guid id;
            using (var scope = app.Services.CreateScope())
                id = (await scope.ServiceProvider.GetRequiredService<ISafetyMonitoringService>().RecordAsync(command, default)).Alert.Id;
            async Task WaitForSweeps()
            {
                var before = clock.Reads;
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                while (clock.Reads < before + 2) await Task.Delay(20, timeout.Token);
            }
            await WaitForSweeps();
            state.Set(cameraId, "delayed-clear", start.AddSeconds(-1), [], [0xff, 0xd8, 0xff, 0xd9]);
            await WaitForSweeps();
            await using (var verify = new SmartPoolDbContext(options))
            {
                Assert.Equal("PENDING", (await verify.Warnings.AsNoTracking().SingleAsync(x => x.Id == id)).Status);
                Assert.Empty(await verify.Incidents.ToListAsync());
            }
            var token = await TokenAsync(app, "LIFEGUARD");
            await using var hub = await HubProbe.ConnectAsync(app.Urls.Single(), token);
            clock.Advance(TimeSpan.FromSeconds(1));
            state.Set(cameraId, "newer-clear", start.AddSeconds(1), [], [0xff, 0xd8, 0xff, 0xd9]);
            var update = await hub.EventAsync("alert_updated");
            Assert.Equal(id, update.GetProperty("id").GetGuid());
            Assert.Equal("CANCELLED", update.GetProperty("status").GetString());
            await using var committed = new SmartPoolDbContext(options);
            var saved = await committed.Warnings.AsNoTracking().SingleAsync(x => x.Id == id);
            Assert.Equal("CANCELLED", saved.Status);
            Assert.Null(saved.VerifiedBy);
            Assert.Equal(start.AddSeconds(1).UtcDateTime, saved.VerifiedAt);
            Assert.Equal(saved.VerifiedAt, saved.UpdatedAt);
            Assert.Null(saved.IncidentId);
            Assert.Empty(await committed.Incidents.ToListAsync());
        }
        finally { await app.StopAsync(); }
    }

    [Fact(DisplayName = "SC64-IT-EXP-004 | ExpiryWorker_UnavailableEvidence_UsesTenSecondFallbackFromAcceptedObservation")]
    [Trait("SafetyScope", "true"), Trait("TestLevel", "Integration"), Trait("TestCaseId", "SC64-IT-EXP-004"), Trait("UseCase", "SC-64")]
    public async Task ExpiryWorker_UnavailableEvidence_UsesTenSecondFallbackFromAcceptedObservation()
    {
        var start = new DateTimeOffset(DateTime.UtcNow.Ticks / 10 * 10, TimeSpan.Zero);
        var clock = new ExpiryClock(start);
        await using var app = await ExpiryHostAsync(clock);
        try
        {
            var token = await TokenAsync(app, "LIFEGUARD");
            await using var hub = await HubProbe.ConnectAsync(app.Urls.Single(), token);
            await hub.InvokeAsync("UnsubscribeCameraAnalysis", cameraId);
            Guid id;
            using (var scope = app.Services.CreateScope())
            {
                var command = Event() with { ObservedAt = start.UtcDateTime };
                id = (await scope.ServiceProvider.GetRequiredService<ISafetyMonitoringService>().RecordAsync(command, default)).Alert.Id;
            }
            // No valid analysis frame is available. Move the injected application
            // clock across the contract boundary; no ten-second wall-clock sleep.
            clock.Advance(TimeSpan.FromSeconds(10));
            var update = await hub.EventAsync("alert_updated");
            Assert.Equal(id, update.GetProperty("id").GetGuid());
            Assert.Equal("CANCELLED", update.GetProperty("status").GetString());
            await using var verify = new SmartPoolDbContext(options);
            var saved = await verify.Warnings.AsNoTracking().SingleAsync(x => x.Id == id);
            Assert.Equal(clock.GetUtcNow().UtcDateTime, saved.VerifiedAt);
            Assert.Equal(clock.GetUtcNow().UtcDateTime, saved.UpdatedAt);
            Assert.Null(saved.VerifiedBy);
            Assert.Empty(await verify.Incidents.ToListAsync());
        }
        finally { await app.StopAsync(); }
    }

    [Fact(DisplayName = "SC64-IT-EXP-001 | ExpiryWorker_RealAnalysisClear_PersistsCancellationAndPublishesCommittedUpdate")]
    [Trait("SafetyScope", "true"), Trait("TestLevel", "Integration"), Trait("TestCaseId", "SC64-IT-EXP-001"), Trait("UseCase", "SC-64")]
    public async Task ExpiryWorker_RealAnalysisClear_PersistsCancellationAndPublishesCommittedUpdate()
    {
        await using var app = await ExpiryHostAsync();
        try
        {
            var token = await TokenAsync(app, "LIFEGUARD");
            await using var hub = await HubProbe.ConnectAsync(app.Urls.Single(), token);
            await hub.InvokeAsync("UnsubscribeCameraAnalysis", cameraId);
            Guid id;
            await using (var seed = new SmartPoolDbContext(options))
                id = (await Repo(seed).RecordAsync(Event("CRITICAL"), default)).Alert.Id;
            var before = DateTime.UtcNow;
            app.Services.GetRequiredService<CameraAnalysisState>().Set(cameraId, "confirmed-clear", DateTimeOffset.UtcNow,
                [], [0xff, 0xd8, 0xff, 0xd9], activeRiskTrackIds: []);
            var update = await hub.EventAsync("alert_updated");
            Assert.Equal(id, update.GetProperty("id").GetGuid());
            Assert.Equal("CANCELLED", update.GetProperty("status").GetString());
            Assert.Equal(System.Text.Json.JsonValueKind.Null, update.GetProperty("handledBy").ValueKind);
            await using var verify = new SmartPoolDbContext(options);
            var saved = await verify.Warnings.AsNoTracking().SingleAsync(x => x.Id == id);
            Assert.Equal("CANCELLED", saved.Status);
            Assert.Null(saved.VerifiedBy);
            Assert.NotNull(saved.VerifiedAt);
            Assert.True(saved.VerifiedAt >= before);
            Assert.True(saved.UpdatedAt >= saved.VerifiedAt);
            Assert.Null(saved.IncidentId);
            Assert.Empty(await verify.Incidents.ToListAsync());
            using var client = new HttpClient { BaseAddress = new(app.Urls.Single()) };
            client.DefaultRequestHeaders.Authorization = new("Bearer", token);
            using var rejected = await client.PatchAsJsonAsync($"/api/alerts/{id}/acknowledge", new { expectedSeverity = "CRITICAL" });
            Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
            Assert.Equal("CANCELLED", (await client.GetFromJsonAsync<AlertDto>($"/api/alerts/{id}"))!.Status);
            Assert.Empty(await verify.Incidents.ToListAsync());
        }
        finally { await app.StopAsync(); }
    }

    [Fact(DisplayName = "SC65-IT-EXP-002 | AcknowledgementCommitsBeforeStaleExpiry_PreservesIncidentAndHandler")]
    [Trait("SafetyScope", "true"), Trait("TestLevel", "Integration"), Trait("TestCaseId", "SC65-IT-EXP-002"), Trait("UseCase", "SC-65")]
    public async Task AcknowledgementCommitsBeforeStaleExpiry_PreservesIncidentAndHandler()
    {
        Guid id;
        DateTime observed;
        await using (var seed = new SmartPoolDbContext(options))
        {
            var dto = (await Repo(seed).RecordAsync(Event("CRITICAL"), default)).Alert;
            id = dto.Id;
            observed = dto.ObservedAt!.Value;
        }
        // The sweep has captured its version; the operator's transaction commits
        // before that stale sweep acquires the repository's alert lock.
        await using (var manual = new SmartPoolDbContext(options))
            await Repo(manual).HandleAsync(id, "ACKNOWLEDGED", userId, true, default, "CRITICAL");
        DateTime? handledAt;
        await using (var handled = new SmartPoolDbContext(options))
            handledAt = (await handled.Warnings.AsNoTracking().SingleAsync(x => x.Id == id)).VerifiedAt;
        await using (var expiry = new SmartPoolDbContext(options))
            await Repo(expiry).CancelExpiredAsync(id, observed, default);
        await using var verify = new SmartPoolDbContext(options);
        var saved = await verify.Warnings.AsNoTracking().SingleAsync(x => x.Id == id);
        Assert.Equal("ACKNOWLEDGED", saved.Status);
        var incident = Assert.Single(await verify.Incidents.Where(x => x.WarningId == id).ToListAsync());
        Assert.Equal(incident.Id, saved.IncidentId);
        Assert.Equal(userId, saved.VerifiedBy);
        Assert.Equal(handledAt, saved.VerifiedAt);
        Assert.NotNull(saved.VerifiedAt);
        Assert.Equal(1, events.Names.Count(x => x == "alert_updated"));
        Assert.Equal(1, events.Names.Count(x => x == "incident_created"));
    }

    [Fact(DisplayName = "SC65-IT-EXP-003 | OutdatedExpirySweep_AfterEscalation_DoesNotCancelNewAlertVersion")]
    [Trait("SafetyScope", "true"), Trait("TestLevel", "Integration"), Trait("TestCaseId", "SC65-IT-EXP-003"), Trait("UseCase", "SC-65")]
    public async Task OutdatedExpirySweep_AfterEscalation_DoesNotCancelNewAlertVersion()
    {
        Guid id;
        DateTime stale;
        var initial = Event();
        await using (var seed = new SmartPoolDbContext(options))
        {
            var dto = (await Repo(seed).RecordAsync(initial, default)).Alert;
            id = dto.Id;
            stale = dto.ObservedAt!.Value;
        }
        await using (var escalate = new SmartPoolDbContext(options))
            await Repo(escalate).RecordAsync(initial with { Decision = initial.Decision with { Severity = "CRITICAL" },
                ObservedAt = initial.ObservedAt.AddSeconds(1) }, default);
        await using (var expiry = new SmartPoolDbContext(options))
            await Repo(expiry).CancelExpiredAsync(id, stale, default);
        await using var verify = new SmartPoolDbContext(options);
        var saved = await verify.Warnings.AsNoTracking().SingleAsync(x => x.Id == id);
        Assert.Equal("PENDING", saved.Status);
        Assert.Equal("CRITICAL", saved.SeverityLevel);
        Assert.Null(saved.VerifiedAt);
        Assert.Null(saved.VerifiedBy);
        Assert.Empty(await verify.Incidents.ToListAsync());
        Assert.Equal(new[] { "alert_created", "alert_escalated" }, events.Names.ToArray());
    }
}
