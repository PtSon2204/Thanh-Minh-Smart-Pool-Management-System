using System.Text.RegularExpressions;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using SmartPool.Application.Features.Notifications.Services;
using SmartPool.Application.Interfaces.Repositories;
using SmartPool.Application.Interfaces.Services;
using SmartPool.Domain.Entities;

namespace SmartPool.Application.Features.Notifications.Commands.SubmitCustomerContact;

/// <summary>
/// Persists public customer contact inquiries as Notification entries assigned to an active Admin
/// without requiring any additional database table, and notifies active Admins via SignalR.
/// </summary>
public sealed class SubmitCustomerContactHandler : IRequestHandler<SubmitCustomerContactCommand, SubmitCustomerContactResult>
{
    private readonly INotificationOperations _notificationOps;
    private readonly IUserOperations _userOps;
    private readonly INotificationService _notificationService;
    private readonly IValidator<SubmitCustomerContactCommand> _validator;
    private readonly ILogger<SubmitCustomerContactHandler> _logger;

    public SubmitCustomerContactHandler(
        INotificationOperations notificationOps,
        IUserOperations userOps,
        INotificationService notificationService,
        IValidator<SubmitCustomerContactCommand> validator,
        ILogger<SubmitCustomerContactHandler> logger)
    {
        _notificationOps = notificationOps;
        _userOps = userOps;
        _notificationService = notificationService;
        _validator = validator;
        _logger = logger;
    }

    public async Task<SubmitCustomerContactResult> Handle(SubmitCustomerContactCommand request, CancellationToken cancellationToken)
    {
        await _validator.ValidateAndThrowAsync(request, cancellationToken);

        var admins = (await _userOps.GetUsersByRoleAsync("ADMIN", cancellationToken))
            .Where(u => u.IsDeleted != true && !string.Equals(u.Status, "Inactive", StringComparison.OrdinalIgnoreCase))
            .ToList();

        var ownerUser = admins.FirstOrDefault()
            ?? (await _userOps.GetAllUsersAsync(cancellationToken))
                .FirstOrDefault(u => u.IsDeleted != true && !string.Equals(u.Status, "Inactive", StringComparison.OrdinalIgnoreCase));

        if (ownerUser == null)
        {
            throw new InvalidOperationException("Chưa có tài khoản quản trị viên hoạt động để tiếp nhận liên hệ.");
        }

        var nowUtc = DateTime.UtcNow;
        var cleanName = request.Name.Trim();
        var cleanEmail = request.Email.Trim();
        var cleanPhone = string.IsNullOrWhiteSpace(request.Phone)
            ? string.Empty
            : Regex.Replace(request.Phone.Trim(), @"\s+", "");
        var subjectCode = request.Subject?.Trim() ?? string.Empty;
        var subjectLabel = CustomerContactCodec.ResolveSubjectLabel(subjectCode);
        var cleanMessage = request.Message.Trim();

        var payload = new CustomerContactCodec.ContactPayload
        {
            Name = cleanName,
            Email = cleanEmail,
            Phone = cleanPhone,
            SubjectCode = subjectCode,
            SubjectLabel = subjectLabel,
            Message = cleanMessage
        };

        var notification = new Notification
        {
            Id = Guid.NewGuid(),
            UserId = ownerUser.Id,
            Title = CustomerContactCodec.BuildNotificationTitle(subjectLabel, cleanName),
            Content = CustomerContactCodec.Serialize(payload),
            Type = CustomerContactCodec.PendingType,
            IsRead = false,
            CreatedAt = nowUtc
        };

        await _notificationOps.AddAsync(notification, cancellationToken);

        await PushAdminRealtimeNotificationsAsync(admins, ownerUser, notification, payload, cancellationToken);

        return new SubmitCustomerContactResult(
            notification.Id,
            "Đã gửi tin nhắn liên hệ thành công! Ban quản lý sẽ phản hồi qua email trong thời gian sớm nhất.",
            nowUtc);
    }

    private async Task PushAdminRealtimeNotificationsAsync(
        List<User> admins,
        User fallbackOwner,
        Notification notification,
        CustomerContactCodec.ContactPayload payload,
        CancellationToken cancellationToken)
    {
        var recipients = admins.Count > 0 ? admins : [fallbackOwner];
        var formattedContent = CustomerContactCodec.FormatDisplayContent(notification.Content);
        var rtPayload = new
        {
            id = notification.Id,
            title = notification.Title,
            content = formattedContent,
            type = notification.Type,
            isRead = false,
            createdAt = notification.CreatedAt,
            contact = new
            {
                id = notification.Id,
                name = payload.Name,
                email = payload.Email,
                phone = payload.Phone,
                subjectLabel = payload.SubjectLabel,
                message = payload.Message,
                isReplied = false,
                createdAt = notification.CreatedAt
            }
        };

        foreach (var admin in recipients)
        {
            try
            {
                await _notificationService.SendToUserAsync(
                    admin.Id.ToString(),
                    "ReceiveNotification",
                    rtPayload,
                    cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Không thể đẩy thông báo SignalR liên hệ khách hàng tới Admin {AdminId}", admin.Id);
            }
        }
    }
}
