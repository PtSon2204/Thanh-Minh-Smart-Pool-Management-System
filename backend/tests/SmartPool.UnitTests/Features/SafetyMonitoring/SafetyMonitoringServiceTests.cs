using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using SmartPool.Application.Features.SafetyMonitoring;
using SmartPool.Application.Interfaces.Services;
using SmartPool.Domain.Entities;

namespace SmartPool.UnitTests.Features.SafetyMonitoring;

public sealed class SafetyMonitoringServiceTests
{
    private readonly Mock<IMonitoringRepository> store = new();
    private readonly Mock<IMonitoringWriteSession> session = new();
    private readonly Mock<INotificationService> notifications = new();
    private readonly List<Incident> incidents = [];
    private readonly Warning warning = new() { Id = Guid.NewGuid(), CamId = Guid.NewGuid(),
        Status = "PENDING", SeverityLevel = "CRITICAL", ImageUrl = "https://example.test/photo.jpg", WarningTime = DateTime.UtcNow };
    private bool committed;
    private SafetyMonitoringService Service => new(store.Object, notifications.Object, Options.Create(new RiskOptions()),
        TimeProvider.System, NullLogger<SafetyMonitoringService>.Instance);

    [Fact]
    public async Task OlderWarningUpload_DoesNotReplaceCriticalPhotoOrPublishUpdate()
    {
        var old = LocalSnapshotUrl.For(warning.Id, Guid.NewGuid());
        var critical = LocalSnapshotUrl.For(warning.Id, Guid.NewGuid());
        warning.ImageUrl = critical;
        await Service.ReplaceLocalSnapshotAsync(warning.Id, old, "https://example.test/warning.jpg", default);
        Assert.Equal(critical, warning.ImageUrl);
        Assert.Equal("CRITICAL", warning.SeverityLevel);
        notifications.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task MatchingLocalPhoto_UploadUpdatesSameAlertAndLinkedIncident()
    {
        warning.ImageUrl = LocalSnapshotUrl.For(warning.Id, Guid.NewGuid());
        warning.IncidentId = Guid.NewGuid();
        var old = warning.ImageUrl;
        var url = "https://example.test/critical.jpg";
        await Service.ReplaceLocalSnapshotAsync(warning.Id, old, url, default);
        Assert.Equal(url, warning.ImageUrl);
        session.Verify(x => x.UpdateIncidentImageAsync(warning.IncidentId.Value, url, It.IsAny<CancellationToken>()), Times.Once);
        notifications.Verify(x => x.SendToGroupAsync("safety-operators", "alert_updated", It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    public SafetyMonitoringServiceTests()
    {
        session.SetupGet(x => x.Current).Returns(warning);
        session.Setup(x => x.GetCameraAsync(warning.CamId!.Value, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Equipment { Id = warning.CamId!.Value, Name = "Camera A", Location = "Bể lớn" });
        session.Setup(x => x.AddIncident(It.IsAny<Incident>())).Callback<Incident>(incidents.Add);
        store.Setup(x => x.WithAlertAsync(warning.Id, It.IsAny<Func<IMonitoringWriteSession, CancellationToken, Task<bool>>>(), It.IsAny<CancellationToken>()))
            .Returns(async (Guid id, Func<IMonitoringWriteSession, CancellationToken, Task<bool>> apply, CancellationToken ct) => {
                var result = await apply(session.Object, ct); committed = true; return result;
            });
        store.Setup(x => x.GetAsync(warning.Id, It.IsAny<Guid>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new AlertDto(warning.Id, warning.CamId, "Camera A", "Bể lớn", "1", "episode",
                warning.SeverityLevel, warning.Status, warning.ImageUrl, "COMPLETED", warning.IncidentId,
                warning.VerifiedBy, warning.VerifiedAt, DateTime.UtcNow));
        notifications.Setup(x => x.SendToGroupAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .Callback(() => Assert.True(committed, "Never publish uncommitted changes")).Returns(Task.CompletedTask);
    }

    [Fact(DisplayName = "MSA-HI-UT-010-01 | HandleCriticalAlert_FirstAcknowledgement_PublishesLinkedIncidentAfterCommit")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-65")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "MSA-HI-UT-010-01")]
    public async Task HandleCriticalAlert_FirstAcknowledgement_PublishesLinkedIncidentAfterCommit()
    {
        var user = Guid.NewGuid();
        var dto = await Service.HandleAsync(warning.Id, "ACKNOWLEDGED", user, true, default, "CRITICAL");
        var incident = Assert.Single(incidents);
        Assert.Equal(incident.Id, dto.IncidentId);
        Assert.Equal(warning.Id, incident.WarningId);
        Assert.Equal(warning.ImageUrl, incident.ImageIncidents);
        Assert.Equal(user, incident.ReportedBy);
        notifications.Verify(x => x.SendToGroupAsync("safety-operators", "incident_created", It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "MSA-HI-UT-011-01 | HandleCriticalAlert_RepeatedAcknowledgement_RejectsWithoutDuplicateIncident")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-65")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "MSA-HI-UT-011-01")]
    public async Task HandleCriticalAlert_RepeatedAcknowledgement_RejectsWithoutDuplicateIncident()
    {
        var user = Guid.NewGuid();
        await Service.HandleAsync(warning.Id, "ACKNOWLEDGED", user, true, default, "CRITICAL");
        await Assert.ThrowsAsync<MonitoringConflictException>(() => Service.HandleAsync(warning.Id, "ACKNOWLEDGED", user, true, default));
        Assert.Single(incidents);
        notifications.Verify(x => x.SendToGroupAsync("safety-operators", "incident_created", It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "MSA-AL-UT-023-01 | StaleSeverity_DoesNotMutateOrCommitOrNotify")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-65")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "MSA-AL-UT-023-01")]
    public async Task StaleSeverity_DoesNotMutateOrCommitOrNotify()
    {
        await Assert.ThrowsAsync<MonitoringConflictException>(() => Service.HandleAsync(warning.Id, "ACKNOWLEDGED", Guid.NewGuid(), true, default, "WARNING"));
        Assert.Equal("PENDING", warning.Status);
        Assert.False(committed);
        Assert.Empty(incidents);
        notifications.VerifyNoOtherCalls();
    }
}
