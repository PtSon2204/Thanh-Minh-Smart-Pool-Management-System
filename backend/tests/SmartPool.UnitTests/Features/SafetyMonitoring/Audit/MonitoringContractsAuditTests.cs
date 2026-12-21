using MediatR;
using Microsoft.AspNetCore.Mvc;
using Moq;
using SmartPool.API.Controllers;
using SmartPool.Application.Common.Models;
using SmartPool.Application.Features.SafetyMonitoring;
using SmartPool.Application.Interfaces.Services;

namespace SmartPool.UnitTests.Features.SafetyMonitoring.Audit;

public sealed class MonitoringContractsAuditTests
{
    [Theory]
    [Trait("Function", "GetAlertsHandler.Handle")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [InlineData("MSA-AL-UT-013-02", "Q02", 1, 1, null, true)]
    [InlineData("MSA-AL-UT-013-03", "Q03", 100000, 100, "PENDING", true)]
    [InlineData("MSA-AL-UT-013-07", "Q07", 1, 20, "ACKNOWLEDGED", true)]
    [InlineData("MSA-AL-UT-013-08", "Q08", 1, 20, "CANCELLED", true)]
    public async Task GetAlerts_ValidPagingAndStatus_DelegatesIdentityAndCancellation(string testCaseId, string utcId, int page, int size, string? status, bool valid)
    {
        _ = testCaseId;
        _ = utcId; // Stable case ID appears in the xUnit/TRX display name.
        var userId = Guid.NewGuid();
        using var stop = new CancellationTokenSource();
        var user = new Mock<ICurrentUser>(MockBehavior.Strict);
        user.SetupGet(x => x.UserId).Returns(userId);
        user.Setup(x => x.IsInRole("ADMIN")).Returns(true);
        var service = new Mock<ISafetyMonitoringService>(MockBehavior.Strict);
        var query = new GetAlertsQuery(Page: page, PageSize: size, Status: status);
        var expected = new PagedResponse<AlertDto>();
        service.Setup(x => x.ListAsync(query, userId, true, stop.Token)).ReturnsAsync(expected);
        var handler = new GetAlertsHandler(service.Object, user.Object);
        if (valid)
        {
            Assert.Same(expected, await handler.Handle(query, stop.Token));
            service.Verify(x => x.ListAsync(query, userId, true, stop.Token), Times.Once);
        }
        else
        {
            await Assert.ThrowsAsync<ArgumentException>(() => handler.Handle(query, stop.Token));
            user.VerifyNoOtherCalls();
        }

        service.VerifyNoOtherCalls();
    }

    [Theory]
    [Trait("Function", "GetAlertsHandler.Handle")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    [InlineData("MSA-AL-UT-013-01", "Q01", 0, 20, null, false)]
    [InlineData("MSA-AL-UT-013-04", "Q04", 100001, 20, null, false)]
    [InlineData("MSA-AL-UT-013-05", "Q05", 1, 0, null, false)]
    [InlineData("MSA-AL-UT-013-06", "Q06", 1, 101, null, false)]
    [InlineData("MSA-AL-UT-013-09", "Q09", 1, 20, "pending", false)]
    [InlineData("MSA-AL-UT-013-10", "Q10", 1, 20, "", false)]
    public async Task GetAlerts_InvalidPagingOrStatus_RejectsBeforeService(string testCaseId, string utcId, int page, int size, string? status, bool valid)
    {
        _ = testCaseId;
        _ = utcId; // Stable case ID appears in the xUnit/TRX display name.
        var userId = Guid.NewGuid();
        using var stop = new CancellationTokenSource();
        var user = new Mock<ICurrentUser>(MockBehavior.Strict);
        user.SetupGet(x => x.UserId).Returns(userId);
        user.Setup(x => x.IsInRole("ADMIN")).Returns(true);
        var service = new Mock<ISafetyMonitoringService>(MockBehavior.Strict);
        var query = new GetAlertsQuery(Page: page, PageSize: size, Status: status);
        var expected = new PagedResponse<AlertDto>();
        service.Setup(x => x.ListAsync(query, userId, true, stop.Token)).ReturnsAsync(expected);
        var handler = new GetAlertsHandler(service.Object, user.Object);
        if (valid)
        {
            Assert.Same(expected, await handler.Handle(query, stop.Token));
            service.Verify(x => x.ListAsync(query, userId, true, stop.Token), Times.Once);
        }
        else
        {
            await Assert.ThrowsAsync<ArgumentException>(() => handler.Handle(query, stop.Token));
            user.VerifyNoOtherCalls();
        }

        service.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("MSA-AL-UT-014-01", "Q11", "list")]
    [InlineData("MSA-AL-UT-014-02", "Q12", "get")]
    [InlineData("MSA-AL-UT-014-03", "Q13", "handle")]
    [Trait("Function", "MonitoringHandlers.Identity")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    public void Handle_MissingIdentity_ThrowsBeforeService(string testCaseId, string utcId, string operation)
    {
        _ = testCaseId;
        _ = utcId; // Stable case ID appears in the xUnit/TRX display name.
        var user = new Mock<ICurrentUser>();
        var service = new Mock<ISafetyMonitoringService>(MockBehavior.Strict);
        Assert.Throws<UnauthorizedAccessException>(() =>
        {
            return operation switch
            {
                "list" => (object)new GetAlertsHandler(service.Object, user.Object).Handle(new(), default),
                "get" => new GetAlertHandler(service.Object, user.Object).Handle(new(Guid.NewGuid()), default),
                _ => new HandleAlertHandler(service.Object, user.Object).Handle(new(Guid.NewGuid(), "CANCELLED"), default)};
        });
        service.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("MSA-AL-UT-015-01", "Q14", "CANCELLED", "NORMAL")]
    [InlineData("MSA-AL-UT-015-02", "Q15", "cancelled", "CRITICAL")]
    [Trait("Function", "HandleAlertHandler.Handle")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    public async Task Handle_InvalidCommand_ThrowsBeforeService(string testCaseId, string utcId, string action, string severity)
    {
        _ = testCaseId;
        _ = utcId; // Stable case ID appears in the xUnit/TRX display name.
        var service = new Mock<ISafetyMonitoringService>(MockBehavior.Strict);
        await Assert.ThrowsAsync<ArgumentException>(() => new HandleAlertHandler(service.Object, Mock.Of<ICurrentUser>()).Handle(new(Guid.NewGuid(), action, severity), default));
        service.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("MSA-AL-UT-016-01", "Q16", false)]
    [InlineData("MSA-AL-UT-016-02", "Q17", true)]
    [Trait("Function", "HandleAlertHandler.Handle")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    public async Task Handle_ValidCommand_ForwardsSeverityIdentityAndCancellation(string testCaseId, string utcId, bool admin)
    {
        _ = testCaseId;
        _ = utcId; // Stable case ID appears in the xUnit/TRX display name.
        var userId = Guid.NewGuid();
        using var stop = new CancellationTokenSource();
        var user = new Mock<ICurrentUser>();
        user.SetupGet(x => x.UserId).Returns(userId);
        user.Setup(x => x.IsInRole("ADMIN")).Returns(admin);
        var command = new HandleAlertCommand(Guid.NewGuid(), "ACKNOWLEDGED", "CRITICAL");
        var service = new Mock<ISafetyMonitoringService>(MockBehavior.Strict);
        service.Setup(x => x.HandleAsync(command.Id, command.Action, userId, admin, stop.Token, command.ExpectedSeverity)).ReturnsAsync((AlertDto)null !);
        Assert.Null(await new HandleAlertHandler(service.Object, user.Object).Handle(command, stop.Token));
        service.Verify(x => x.HandleAsync(command.Id, command.Action, userId, admin, stop.Token, command.ExpectedSeverity), Times.Once);
        service.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("MSA-AL-UT-017-01", "C01", "ack", null)]
    [InlineData("MSA-AL-UT-017-02", "C02", "ack", "")]
    [InlineData("MSA-AL-UT-017-03", "C03", "cancel", " ")]
    [Trait("Function", "AlertsController.Acknowledge/Cancel")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-65")]
    [Trait("TestLevel", "Unit")]
    public async Task AcknowledgeOrCancel_MissingExpectedSeverity_ReturnsBadRequestWithoutSending(string testCaseId, string utcId, string action, string? severity)
    {
        _ = testCaseId;
        _ = utcId; // Stable case ID appears in the xUnit/TRX display name.
        var sender = new Mock<ISender>(MockBehavior.Strict);
        var controller = new AlertsController(sender.Object);
        var request = severity == null ? null : new AcknowledgeAlertRequest(severity);
        var result = action == "ack" ? await controller.Acknowledge(Guid.NewGuid(), request, default) : await controller.Cancel(Guid.NewGuid(), request, default);
        Assert.IsType<BadRequestObjectResult>(result);
        sender.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("MSA-AL-UT-018-01", "C04", "missing", 404)]
    [InlineData("MSA-AL-UT-018-02", "C05", "conflict", 409)]
    [InlineData("MSA-AL-UT-018-03", "C06", "argument", 400)]
    [Trait("Function", "AlertsController.Get")]
    [Trait("SafetyScope", "true")]
    [Trait("UseCase", "SC-64")]
    [Trait("TestLevel", "Unit")]
    public async Task Get_KnownApplicationException_MapsHttpStatus(string testCaseId, string utcId, string error, int status)
    {
        _ = testCaseId;
        _ = utcId; // Stable case ID appears in the xUnit/TRX display name.
        var id = Guid.NewGuid();
        var sender = new Mock<ISender>(MockBehavior.Strict);
        Exception exception = error switch
        {
            "missing" => new KeyNotFoundException(),
            "conflict" => new MonitoringConflictException("changed"),
            _ => new ArgumentException("invalid")};
        sender.Setup(x => x.Send(It.Is<GetAlertQuery>(q => q.Id == id), It.IsAny<CancellationToken>())).ThrowsAsync(exception);
        var result = await new AlertsController(sender.Object).Get(id, default);
        Assert.Equal(status, result is ObjectResult obj ? obj.StatusCode : ((StatusCodeResult)result).StatusCode);
    }
}
