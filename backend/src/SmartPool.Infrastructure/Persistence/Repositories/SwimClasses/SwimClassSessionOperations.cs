using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using SmartPool.Application.Features.ManageSwimClasses;
using SmartPool.Application.Features.ManageSwimClasses.Commands.ActivateSwimClass;
using SmartPool.Application.Features.ManageSwimClasses.Commands.CreateClassSessions;
using SmartPool.Domain.Entities;

namespace SmartPool.Infrastructure.Persistence.Repositories.SwimClasses;

public sealed partial class SwimClassOperations
{
    public async Task<CreateClassSessionsResponse> CreateSessionsAsync(
        CreateClassSessionsCommand request,
        Guid coachUserId,
        CancellationToken cancellationToken)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await LockClassAsync(request.ClassId, cancellationToken);

        var swimClass = await context.SwimClasses
            .FirstOrDefaultAsync(item => item.Id == request.ClassId, cancellationToken)
            ?? throw new KeyNotFoundException("Không tìm thấy lớp dạy bơi.");

        EnsureClassOwner(swimClass, coachUserId);

        if (swimClass.Status is not ("Draft" or "Registering" or "Active"))
            throw new SwimClassStateConflictException("Chỉ có thể thêm buổi học cho lớp Draft, Registering hoặc Active.");

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var expiredStarts = request.Sessions
            .Select((item, index) => (item, index))
            .Where(entry => entry.item.StartsAt.UtcDateTime <= now)
            .Select(entry => new ValidationFailure($"Sessions[{entry.index}].StartsAt",
                "Buổi học phải bắt đầu trong tương lai."))
            .ToList();
        if (expiredStarts.Count != 0) throw new ValidationException(expiredStarts);

        var proposed = request.Sessions.Select((item, index) => new ProposedClassSession(
            index,
            coachUserId,
            item.StartsAt.UtcDateTime,
            item.EndsAt.UtcDateTime)).ToArray();

        if (
            proposed.Any(item => item.StartsAt < swimClass.RegistrationEndAt))
            throw new SwimClassStateConflictException(
                "Buổi học không được bắt đầu trước hạn kết thúc đăng ký.");

        await LockCoachesForClassScheduleAsync(
            request.ClassId, coachUserId, cancellationToken);
        var eligibleCoach = await EligibleCoaches()
            .AnyAsync(user => user.Id == coachUserId, cancellationToken);
        if (!eligibleCoach)
            throw new ValidationException([new ValidationFailure("CreatedByUserId",
                "Người tạo lớp phải có tài khoản hoạt động và là Coach.")]);

        var earliestStart = proposed.Min(item => item.StartsAt);
        var latestEnd = proposed.Max(item => item.EndsAt);
        var storedSessions = await context.ClassSessions.AsNoTracking()
            .Where(item => item.Status != "Cancelled" &&
                (item.ClassId == request.ClassId || item.CoachUserId == coachUserId) &&
                item.StartsAt < latestEnd && item.EndsAt > earliestStart)
            .Select(item => new ExistingClassSession(
                item.Id, item.ClassId, item.CoachUserId, item.StartsAt, item.EndsAt))
            .ToListAsync(cancellationToken);

        var conflicts = ClassSessionConflictDetector.Find(request.ClassId, proposed, storedSessions);
        if (conflicts.Count != 0)
            throw new ClassSessionConflictException("Một hoặc nhiều buổi học bị trùng lịch.", conflicts);

        foreach (var session in proposed)
        {
            await EnsureNoConfirmedStudentConflictForCoachAsync(
                coachUserId, session.StartsAt, session.EndsAt, cancellationToken);
            await EnsureNoTeachingConflictForConfirmedStudentsAsync(
                request.ClassId, session.StartsAt, session.EndsAt, cancellationToken);
            await EnsureNoConfirmedStudentClassConflictAsync(
                request.ClassId, session.StartsAt, session.EndsAt, cancellationToken);
        }

        var sessions = proposed.Select(item => new ClassSession
        {
            Id = Guid.NewGuid(),
            ClassId = request.ClassId,
            CoachUserId = item.CoachUserId,
            StartsAt = item.StartsAt,
            EndsAt = item.EndsAt,
            Status = "Scheduled",
            CreatedAt = now,
            UpdatedAt = now
        }).ToArray();

        context.ClassSessions.AddRange(sessions);
        swimClass.UpdatedAt = NextVersionTimestamp(now, swimClass.UpdatedAt);
        var notifications = swimClass.Status is "Registering" or "Active"
            ? await AddClassNotificationsAsync(request.ClassId, [coachUserId],
                "Lịch lớp dạy bơi thay đổi",
                $"Lịch học của lớp {swimClass.Name} đã có buổi mới. Vui lòng xem lại thời khóa biểu.",
                "swim_class_session_updated", now, cancellationToken)
            : [];
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await PublishClassNotificationsAsync(request.ClassId, notifications);

        return new CreateClassSessionsResponse(request.ClassId,
            sessions.Select(item => new ClassSessionResponse(
                item.Id, item.ClassId, item.CoachUserId, item.StartsAt,
                item.EndsAt, item.Status, item.CreatedAt, item.UpdatedAt)).ToArray());
    }

    public async Task<ActivateSwimClassResponse> ActivateAsync(
        Guid classId,
        Guid coachUserId,
        CancellationToken cancellationToken)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await LockClassAsync(classId, cancellationToken);

        var swimClass = await context.SwimClasses
            .FirstOrDefaultAsync(item => item.Id == classId, cancellationToken)
            ?? throw new KeyNotFoundException("Không tìm thấy lớp dạy bơi.");

        EnsureClassOwner(swimClass, coachUserId);

        if (swimClass.Status != "Draft")
            throw new SwimClassStateConflictException("Chỉ có thể kích hoạt lớp đang ở trạng thái Draft.");

        var now = timeProvider.GetUtcNow().UtcDateTime;

// 1. Tìm các buổi học sắp diễn ra do Coach tạo lớp phụ trách
var upcomingSessions = await context.ClassSessions
    .AsNoTracking()
    .Where(item =>
        item.ClassId == classId &&
        item.CoachUserId == coachUserId &&
        item.Status == "Scheduled" &&
        item.StartsAt > now &&
        item.EndsAt > item.StartsAt)
    .Select(item => item.StartsAt)
    .ToArrayAsync(cancellationToken);

// 2. Kiểm tra có ít nhất một buổi học
if (upcomingSessions.Length == 0)
    throw new SwimClassStateConflictException(
        "Lớp cần ít nhất một buổi học hợp lệ trong tương lai.");

// 3. Kiểm tra Coach vẫn hoạt động và có quyền COACH
var eligibleCoach = await EligibleCoaches()
    .AnyAsync(user => user.Id == coachUserId, cancellationToken);

if (!eligibleCoach)
    throw new SwimClassStateConflictException(
        "Coach tạo lớp phải có tài khoản hoạt động và quyền COACH.");

// 4. Kiểm tra hạn đăng ký
var earliestStart = upcomingSessions.Min();

if (swimClass.RegistrationEndAt > earliestStart)
    throw new SwimClassStateConflictException(
        "Hạn đăng ký phải kết thúc không muộn hơn buổi học đầu tiên.");

        swimClass.Status = now < swimClass.RegistrationEndAt ? "Registering" : "Active";
        swimClass.UpdatedAt = NextVersionTimestamp(now, swimClass.UpdatedAt);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new ActivateSwimClassResponse(swimClass.Id, swimClass.Status, swimClass.UpdatedAt);
    }

    private async Task LockClassAsync(Guid classId, CancellationToken cancellationToken)
    {
        var key = $"swim-class:{classId:D}";
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", cancellationToken);
    }

    private async Task LockCoachAsync(Guid coachId, CancellationToken cancellationToken)
    {
        var key = $"swim-coach:{coachId:D}";
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", cancellationToken);
    }

}
