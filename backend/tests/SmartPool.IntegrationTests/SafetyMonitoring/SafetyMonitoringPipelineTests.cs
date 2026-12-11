using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SmartPool.Application.Features.SafetyMonitoring;
using SmartPool.Application.Interfaces.Services;
using SmartPool.Infrastructure.Persistence.DbContext;
using SmartPool.Infrastructure.Persistence.Repositories;

namespace SmartPool.IntegrationTests.SafetyMonitoring;

public sealed partial class SafetyMonitoringTests
{
    [Fact(DisplayName = "MSA-AL-IT-026-01 | AlertPagination_WithEqualCreationTimes_UsesStableIdOrderAndFilteredTotal"), Trait("PlanId", "RISK-10")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "MSA-AL-IT-026-01")]
    public async Task AlertPagination_WithEqualCreationTimes_UsesStableIdOrderAndFilteredTotal()
    {
        var ids = new List<Guid>();
        await using (var seed = new SmartPoolDbContext(options))
        {
            for (var index = 0; index < 3; index++)
                ids.Add((await Repo(seed).RecordAsync(Event(episode: $"same-created-{index}"), default)).Alert.Id);
            await seed.Warnings.Where(x => ids.Contains(x.Id)).ExecuteUpdateAsync(set => set.SetProperty(x => x.CreatedAt, new DateTime(2026, 11, 25, 0, 0, 0, DateTimeKind.Utc)));
        }

        var sorted = ids.OrderBy(x => x.ToString(), StringComparer.Ordinal).ToArray();
        await using var db = new SmartPoolDbContext(options);
        var repository = new MonitoringRepository(db);
        for (var page = 1; page <= 3; page++)
        {
            var result = await repository.ListAsync(new GetAlertsQuery(CameraId: cameraId, Page: page, PageSize: 1, Status: "PENDING"), userId, true, default);
            Assert.Equal(3, result.TotalCount);
            Assert.Equal(sorted[page - 1], Assert.Single(result.Items).Id);
        }

        Assert.Empty((await repository.ListAsync(new GetAlertsQuery(CameraId: cameraId, Page: 4, PageSize: 1), userId, true, default)).Items);
    }

    [Fact(DisplayName = "MSA-AL-IT-027-01 | EngineToPostgres_RejectsWeakEvidence_EscalatesAndRecoversWithoutHandlingPendingAlert"), Trait("PlanId", "RISK-01"), Trait("PlanId", "RISK-02"), Trait("PlanId", "RISK-04")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "MSA-AL-IT-027-01")]
    public async Task EngineToPostgres_RejectsWeakEvidence_EscalatesAndRecoversWithoutHandlingPendingAlert()
    {
        // Arrange: production thresholds, controlled source timestamps and real PostgreSQL.
        var engine = new RiskDecisionEngine(new RiskOptions());
        TrackedDetection Detection(string cls, double confidence = .9) => new("pipeline-track", cls, confidence, [.1, .1, .3, .5]);
        await using var db = new SmartPoolDbContext(options);
        var service = Repo(db);
        async Task Feed(double time, string cls, double confidence = .9)
        {
            foreach (var decision in engine.Observe(time, [Detection(cls, confidence)]))
                await service.RecordAsync(new(cameraId, decision, confidence, DateTime.UnixEpoch.AddSeconds(time), "https://example.test/pipeline.jpg"), default);
        }

        // Act / assert: confidence and minimum observations are enforced before persistence.
        await Feed(0, "drowning", .59);
        await Feed(1, "normal");
        await Feed(2, "normal");
        Assert.Empty(await db.Warnings.AsNoTracking().ToListAsync());
        await Feed(3, "drowning"); // 1/3: below warning ratio.
        Assert.Empty(await db.Warnings.AsNoTracking().ToListAsync());
        await Feed(4, "drowning"); // 2/4: warning.
        var warning = await db.Warnings.AsNoTracking().SingleAsync();
        Assert.Equal("WARNING", warning.SeverityLevel);
        foreach (var second in Enumerable.Range(5, 6))
            await Feed(second, "drowning");
        var critical = await db.Warnings.AsNoTracking().SingleAsync();
        Assert.Equal(warning.Id, critical.Id);
        Assert.Equal("CRITICAL", critical.SeverityLevel);
        var episode = critical.RiskEpisode;
        await Feed(20, "normal"); // Gap does not imply recovery or a handled alert.
        Assert.Contains("pipeline-track", engine.ActiveTrackIds());
        foreach (var second in Enumerable.Range(21, 10))
            await Feed(second, "normal");
        Assert.Empty(engine.ActiveTrackIds());
        await using var verify = new SmartPoolDbContext(options);
        var saved = await verify.Warnings.AsNoTracking().SingleAsync();
        Assert.Equal(episode, saved.RiskEpisode);
        Assert.Equal("PENDING", saved.Status);
        Assert.Empty(await verify.Incidents.ToListAsync());
        Assert.Equal(new[] { "alert_created", "alert_escalated" }, events.Names.ToArray());
        // Sustained recovery starts a new engine episode; a later risk after
        // cooldown must create a distinct row without handling the old one.
        await Feed(41, "drowning");
        await Feed(42, "drowning");
        await Feed(43, "drowning");
        await using var afterRecovery = new SmartPoolDbContext(options);
        var recoveredRows = await afterRecovery.Warnings.AsNoTracking().OrderBy(x => x.CreatedAt).ToArrayAsync();
        Assert.Equal(2, recoveredRows.Length);
        Assert.All(recoveredRows, row => Assert.Equal("PENDING", row.Status));
        Assert.Equal(2, recoveredRows.Select(row => row.RiskEpisode).Distinct().Count());
        Assert.Empty(await afterRecovery.Incidents.ToListAsync());
    }

    [Fact(DisplayName = "CAM-IT-009-01 | ConcurrentEpisodeWriters_DeduplicateWithinCamera_AndIsolateOtherCameraAndTrack"), Trait("PlanId", "RISK-03")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "CAM-IT-009-01")]
    public async Task ConcurrentEpisodeWriters_DeduplicateWithinCamera_AndIsolateOtherCameraAndTrack()
    {
        var other = Guid.NewGuid();
        await using (var seed = new SmartPoolDbContext(options))
        {
            seed.Equipments.Add(new() { Id = other, Name = "Camera B", Category = "Camera", Status = "Active" });
            await seed.SaveChangesAsync();
        }

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<Guid> Write(RecordRiskCommand command)
        {
            await gate.Task;
            await using var db = new SmartPoolDbContext(options);
            return (await Repo(db).RecordAsync(command, default)).Alert.Id;
        }

        var command = Event();
        var writes = Enumerable.Range(0, 6).Select(_ => Write(command)).ToArray();
        gate.SetResult();
        var ids = await Task.WhenAll(writes);
        Assert.Single(ids.Distinct());
        await using (var db = new SmartPoolDbContext(options))
        {
            await Repo(db).RecordAsync(command with { CameraId = other }, default);
            await Repo(db).RecordAsync(command with { Decision = command.Decision with { TrackId = "2" } }, default);
        }

        await using var verify = new SmartPoolDbContext(options);
        Assert.Equal(3, await verify.Warnings.CountAsync());
        Assert.Equal(2, await verify.Warnings.CountAsync(x => x.CamId == cameraId));
        Assert.Equal(1, await verify.Warnings.CountAsync(x => x.CamId == other));
        Assert.Equal(3, events.Names.Count(x => x == "alert_created"));
    }

    [Fact(DisplayName = "MSA-AL-IT-028-01 | FailedAiPublication_DoesNotRollbackCommittedAlert_AndHttpRecoversIt"), Trait("PlanId", "RT-02")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "MSA-AL-IT-028-01")]
    public async Task FailedAiPublication_DoesNotRollbackCommittedAlert_AndHttpRecoversIt()
    {
        await using var app = await ApiAsync();
        try
        {
            Guid id;
            await using (var db = new SmartPoolDbContext(options))
            {
                var service = new SafetyMonitoringService(new MonitoringRepository(db), new FailingNotifications(), Options.Create(new RiskOptions()), TimeProvider.System, NullLogger<SafetyMonitoringService>.Instance);
                id = (await service.RecordAsync(Event(), default)).Alert.Id;
            }

            using var client = new HttpClient
            {
                BaseAddress = new(app.Urls.Single())
            };
            client.DefaultRequestHeaders.Authorization = new("Bearer", await TokenAsync(app, "LIFEGUARD"));
            var response = await client.GetAsync($"/api/alerts/{id}");
            Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
            var dto = System.Text.Json.JsonSerializer.Deserialize<AlertDto>(await response.Content.ReadAsStringAsync(), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
            Assert.Equal(id, dto.Id);
            Assert.Equal("PENDING", dto.Status);
            await using var verify = new SmartPoolDbContext(options);
            Assert.Equal(1, await verify.Warnings.CountAsync(x => x.Id == id));
        }
        finally
        {
            await app.StopAsync();
        }
    }

    private sealed class FailingNotifications : INotificationService
    {
        public Task SendToAllAsync(string name, object payload, CancellationToken ct = default) => Task.FromException(new IOException("Controlled notification outage"));
        public Task SendToUserAsync(string user, string name, object payload, CancellationToken ct = default) => Task.FromException(new IOException("Controlled notification outage"));
        public Task SendToGroupAsync(string group, string name, object payload, CancellationToken ct = default) => Task.FromException(new IOException("Controlled notification outage"));
    }
}
