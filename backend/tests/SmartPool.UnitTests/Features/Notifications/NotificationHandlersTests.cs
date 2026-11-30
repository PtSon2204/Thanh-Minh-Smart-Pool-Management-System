using Moq;
using SmartPool.Application.Features.Notifications.Commands.CreateNotification;
using SmartPool.Application.Features.Notifications.Commands.MarkNotificationAsRead;
using SmartPool.Application.Features.Notifications.Queries.GetNotifications;
using SmartPool.Application.Interfaces.Repositories;
using SmartPool.Application.Interfaces.Services;
using SmartPool.Domain.Entities;
using Xunit;

namespace SmartPool.UnitTests.Features.Notifications;

public sealed class NotificationHandlersTests
{
    private readonly Mock<INotificationOperations> _notificationOpsMock = new();
    private readonly Mock<INotificationService> _notificationServiceMock = new();
    private readonly Mock<ICurrentUser> _currentUserMock = new();

    [Fact(DisplayName = "UTC_NT01 (N) - Lấy danh sách thông báo Admin có phân trang -> Trả về đúng kết quả và số chưa đọc")]
    public async Task UTC_NT01_GetNotifications_ReturnsPagedResult()
    {
        var expected = new GetNotificationsResult
        {
            Page = 1,
            PageSize = 20,
            TotalCount = 2,
            UnreadCount = 1,
            Items =
            [
                new GetNotificationResponse
                {
                    Id = Guid.NewGuid(),
                    Title = "Cảnh báo thiết bị",
                    Content = "Máy bơm lọc tuần hoàn gặp sự cố rò rỉ.",
                    Type = "incident",
                    IsRead = false,
                    CreatedAt = DateTime.UtcNow
                },
                new GetNotificationResponse
                {
                    Id = Guid.NewGuid(),
                    Title = "Đơn vé mới",
                    Content = "Khách hàng Nguyễn Văn A đã thanh toán 550.000 đ.",
                    Type = "ticket_month",
                    IsRead = true,
                    CreatedAt = DateTime.UtcNow.AddMinutes(-15)
                }
            ]
        };

        _notificationOpsMock
            .Setup(o => o.GetNotificationsAsync(It.IsAny<GetNotificationsQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(expected);

        var handler = new GetNotificationsHandler(_notificationOpsMock.Object);
        var query = new GetNotificationsQuery { Page = 1, PageSize = 20 };

        var result = await handler.Handle(query, CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(2, result.TotalCount);
        Assert.Equal(1, result.UnreadCount);
        Assert.Equal(2, result.Items.Count);
        _notificationOpsMock.Verify(o => o.GetNotificationsAsync(query, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "UTC_NT02 (N) - Lọc danh sách thông báo theo Type và trạng thái IsRead -> Truyền đúng bộ lọc xuống repository")]
    public async Task UTC_NT02_GetNotifications_WithTypeAndIsReadFilter_ForwardsExactQuery()
    {
        _notificationOpsMock
            .Setup(o => o.GetNotificationsAsync(
                It.Is<GetNotificationsQuery>(q => q.Type == "incident" && q.IsRead == false && q.Page == 2 && q.PageSize == 10),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new GetNotificationsResult { Page = 2, PageSize = 10, TotalCount = 0, UnreadCount = 0 });

        var handler = new GetNotificationsHandler(_notificationOpsMock.Object);
        var result = await handler.Handle(new GetNotificationsQuery
        {
            Type = "incident",
            IsRead = false,
            Page = 2,
            PageSize = 10
        }, CancellationToken.None);

        Assert.Equal(2, result.Page);
        Assert.Equal(10, result.PageSize);
        _notificationOpsMock.VerifyAll();
    }

    [Fact(DisplayName = "UTC_NT03 (N) - Tạo thông báo với UserId chỉ định -> Lưu thông báo chưa đọc và phát SignalR ReceiveNotification")]
    public async Task UTC_NT03_CreateNotification_WithExplicitUserId_SavesAndBroadcastsSignalR()
    {
        var targetUserId = Guid.NewGuid();
        Notification? savedNotification = null;

        _notificationOpsMock
            .Setup(o => o.AddAsync(It.IsAny<Notification>(), It.IsAny<CancellationToken>()))
            .Callback<Notification, CancellationToken>((n, _) => savedNotification = n)
            .Returns(Task.CompletedTask);

        var handler = new CreateNotificationHandler(
            _notificationOpsMock.Object,
            _notificationServiceMock.Object,
            _currentUserMock.Object);

        var command = new CreateNotificationCommand
        {
            UserId = targetUserId,
            Title = "Nhắc đo nước",
            Content = "Ca sáng cần thực hiện đo chất lượng nước.",
            Type = "water_quality"
        };

        var createdId = await handler.Handle(command, CancellationToken.None);

        Assert.NotEqual(Guid.Empty, createdId);
        Assert.NotNull(savedNotification);
        Assert.Equal(createdId, savedNotification!.Id);
        Assert.Equal(targetUserId, savedNotification.UserId);
        Assert.Equal("Nhắc đo nước", savedNotification.Title);
        Assert.Equal("water_quality", savedNotification.Type);
        Assert.False(savedNotification.IsRead);

        _notificationServiceMock.Verify(s => s.SendToAllAsync(
            "ReceiveNotification",
            It.IsAny<object>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "UTC_NT04 (N) - Tạo thông báo khi UserId = Guid.Empty -> Tự động lấy CurrentUser.UserId")]
    public async Task UTC_NT04_CreateNotification_WhenUserIdEmpty_FallsBackToCurrentUser()
    {
        var currentUserId = Guid.NewGuid();
        _currentUserMock.Setup(u => u.UserId).Returns(currentUserId);

        var handler = new CreateNotificationHandler(
            _notificationOpsMock.Object,
            _notificationServiceMock.Object,
            _currentUserMock.Object);

        await handler.Handle(new CreateNotificationCommand
        {
            UserId = Guid.Empty,
            Title = "Thông báo hệ thống",
            Content = "Cập nhật cấu hình ca trực"
        }, CancellationToken.None);

        _notificationOpsMock.Verify(o => o.AddAsync(
            It.Is<Notification>(n => n.UserId == currentUserId && n.Type == "system"),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "UTC_NT05 (B) - Tạo thông báo khi cả UserId và CurrentUser.UserId đều rỗng -> Gán Guid.Empty an toàn")]
    public async Task UTC_NT05_CreateNotification_WhenBothUserIdsMissing_UsesEmptyGuid()
    {
        _currentUserMock.Setup(u => u.UserId).Returns((Guid?)null);

        var handler = new CreateNotificationHandler(
            _notificationOpsMock.Object,
            _notificationServiceMock.Object,
            _currentUserMock.Object);

        var id = await handler.Handle(new CreateNotificationCommand
        {
            UserId = Guid.Empty,
            Title = "Thông báo chung",
            Content = "Bảo trì định kỳ"
        }, CancellationToken.None);

        Assert.NotEqual(Guid.Empty, id);
        _notificationOpsMock.Verify(o => o.AddAsync(
            It.Is<Notification>(n => n.UserId == Guid.Empty),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "UTC_NT06 (A) - SignalR gặp sự cố khi phát thông báo -> Không làm gián đoạn việc lưu thông báo")]
    public async Task UTC_NT06_CreateNotification_WhenSignalRThrows_StillReturnsCreatedId()
    {
        _notificationServiceMock
            .Setup(s => s.SendToAllAsync(It.IsAny<string>(), It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("SignalR hub disconnected"));

        var handler = new CreateNotificationHandler(
            _notificationOpsMock.Object,
            _notificationServiceMock.Object,
            _currentUserMock.Object);

        var id = await handler.Handle(new CreateNotificationCommand
        {
            UserId = Guid.NewGuid(),
            Title = "Đơn vé mới",
            Content = "Thanh toán thành công"
        }, CancellationToken.None);

        Assert.NotEqual(Guid.Empty, id);
        _notificationOpsMock.Verify(o => o.AddAsync(It.IsAny<Notification>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "UTC_NT07 (N) - Đánh dấu đã đọc với thông báo tồn tại -> Cập nhật IsRead = true và trả về true")]
    public async Task UTC_NT07_MarkNotificationAsRead_ExistingId_UpdatesIsReadTrue()
    {
        var notificationId = Guid.NewGuid();
        var entity = new Notification
        {
            Id = notificationId,
            UserId = Guid.NewGuid(),
            Title = "Sự cố thiết bị",
            Content = "Rò rỉ van lọc",
            IsRead = false
        };

        _notificationOpsMock
            .Setup(o => o.GetByIdAsync(notificationId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(entity);

        var handler = new MarkNotificationAsReadHandler(_notificationOpsMock.Object);
        var result = await handler.Handle(new MarkNotificationAsReadCommand(notificationId), CancellationToken.None);

        Assert.True(result);
        Assert.True(entity.IsRead);
        _notificationOpsMock.Verify(o => o.UpdateAsync(
            It.Is<Notification>(n => n.Id == notificationId && n.IsRead == true),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "UTC_NT08 (E) - Đánh dấu đã đọc với thông báo không tồn tại -> Ném KeyNotFoundException")]
    public async Task UTC_NT08_MarkNotificationAsRead_NotFound_ThrowsKeyNotFoundException()
    {
        var missingId = Guid.NewGuid();
        _notificationOpsMock
            .Setup(o => o.GetByIdAsync(missingId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Notification?)null);

        var handler = new MarkNotificationAsReadHandler(_notificationOpsMock.Object);

        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            handler.Handle(new MarkNotificationAsReadCommand(missingId), CancellationToken.None));

        _notificationOpsMock.Verify(o => o.UpdateAsync(It.IsAny<Notification>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
