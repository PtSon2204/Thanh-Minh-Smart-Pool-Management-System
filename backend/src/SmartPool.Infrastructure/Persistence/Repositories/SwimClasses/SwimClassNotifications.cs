using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SmartPool.Domain.Entities;
using System.Net;

namespace SmartPool.Infrastructure.Persistence.Repositories.SwimClasses;

public sealed partial class SwimClassOperations
{
    private async Task<List<Notification>> AddClassNotificationsAsync(
        Guid classId,
        IEnumerable<Guid> coachUserIds,
        string title,
        string content,
        string type,
        DateTime now,
        CancellationToken cancellationToken)
    {
        var recipients = await context.ClassRegistrations.AsNoTracking()
            .Where(item => item.ClassId == classId && item.Status == "Confirmed")
            .Select(item => item.CustomerUserId)
            .ToListAsync(cancellationToken);
        recipients.AddRange(coachUserIds);

        var notifications = recipients.Distinct()
            .Select(userId => new Notification
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                Title = title,
                Content = content,
                Type = type,
                IsRead = false,
                CreatedAt = now
            })
            .ToList();
        context.Notifications.AddRange(notifications);
        return notifications;
    }

    private async Task PublishClassNotificationsAsync(
        Guid classId,
        IReadOnlyList<Notification> notifications)
    {
        var emailTypes = new HashSet<string>(StringComparer.Ordinal)
        {
            "swim_class_registration_requested",
            "swim_class_registration_reviewed",
            "swim_class_registration_cancelled",
            "swim_class_updated",
            "swim_class_deactivated",
            "swim_class_completed",
            "swim_class_session_updated",
            "swim_class_session_cancelled"
        };
        var emailRecipientIds = notifications
            .Where(item => emailTypes.Contains(item.Type))
            .Select(item => item.UserId)
            .Distinct()
            .ToArray();
        Dictionary<Guid, string> emailAddresses = new();
        if (emailRecipientIds.Length > 0)
        {
            try
            {
                emailAddresses = await context.Users.AsNoTracking()
                    .Where(user => emailRecipientIds.Contains(user.Id) &&
                        user.Email != null && user.Email != "")
                    .Select(user => new { user.Id, user.Email })
                    .ToDictionaryAsync(user => user.Id, user => user.Email!, CancellationToken.None);
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception,
                    "Could not resolve email recipients for class {ClassId}.", classId);
            }
        }

        foreach (var notification in notifications)
        {
            try
            {
                await notificationService.SendToUserAsync(
                    notification.UserId.ToString(),
                    "notification_received",
                    new
                    {
                        notification.Id,
                        ClassId = classId,
                        notification.Title,
                        notification.Content,
                        notification.Type,
                        notification.CreatedAt
                    },
                    CancellationToken.None);
            }
            catch (Exception exception)
            {
                // The database record is already committed and remains available.
                logger.LogWarning(exception,
                    "Could not deliver class notification {NotificationId} to user {UserId}.",
                    notification.Id, notification.UserId);
            }

            if (emailTypes.Contains(notification.Type) &&
                emailAddresses.TryGetValue(notification.UserId, out var address))
            {
                try
                {
                    var subject = notification.Title;
                    var body = $"<p>{WebUtility.HtmlEncode(notification.Content)}</p>";
                    await emailService.SendAsync(address, subject, body, CancellationToken.None);
                }
                catch (Exception exception)
                {
                    logger.LogWarning(exception,
                        "Could not email class notification {NotificationId} to user {UserId}.",
                        notification.Id, notification.UserId);
                }
            }
        }
    }
}
