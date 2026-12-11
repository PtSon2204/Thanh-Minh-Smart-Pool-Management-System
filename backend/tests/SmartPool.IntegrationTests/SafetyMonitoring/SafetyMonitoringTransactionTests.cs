using Microsoft.EntityFrameworkCore;
using SmartPool.Infrastructure.Persistence.DbContext;

namespace SmartPool.IntegrationTests.SafetyMonitoring;

public sealed partial class SafetyMonitoringTests
{
    [Fact(DisplayName = "SC-IT-012-01 | SnapshotCompletion_WarningUpdateFails_RollsBackLinkedIncidentImage")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "SC-IT-012-01")]
    public async Task SnapshotCompletion_WarningUpdateFails_RollsBackLinkedIncidentImage()
    {
        Guid id;
        const string replacement = "https://example.test/rejected-replacement.jpg";
        await using (var seed = new SmartPoolDbContext(options))
        {
            id = (await Repo(seed).RecordAsync(Event("CRITICAL"), default)).Alert.Id;
            await Repo(seed).HandleAsync(id, "ACKNOWLEDGED", userId, true, default, "CRITICAL");
            await seed.Database.ExecuteSqlRawAsync("""
                ALTER TABLE smart_pool.warnings ADD CONSTRAINT reject_test_snapshot
                CHECK (image_url <> 'https://example.test/rejected-replacement.jpg') NOT VALID
                """);
        }

        var beforeEvents = events.Names.ToArray();
        await using (var failing = new SmartPoolDbContext(options))
            await Assert.ThrowsAsync<DbUpdateException>(() => Repo(failing).CompleteSnapshotAsync(id, replacement, default));
        await using (var verify = new SmartPoolDbContext(options))
        {
            var warning = await verify.Warnings.AsNoTracking().SingleAsync();
            var incident = await verify.Incidents.AsNoTracking().SingleAsync();
            Assert.Equal(Event().ImageUrl, warning.ImageUrl);
            Assert.Equal(warning.ImageUrl, incident.ImageIncidents);
            Assert.Equal(beforeEvents, events.Names.ToArray());
            await verify.Database.ExecuteSqlRawAsync("ALTER TABLE smart_pool.warnings DROP CONSTRAINT reject_test_snapshot");
        }

        await using (var retry = new SmartPoolDbContext(options))
            await Repo(retry).CompleteSnapshotAsync(id, replacement, default);
        await using var final = new SmartPoolDbContext(options);
        Assert.Equal(replacement, (await final.Warnings.AsNoTracking().SingleAsync()).ImageUrl);
        Assert.Equal(replacement, (await final.Incidents.AsNoTracking().SingleAsync()).ImageIncidents);
        Assert.Equal(beforeEvents.Length + 1, events.Names.Count);
        Assert.Equal("alert_updated", events.Names.Last());
    }

    [Fact(DisplayName = "MSA-HI-IT-020-01 | Acknowledgement_IncidentInsertFails_RollsBackWarningAndAllowsSafeRetry")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-65")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "MSA-HI-IT-020-01")]
    public async Task Acknowledgement_IncidentInsertFails_RollsBackWarningAndAllowsSafeRetry()
    {
        Guid id;
        await using (var seed = new SmartPoolDbContext(options))
        {
            id = (await Repo(seed).RecordAsync(Event("CRITICAL"), default)).Alert.Id;
            // Reject the real INSERT after the service has changed its tracked Warning.
            await seed.Database.ExecuteSqlRawAsync("""
                ALTER TABLE smart_pool.incidents ADD CONSTRAINT reject_test_incident
                CHECK (warning_id IS NULL) NOT VALID
                """);
        }

        await using (var failing = new SmartPoolDbContext(options))
            await Assert.ThrowsAsync<DbUpdateException>(() => Repo(failing).HandleAsync(id, "ACKNOWLEDGED", userId, true, default, "CRITICAL"));
        await using (var verify = new SmartPoolDbContext(options))
        {
            var warning = await verify.Warnings.AsNoTracking().SingleAsync(x => x.Id == id);
            Assert.Equal("PENDING", warning.Status);
            Assert.Null(warning.VerifiedBy);
            Assert.Null(warning.VerifiedAt);
            Assert.Null(warning.IncidentId);
            Assert.Empty(await verify.Incidents.ToListAsync());
            Assert.Equal(new[] { "alert_created" }, events.Names.ToArray());
            await verify.Database.ExecuteSqlRawAsync("ALTER TABLE smart_pool.incidents DROP CONSTRAINT reject_test_incident");
        }

        await using (var retry = new SmartPoolDbContext(options))
            await Repo(retry).HandleAsync(id, "ACKNOWLEDGED", userId, true, default, "CRITICAL");
        await using var final = new SmartPoolDbContext(options);
        var saved = await final.Warnings.AsNoTracking().SingleAsync(x => x.Id == id);
        var incident = await final.Incidents.AsNoTracking().SingleAsync();
        Assert.Equal("ACKNOWLEDGED", saved.Status);
        Assert.Equal(userId, saved.VerifiedBy);
        Assert.Equal(id, incident.WarningId);
        Assert.Equal(incident.Id, saved.IncidentId);
        Assert.Equal(new[] { "alert_created", "alert_updated", "incident_created" }, events.Names.ToArray());
    }
}
