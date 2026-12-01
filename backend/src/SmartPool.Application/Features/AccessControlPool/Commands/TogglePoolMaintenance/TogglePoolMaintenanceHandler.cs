using System.Net;
using MediatR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SmartPool.Application.Features.AccessControlPool.Helpers;
using SmartPool.Application.Features.Notifications.Models;
using SmartPool.Application.Features.Notifications.Services;
using SmartPool.Application.Interfaces.Repositories;
using SmartPool.Application.Interfaces.Services;

namespace SmartPool.Application.Features.AccessControlPool.Commands.TogglePoolMaintenance;

public sealed class TogglePoolMaintenanceHandler : IRequestHandler<TogglePoolMaintenanceCommand, TogglePoolMaintenanceResponse>
{
    private const string AnnouncementSubject = "[Bể bơi Thành Minh] Thông báo tạm đóng cửa bể bơi";
    private const string AnnouncementType = "THÔNG BÁO TẠM ĐÓNG CỬA BỂ BƠI";

    private readonly IPoolOperationalConfigOperations _configOperations;
    private readonly IUserOperations _userOperations;
    private readonly IEmailService _emailService;
    private readonly IEmailHistoryStore _historyStore;
    private readonly IConfiguration _configuration;
    private readonly INotificationService _notificationService;
    private readonly ILogger<TogglePoolMaintenanceHandler> _logger;
    private readonly IServiceScopeFactory? _scopeFactory;

    public TogglePoolMaintenanceHandler(
        IPoolOperationalConfigOperations configOperations,
        IUserOperations userOperations,
        IEmailService emailService,
        IEmailHistoryStore historyStore,
        IConfiguration configuration,
        INotificationService notificationService,
        ILogger<TogglePoolMaintenanceHandler> logger,
        IServiceScopeFactory? scopeFactory = null)
    {
        _configOperations = configOperations;
        _userOperations = userOperations;
        _emailService = emailService;
        _historyStore = historyStore;
        _configuration = configuration;
        _notificationService = notificationService;
        _logger = logger;
        _scopeFactory = scopeFactory;
    }

    public async Task<TogglePoolMaintenanceResponse> Handle(
        TogglePoolMaintenanceCommand request,
        CancellationToken cancellationToken)
    {
        var config = await _configOperations.GetOrCreateForUpdateAsync(cancellationToken);
        var wasAlreadyMaintenance = PoolMaintenanceGuard.IsMaintenance(config.OperationalStatus);

        var targetStatus = PoolMaintenanceGuard.IsMaintenance(request.Status)
            ? PoolMaintenanceGuard.MaintenanceStatus
            : PoolMaintenanceGuard.OperatingStatus;

        config.OperationalStatus = targetStatus;
        config.StatusReason = targetStatus == PoolMaintenanceGuard.MaintenanceStatus
            ? PoolMaintenanceGuard.NormalizeReason(request.Reason)
            : null;
        config.IsAutoSuspended = targetStatus == PoolMaintenanceGuard.MaintenanceStatus;
        config.UpdatedAt = DateTime.UtcNow;
        config.UpdatedBy = string.IsNullOrWhiteSpace(request.UpdatedBy) ? "Admin" : request.UpdatedBy.Trim();

        await _configOperations.SaveChangesAsync(cancellationToken);
        await BroadcastPoolStatusAsync(config, cancellationToken);

        bool autoEmailTriggered = false;
        int recipientCount = 0;

        if (targetStatus == PoolMaintenanceGuard.MaintenanceStatus && !wasAlreadyMaintenance)
        {
            autoEmailTriggered = true;
            var recipients = await GetEligibleRecipientsAsync(cancellationToken);
            recipientCount = recipients.Count;

            if (recipients.Count > 0)
            {
                var closureReason = config.StatusReason!;
                if (_scopeFactory is not null)
                {
                    _ = Task.Run(() => DispatchMaintenanceEmailsInBackgroundAsync(_scopeFactory, recipients, closureReason));
                }
                else
                {
                    await SendMaintenanceEmailsAsync(
                        recipients,
                        closureReason,
                        _emailService,
                        _historyStore,
                        _configuration,
                        _logger,
                        cancellationToken);
                }
            }
        }

        var responseMessage = targetStatus == PoolMaintenanceGuard.MaintenanceStatus
            ? "Đã xác nhận tạm dừng hoạt động bể bơi để bảo trì."
            : "Đã mở lại hoạt động bình thường cho bể bơi.";

        return new TogglePoolMaintenanceResponse(
            responseMessage,
            config,
            autoEmailTriggered,
            recipientCount);
    }

    private async Task<List<(string Email, string Name)>> GetEligibleRecipientsAsync(CancellationToken cancellationToken)
    {
        var users = await _userOperations.GetAllUsersAsync(cancellationToken);
        return users
            .Where(u => u.IsDeleted != true
                && (string.IsNullOrWhiteSpace(u.Status) || u.Status.Equals("ACTIVE", StringComparison.OrdinalIgnoreCase))
                && !string.IsNullOrWhiteSpace(u.Email))
            .Select(u => (
                Email: u.Email!.Trim(),
                Name: string.IsNullOrWhiteSpace(u.UserProfile?.FullName)
                    ? (string.IsNullOrWhiteSpace(u.Username) ? "Quý khách" : u.Username.Trim())
                    : u.UserProfile.FullName.Trim()))
            .DistinctBy(x => x.Email, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private async Task BroadcastPoolStatusAsync(
        Domain.Entities.PoolOperationalConfig config,
        CancellationToken cancellationToken)
    {
        try
        {
            await _notificationService.SendToAllAsync("PoolStatusUpdated", new
            {
                operationalStatus = config.OperationalStatus,
                statusReason = config.StatusReason,
                isAutoSuspended = config.IsAutoSuspended,
                updatedAt = config.UpdatedAt,
                updatedBy = config.UpdatedBy
            }, cancellationToken);

            await _notificationService.SendToAllAsync("WaterQualityUpdated", new
            {
                source = "pool-maintenance",
                operationalStatus = config.OperationalStatus,
                statusReason = config.StatusReason
            }, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[TogglePoolMaintenanceHandler] Không thể phát SignalR cập nhật trạng thái bể bơi.");
        }
    }

    private static async Task DispatchMaintenanceEmailsInBackgroundAsync(
        IServiceScopeFactory scopeFactory,
        IReadOnlyList<(string Email, string Name)> recipients,
        string closureReason)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var emailService = scope.ServiceProvider.GetRequiredService<IEmailService>();
            var historyStore = scope.ServiceProvider.GetRequiredService<IEmailHistoryStore>();
            var configuration = scope.ServiceProvider.GetRequiredService<IConfiguration>();
            var logger = scope.ServiceProvider.GetRequiredService<ILogger<TogglePoolMaintenanceHandler>>();

            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            await SendMaintenanceEmailsAsync(
                recipients,
                closureReason,
                emailService,
                historyStore,
                configuration,
                logger,
                cts.Token);
        }
        catch (Exception ex)
        {
            // Keep background dispatch isolated from HTTP response lifecycle.
            Console.Error.WriteLine($"[TogglePoolMaintenanceHandler] Lỗi gửi email đóng cửa bể nền: {ex}");
        }
    }

    private static async Task SendMaintenanceEmailsAsync(
        IReadOnlyList<(string Email, string Name)> recipients,
        string closureReason,
        IEmailService emailService,
        IEmailHistoryStore historyStore,
        IConfiguration configuration,
        ILogger<TogglePoolMaintenanceHandler> logger,
        CancellationToken cancellationToken)
    {
        var brevoApiKey = configuration["EmailSettings:BrevoApiKey"];
        var smtpUser = configuration["EmailSettings:Username"];
        var sinkDir = configuration["EmailSettings:SinkDirectory"];
        var hasBrevo = !string.IsNullOrWhiteSpace(brevoApiKey);
        var hasSmtp = !string.IsNullOrWhiteSpace(smtpUser) && !smtpUser.Contains("placeholder", StringComparison.OrdinalIgnoreCase);
        var hasSink = !string.IsNullOrWhiteSpace(sinkDir);
        var isMock = !hasBrevo && !hasSmtp && !hasSink;

        var encodedReason = WebUtility.HtmlEncode(closureReason);
        var content =
            "Ban quản lý Bể bơi Thông minh Thanh Minh xin thông báo tới toàn bộ Quý khách hàng và Nhân viên: bể bơi hiện đang TẠM ĐÓNG CỬA để xử lý kỹ thuật và đảm bảo an toàn vận hành.\n\n" +
            $"Lý do: {encodedReason}\n\n" +
            "Trong thời gian tạm đóng cửa, hệ thống tạm ngưng đặt vé online, bán vé tại quầy và tiếp nhận khách vào bể. " +
            "Quyền lợi vé tháng hoặc vé nhiều lượt đang còn hiệu lực của Quý khách vẫn được bảo lưu nguyên vẹn; đội ngũ nhân viên/cứu hộ vui lòng phối hợp ngừng đón khách và xử lý theo quy định.\n\n" +
            "Chúng tôi sẽ cập nhật trạng thái ngay khi bể bơi hoàn tất xử lý và mở cửa trở lại. Xin cảm ơn!";

        var metadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["announcementType"] = AnnouncementType
        };

        foreach (var (toEmail, recipientName) in recipients)
        {
            var htmlBody = EmailTemplateBuilder.BuildHtml(
                "announcement",
                WebUtility.HtmlEncode(recipientName),
                AnnouncementSubject,
                content,
                metadata);

            var historyItem = new EmailHistoryItem
            {
                Recipient = toEmail,
                RecipientName = recipientName,
                Subject = AnnouncementSubject,
                TemplateType = "announcement",
                SentAt = DateTime.UtcNow,
                HtmlBody = htmlBody,
            };

            if (isMock)
            {
                logger.LogInformation(
                    "[DEV-SIMULATED-EMAIL] Pool Closure Notice -> To: {To} | Subject: {Subject}",
                    toEmail,
                    AnnouncementSubject);

                historyItem.Status = "Thành công (Dev Mode)";
                await historyStore.AddLogAsync(historyItem);
                continue;
            }

            try
            {
                await emailService.SendAsync(toEmail, AnnouncementSubject, htmlBody, cancellationToken);
                historyItem.Status = "Thành công";
                await historyStore.AddLogAsync(historyItem);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "[TogglePoolMaintenanceHandler] Lỗi gửi email thông báo đóng bể tới {To}: {Msg}", toEmail, ex.Message);
                historyItem.Status = "Thất bại";
                historyItem.ErrorMessage = ex.Message;
                await historyStore.AddLogAsync(historyItem);
            }
        }
    }
}
