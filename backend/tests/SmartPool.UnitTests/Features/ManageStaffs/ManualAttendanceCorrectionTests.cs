using SmartPool.Application.Features.ManageStaffs.Commands.CorrectAttendance;

namespace SmartPool.UnitTests.Features.ManageStaffs;

public sealed class ManualAttendanceCorrectionTests
{
    [Fact]
    public void GivenBlankReason_WhenValidatingManualCorrection_ThenRequestIsRejected()
    {
        var command = ValidCommand();
        command.Reason = "  ";

        Assert.False(new ManualAttendanceCorrectionValidator().Validate(command).IsValid);
    }

    [Fact]
    public void GivenCorrectionTimes_WhenApplyingWorkDateAndFutureRules_ThenSevenDayBoundaryIsInclusive()
    {
        var today = new DateOnly(2026, 10, 19);
        var now = new DateTimeOffset(2026, 10, 19, 10, 0, 0, TimeSpan.FromHours(7));

        Assert.True(ManualAttendanceCorrectionPolicy.IsWithinLookback(today.AddDays(-7), today, 7));
        Assert.False(ManualAttendanceCorrectionPolicy.IsWithinLookback(today.AddDays(-8), today, 7));
        Assert.False(ManualAttendanceCorrectionPolicy.IsWithinLookback(today.AddDays(1), today, 7));
        Assert.False(ManualAttendanceCorrectionPolicy.IsNotFuture(now.AddSeconds(1), now));
    }

    [Fact]
    public void GivenCheckInCorrection_WhenCheckingSavedDateAndEarliestTime_ThenShiftEndIsNotAnUpperBound()
    {
        var date = new DateOnly(2026, 12, 2);
        var start = new TimeOnly(13, 30);
        var boundary = new DateTimeOffset(2026, 12, 2, 12, 30, 0, TimeSpan.FromHours(7));
        Assert.True(ManualAttendanceCorrectionPolicy.IsAllowedCheckIn(boundary, date, start));
        Assert.False(ManualAttendanceCorrectionPolicy.IsAllowedCheckIn(boundary.AddMinutes(-1), date, start));
        Assert.True(ManualAttendanceCorrectionPolicy.IsAllowedCheckIn(boundary.AddHours(10), date, start));
        Assert.False(ManualAttendanceCorrectionPolicy.IsAllowedCheckIn(boundary.AddDays(-1), date, start));
        Assert.False(ManualAttendanceCorrectionPolicy.IsAllowedCheckIn(boundary.AddDays(1), date, start));
    }

    [Fact]
    public void GivenEarlyShift_WhenCorrecting_ThenEarliestIsClampedToSavedDateMidnight()
    {
        var date = new DateOnly(2026, 12, 2);
        var midnight = new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.FromHours(7));
        Assert.Equal(TimeOnly.MinValue, ManualAttendanceCorrectionPolicy.EarliestCheckIn(new TimeOnly(0, 30)));
        Assert.True(ManualAttendanceCorrectionPolicy.IsAllowedCheckIn(midnight, date, new TimeOnly(0, 30)));
        Assert.False(ManualAttendanceCorrectionPolicy.IsAllowedCheckIn(midnight.AddMinutes(-1), date, new TimeOnly(0, 30)));
        Assert.True(ManualAttendanceCorrectionPolicy.IsOnWorkDate(midnight.AddHours(23).AddMinutes(59), date));
        Assert.False(ManualAttendanceCorrectionPolicy.IsOnWorkDate(midnight.AddDays(1), date));
    }

    [Fact]
    public void GivenCheckOutAtOrBeforeCheckIn_WhenValidatingManualCorrection_ThenRequestIsRejected()
    {
        var command = ValidCommand();
        command.CheckOutTime = command.CheckInTime;

        Assert.False(new ManualAttendanceCorrectionValidator().Validate(command).IsValid);
    }

    private static ManualAttendanceCorrectionCommand ValidCommand() => new()
    {
        AssignmentId = Guid.NewGuid(),
        PerformedByUserId = Guid.NewGuid(),
        UpdateCheckIn = true,
        UpdateCheckOut = true,
        CheckInTime = new DateTimeOffset(2026, 10, 19, 8, 0, 0, TimeSpan.FromHours(7)),
        CheckOutTime = new DateTimeOffset(2026, 10, 19, 12, 0, 0, TimeSpan.FromHours(7)),
        ExpectedUpdatedAtUtc = new DateTimeOffset(2026, 10, 19, 6, 0, 0, TimeSpan.Zero),
        Reason = "Chấm công bổ sung"
    };
}
