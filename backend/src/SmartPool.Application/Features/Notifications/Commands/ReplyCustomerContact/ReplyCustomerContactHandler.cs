using FluentValidation;
using MediatR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SmartPool.Application.Features.Notifications.Models;
using SmartPool.Application.Features.Notifications.Services;
using SmartPool.Application.Interfaces.Repositories;
using SmartPool.Application.Interfaces.Services;

namespace SmartPool.Application.Features.Notifications.Commands.ReplyCustomerContact;

/// <summary>
/// Sends an HTML email reply to a customer's contact message and updates the underlying
/// Notification record with the reply text and CUSTOMER_CONTACT_REPLIED status.
/// </summary>
public sealed class ReplyCustomerContactHandler : IRequestHandler<ReplyCustomerContactCommand, ReplyCustomerContactResult>
{
    private readonly INotificationOperations _notificationOps;
    private readonly IEmailService _emailService;
    private readonly IEmailHistoryStore _historyStore;
    private readonly IConfiguration _config;
    private readonly IValidator<ReplyCustomerContactCommand> _validator;
    private readonly ILogger<ReplyCustomerContactHandler> _logger;

    public ReplyCustomerContactHandler(
        INotificationOperations notificationOps,
        IEmailService emailService,
        IEmailHistoryStore historyStore,
        IConfiguration config,
        IValidator<ReplyCustomerContactCommand> validator,
        ILogger<ReplyCustomerContactHandler> logger)
    {
        _notificationOps = notificationOps;
        _emailService = emailService;
        _historyStore = historyStore;
        _config = config;
        _validator = validator;
        _logger = logger;
    }

    public async Task<ReplyCustomerContactResult> Handle(ReplyCustomerContactCommand request, CancellationToken cancellationToken)
    {
        await _validator.ValidateAndThrowAsync(request, cancellationToken);

        var notification = await _notificationOps.GetByIdAsync(request.NotificationId, cancellationToken);
        if (notification == null || !CustomerContactCodec.IsCustomerContactType(notification.Type))
        {
            throw new KeyNotFoundException("Không tìm thấy tin nhắn liên hệ.");
        }

        var payload = CustomerContactCodec.TryDeserialize(notification.Content);
        if (payload == null || string.IsNullOrWhiteSpace(payload.Email))
        {
            return new ReplyCustomerContactResult
            {
                Success = false,
                Message = "Bản ghi liên hệ không có địa chỉ email khách hàng hợp lệ."
            };
        }

        var subject = string.IsNullOrWhiteSpace(request.Subject)
            ? $"[Thanh Minh Smart Pool] Phản hồi liên hệ: {payload.SubjectLabel}"
            : request.Subject.Trim();
        var cleanReply = request.ReplyMessage.Trim();
        var htmlBody = EmailTemplateBuilder.BuildContactReplyHtml(
            payload.Name,
            subject,
            payload.SubjectLabel,
            payload.Message,
            cleanReply);

        var nowUtc = DateTime.UtcNow;
        var isMock = EmailDeliveryConfig.IsMockMode(_config);
        var emailStatus = isMock ? "Thành công (Dev Mode)" : "Thành công";

        if (isMock)
        {
            _logger.LogInformation("[DEV-SIMULATED-CONTACT-REPLY] To: {To} | Subject: {Subject}", payload.Email, subject);
        }
        else
        {
            try
            {
                await _emailService.SendAsync(payload.Email, subject, htmlBody, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Lỗi gửi email phản hồi liên hệ tới {Email}", payload.Email);
                await _historyStore.AddLogAsync(new EmailHistoryItem
                {
                    Recipient = payload.Email,
                    RecipientName = payload.Name,
                    Subject = subject,
                    TemplateType = "contact_reply",
                    Status = "Thất bại",
                    ErrorMessage = ex.Message,
                    SentAt = nowUtc,
                    HtmlBody = htmlBody
                });

                return new ReplyCustomerContactResult
                {
                    Success = false,
                    EmailStatus = "Thất bại",
                    Message = $"Gửi email phản hồi thất bại: {ex.Message}"
                };
            }
        }

        await _historyStore.AddLogAsync(new EmailHistoryItem
        {
            Recipient = payload.Email,
            RecipientName = payload.Name,
            Subject = subject,
            TemplateType = "contact_reply",
            Status = emailStatus,
            SentAt = nowUtc,
            HtmlBody = htmlBody
        });

        payload.ReplyMessage = cleanReply;
        payload.RepliedAt = nowUtc;
        payload.RepliedBy = string.IsNullOrWhiteSpace(request.RepliedByName) ? "Ban quản lý" : request.RepliedByName.Trim();

        notification.Content = CustomerContactCodec.Serialize(payload);
        notification.Type = CustomerContactCodec.RepliedType;
        notification.IsRead = true;

        await _notificationOps.UpdateAsync(notification, cancellationToken);

        return new ReplyCustomerContactResult
        {
            Success = true,
            EmailStatus = emailStatus,
            HtmlBody = htmlBody,
            Message = isMock
                ? $"Đã ghi nhận phản hồi và gửi email tới {payload.Email} [Chế độ Dev]."
                : $"Đã gửi email phản hồi thành công tới {payload.Email}.",
            Contact = CustomerContactCodec.ToDto(notification)
        };
    }
}
