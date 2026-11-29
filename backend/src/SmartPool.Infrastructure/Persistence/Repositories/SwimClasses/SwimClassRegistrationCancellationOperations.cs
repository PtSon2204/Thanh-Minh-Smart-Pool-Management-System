using Microsoft.EntityFrameworkCore;
using SmartPool.Application.Features.ManageSwimClasses;
using SmartPool.Application.Features.ManageSwimClasses.Commands.CancelMyClassRegistration;
using SmartPool.Domain.Entities;

namespace SmartPool.Infrastructure.Persistence.Repositories.SwimClasses;

public sealed partial class SwimClassOperations
{
    public async Task<CancelMyClassRegistrationResponse> CancelMyRegistrationAsync(
        Guid classId, Guid customerUserId, CancellationToken cancellationToken)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await LockClassAsync(classId, cancellationToken);

        if (await context.SwimClasses.AsNoTracking().AnyAsync(item =>
                item.Id == classId && item.Status == "Completed", cancellationToken))
            throw new SwimClassStateConflictException("Lớp đã kết thúc, không thể hủy đăng ký.");

        var registration = await context.ClassRegistrations.SingleOrDefaultAsync(
            item => item.ClassId == classId && item.CustomerUserId == customerUserId,
            cancellationToken) ?? throw new KeyNotFoundException("Bạn chưa đăng ký lớp này.");
        if (registration.Status is not ("Confirmed" or "PendingApproval"))
            throw new SwimClassStateConflictException("Chỉ có thể rút yêu cầu đang chờ hoặc hủy đăng ký đã xác nhận.");

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var wasPending = registration.Status == "PendingApproval";
        DateTime? firstScheduledStart = null;
        if (!wasPending)
        {
            firstScheduledStart = await context.ClassSessions.AsNoTracking()
                .Where(item => item.ClassId == classId && item.Status == "Scheduled")
                .OrderBy(item => item.StartsAt)
                .Select(item => (DateTime?)item.StartsAt)
                .FirstOrDefaultAsync(cancellationToken);
        }
        if (!ClassRegistrationCancellationPolicy.CanWithdraw(
                registration.Status, firstScheduledStart, now))
            throw new SwimClassStateConflictException(
                "Đã đến giờ bắt đầu buổi học đầu tiên; vui lòng liên hệ Coach để hủy đăng ký.");

        registration.Status = "Cancelled";
        registration.CancelledAt = now;
        registration.CancelledByUserId = customerUserId;
        registration.CancelReason = wasPending ? "Customer đã rút yêu cầu tham gia lớp." : null;
        registration.UpdatedAt = NextVersionTimestamp(now, registration.UpdatedAt);
        var swimClass = await context.SwimClasses.AsNoTracking()
            .Where(item => item.Id == classId)
            .Select(item => new { item.CreatedByUserId, item.Name })
            .SingleAsync(cancellationToken);
        var notification = new Notification
        {
            Id = Guid.NewGuid(), UserId = swimClass.CreatedByUserId,
            Title = wasPending ? "Yêu cầu tham gia lớp đã được rút" : "Đăng ký lớp đã được hủy",
            Content = wasPending
                ? $"Customer đã rút yêu cầu tham gia lớp {swimClass.Name}."
                : $"Customer đã hủy đăng ký lớp {swimClass.Name}.",
            Type = "swim_class_registration_cancelled",
            IsRead = false, CreatedAt = now
        };
        context.Notifications.Add(notification);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await PublishClassNotificationsAsync(classId, [notification]);
        return new CancelMyClassRegistrationResponse(
            registration.Id, classId, registration.Status, customerUserId, now);
    }
}
