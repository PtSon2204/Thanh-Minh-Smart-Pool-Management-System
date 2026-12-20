using FluentValidation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using SmartPool.Application.Features.Notifications.Commands.ReplyCustomerContact;
using SmartPool.Application.Features.Notifications.Commands.SubmitCustomerContact;
using SmartPool.Application.Features.Notifications.Models;
using SmartPool.Application.Features.Notifications.Services;
using SmartPool.Application.Interfaces.Repositories;
using SmartPool.Application.Interfaces.Services;
using SmartPool.Domain.Entities;
using Xunit;

namespace SmartPool.UnitTests.Features.Notifications;

public sealed class CustomerContactHandlersTests
{
    private readonly Mock<INotificationOperations> _notificationOpsMock = new();
    private readonly Mock<IUserOperations> _userOpsMock = new();
    private readonly Mock<INotificationService> _notificationServiceMock = new();
    private readonly Mock<IEmailService> _emailServiceMock = new();
    private readonly Mock<IEmailHistoryStore> _historyStoreMock = new();
    private readonly Mock<IConfiguration> _configMock = new();

    private SubmitCustomerContactHandler CreateSubmitHandler() => new(
        _notificationOpsMock.Object,
        _userOpsMock.Object,
        _notificationServiceMock.Object,
        new SubmitCustomerContactValidator(),
        new Mock<ILogger<SubmitCustomerContactHandler>>().Object);

    private ReplyCustomerContactHandler CreateReplyHandler() => new(
        _notificationOpsMock.Object,
        _emailServiceMock.Object,
        _historyStoreMock.Object,
        _configMock.Object,
        new ReplyCustomerContactValidator(),
        new Mock<ILogger<ReplyCustomerContactHandler>>().Object);

    [Fact(DisplayName = "UTC_CC01 (N) - Khách gửi liên hệ hợp lệ -> Lưu vào notifications với Type CUSTOMER_CONTACT và đẩy SignalR tới Admin")]
    public async Task UTC_CC01_SubmitContact_ValidInput_SavesNotificationAndNotifiesAdmin()
    {
        var adminUser = new User
        {
            Id = Guid.NewGuid(),
            Username = "admin",
            Email = "admin@smartpool.vn",
            Status = "Active",
            Role = new Role { Name = "ADMIN" }
        };
        _userOpsMock.Setup(u => u.GetUsersByRoleAsync("ADMIN", It.IsAny<CancellationToken>()))
            .ReturnsAsync([adminUser]);

        Notification? saved = null;
        _notificationOpsMock.Setup(n => n.AddAsync(It.IsAny<Notification>(), It.IsAny<CancellationToken>()))
            .Callback<Notification, CancellationToken>((n, _) => saved = n)
            .Returns(Task.CompletedTask);

        var result = await CreateSubmitHandler().Handle(new SubmitCustomerContactCommand
        {
            Name = "Nguyễn Văn A",
            Email = "guest@gmail.com",
            Phone = "0901234567",
            Subject = "dat-ve",
            Message = "Cho tôi hỏi giờ mở cửa cuối tuần?"
        }, CancellationToken.None);

        Assert.NotEqual(Guid.Empty, result.Id);
        Assert.NotNull(saved);
        Assert.Equal(adminUser.Id, saved!.UserId);
        Assert.Equal(CustomerContactCodec.PendingType, saved.Type);
        Assert.False(saved.IsRead);

        var dto = CustomerContactCodec.ToDto(saved);
        Assert.Equal("Nguyễn Văn A", dto.Name);
        Assert.Equal("guest@gmail.com", dto.Email);
        Assert.Equal("Đặt vé bơi / Mua vé tháng", dto.SubjectLabel);
        Assert.False(dto.IsReplied);

        _notificationServiceMock.Verify(s => s.SendToUserAsync(
            adminUser.Id.ToString(),
            "ReceiveNotification",
            It.IsAny<object>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "UTC_CC02 (A) - Khách gửi liên hệ sai email hoặc thiếu nội dung -> Ném ValidationException")]
    public async Task UTC_CC02_SubmitContact_InvalidInput_ThrowsValidationException()
    {
        await Assert.ThrowsAsync<ValidationException>(() => CreateSubmitHandler().Handle(new SubmitCustomerContactCommand
        {
            Name = "Nguyễn Văn A",
            Email = "not-an-email",
            Message = ""
        }, CancellationToken.None));

        _notificationOpsMock.Verify(n => n.AddAsync(It.IsAny<Notification>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName = "UTC_CC03 (N) - Admin phản hồi liên hệ -> Gửi email thật tới khách vãng lai, lưu lịch sử và cập nhật trạng thái")]
    public async Task UTC_CC03_ReplyContact_LiveEmail_SendsEmailAndMarksReplied()
    {
        _configMock.Setup(c => c["EmailSettings:BrevoApiKey"]).Returns("xkeysib-live-key");

        var contactId = Guid.NewGuid();
        var payload = new CustomerContactCodec.ContactPayload
        {
            Name = "Khách Vãng Lai",
            Email = "visitor@example.com",
            Phone = "0912345678",
            SubjectCode = "hoc-boi",
            SubjectLabel = "Đăng ký lớp học bơi",
            Message = "Lớp cho bé 7 tuổi học mấy giờ?"
        };
        var notification = new Notification
        {
            Id = contactId,
            UserId = Guid.NewGuid(),
            Title = "[Liên hệ] Đăng ký lớp học bơi - Khách Vãng Lai",
            Content = CustomerContactCodec.Serialize(payload),
            Type = CustomerContactCodec.PendingType,
            IsRead = false,
            CreatedAt = DateTime.UtcNow.AddHours(-1)
        };

        _notificationOpsMock.Setup(n => n.GetByIdAsync(contactId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(notification);

        var result = await CreateReplyHandler().Handle(new ReplyCustomerContactCommand
        {
            NotificationId = contactId,
            ReplyMessage = "Bể mở lớp thiếu nhi vào 16:30 thứ 2-4-6 bạn nhé.",
            RepliedByName = "admin01"
        }, CancellationToken.None);

        Assert.True(result.Success);
        Assert.NotNull(result.Contact);
        Assert.True(result.Contact!.IsReplied);
        Assert.Equal("Bể mở lớp thiếu nhi vào 16:30 thứ 2-4-6 bạn nhé.", result.Contact.ReplyMessage);
        Assert.Equal("admin01", result.Contact.RepliedBy);
        Assert.Equal(CustomerContactCodec.RepliedType, notification.Type);
        Assert.True(notification.IsRead);

        _emailServiceMock.Verify(e => e.SendAsync(
            "visitor@example.com",
            It.Is<string>(s => s.Contains("Phản hồi liên hệ")),
            It.Is<string>(html => html.Contains("16:30") && html.Contains("Khách Vãng Lai")),
            It.IsAny<CancellationToken>()), Times.Once);
        _historyStoreMock.Verify(h => h.AddLogAsync(It.Is<EmailHistoryItem>(item =>
            item.Recipient == "visitor@example.com" &&
            item.TemplateType == "contact_reply" &&
            item.Status == "Thành công")), Times.Once);
        _notificationOpsMock.Verify(n => n.UpdateAsync(notification, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "UTC_CC04 (A) - Lỗi gửi email khi phản hồi -> Giữ nguyên trạng thái chờ phản hồi và trả Success = false")]
    public async Task UTC_CC04_ReplyContact_SmtpFailure_KeepsPendingAndReturnsFailure()
    {
        _configMock.Setup(c => c["EmailSettings:BrevoApiKey"]).Returns("xkeysib-live-key");

        var contactId = Guid.NewGuid();
        var notification = new Notification
        {
            Id = contactId,
            UserId = Guid.NewGuid(),
            Type = CustomerContactCodec.PendingType,
            Content = CustomerContactCodec.Serialize(new CustomerContactCodec.ContactPayload
            {
                Name = "Khách B",
                Email = "b@example.com",
                SubjectLabel = "Chủ đề khác",
                Message = "Test"
            })
        };

        _notificationOpsMock.Setup(n => n.GetByIdAsync(contactId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(notification);
        _emailServiceMock.Setup(e => e.SendAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("SMTP timeout"));

        var result = await CreateReplyHandler().Handle(new ReplyCustomerContactCommand
        {
            NotificationId = contactId,
            ReplyMessage = "Xin chào"
        }, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal("Thất bại", result.EmailStatus);
        Assert.Equal(CustomerContactCodec.PendingType, notification.Type);
        _notificationOpsMock.Verify(n => n.UpdateAsync(It.IsAny<Notification>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName = "UTC_CC05 (E) - Phản hồi ID không tồn tại hoặc không phải bản ghi liên hệ -> Ném KeyNotFoundException")]
    public async Task UTC_CC05_ReplyContact_MissingOrWrongType_ThrowsKeyNotFound()
    {
        var nonContactId = Guid.NewGuid();
        _notificationOpsMock.Setup(n => n.GetByIdAsync(nonContactId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Notification { Id = nonContactId, Type = "WATER_QUALITY_ALERT", Content = "Alert" });

        await Assert.ThrowsAsync<KeyNotFoundException>(() => CreateReplyHandler().Handle(new ReplyCustomerContactCommand
        {
            NotificationId = nonContactId,
            ReplyMessage = "Trả lời"
        }, CancellationToken.None));
    }

    [Fact(DisplayName = "UTC_CC06 (N) - FormatDisplayContent định dạng JSON liên hệ thành văn bản tiếng Việt rõ ràng")]
    public void UTC_CC06_FormatDisplayContent_FormatsReadableSummary()
    {
        var json = CustomerContactCodec.Serialize(new CustomerContactCodec.ContactPayload
        {
            Name = "Trần B",
            Email = "b@pool.vn",
            Phone = "0988777666",
            SubjectLabel = "Góp ý chất lượng dịch vụ",
            Message = "Nước rất sạch",
            ReplyMessage = "Cảm ơn bạn",
            RepliedBy = "admin"
        });

        var formatted = CustomerContactCodec.FormatDisplayContent(json);

        Assert.Contains("Trần B", formatted);
        Assert.Contains("b@pool.vn", formatted);
        Assert.Contains("Nước rất sạch", formatted);
        Assert.Contains("Phản hồi (admin): Cảm ơn bạn", formatted);
        Assert.DoesNotContain("{", formatted);
    }

    [Fact(DisplayName = "UTC_CC07 (A) - SĐT không đúng định dạng VN, họ tên chứa số hoặc tin nhắn quá ngắn -> Ném ValidationException")]
    public async Task UTC_CC07_SubmitContact_InvalidPhoneOrShortFields_ThrowsValidationException()
    {
        await Assert.ThrowsAsync<ValidationException>(() => CreateSubmitHandler().Handle(new SubmitCustomerContactCommand
        {
            Name = "Nguyễn Văn A",
            Email = "guest@gmail.com",
            Phone = "0123456789",
            Message = "Cho tôi hỏi giờ mở cửa cuối tuần?"
        }, CancellationToken.None));

        await Assert.ThrowsAsync<ValidationException>(() => CreateSubmitHandler().Handle(new SubmitCustomerContactCommand
        {
            Name = "123456",
            Email = "guest@gmail.com",
            Message = "Cho tôi hỏi giờ mở cửa cuối tuần?"
        }, CancellationToken.None));

        await Assert.ThrowsAsync<ValidationException>(() => CreateSubmitHandler().Handle(new SubmitCustomerContactCommand
        {
            Name = "Nguyễn Văn A",
            Email = "guest@gmail.com",
            Message = "Ngắn"
        }, CancellationToken.None));
    }

    [Fact(DisplayName = "UTC_CC08 (N) - SĐT có khoảng trắng hợp lệ (0901 234 567) hoặc bỏ trống -> Chuẩn hóa và lưu thành công")]
    public async Task UTC_CC08_SubmitContact_OptionalOrSpacedPhone_NormalizesAndSaves()
    {
        var adminUser = new User
        {
            Id = Guid.NewGuid(),
            Username = "admin",
            Email = "admin@smartpool.vn",
            Status = "Active",
            Role = new Role { Name = "ADMIN" }
        };
        _userOpsMock.Setup(u => u.GetUsersByRoleAsync("ADMIN", It.IsAny<CancellationToken>()))
            .ReturnsAsync([adminUser]);

        Notification? saved = null;
        _notificationOpsMock.Setup(n => n.AddAsync(It.IsAny<Notification>(), It.IsAny<CancellationToken>()))
            .Callback<Notification, CancellationToken>((n, _) => saved = n)
            .Returns(Task.CompletedTask);

        await CreateSubmitHandler().Handle(new SubmitCustomerContactCommand
        {
            Name = "Hà Tuấn Phong",
            Email = "guest@gmail.com",
            Phone = "0901 234 567",
            Subject = "dat-ve",
            Message = "Cho tôi hỏi giá vé tháng người lớn?"
        }, CancellationToken.None);

        Assert.NotNull(saved);
        Assert.Equal("0901234567", CustomerContactCodec.ToDto(saved!).Phone);
    }
}
