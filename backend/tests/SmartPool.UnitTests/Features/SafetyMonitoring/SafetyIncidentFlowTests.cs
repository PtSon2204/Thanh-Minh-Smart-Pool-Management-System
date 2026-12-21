using Moq;
using SmartPool.Application.Features.ManageSafetyAlerts.Commands.ActivateSafetyAlert;
using SmartPool.Application.Features.ManageSafetyAlerts.Queries.GetSafetyIncidents;
using SmartPool.Application.Interfaces.Repositories;
using SmartPool.Application.Interfaces.Services;
using SmartPool.Domain.Entities;

namespace SmartPool.UnitTests.Features.SafetyMonitoring;

public sealed class SafetyIncidentFlowTests
{
    private readonly Mock<ISafetyAlertOperations> operations = new();
    private readonly Mock<INotificationService> notifications = new();

    [Fact(DisplayName = "MSA-HI-UT-008-01 | GetIncidentHistory_ValidatedQuery_DelegatesToReader")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-67")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "MSA-HI-UT-008-01")]
    public async Task GetIncidentHistory_ValidatedQuery_DelegatesToReader()
    {
        var reader = new Mock<ISafetyIncidentReader>();
        var query = new GetSafetyIncidentsQuery
        {
            SourceType = "camera",
            PageSize = 1,
            Status = "Resolved"
        };
        var expected = new GetSafetyIncidentsResult
        {
            TotalIncidents = 3,
            CameraCount = 3,
            TotalCount = 3
        };
        reader.Setup(x => x.SearchAsync(query, It.IsAny<CancellationToken>())).ReturnsAsync(expected);
        Assert.Same(expected, await new GetSafetyIncidentsHandler(reader.Object).Handle(query, default));
        reader.Verify(x => x.SearchAsync(query, It.IsAny<CancellationToken>()), Times.Once);
        reader.VerifyNoOtherCalls();
    }

    [Fact(DisplayName = "MSA-HI-UT-009-01 | GetIncidentHistory_PageSizeAboveMaximum_RejectsBeforeReader")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-67")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "MSA-HI-UT-009-01")]
    public async Task GetIncidentHistory_PageSizeAboveMaximum_RejectsBeforeReader()
    {
        var reader = new Mock<ISafetyIncidentReader>(MockBehavior.Strict);
        await Assert.ThrowsAsync<ArgumentException>(() => new GetSafetyIncidentsHandler(reader.Object).Handle(new() { PageSize = 101 }, default));
        reader.VerifyNoOtherCalls();
    }

    [Fact(DisplayName = "SC-UT-016-01 | CameraWithoutSnapshot_StaysPendingAndKeepsLocation")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "SC-UT-016-01")]
    public void CameraWithoutSnapshot_StaysPendingAndKeepsLocation()
    {
        var row = new Incident
        {
            Id = Guid.NewGuid(),
            Title = "Camera A",
            WarningId = Guid.NewGuid(),
            Location = "Khu vực A",
            Status = "Pending",
            SeverityLevel = "EMERGENCY"
        };
        var dto = SafetyIncidentMapper.ToDto(row, null, null);
        Assert.Equal("Pending", dto.Status);
        Assert.Equal("Khu vực A", dto.Zone);
        Assert.Equal("Camera AI giám sát", dto.SourceType);
    }

    [Fact(DisplayName = "CAM-UT-043-01 | ManualPhotoDoesNotBecomeCameraAi_AndLegacyStatusIsNormalized")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-66")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "CAM-UT-043-01")]
    public void ManualPhotoDoesNotBecomeCameraAi_AndLegacyStatusIsNormalized()
    {
        var dto = SafetyIncidentMapper.ToDto(new Incident { Id = Guid.NewGuid(), Title = "Bể trẻ em", Status = "completed", ImageIncidents = "photo.jpg", SeverityLevel = "WARNING" }, null, null);
        Assert.Equal("Cứu hộ viên phát hiện thực tế", dto.SourceType);
        Assert.Equal("Resolved", dto.Status);
        Assert.Equal("Bể trẻ em", dto.Zone);
    }

    [Fact(DisplayName = "RT-UT-010-01 | Activation_PersistsPendingBeforeBroadcast_AndEchoesCorrelation")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-66")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "RT-UT-010-01")]
    public async Task Activation_PersistsPendingBeforeBroadcast_AndEchoesCorrelation()
    {
        Incident? saved = null;
        var committed = false;
        operations.Setup(x => x.AddIncidentAsync(It.IsAny<Incident>(), It.IsAny<CancellationToken>())).Callback<Incident, CancellationToken>((row, _) =>
        {
            saved = row;
            committed = true;
        }).Returns(Task.CompletedTask);
        notifications.Setup(x => x.SendToAllAsync("safety_alert", It.IsAny<object>(), It.IsAny<CancellationToken>())).Callback(() => Assert.True(committed)).Returns(Task.CompletedTask);
        var correlation = Guid.NewGuid();
        var result = await new ActivateSafetyAlertHandler(notifications.Object, operations.Object).Handle(new() { Zone = "Bể trẻ em", ClientRequestId = correlation }, default);
        Assert.Equal(correlation, result.ClientRequestId);
        Assert.NotNull(saved);
        Assert.Equal("Pending", saved.Status);
        Assert.Equal("Bể trẻ em", saved.Location);
        Assert.Equal(saved.Id, result.AlertId);
    }

    [Fact(DisplayName = "RT-UT-011-01 | FailedSave_DoesNotReportSuccessfulActivationOrBroadcast")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-66")]
    [Trait("TestLevel", "Unit")]
    [Trait("TestCaseId", "RT-UT-011-01")]
    public async Task FailedSave_DoesNotReportSuccessfulActivationOrBroadcast()
    {
        operations.Setup(x => x.AddIncidentAsync(It.IsAny<Incident>(), It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("DB failed"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => new ActivateSafetyAlertHandler(notifications.Object, operations.Object).Handle(new() { Zone = "Bể lớn" }, default));
        notifications.Verify(x => x.SendToAllAsync(It.IsAny<string>(), It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
