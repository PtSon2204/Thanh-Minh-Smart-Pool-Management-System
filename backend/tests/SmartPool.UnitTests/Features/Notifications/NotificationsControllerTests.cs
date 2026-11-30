using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using SmartPool.API.Controllers;
using SmartPool.Application.Features.Notifications;
using SmartPool.Application.Features.Notifications.Commands.CreateNotification;
using SmartPool.Application.Features.Notifications.Commands.MarkNotificationAsRead;
using SmartPool.Application.Features.Notifications.Commands.SendEmailNotification;
using SmartPool.Application.Features.Notifications.Models;
using SmartPool.Application.Features.Notifications.Queries.GetEmailHistory;
using SmartPool.Application.Features.Notifications.Queries.GetNotifications;
using SmartPool.Application.Features.Notifications.Queries.PreviewEmail;
using Xunit;

namespace SmartPool.UnitTests.Features.Notifications;

public sealed class NotificationsControllerTests
{
    private readonly Mock<ISender> _senderMock = new();

    private NotificationsController CreateController(Guid? authenticatedUserId = null)
    {
        var controller = new NotificationsController(_senderMock.Object);
        var identity = authenticatedUserId.HasValue
            ? new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, authenticatedUserId.Value.ToString())], "TestAuth")
            : new ClaimsIdentity();

        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(identity)
            }
        };
        return controller;
    }

    [Fact(DisplayName = "UTC_NC01 (A) - GetMine không có claim người dùng hợp lệ -> Trả về 401 Unauthorized")]
    public async Task UTC_NC01_GetMine_WithoutUserClaim_ReturnsUnauthorized()
    {
        var controller = CreateController(authenticatedUserId: null);

        var actionResult = await controller.GetMine(1, 20, CancellationToken.None);

        Assert.IsType<UnauthorizedResult>(actionResult);
    }

    [Fact(DisplayName = "UTC_NC02 (N) - GetMine có claim hợp lệ -> Gửi GetMyNotificationsQuery và trả về 200 OK")]
    public async Task UTC_NC02_GetMine_WithValidClaim_ReturnsOkResult()
    {
        var userId = Guid.NewGuid();
        var expected = new GetNotificationsResult { TotalCount = 3, UnreadCount = 1, Page = 1, PageSize = 10 };

        _senderMock
            .Setup(s => s.Send(It.Is<GetMyNotificationsQuery>(q => q.UserId == userId && q.Page == 1 && q.PageSize == 10), It.IsAny<CancellationToken>()))
            .ReturnsAsync(expected);

        var controller = CreateController(userId);
        var actionResult = await controller.GetMine(1, 10, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(actionResult);
        Assert.Same(expected, ok.Value);
    }

    [Fact(DisplayName = "UTC_NC03 (N/A) - MarkMineAsRead trả về 200 khi cập nhật thành công và 404 khi không tìm thấy")]
    public async Task UTC_NC03_MarkMineAsRead_ReturnsOkWhenChangedAndNotFoundWhenFalse()
    {
        var userId = Guid.NewGuid();
        var notifId = Guid.NewGuid();

        _senderMock
            .SetupSequence(s => s.Send(It.Is<MarkMyNotificationReadCommand>(c => c.UserId == userId && c.NotificationId == notifId), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true)
            .ReturnsAsync(false);

        var controller = CreateController(userId);

        var okResult = await controller.MarkMineAsRead(notifId, CancellationToken.None);
        Assert.IsType<OkObjectResult>(okResult);

        var notFoundResult = await controller.MarkMineAsRead(notifId, CancellationToken.None);
        Assert.IsType<NotFoundObjectResult>(notFoundResult);
    }

    [Fact(DisplayName = "UTC_NC04 (N) - GetNotifications dành cho Admin -> Trả về 200 OK kèm danh sách thông báo")]
    public async Task UTC_NC04_GetNotifications_ReturnsOkWithResult()
    {
        var query = new GetNotificationsQuery { Type = "incident", IsRead = false, Page = 1, PageSize = 20 };
        var expected = new GetNotificationsResult { TotalCount = 1, UnreadCount = 1 };

        _senderMock.Setup(s => s.Send(query, It.IsAny<CancellationToken>())).ReturnsAsync(expected);

        var actionResult = await CreateController().GetNotifications(query, CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(actionResult);
        Assert.Same(expected, ok.Value);
    }

    [Fact(DisplayName = "UTC_NC05 (N/E) - MarkAsRead trả về 200 OK khi hợp lệ và 404 NotFound khi ném KeyNotFoundException")]
    public async Task UTC_NC05_MarkAsRead_HandlesSuccessAndNotFound()
    {
        var existingId = Guid.NewGuid();
        var missingId = Guid.NewGuid();

        _senderMock
            .Setup(s => s.Send(It.Is<MarkNotificationAsReadCommand>(c => c.NotificationId == existingId), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        _senderMock
            .Setup(s => s.Send(It.Is<MarkNotificationAsReadCommand>(c => c.NotificationId == missingId), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new KeyNotFoundException("Không tìm thấy thông báo"));

        var controller = CreateController();

        var okResult = await controller.MarkAsRead(existingId, CancellationToken.None);
        Assert.IsType<OkObjectResult>(okResult);

        var notFoundResult = await controller.MarkAsRead(missingId, CancellationToken.None);
        Assert.IsType<NotFoundObjectResult>(notFoundResult);
    }

    [Fact(DisplayName = "UTC_NC06 (N) - CreateNotification -> Trả về 201 CreatedAtAction")]
    public async Task UTC_NC06_CreateNotification_ReturnsCreatedAtAction()
    {
        var newId = Guid.NewGuid();
        var command = new CreateNotificationCommand { Title = "Test", Content = "Nội dung" };
        _senderMock.Setup(s => s.Send(command, It.IsAny<CancellationToken>())).ReturnsAsync(newId);

        var actionResult = await CreateController().CreateNotification(command, CancellationToken.None);

        var created = Assert.IsType<CreatedAtActionResult>(actionResult);
        Assert.Equal(StatusCodes.Status201Created, created.StatusCode ?? StatusCodes.Status201Created);
        Assert.Equal(nameof(NotificationsController.GetNotifications), created.ActionName);
    }

    [Fact(DisplayName = "UTC_NC07 (N) - SendEmail, PreviewEmail và GetEmailHistory trả về đúng định dạng phản hồi")]
    public async Task UTC_NC07_EmailEndpoints_ReturnExpectedResponses()
    {
        var sendCmd = new SendEmailNotificationCommand { ToEmail = "user@test.com", Subject = "Test" };
        var sendResult = new SendEmailResult { Success = true, Message = "OK" };
        _senderMock.Setup(s => s.Send(sendCmd, It.IsAny<CancellationToken>())).ReturnsAsync(sendResult);

        var previewQuery = new PreviewEmailQuery { TemplateType = "announcement" };
        _senderMock.Setup(s => s.Send(previewQuery, It.IsAny<CancellationToken>())).ReturnsAsync("<html>Preview</html>");

        IReadOnlyList<EmailHistoryItem> history = [new EmailHistoryItem { Recipient = "user@test.com" }];
        _senderMock.Setup(s => s.Send(It.Is<GetEmailHistoryQuery>(q => q.Limit == 30), It.IsAny<CancellationToken>())).ReturnsAsync(history);

        var controller = CreateController();

        var sendAction = await controller.SendEmail(sendCmd, CancellationToken.None);
        var sendOk = Assert.IsType<OkObjectResult>(sendAction);
        Assert.Same(sendResult, sendOk.Value);

        var previewAction = await controller.PreviewEmail(previewQuery, CancellationToken.None);
        var contentResult = Assert.IsType<ContentResult>(previewAction);
        Assert.Equal("text/html; charset=utf-8", contentResult.ContentType);
        Assert.Equal("<html>Preview</html>", contentResult.Content);

        var historyAction = await controller.GetEmailHistory(30, CancellationToken.None);
        var historyOk = Assert.IsType<OkObjectResult>(historyAction);
        Assert.Same(history, historyOk.Value);
    }
}
