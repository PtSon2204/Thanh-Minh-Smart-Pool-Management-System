using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SmartPool.Infrastructure.Persistence.DbContext;

namespace SmartPool.IntegrationTests.SafetyMonitoring;

public sealed partial class SafetyMonitoringTests
{
    [Fact(DisplayName = "MSA-HI-IT-004-01 | RemoveVideoAnalysisMigration_DeletesUploadRows_PreservesLiveAndIncident_AndDropsLegacySchema"), Trait("PlanId", "LEG-02")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "MSA-HI-IT-004-01")]
    public async Task RemoveVideoAnalysisMigration_DeletesUploadRows_PreservesLiveAndIncident_AndDropsLegacySchema()
    {
        await using var db = new SmartPoolDbContext(options);
        var live = (await Repo(db).RecordAsync(Event("CRITICAL"), default)).Alert.Id;
        var incident = (await Repo(db).HandleAsync(live, "ACKNOWLEDGED", userId, true, default)).IncidentId;
        var migrator = db.GetService<IMigrator>();
        // Reconstruct the predecessor using actual migration Down operations, not invented table definitions.
        var migrations = db.Database.GetMigrations().ToArray();
        var remove = Array.FindIndex(migrations, x => x.Contains("RemoveVideoAnalysis"));
        Assert.True(remove > 0);
        await migrator.MigrateAsync(migrations[remove - 1]);
        var upload = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO smart_pool.warnings
                (id,cam_id,warning_time,image_url,severity_level,confidence,status,created_at,updated_at,source_type,snapshot_attempts,snapshot_status)
            VALUES ({upload},{cameraId},now(),'https://example.test/old-upload.jpg','WARNING',0.9,'PENDING',now(),now(),'UPLOAD',0,'COMPLETED')
            """);
        await migrator.MigrateAsync();
        await using var verify = new SmartPoolDbContext(options);
        Assert.False(await verify.Warnings.AnyAsync(x => x.Id == upload));
        var warning = await verify.Warnings.AsNoTracking().SingleAsync(x => x.Id == live);
        Assert.Equal("ACKNOWLEDGED", warning.Status);
        Assert.Equal(incident, warning.IncidentId);
        Assert.Equal(live, (await verify.Incidents.AsNoTracking().SingleAsync()).WarningId);
        var obsolete = await verify.Database.SqlQueryRaw<int>("""
            SELECT count(*)::int AS "Value" FROM information_schema.columns
            WHERE table_schema='smart_pool' AND
                (table_name='video_analysis_jobs' OR (table_name='warnings' AND column_name IN ('source_type','video_job_id','video_timestamp')))
            """).SingleAsync();
        Assert.Equal(0, obsolete);
        var index = await verify.Database.SqlQueryRaw<int>("""
            SELECT count(*)::int AS "Value" FROM pg_indexes WHERE schemaname='smart_pool' AND indexname='IX_warnings_risk_episode'
            """).SingleAsync();
        Assert.Equal(1, index);
    }
}
