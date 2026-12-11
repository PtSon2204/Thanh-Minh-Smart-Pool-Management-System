using Microsoft.EntityFrameworkCore;
using SmartPool.Application.Features.ManageSafetyAlerts.Queries.GetSafetyIncidents;
using SmartPool.Domain.Entities;
using SmartPool.Infrastructure.Persistence.DbContext;
using SmartPool.Infrastructure.Persistence.Repositories.SafetyMonitoring;

namespace SmartPool.IntegrationTests.SafetyMonitoring;

public sealed partial class SafetyMonitoringTests
{
    [Fact(DisplayName = "MSA-HI-IT-005-01 | SearchIncidents_FirstPage_ReturnsSummaryBeforePagination")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-67")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "MSA-HI-IT-005-01")]
    public async Task SearchIncidents_FirstPage_ReturnsSummaryBeforePagination()
    {
        await using var db = new SmartPoolDbContext(options);
        var(manualId, time) = await SeedIncidentReaderRowsAsync(db);
        var reader = new SafetyIncidentReader(db);
        var all = await reader.SearchAsync(new() { PageSize = 1 }, default);
        Assert.Single(all.Items);
        Assert.Equal(3, all.TotalCount);
        Assert.Equal(1, all.CameraCount);
        Assert.Equal(2, all.LifeguardCount);
        Assert.Equal(1, all.PendingCount);
        Assert.Equal(1, all.ResolvedCount);
        Assert.Equal(1, all.InProgressCount);
        Assert.Equal(2, all.EmergencyCount);
        Assert.Equal(manualId, all.Items[0].Id);
    }

    [Fact(DisplayName = "MSA-HI-IT-006-01 | SearchIncidents_ManualResolvedProfile_ReturnsNormalizedProjection")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-67")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "MSA-HI-IT-006-01")]
    public async Task SearchIncidents_ManualResolvedProfile_ReturnsNormalizedProjection()
    {
        await using var db = new SmartPoolDbContext(options);
        var(manualId, time) = await SeedIncidentReaderRowsAsync(db);
        var reader = new SafetyIncidentReader(db);
        var manual = await reader.SearchAsync(new() { SourceType = "lifeguard", Search = "nguyễn an", Status = "resolved" }, default);
        var row = Assert.Single(manual.Items);
        Assert.Equal(manualId, row.Id);
        Assert.Equal("Nguyễn An", row.ReportedByName);
        Assert.Equal("Resolved", row.Status);
        Assert.Equal(0, manual.CameraCount);
    }

    [Fact(DisplayName = "MSA-HI-IT-007-01 | SearchIncidents_IncidentCode_ReturnsMatchingIncident")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-67")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "MSA-HI-IT-007-01")]
    public async Task SearchIncidents_IncidentCode_ReturnsMatchingIncident()
    {
        await using var db = new SmartPoolDbContext(options);
        var(manualId, time) = await SeedIncidentReaderRowsAsync(db);
        var reader = new SafetyIncidentReader(db);
        var row = (await reader.SearchAsync(new() { SourceType = "lifeguard", Search = "nguyễn an", Status = "resolved" }, default)).Items.Single();
        var byCode = await reader.SearchAsync(new() { Search = row.IncidentCode.ToLowerInvariant() }, default);
        Assert.Equal(manualId, Assert.Single(byCode.Items).Id);
    }

    [Fact(DisplayName = "CAM-IT-005-01 | SearchIncidents_CameraSeverityAndTimeRange_ReturnsMatchingIncident")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-67")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "CAM-IT-005-01")]
    public async Task SearchIncidents_CameraSeverityAndTimeRange_ReturnsMatchingIncident()
    {
        await using var db = new SmartPoolDbContext(options);
        var(manualId, time) = await SeedIncidentReaderRowsAsync(db);
        var reader = new SafetyIncidentReader(db);
        var camera = await reader.SearchAsync(new() { SourceType = "camera", PageSize = 1, SeverityLevel = "emergency", FromDate = time.AddMinutes(-3), ToDate = time.AddMinutes(-1) }, default);
        Assert.Single(camera.Items);
        Assert.Equal(1, camera.CameraCount);
        Assert.Equal(1, camera.TotalCount);
    }

    [Fact(DisplayName = "MSA-HI-IT-008-01 | SearchIncidents_SecondPage_ReturnsNextIncident")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-67")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "MSA-HI-IT-008-01")]
    public async Task SearchIncidents_SecondPage_ReturnsNextIncident()
    {
        await using var db = new SmartPoolDbContext(options);
        var(manualId, time) = await SeedIncidentReaderRowsAsync(db);
        var reader = new SafetyIncidentReader(db);
        var second = await reader.SearchAsync(new() { PageNumber = 2, PageSize = 1 }, default);
        Assert.Equal("In Progress", Assert.Single(second.Items).Status);
    }

    [Fact(DisplayName = "MSA-HI-IT-009-01 | SearchIncidents_UnmatchedSearch_ReturnsEmptyPage")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-67")]
    [Trait("TestLevel", "Integration")]
    [Trait("TestCaseId", "MSA-HI-IT-009-01")]
    public async Task SearchIncidents_UnmatchedSearch_ReturnsEmptyPage()
    {
        await using var db = new SmartPoolDbContext(options);
        var(manualId, time) = await SeedIncidentReaderRowsAsync(db);
        var reader = new SafetyIncidentReader(db);
        var empty = await reader.SearchAsync(new() { Search = "no matching incident" }, default);
        Assert.Empty(empty.Items);
        Assert.Equal(0, empty.TotalCount);
    }

    private async Task<(Guid ManualId, DateTime Time)> SeedIncidentReaderRowsAsync(SmartPoolDbContext db)
    {

        var time = DateTime.UtcNow;
        db.UserProfiles.Add(new() { UserId = userId, FullName = "Nguyễn An" });
        var manualId = Guid.NewGuid();
        db.Incidents.AddRange(
            new Incident { Id = manualId, Title = "Bể trẻ em", ReportedBy = userId, Status = "completed",
                ImageIncidents = "manual-photo.jpg", SeverityLevel = "WARNING", IncidentTime = time },
            new Incident { Id = Guid.NewGuid(), Title = "Manual", ReportedBy = userId, Location = "Khu vực A",
                Status = "processing", SeverityLevel = "EMERGENCY", IncidentTime = time.AddMinutes(-1) },
            new Incident { Id = Guid.NewGuid(), Title = "Camera A", CameraId = cameraId, Location = "Khu vực A",
                Status = "Pending", SeverityLevel = "EMERGENCY", IncidentTime = time.AddMinutes(-2) });
        await db.SaveChangesAsync();

        return (manualId, time);
    }
}
