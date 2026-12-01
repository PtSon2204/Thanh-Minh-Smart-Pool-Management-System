using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Moq;
using SmartPool.Application.Features.AccessControlPool.Commands.TogglePoolMaintenance;
using SmartPool.Application.Features.Notifications.Models;
using SmartPool.Application.Interfaces.Repositories;
using SmartPool.Application.Interfaces.Services;
using SmartPool.Domain.Entities;

namespace SmartPool.UnitTests.Features.AccessControl;

public sealed class TogglePoolMaintenanceHandlerTests
{
    private readonly Mock<IPoolOperationalConfigOperations> _configOps = new();
    private readonly Mock<IUserOperations> _userOps = new();
    private readonly Mock<IEmailService> _emailService = new();
    private readonly Mock<IEmailHistoryStore> _historyStore = new();
    private readonly Mock<IConfiguration> _config = new();
    private readonly Mock<INotificationService> _notificationService = new();
    private readonly Mock<ILogger<TogglePoolMaintenanceHandler>> _logger = new();

    private TogglePoolMaintenanceHandler CreateHandler()
        => new(
            _configOps.Object,
            _userOps.Object,
            _emailService.Object,
            _historyStore.Object,
            _config.Object,
            _notificationService.Object,
            _logger.Object);

    [Fact]
    public async Task GivenOperatingPool_WhenClosingForMaintenance_ThenLocksPoolBroadcastsSignalRAndEmailsActiveCustomers()
    {
        var operationalConfig = new PoolOperationalConfig
        {
            Id = Guid.Parse("00000000-0000-0000-0000-000000000001"),
            OperationalStatus = "Operating",
            IsAutoSuspended = false
        };
        _configOps.Setup(x => x.GetOrCreateForUpdateAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(operationalConfig);

        _config.Setup(c => c["EmailSettings:BrevoApiKey"]).Returns("live-api-key");

        var users = new List<User>
        {
            new()
            {
                Id = Guid.NewGuid(),
                Email = "khach1@example.com",
                Username = "khach1",
                Status = "ACTIVE",
                IsDeleted = false,
                Role = new Role { Name = "CUSTOMER" },
                UserProfile = new UserProfile { FullName = "Nguyễn Văn A" }
            },
            new()
            {
                Id = Guid.NewGuid(),
                Email = "KHACH1@EXAMPLE.COM",
                Username = "khach1_dup",
                Status = "ACTIVE",
                IsDeleted = false,
                Role = new Role { Name = "CUSTOMER" }
            },
            new()
            {
                Id = Guid.NewGuid(),
                Email = "khach2@example.com",
                Username = "khach2",
                Status = null,
                IsDeleted = false,
                Role = new Role { Name = "CUSTOMER" }
            },
            new()
            {
                Id = Guid.NewGuid(),
                Email = "locked@example.com",
                Status = "LOCKED",
                IsDeleted = false,
                Role = new Role { Name = "CUSTOMER" }
            },
            new()
            {
                Id = Guid.NewGuid(),
                Email = "deleted@example.com",
                Status = "ACTIVE",
                IsDeleted = true,
                Role = new Role { Name = "CUSTOMER" }
            },
            new()
            {
                Id = Guid.NewGuid(),
                Email = "lifeguard@example.com",
                Username = "cuuho1",
                Status = "ACTIVE",
                IsDeleted = false,
                Role = new Role { Name = "LIFEGUARD" },
                UserProfile = new UserProfile { FullName = "Trần B" }
            },
            new()
            {
                Id = Guid.NewGuid(),
                Email = "admin@example.com",
                Status = "ACTIVE",
                IsDeleted = false,
                Role = new Role { Name = "ADMIN" }
            },
            new()
            {
                Id = Guid.NewGuid(),
                Email = "   ",
                Status = "ACTIVE",
                IsDeleted = false,
                Role = new Role { Name = "CUSTOMER" }
            }
        };
        _userOps.Setup(x => x.GetAllUsersAsync(It.IsAny<CancellationToken>())).ReturnsAsync(users);

        var response = await CreateHandler().Handle(
            new TogglePoolMaintenanceCommand("Maintenance", "pH < 6.8 nguy hiểm", "Admin Test"),
            CancellationToken.None);

        Assert.Equal("Maintenance", response.Config.OperationalStatus);
        Assert.Equal("pH < 6.8 nguy hiểm", response.Config.StatusReason);
        Assert.True(response.Config.IsAutoSuspended);
        Assert.Equal("Admin Test", response.Config.UpdatedBy);
        Assert.True(response.AutoEmailTriggered);
        Assert.Equal(4, response.RecipientCount);

        _configOps.Verify(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
        _notificationService.Verify(x => x.SendToAllAsync("PoolStatusUpdated", It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Once);
        _notificationService.Verify(x => x.SendToAllAsync("WaterQualityUpdated", It.IsAny<object>(), It.IsAny<CancellationToken>()), Times.Once);

        _emailService.Verify(s => s.SendAsync(
            "khach1@example.com",
            "[Bể bơi Thành Minh] Thông báo tạm đóng cửa bể bơi",
            It.Is<string>(html => html.Contains("Nguyễn Văn A") && html.Contains("pH &lt; 6.8 nguy hiểm")),
            It.IsAny<CancellationToken>()), Times.Once);

        _emailService.Verify(s => s.SendAsync(
            "khach2@example.com",
            "[Bể bơi Thành Minh] Thông báo tạm đóng cửa bể bơi",
            It.Is<string>(html => html.Contains("khach2")),
            It.IsAny<CancellationToken>()), Times.Once);

        _emailService.Verify(s => s.SendAsync(
            "lifeguard@example.com",
            "[Bể bơi Thành Minh] Thông báo tạm đóng cửa bể bơi",
            It.Is<string>(html => html.Contains("Trần B")),
            It.IsAny<CancellationToken>()), Times.Once);

        _emailService.Verify(s => s.SendAsync(
            "admin@example.com",
            "[Bể bơi Thành Minh] Thông báo tạm đóng cửa bể bơi",
            It.IsAny<string>(),
            It.IsAny<CancellationToken>()), Times.Once);

        _emailService.Verify(s => s.SendAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Exactly(4));
        _historyStore.Verify(h => h.AddLogAsync(It.Is<EmailHistoryItem>(item => item.Status == "Thành công")), Times.Exactly(4));
    }

    [Fact]
    public async Task GivenAlreadyClosedPool_WhenUpdatingReason_ThenDoesNotSendDuplicateClosureEmails()
    {
        var operationalConfig = new PoolOperationalConfig
        {
            OperationalStatus = "Maintenance",
            StatusReason = "Lý do cũ",
            IsAutoSuspended = true
        };
        _configOps.Setup(x => x.GetOrCreateForUpdateAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(operationalConfig);

        var response = await CreateHandler().Handle(
            new TogglePoolMaintenanceCommand("Maintenance", "Lý do mới", "Admin"),
            CancellationToken.None);

        Assert.Equal("Maintenance", response.Config.OperationalStatus);
        Assert.Equal("Lý do mới", response.Config.StatusReason);
        Assert.False(response.AutoEmailTriggered);
        Assert.Equal(0, response.RecipientCount);

        _userOps.Verify(x => x.GetAllUsersAsync(It.IsAny<CancellationToken>()), Times.Never);
        _emailService.Verify(s => s.SendAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GivenClosedPool_WhenReopening_ThenClearsReasonAndDoesNotSendClosureEmails()
    {
        var operationalConfig = new PoolOperationalConfig
        {
            OperationalStatus = "Maintenance",
            StatusReason = "Đang bảo trì",
            IsAutoSuspended = true
        };
        _configOps.Setup(x => x.GetOrCreateForUpdateAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(operationalConfig);

        var response = await CreateHandler().Handle(
            new TogglePoolMaintenanceCommand("Operating", null, "Admin"),
            CancellationToken.None);

        Assert.Equal("Operating", response.Config.OperationalStatus);
        Assert.Null(response.Config.StatusReason);
        Assert.False(response.Config.IsAutoSuspended);
        Assert.False(response.AutoEmailTriggered);
        Assert.Equal(0, response.RecipientCount);

        _emailService.Verify(s => s.SendAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GivenOneCustomerEmailFails_WhenClosingPool_ThenContinuesSendingRemainingCustomersAndRecordsFailure()
    {
        var operationalConfig = new PoolOperationalConfig { OperationalStatus = "Operating" };
        _configOps.Setup(x => x.GetOrCreateForUpdateAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(operationalConfig);

        _config.Setup(c => c["EmailSettings:BrevoApiKey"]).Returns("live-api-key");

        var users = new List<User>
        {
            new() { Id = Guid.NewGuid(), Email = "fail@example.com", Role = new Role { Name = "CUSTOMER" } },
            new() { Id = Guid.NewGuid(), Email = "ok@example.com", Role = new Role { Name = "CUSTOMER" } }
        };
        _userOps.Setup(x => x.GetAllUsersAsync(It.IsAny<CancellationToken>())).ReturnsAsync(users);

        _emailService.Setup(s => s.SendAsync("fail@example.com", It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("SMTP rejected"));

        var response = await CreateHandler().Handle(
            new TogglePoolMaintenanceCommand("Maintenance", "Bảo trì khẩn cấp", "Admin"),
            CancellationToken.None);

        Assert.True(response.AutoEmailTriggered);
        Assert.Equal(2, response.RecipientCount);
        _historyStore.Verify(h => h.AddLogAsync(It.Is<EmailHistoryItem>(i => i.Recipient == "fail@example.com" && i.Status == "Thất bại")), Times.Once);
        _historyStore.Verify(h => h.AddLogAsync(It.Is<EmailHistoryItem>(i => i.Recipient == "ok@example.com" && i.Status == "Thành công")), Times.Once);
    }

    [Fact]
    public async Task GivenDevModeWithoutProvider_WhenClosingPool_ThenLogsSimulatedHistoryWithoutCallingEmailService()
    {
        var operationalConfig = new PoolOperationalConfig { OperationalStatus = "Operating" };
        _configOps.Setup(x => x.GetOrCreateForUpdateAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(operationalConfig);
        _config.Setup(c => c["EmailSettings:Username"]).Returns("placeholder@example.com");

        var users = new List<User>
        {
            new() { Id = Guid.NewGuid(), Email = "cust@example.com", Role = new Role { Name = "CUSTOMER" } }
        };
        _userOps.Setup(x => x.GetAllUsersAsync(It.IsAny<CancellationToken>())).ReturnsAsync(users);

        var response = await CreateHandler().Handle(
            new TogglePoolMaintenanceCommand("Maintenance", null, "Admin"),
            CancellationToken.None);

        Assert.True(response.AutoEmailTriggered);
        Assert.Equal(1, response.RecipientCount);
        _emailService.Verify(s => s.SendAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _historyStore.Verify(h => h.AddLogAsync(It.Is<EmailHistoryItem>(i => i.Status == "Thành công (Dev Mode)")), Times.Once);
    }
}
