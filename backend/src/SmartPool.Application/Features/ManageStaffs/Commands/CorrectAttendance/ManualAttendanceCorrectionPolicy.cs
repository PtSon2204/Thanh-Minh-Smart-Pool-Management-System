namespace SmartPool.Application.Features.ManageStaffs.Commands.CorrectAttendance;

public static class ManualAttendanceCorrectionPolicy
{
    private static readonly TimeZoneInfo VietnamTimeZone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");

    public static bool HasVietnamOffset(DateTimeOffset? value) => value?.Offset == TimeSpan.FromHours(7);

    public static bool IsNotFuture(DateTimeOffset value, DateTimeOffset now) => value.UtcDateTime <= now.UtcDateTime;

    public static bool IsWithinLookback(DateOnly workDate, DateOnly today, int lookbackDays)
    {
        var daysAgo = today.DayNumber - workDate.DayNumber;
        return daysAgo >= 0 && daysAgo <= lookbackDays;
    }

    public static TimeOnly EarliestCheckIn(TimeOnly shiftStart) =>
        TimeOnly.FromTimeSpan(shiftStart.ToTimeSpan() < TimeSpan.FromHours(1)
            ? TimeSpan.Zero : shiftStart.ToTimeSpan() - TimeSpan.FromHours(1));

    public static bool IsOnWorkDate(DateTimeOffset value, DateOnly workDate) => VietnamDate(value) == workDate;

    public static bool IsAllowedCheckIn(DateTimeOffset value, DateOnly workDate, TimeOnly shiftStart) =>
        IsOnWorkDate(value, workDate) &&
        TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(value, VietnamTimeZone).DateTime) >= EarliestCheckIn(shiftStart);

    public static DateOnly VietnamDate(DateTimeOffset utcNow) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(utcNow, VietnamTimeZone).DateTime);
}
