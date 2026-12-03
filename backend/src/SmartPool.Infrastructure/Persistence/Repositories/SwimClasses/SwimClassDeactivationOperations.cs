using Microsoft.EntityFrameworkCore;
using SmartPool.Application.Features.ManageSwimClasses;
using SmartPool.Application.Features.ManageSwimClasses.Commands.DeactivateSwimClass;
using SmartPool.Domain.Entities;

namespace SmartPool.Infrastructure.Persistence.Repositories.SwimClasses;

public sealed partial class SwimClassOperations
{
    public async Task<DeactivateSwimClassResponse> DeactivateAsync(
        DeactivateSwimClassCommand request, Guid coachUserId, CancellationToken cancellationToken)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await LockClassAsync(request.ClassId, cancellationToken);
        var swimClass = await context.SwimClasses.SingleOrDefaultAsync(
            item => item.Id == request.ClassId, cancellationToken)
            ?? throw new KeyNotFoundException("Không tìm thấy lớp dạy bơi.");
        EnsureClassOwner(swimClass, coachUserId);
        if (swimClass.UpdatedAt != request.ExpectedUpdatedAt.UtcDateTime)
            throw new SwimClassStateConflictException(
                "Lớp đã được cập nhật. Vui lòng tải lại trước khi ngừng lớp.");
        if (swimClass.Status is not ("Draft" or "Registering" or "Active"))
            throw new SwimClassStateConflictException("Chỉ có thể ngừng lớp Draft, Registering hoặc Active.");

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var reason = request.Reason.Trim();
        var remainingSessions = await context.ClassSessions
            .Where(item => item.ClassId == request.ClassId && item.Status == "Scheduled" &&
                item.EndsAt > now)
            .ToListAsync(cancellationToken);
        if (remainingSessions.Count == 0)
            throw new SwimClassStateConflictException("Chỉ có thể ngừng lớp khi còn buổi học chưa kết thúc.");
        var pendingRegistrations = await context.ClassRegistrations
            .Where(item => item.ClassId == request.ClassId && item.Status == "PendingApproval")
            .ToListAsync(cancellationToken);
        // Resolve recipients while the class and its sessions still have their original state.
        var notifications = await AddClassNotificationsAsync(request.ClassId,
            remainingSessions.Select(item => item.CoachUserId).Append(coachUserId),
            "Lớp dạy bơi đã ngừng hoạt động",
            $"Lớp {swimClass.Name} đã ngừng hoạt động. Lý do: {reason}",
            "swim_class_deactivated", now, cancellationToken);
        foreach (var session in remainingSessions)
        {
            session.Status = "Cancelled";
            session.CancelReason = reason;
            session.UpdatedAt = NextVersionTimestamp(now, session.UpdatedAt);
        }
        var pendingNotifications = new List<Notification>();
        foreach (var registration in pendingRegistrations)
        {
            registration.Status = "Cancelled";
            registration.CancelledAt = now;
            registration.CancelledByUserId = coachUserId;
            registration.CancelReason = reason;
            registration.UpdatedAt = NextVersionTimestamp(now, registration.UpdatedAt);
            pendingNotifications.Add(new Notification
            {
                Id = Guid.NewGuid(),
                UserId = registration.CustomerUserId,
                Title = "Yêu cầu tham gia lớp đã được hủy",
                Content = $"Lớp {swimClass.Name} đã ngừng hoạt động. Lý do: {reason}",
                Type = "swim_class_registration_cancelled",
                IsRead = false,
                CreatedAt = now
            });
        }
        context.Notifications.AddRange(pendingNotifications);
        notifications.AddRange(pendingNotifications);

        swimClass.Status = "Inactive";
        swimClass.InactiveReason = reason;
        swimClass.InactivatedAt = now;
        swimClass.UpdatedAt = NextVersionTimestamp(now, swimClass.UpdatedAt);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await PublishClassNotificationsAsync(request.ClassId, notifications);
        return new DeactivateSwimClassResponse(swimClass.Id, swimClass.Status,
            reason, now, swimClass.UpdatedAt);
    }
}
