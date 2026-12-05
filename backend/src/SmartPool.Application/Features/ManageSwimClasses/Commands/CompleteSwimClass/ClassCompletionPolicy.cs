namespace SmartPool.Application.Features.ManageSwimClasses.Commands.CompleteSwimClass;

public static class ClassCompletionPolicy
{
    public static void EnsureCanComplete(string status, IReadOnlyCollection<DateTime> completedEnds,
        bool hasScheduledSessions, bool hasPendingRegistrations, bool hasMissingAttendances, DateTime nowUtc)
    {
        if (status != "Active")
            throw new SwimClassStateConflictException("Chỉ có thể kết thúc lớp đang hoạt động.");
        if (completedEnds.Count == 0 || hasScheduledSessions || completedEnds.Any(end => end >= nowUtc))
            throw new SwimClassStateConflictException("Chỉ kết thúc lớp sau khi mọi buổi học đã được hoàn thành.");
        if (hasPendingRegistrations)
            throw new SwimClassStateConflictException("Hãy xử lý các yêu cầu tham gia còn chờ trước khi kết thúc lớp.");
        if (hasMissingAttendances)
            throw new SwimClassStateConflictException("Hãy hoàn tất điểm danh các buổi trước khi kết thúc lớp.");
    }
}
