using Microsoft.EntityFrameworkCore;
using SmartPool.Domain.Entities;
using SmartPool.Infrastructure.Persistence.DbContext;

namespace SmartPool.Infrastructure.Services;

public static class ClassSessionAutoCompletion
{
    public static async Task<int> CompleteReadyAsync(SmartPoolDbContext context, DateTime nowUtc,
        Guid? sessionId = null, CancellationToken cancellationToken = default)
    {
        var sessions = DueSessions(context, nowUtc);
        if (sessionId is { } id) sessions = sessions.Where(session => session.Id == id);

        var classIds = await sessions.Select(session => session.ClassId).Distinct()
            .ToListAsync(cancellationToken);
        var completed = 0;
        foreach (var classId in classIds)
        {
            var ownsTransaction = context.Database.CurrentTransaction is null;
            await using var transaction = ownsTransaction
                ? await context.Database.BeginTransactionAsync(cancellationToken) : null;
            var key = $"swim-class:{classId:D}";
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", cancellationToken);
            var absentCutoffUtc = nowUtc.AddMinutes(-30);
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO smart_pool.class_attendances
                    (id, session_id, registration_id, status, submitted_at, created_at, updated_at)
                SELECT uuid_generate_v4(), session.id, registration.id, 'Absent',
                    {nowUtc}, {nowUtc}, {nowUtc}
                FROM smart_pool.class_sessions AS session
                JOIN smart_pool.swim_classes AS swim_class ON swim_class.id = session.class_id
                JOIN smart_pool.class_registrations AS registration ON registration.class_id = session.class_id
                WHERE session.class_id = {classId}
                    AND session.status = 'Scheduled'
                    AND swim_class.status = 'Active'
                    AND session.ends_at <= {absentCutoffUtc}
                    AND registration.status = 'Confirmed'
                    AND (registration.confirmed_at IS NULL OR registration.confirmed_at <= session.ends_at)
                    AND NOT EXISTS (
                        SELECT 1 FROM smart_pool.class_attendances AS attendance
                        WHERE attendance.session_id = session.id
                            AND attendance.registration_id = registration.id)
                ON CONFLICT (session_id, registration_id) DO NOTHING
                """, cancellationToken);
            completed += await ReadySessions(context, nowUtc)
                .Where(session => session.ClassId == classId)
                .ExecuteUpdateAsync(update => update
                    .SetProperty(session => session.Status, "Completed")
                    .SetProperty(session => session.UpdatedAt, nowUtc), cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        }
        return completed;
    }

    private static IQueryable<ClassSession> DueSessions(SmartPoolDbContext context, DateTime nowUtc) =>
        context.ClassSessions.Where(session => session.Status == "Scheduled" &&
            session.EndsAt < nowUtc && session.Class.Status == "Active");

    private static IQueryable<ClassSession> ReadySessions(SmartPoolDbContext context, DateTime nowUtc) =>
        DueSessions(context, nowUtc)
            .Where(session => !context.ClassRegistrations.Any(registration =>
                registration.ClassId == session.ClassId && registration.Status == "Confirmed" &&
                (registration.ConfirmedAt == null || registration.ConfirmedAt <= session.EndsAt) &&
                !context.ClassAttendances.Any(attendance =>
                    attendance.SessionId == session.Id && attendance.RegistrationId == registration.Id &&
                    (attendance.Status == "Verified" || attendance.Status == "Absent"))));
}
