using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SmartPool.Application.Features.ManageEquipments.Cameras;
using SmartPool.Application.Features.SafetyMonitoring;
using SmartPool.Application.Interfaces.Services;
using SmartPool.Infrastructure.Persistence.DbContext;
using SmartPool.Infrastructure.Persistence.Repositories;
using SmartPool.Infrastructure.SafetyMonitoring;

namespace SmartPool.IntegrationTests.SafetyMonitoring;

public sealed partial class SafetyMonitoringTests
{
    [Fact(DisplayName = "MSA-AL-IT-021-01 | AnalysisHttp_UsesAllStates_ExpiresStaleFrames_AndRetainsOnlyEightRecentIdentities"), Trait("PlanId", "CAM-06")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "MSA-AL-IT-021-01")]
    public async Task AnalysisHttp_UsesAllStates_ExpiresStaleFrames_AndRetainsOnlyEightRecentIdentities()
    {
        var camera = new ControlledCameraStatus();
        await using var app = await ApiAsync(configureTestServices: services =>
        {
            services.RemoveAll<ICameraService>();
            services.AddSingleton<ICameraService>(camera);
            foreach (var descriptor in services.Where(x => x.ServiceType == typeof(IHostedService) && x.ImplementationType == typeof(LiveMonitoringWorker)).ToArray())
                services.Remove(descriptor);
        });
        try
        {
            using var client = new HttpClient
            {
                BaseAddress = new(app.Urls.Single())
            };
            client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "LIFEGUARD"));
            async Task<CameraAnalysisDto> Read() => (await client.GetFromJsonAsync<CameraAnalysisDto>($"/api/cameras/{cameraId}/analysis"))!;
            Assert.Equal("NotConfigured", (await Read()).State);
            var monitoring = app.Services.GetRequiredService<IOptions<MonitoringOptions>>().Value;
            // Configured is a file-existence check. No native worker is launched:
            // this test integrates real HTTP, DI/state and frame retrieval only.
            monitoring.Enabled = true;
            monitoring.PythonPath = monitoring.WorkerPath = monitoring.ModelPath = typeof(CameraAnalysisState).Assembly.Location;
            camera.State = "Disconnected";
            Assert.Equal("CameraOffline", (await Read()).State);
            camera.State = "Connected";
            Assert.Equal("Offline", (await Read()).State);
            var state = app.Services.GetRequiredService<CameraAnalysisState>();
            byte[] jpeg = [0xff, 0xd8, 0x01, 0xff, 0xd9];
            for (var index = 0; index < 9; index++)
                state.Set(cameraId, $"bounded-{index}", DateTimeOffset.UtcNow.AddMilliseconds(-100 + index), [], jpeg, rtpTimestamp: (uint)(9000 + index), trackingSession: "http-state-session");
            var current = await Read();
            Assert.Equal("Connected", current.State);
            Assert.Equal("bounded-8", current.FrameId);
            Assert.Equal(cameraId, current.CameraId);
            Assert.Equal((uint)9008, current.RtpTimestamp);
            var frame = await client.GetAsync($"/api/cameras/{cameraId}/analysis/frame?frameId=bounded-8");
            Assert.Equal(HttpStatusCode.OK, frame.StatusCode);
            Assert.Equal(jpeg, await frame.Content.ReadAsByteArrayAsync());
            Assert.True(frame.Headers.CacheControl!.NoStore);
            Assert.Equal(HttpStatusCode.Gone, (await client.GetAsync($"/api/cameras/{cameraId}/analysis/frame?frameId=bounded-0")).StatusCode);
            Assert.Equal(HttpStatusCode.Gone, (await client.GetAsync($"/api/cameras/{Guid.NewGuid()}/analysis/frame?frameId=bounded-8")).StatusCode);
            state.Set(cameraId, "stale", DateTimeOffset.UtcNow.AddSeconds(-7), [], jpeg);
            Assert.Equal("Offline", (await Read()).State);
            Assert.Equal(HttpStatusCode.Gone, (await client.GetAsync($"/api/cameras/{cameraId}/analysis/frame?frameId=stale")).StatusCode);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    [Fact(DisplayName = "MSA-AL-IT-022-01 | CancelledAlert_RearmsExactlyAtCooldownBoundary_UsingControlledClockAndFreshDbContexts"), Trait("PlanId", "RISK-09")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "MSA-AL-IT-022-01")]
    public async Task CancelledAlert_RearmsExactlyAtCooldownBoundary_UsingControlledClockAndFreshDbContexts()
    {
        var clock = new MutableSafetyClock(new DateTimeOffset(2026, 11, 25, 0, 0, 0, TimeSpan.Zero));
        SafetyMonitoringService Service(SmartPoolDbContext db) => new(new MonitoringRepository(db), events, Options.Create(new RiskOptions()), clock, NullLogger<SafetyMonitoringService>.Instance);
        Guid first;
        await using (var db = new SmartPoolDbContext(options))
        {
            first = (await Service(db).RecordAsync(Event(), default)).Alert.Id;
            await Service(db).HandleAsync(first, "CANCELLED", userId, true, default);
        }

        clock.Now = clock.Now.AddSeconds(15).AddTicks(-1);
        await using (var db = new SmartPoolDbContext(options))
            Assert.Equal(first, (await Service(db).RecordAsync(Event(), default)).Alert.Id);
        clock.Now = clock.Now.AddTicks(1);
        Guid rearmed;
        await using (var db = new SmartPoolDbContext(options))
            rearmed = (await Service(db).RecordAsync(Event(), default)).Alert.Id;
        Assert.NotEqual(first, rearmed);
        clock.Now = clock.Now.AddSeconds(1);
        await using (var db = new SmartPoolDbContext(options))
            Assert.Equal(rearmed, (await Service(db).RecordAsync(Event(), default)).Alert.Id);
        await using var verify = new SmartPoolDbContext(options);
        Assert.Equal(2, await verify.Warnings.CountAsync());
        Assert.Empty(await verify.Incidents.ToListAsync());
    }

    [Fact(DisplayName = "CFG-IT-007-01 | ThresholdBootstrap_RefreshesASecondRunningHost_FromCommittedDatabaseVersion"), Trait("PlanId", "CFG-02")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-68")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "CFG-IT-007-01")]
    public async Task ThresholdBootstrap_RefreshesASecondRunningHost_FromCommittedDatabaseVersion()
    {
        await using var first = await ApiAsync();
        await using var second = await ApiAsync();
        try
        {
            var a = first.Services.GetRequiredService<IRiskThresholds>();
            var b = second.Services.GetRequiredService<IRiskThresholds>();
            var saved = await a.SaveAsync(new RiskOptions { ConfidenceThreshold = .83 }.ToDto(0, "DATABASE"), userId, default);
            await EventuallyAsync(() => Task.FromResult(b.Current.ConfidenceThreshold == .83), 15);
            var effective = await b.GetEffectiveAsync(default);
            Assert.Equal(saved.Version, effective.Version);
            Assert.Equal("DATABASE", effective.Origin);
            await using var verify = new SmartPoolDbContext(options);
            Assert.Equal(saved.Version, (await verify.SafetyMonitoringThresholds.AsNoTracking().SingleAsync()).Version);
        }
        finally
        {
            await second.StopAsync();
            await first.StopAsync();
        }
    }

    private sealed class MutableSafetyClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class ControlledCameraStatus : ICameraService
    {
        public string State { get; set; } = "Disconnected";
        public CameraConnectionStatus GetStatus(Guid id) => new(State, DateTimeOffset.UtcNow);
        public byte[]? GetFrame(Guid id) => null;
        public Task<string> GetIdentityAsync(CameraConnectionConfiguration configuration, CancellationToken ct) => throw new NotSupportedException();
        public Task<ICameraRegistration> PrepareAsync(CameraConnectionConfiguration configuration, CancellationToken ct) => throw new NotSupportedException();
    }
}
