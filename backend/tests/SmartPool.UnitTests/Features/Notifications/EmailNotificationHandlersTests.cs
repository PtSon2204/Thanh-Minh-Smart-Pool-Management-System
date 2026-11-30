using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using SmartPool.Application.Features.Notifications.Commands.SendEmailNotification;
using SmartPool.Application.Features.Notifications.Models;
using SmartPool.Application.Features.Notifications.Queries.GetEmailHistory;
using SmartPool.Application.Features.Notifications.Queries.PreviewEmail;
using SmartPool.Application.Features.Notifications.Services;
using SmartPool.Application.Interfaces.Repositories;
using SmartPool.Application.Interfaces.Services;
using SmartPool.Domain.Entities;
using Xunit;

namespace SmartPool.UnitTests.Features.Notifications;

public sealed class EmailNotificationHandlersTests
{
    private readonly Mock<IEmailService> _emailServiceMock = new();
    private readonly Mock<IEmailHistoryStore> _historyStoreMock = new();
    private readonly Mock<IUserOperations> _userOpsMock = new();
    private readonly Mock<IConfiguration> _configMock = new();
    private readonly Mock<ILogger<SendEmailNotificationHandler>> _loggerMock = new();

    private SendEmailNotificationHandler CreateSendHandler()
    {
        return new SendEmailNotificationHandler(
            _emailServiceMock.Object,
            _historyStoreMock.Object,
            _userOpsMock.Object,
            _configMock.Object,
            _loggerMock.Object);
    }

    [Theory(DisplayName = "UTC_EM01 (A) - Gửi đơn lẻ (single) nhưng ToEmail rỗng hoặc khoảng trắng -> Trả về Success = false")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task UTC_EM01_SingleAudience_EmptyEmail_ReturnsFailure(string? emptyEmail)
    {
        var result = await CreateSendHandler().Handle(new SendEmailNotificationCommand
        {
            TargetAudience = "single",
            ToEmail = emptyEmail,
            Subject = "Xác nhận vé"
        }, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("không được để trống", result.Message);
        _emailServiceMock.Verify(s => s.SendAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName = "UTC_EM02 (A) - Gửi đơn lẻ nhưng email chưa đăng ký trong hệ thống -> Trả về Success = false")]
    public async Task UTC_EM02_SingleAudience_UnregisteredEmail_ReturnsFailure()
    {
        _userOpsMock
            .Setup(u => u.GetByEmailAsync("unknown@example.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync((User?)null);

        var result = await CreateSendHandler().Handle(new SendEmailNotificationCommand
        {
            TargetAudience = "single",
            ToEmail = "  unknown@example.com  ",
            Subject = "Xác nhận vé"
        }, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("không tồn tại trong hệ thống", result.Message);
        _historyStoreMock.Verify(h => h.AddLogAsync(It.IsAny<EmailHistoryItem>()), Times.Never);
    }

    [Fact(DisplayName = "UTC_EM03 (N) - Gửi đơn lẻ ở chế độ Dev Mode (chưa cấu hình SMTP/Brevo) -> Ghi log Thành công (Dev Mode)")]
    public async Task UTC_EM03_SingleAudience_DevMode_SimulatesAndLogsHistory()
    {
        _configMock.Setup(c => c["EmailSettings:BrevoApiKey"]).Returns((string?)null);
        _configMock.Setup(c => c["EmailSettings:Username"]).Returns("placeholder@example.com");

        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = "khachhang@example.com",
            Username = "nguyenvana",
            UserProfile = new UserProfile { FullName = "Nguyễn Văn A" }
        };
        _userOpsMock
            .Setup(u => u.GetByEmailAsync("khachhang@example.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        var result = await CreateSendHandler().Handle(new SendEmailNotificationCommand
        {
            TargetAudience = "single",
            ToEmail = "khachhang@example.com",
            Subject = "Xác nhận đặt vé",
            TemplateType = "ticket_confirmation"
        }, CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal("khachhang@example.com", result.Recipient);
        Assert.Equal(1, result.TotalRecipients);
        Assert.Contains("Nguyễn Văn A", result.HtmlBody);

        _emailServiceMock.Verify(s => s.SendAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _historyStoreMock.Verify(h => h.AddLogAsync(It.Is<EmailHistoryItem>(item =>
            item.Recipient == "khachhang@example.com" &&
            item.RecipientName == "Nguyễn Văn A" &&
            item.Status == "Thành công (Dev Mode)")), Times.Once);
    }

    [Fact(DisplayName = "UTC_EM04 (N) - Gửi đơn lẻ khi có cấu hình Brevo/SMTP -> Gọi IEmailService.SendAsync và lưu trạng thái Thành công")]
    public async Task UTC_EM04_SingleAudience_LiveProvider_CallsEmailServiceAndLogsSuccess()
    {
        _configMock.Setup(c => c["EmailSettings:BrevoApiKey"]).Returns("xkeysib-real-key");

        var user = new User { Id = Guid.NewGuid(), Email = "vip@example.com", Username = "vipmember" };
        _userOpsMock
            .Setup(u => u.GetByEmailAsync("vip@example.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        var result = await CreateSendHandler().Handle(new SendEmailNotificationCommand
        {
            TargetAudience = "single",
            ToEmail = "vip@example.com",
            RecipientName = "Trần Thị B",
            Subject = "Nhắc gia hạn vé tháng",
            TemplateType = "ticket_reminder"
        }, CancellationToken.None);

        Assert.True(result.Success);
        _emailServiceMock.Verify(s => s.SendAsync(
            "vip@example.com",
            "Nhắc gia hạn vé tháng",
            It.Is<string>(html => html.Contains("Trần Thị B")),
            It.IsAny<CancellationToken>()), Times.Once);

        _historyStoreMock.Verify(h => h.AddLogAsync(It.Is<EmailHistoryItem>(item =>
            item.Recipient == "vip@example.com" &&
            item.Status == "Thành công" &&
            item.ErrorMessage == null)), Times.Once);
    }

    [Fact(DisplayName = "UTC_EM05 (E) - IEmailService ném ngoại lệ khi gửi -> Ghi lịch sử Thất bại kèm ErrorMessage và trả về Success = false")]
    public async Task UTC_EM05_SingleAudience_WhenSmtpThrows_LogsFailureAndReturnsFalse()
    {
        _configMock.Setup(c => c["EmailSettings:Username"]).Returns("mailer@thanhminhpool.vn");

        var user = new User { Id = Guid.NewGuid(), Email = "fail@example.com", Username = "failuser" };
        _userOpsMock
            .Setup(u => u.GetByEmailAsync("fail@example.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        _emailServiceMock
            .Setup(s => s.SendAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("SMTP connection timed out"));

        var result = await CreateSendHandler().Handle(new SendEmailNotificationCommand
        {
            TargetAudience = "single",
            ToEmail = "fail@example.com",
            Subject = "Thông báo bảo trì",
            TemplateType = "announcement"
        }, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal("Gửi email thất bại.", result.Message);
        _historyStoreMock.Verify(h => h.AddLogAsync(It.Is<EmailHistoryItem>(item =>
            item.Recipient == "fail@example.com" &&
            item.Status == "Thất bại" &&
            item.ErrorMessage == "SMTP connection timed out")), Times.Once);
    }

    [Fact(DisplayName = "UTC_EM06 (N) - Gửi theo nhóm customers -> Chỉ lọc role CUSTOMER và loại bỏ email trùng lặp")]
    public async Task UTC_EM06_CustomersAudience_FiltersCustomersAndDeduplicatesEmails()
    {
        _configMock.Setup(c => c["EmailSettings:BrevoApiKey"]).Returns("live-key");

        var users = new List<User>
        {
            new() { Id = Guid.NewGuid(), Email = "c1@example.com", Username = "c1", Role = new Role { Name = "CUSTOMER" } },
            new() { Id = Guid.NewGuid(), Email = "C1@EXAMPLE.COM", Username = "c1_dup", Role = new Role { Name = "CUSTOMER" } },
            new() { Id = Guid.NewGuid(), Email = "c2@example.com", Username = "c2", Role = new Role { Name = "CUSTOMER" } },
            new() { Id = Guid.NewGuid(), Email = "staff@example.com", Username = "s1", Role = new Role { Name = "LIFEGUARD" } },
            new() { Id = Guid.NewGuid(), Email = null, Username = "no_email", Role = new Role { Name = "CUSTOMER" } }
        };

        _userOpsMock.Setup(u => u.GetAllUsersAsync(It.IsAny<CancellationToken>())).ReturnsAsync(users);

        var result = await CreateSendHandler().Handle(new SendEmailNotificationCommand
        {
            TargetAudience = "customers",
            Subject = "", // kiểm tra fallback tiêu đề mặc định
            TemplateType = "event_promo",
            Content = "Ưu đãi mùa hè giảm 20%"
        }, CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(2, result.TotalRecipients);
        Assert.Equal("Toàn bộ Khách hàng", result.Recipient);
        Assert.Equal("[Bể bơi Thanh Minh] Thông báo từ hệ thống", result.Subject);
        _emailServiceMock.Verify(s => s.SendAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact(DisplayName = "UTC_EM07 (N) - Gửi theo nhóm staff -> Chỉ lọc nhân viên nội bộ (Role != CUSTOMER)")]
    public async Task UTC_EM07_StaffAudience_FiltersNonCustomerRolesOnly()
    {
        _configMock.Setup(c => c["EmailSettings:BrevoApiKey"]).Returns("live-key");

        var users = new List<User>
        {
            new() { Id = Guid.NewGuid(), Email = "cust@example.com", Role = new Role { Name = "CUSTOMER" } },
            new() { Id = Guid.NewGuid(), Email = "lifeguard@example.com", Role = new Role { Name = "LIFEGUARD" } },
            new() { Id = Guid.NewGuid(), Email = "admin@example.com", Role = new Role { Name = "ADMIN" } }
        };
        _userOpsMock.Setup(u => u.GetAllUsersAsync(It.IsAny<CancellationToken>())).ReturnsAsync(users);

        var result = await CreateSendHandler().Handle(new SendEmailNotificationCommand
        {
            TargetAudience = "staff",
            Subject = "Họp giao ban đầu tuần",
            TemplateType = "announcement"
        }, CancellationToken.None);

        Assert.True(result.Success);
        Assert.Equal(2, result.TotalRecipients);
        Assert.Equal("Toàn bộ Nhân viên", result.Recipient);
    }

    [Fact(DisplayName = "UTC_EM08 (A) - Gửi theo nhóm nhưng danh sách người nhận trống -> Trả về Success = false")]
    public async Task UTC_EM08_BulkAudience_NoMatchingRecipients_ReturnsFailure()
    {
        _userOpsMock.Setup(u => u.GetAllUsersAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new List<User>());

        var result = await CreateSendHandler().Handle(new SendEmailNotificationCommand
        {
            TargetAudience = "all",
            Subject = "Thông báo toàn hệ thống"
        }, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("Không tìm thấy người nhận", result.Message);
    }

    [Fact(DisplayName = "UTC_EM09 (N) - PreviewEmailHandler -> Tạo bản xem trước HTML với tên mặc định Nguyễn Văn A khi bỏ trống")]
    public async Task UTC_EM09_PreviewEmailHandler_UsesDefaultRecipientAndRendersHtml()
    {
        var handler = new PreviewEmailHandler();
        var html = await handler.Handle(new PreviewEmailQuery
        {
            TemplateType = "announcement",
            RecipientName = null,
            Subject = "Thông báo lịch mở cửa",
            Content = "Bể bơi mở cửa từ 05:30 hàng ngày."
        }, CancellationToken.None);

        Assert.Contains("<!DOCTYPE html>", html);
        Assert.Contains("Nguyễn Văn A", html);
        Assert.Contains("Bể bơi mở cửa từ 05:30 hàng ngày.", html);
    }

    [Fact(DisplayName = "UTC_EM10 (N) - GetEmailHistoryHandler -> Truy vấn lịch sử gửi email theo đúng giới hạn Limit")]
    public async Task UTC_EM10_GetEmailHistoryHandler_ReturnsHistoryWithRequestedLimit()
    {
        IReadOnlyList<EmailHistoryItem> items =
        [
            new EmailHistoryItem { Recipient = "a@test.com", Subject = "Test 1" },
            new EmailHistoryItem { Recipient = "b@test.com", Subject = "Test 2" }
        ];
        _historyStoreMock.Setup(s => s.GetHistoryAsync(25)).ReturnsAsync(items);

        var handler = new GetEmailHistoryHandler(_historyStoreMock.Object);
        var result = await handler.Handle(new GetEmailHistoryQuery(25), CancellationToken.None);

        Assert.Equal(2, result.Count);
        _historyStoreMock.Verify(s => s.GetHistoryAsync(25), Times.Once);
    }

    [Theory(DisplayName = "UTC_EM11 (N) - EmailTemplateBuilder.BuildHtml render đầy đủ cho tất cả loại template")]
    [InlineData("ticket_confirmation", "TM-123456")]
    [InlineData("ticket_reminder", "VBT-2026")]
    [InlineData("announcement", "Bảo trì hệ thống lọc")]
    [InlineData("event_promo", "Khuyến mãi hè")]
    [InlineData("custom", "Nội dung tùy chỉnh")]
    public void UTC_EM11_EmailTemplateBuilder_BuildHtml_SupportsAllTemplates(string templateType, string expectedMarker)
    {
        var meta = new Dictionary<string, string>
        {
            ["ticketCode"] = expectedMarker,
            ["announcementType"] = expectedMarker,
            ["promoTitle"] = expectedMarker
        };

        var html = EmailTemplateBuilder.BuildHtml(
            templateType,
            "Lê Minh Hoàng",
            "Tiêu đề kiểm thử",
            expectedMarker,
            meta);

        Assert.Contains("Lê Minh Hoàng", html);
        Assert.Contains("Tiêu đề kiểm thử", html);
        Assert.Contains(expectedMarker, html);
    }

    [Fact(DisplayName = "UTC_EM12 (N) - EmailTemplateBuilder.BuildOrderTicketConfirmationHtml hiển thị vé lượt, vé tháng, QR và giảm giá Voucher")]
    public void UTC_EM12_BuildOrderTicketConfirmationHtml_RendersTicketsDiscountAndQr()
    {
        var tickets = new List<TicketEmailItemDto>
        {
            new() { TicketCode = "654321", TicketTypeName = "Vé lượt người lớn", Category = "VE_LUOT", Details = "1 lượt bơi", UnitPrice = 50_000m },
            new() { TicketCode = "888999", TicketTypeName = "Vé tháng người lớn", Category = "VE_THANG", Details = "30 ngày", UnitPrice = 500_000m }
        };

        var html = EmailTemplateBuilder.BuildOrderTicketConfirmationHtml(
            recipientName: "Phạm Thu Hà",
            subject: "[Thanh Minh] Xác nhận đơn vé #ORD-99",
            orderRef: "ORD-99",
            totalAmount: 550_000m,
            discountAmount: 50_000m,
            finalAmount: 500_000m,
            paymentTimeUtc: new DateTime(2026, 11, 27, 1, 30, 0, DateTimeKind.Utc),
            tickets: tickets);

        Assert.Contains("Phạm Thu Hà", html);
        Assert.Contains("ORD-99", html);
        Assert.Contains("654321", html);
        Assert.Contains("888999", html);
        Assert.Contains("Vé lượt", html);
        Assert.Contains("Vé tháng", html);
        Assert.Contains("Giảm giá (Voucher):", html);
        Assert.Contains("08:30 - 27/11/2026", html); // UTC+7
    }
}
