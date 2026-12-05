using Microsoft.EntityFrameworkCore;
using Npgsql;
using SmartPool.Application.Features.ManageStaffs;
using SmartPool.Application.Features.ManageStaffs.Commands.RecordAttendance;
using SmartPool.Domain.Entities;

namespace SmartPool.IntegrationTests.ManageStaffs;

public sealed class StaffAttendanceIntegrationTests
{
    [Theory]
    [InlineData(0)] // 07:00 Vietnam: exactly 60 minutes early.
    [InlineData(3)] // 10:00 Vietnam: already started.
    public async Task ManualAttendanceUsesScheduledTimingAndWritesServerTimeAudit(int utcHour)
    {
        await using var fixture = await AttendanceFixture.CreateAsync();
        fixture.Clock.Now = new DateTimeOffset(2026, 10, 19, 0, 0, 0, TimeSpan.Zero).AddHours(utcHour);
        var checkIn = fixture.Clock.Now.UtcDateTime;
        await Assert.ThrowsAsync<StaffConflictException>(() => fixture.ManualAttendAsync(false));
        await fixture.ManualAttendAsync(true);
        await Assert.ThrowsAsync<StaffConflictException>(() => fixture.ManualAttendAsync(true));
        await Assert.ThrowsAsync<StaffConflictException>(() => fixture.ManualAttendAsync(false)); // Same instant.
        fixture.Clock.Now = new DateTimeOffset(2026, 10, 19, 10, 0, 0, TimeSpan.Zero); // Shift end, 17:00 Vietnam.
        await fixture.ManualAttendAsync(false);
        await Assert.ThrowsAsync<StaffConflictException>(() => fixture.ManualAttendAsync(false));

        await using var read = fixture.Employment.CreateContext();
        var assignment = await read.EmployeeShifts.SingleAsync(s => s.Id == fixture.AssignmentId);
        Assert.Equal("Completed", assignment.Status);
        Assert.Equal(checkIn, assignment.CheckInTime);
        Assert.Equal(fixture.Clock.Now.UtcDateTime, assignment.CheckOutTime);
        Assert.Equal("Manual", assignment.CheckInMethod);
        Assert.Equal("Manual", assignment.CheckOutMethod);
        var logs = await read.AttendanceLogs.Where(log => log.EmployeeShiftId == fixture.AssignmentId)
            .OrderBy(log => log.PerformedAtUtc).ToListAsync();
        Assert.Equal(new[] { "CheckIn", "CheckOut" }, logs.Select(log => log.Action));
        Assert.All(logs, log =>
        {
            Assert.Equal("Manual", log.Method);
            Assert.Equal("QR unavailable", log.Reason);
            Assert.Equal(fixture.Employment.EligibleAdminUserId, log.PerformedByUserId);
        });
        Assert.Equal(checkIn, logs[0].PerformedAtUtc);
        Assert.Equal("Scheduled", logs[0].BeforeStatus);
        Assert.Equal("Present", logs[0].AfterStatus);
        Assert.Equal("Present", logs[1].BeforeStatus);
        Assert.Equal("Completed", logs[1].AfterStatus);
    }

    [Theory]
    [InlineData(-2)] // 05:00 Vietnam: three hours early.
    [InlineData(-7)] // Vietnam midnight: current work date, but outside QR timing.
    [InlineData(10)] // Exact scheduled end: check-in is no longer allowed.
    [InlineData(11)] // After scheduled end.
    public async Task ManualAttendanceRejectsCheckInOutsideSharedTiming(int utcHour)
    {
        await using var fixture = await AttendanceFixture.CreateAsync();
        fixture.Clock.Now = new DateTimeOffset(2026, 10, 19, 0, 0, 0, TimeSpan.Zero).AddHours(utcHour);
        await Assert.ThrowsAsync<StaffConflictException>(() => fixture.ManualAttendAsync(true));
        await using var read = fixture.Employment.CreateContext();
        var assignment = await read.EmployeeShifts.SingleAsync(s => s.Id == fixture.AssignmentId);
        Assert.Equal("Scheduled", assignment.Status);
        Assert.Null(assignment.CheckInTime);
        Assert.Empty(await read.AttendanceLogs.Where(log => log.EmployeeShiftId == fixture.AssignmentId).ToListAsync());
    }

    [Fact]
    public async Task ManualAttendanceRejectsCheckoutBeforeShiftEndWithoutAudit()
    {
        await using var fixture = await AttendanceFixture.CreateAsync();
        await fixture.ManualAttendAsync(true);
        fixture.Clock.Now = fixture.Clock.Now.AddHours(1);
        await Assert.ThrowsAsync<StaffConflictException>(() => fixture.ManualAttendAsync(false));
        await using var read = fixture.Employment.CreateContext();
        var assignment = await read.EmployeeShifts.SingleAsync(s => s.Id == fixture.AssignmentId);
        Assert.Equal("Present", assignment.Status);
        Assert.Null(assignment.CheckOutTime);
        Assert.Single(await read.AttendanceLogs.Where(log => log.EmployeeShiftId == fixture.AssignmentId).ToListAsync());
    }

    [Theory]
    [InlineData(-1, true)]
    [InlineData(1, true)]
    [InlineData(-1, false)]
    [InlineData(1, false)]
    public async Task ManualAttendanceRejectsNonCurrentVietnamWorkDates(int daysFromAssignment, bool checkIn)
    {
        await using var fixture = await AttendanceFixture.CreateAsync();
        if (!checkIn) await fixture.ManualAttendAsync(true);
        fixture.Clock.Now = fixture.Clock.Now.AddDays(daysFromAssignment);
        await Assert.ThrowsAsync<StaffConflictException>(() => fixture.ManualAttendAsync(checkIn));
        await using var read = fixture.Employment.CreateContext();
        Assert.Equal(checkIn ? 0 : 1, await read.AttendanceLogs.CountAsync(log => log.EmployeeShiftId == fixture.AssignmentId));
        var assignment = await read.EmployeeShifts.SingleAsync(s => s.Id == fixture.AssignmentId);
        Assert.Null(assignment.CheckOutTime);
        Assert.Equal(checkIn ? "Scheduled" : "Present", assignment.Status);
    }

    [Fact]
    public async Task ManualAttendanceRejectsCancelledAndMissingAssignments()
    {
        await using var fixture = await AttendanceFixture.CreateAsync();
        await using (var context = fixture.Employment.CreateContext())
            await context.EmployeeShifts.Where(s => s.Id == fixture.AssignmentId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(s => s.Status, "Cancelled"));
        await Assert.ThrowsAsync<StaffConflictException>(() => fixture.ManualAttendAsync(true));
        await Assert.ThrowsAsync<StaffConflictException>(() => fixture.ManualAttendAsync(false));
        await using var read = fixture.Employment.CreateContext();
        Assert.Equal(0, await read.AttendanceLogs.CountAsync(log => log.EmployeeShiftId == fixture.AssignmentId));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => fixture.Employment.CreateOperations(read, fixture.Clock)
            .RecordAttendanceAsync(new RecordAttendanceCommand
            {
                Id = Guid.NewGuid(), CheckIn = true, Method = "Manual", Reason = "QR unavailable",
                PerformedByUserId = fixture.Employment.EligibleAdminUserId
            }, default));
    }

    [Fact]
    public async Task ConcurrentManualCheckInsHaveOneWinnerAndOneAudit()
    {
        await using var fixture = await AttendanceFixture.CreateAsync();
        fixture.Clock.Now = fixture.Clock.Now.AddHours(-2); // Exact shared check-in boundary.
        async Task<bool> TryAttend()
        {
            try { await fixture.ManualAttendAsync(true); return true; }
            catch (StaffConflictException) { return false; }
        }
        var results = await Task.WhenAll(TryAttend(), TryAttend());
        Assert.Equal(1, results.Count(success => success));
        await using var read = fixture.Employment.CreateContext();
        Assert.Equal(1, await read.AttendanceLogs.CountAsync(log => log.EmployeeShiftId == fixture.AssignmentId));
    }

    [Fact]
    public async Task CheckInAndCheckOutUseServerTimeAndCannotBeRepeated()
    {
        await using var fixture = await AttendanceFixture.CreateAsync();
        await Assert.ThrowsAsync<StaffConflictException>(() => fixture.AttendAsync(false));
        await fixture.AttendAsync(true);
        await Assert.ThrowsAsync<StaffConflictException>(() => fixture.AttendAsync(true));
        fixture.Clock.Now = fixture.Clock.Now.AddHours(3);
        await Assert.ThrowsAsync<StaffConflictException>(() => fixture.AttendAsync(false));
        fixture.Clock.Now = fixture.Clock.Now.AddHours(5);
        await fixture.AttendAsync(false);
        await Assert.ThrowsAsync<StaffConflictException>(() => fixture.AttendAsync(false));
        await using var read = fixture.Employment.CreateContext();
        var assignment = await read.EmployeeShifts.SingleAsync(s => s.Id == fixture.AssignmentId);
        Assert.Equal("Completed", assignment.Status);
        Assert.Equal(new DateTime(2026, 10, 19, 2, 0, 0, DateTimeKind.Utc), assignment.CheckInTime);
        Assert.Equal(fixture.Clock.Now.UtcDateTime, assignment.CheckOutTime);
        var audits = await read.AttendanceLogs.Where(log => log.EmployeeShiftId == fixture.AssignmentId)
            .OrderBy(log => log.PerformedAtUtc).ToListAsync();
        Assert.Equal(new[] { "CheckIn", "CheckOut" }, audits.Select(log => log.Action));
        Assert.All(audits, log =>
        {
            Assert.Equal(fixture.EmployeeId, log.PerformedByUserId);
            Assert.Equal("QR", log.Method);
        });
    }

    [Fact]
    public async Task ForeignEmployeeAndInactiveEmploymentCannotCheckIn()
    {
        await using var fixture = await AttendanceFixture.CreateAsync();
        await Assert.ThrowsAsync<StaffForbiddenException>(() => fixture.AttendAsync(true, Guid.NewGuid()));
        await using (var context = fixture.Employment.CreateContext())
            await context.Employees.Where(e => e.UserId == fixture.EmployeeId).ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, "Inactive"));
        await Assert.ThrowsAsync<StaffConflictException>(() => fixture.AttendAsync(true));
    }

    [Fact]
    public async Task InactiveEmploymentCanCheckOutAnExistingAttendance()
    {
        await using var fixture = await AttendanceFixture.CreateAsync();
        await fixture.AttendAsync(true);
        await using (var context = fixture.Employment.CreateContext())
            await context.Employees.Where(employee => employee.UserId == fixture.EmployeeId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(employee => employee.Status, "Inactive"));

        fixture.Clock.Now = fixture.Clock.Now.AddHours(8);
        await fixture.AttendAsync(false);

        await using var read = fixture.Employment.CreateContext();
        var assignment = await read.EmployeeShifts.SingleAsync(shift => shift.Id == fixture.AssignmentId);
        Assert.Equal("Completed", assignment.Status);
        Assert.NotNull(assignment.CheckOutTime);
    }

    [Fact]
    public async Task ConcurrentCheckInsHaveOneWinner()
    {
        await using var fixture = await AttendanceFixture.CreateAsync();
        async Task<bool> TryAttend()
        {
            try { await fixture.AttendAsync(true); return true; }
            catch (StaffConflictException) { return false; }
        }
        var results = await Task.WhenAll(TryAttend(), TryAttend());
        Assert.Equal(1, results.Count(success => success));
        await using var read = fixture.Employment.CreateContext();
        Assert.Equal(1, await read.AttendanceLogs.CountAsync(log => log.EmployeeShiftId == fixture.AssignmentId));
    }

    [Fact]
    public async Task FutureAndCancelledAssignmentsCannotCheckIn()
    {
        await using var fixture = await AttendanceFixture.CreateAsync();
        fixture.Clock.Now = fixture.Clock.Now.AddDays(-1);
        await Assert.ThrowsAsync<StaffConflictException>(() => fixture.AttendAsync(true));
        fixture.Clock.Now = fixture.Clock.Now.AddDays(1);
        await using (var context = fixture.Employment.CreateContext())
            await context.EmployeeShifts.Where(s => s.Id == fixture.AssignmentId).ExecuteUpdateAsync(s => s.SetProperty(e => e.Status, "Cancelled"));
        await Assert.ThrowsAsync<StaffConflictException>(() => fixture.AttendAsync(true));
    }

    [Fact]
    public async Task OvernightShiftCanCheckInAfterMidnightAndCheckOutOnFollowingDate()
    {
        await using var fixture = await AttendanceFixture.CreateAsync(overnight: true);
        // 02:00 on Oct 20 in Vietnam, for the shift starting Oct 19 at 22:00.
        fixture.Clock.Now = new DateTimeOffset(2026, 10, 19, 19, 0, 0, TimeSpan.Zero);
        await fixture.AttendAsync(true);
        fixture.Clock.Now = fixture.Clock.Now.AddHours(4);
        await fixture.AttendAsync(false);
        await using var read = fixture.Employment.CreateContext();
        Assert.Equal("Completed", await read.EmployeeShifts.Where(s => s.Id == fixture.AssignmentId).Select(s => s.Status).SingleAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DatabaseRejectsCheckoutWithoutCheckinOrBeforeCheckin(bool earlierCheckout)
    {
        await using var fixture = await AttendanceFixture.CreateAsync();
        await using var context = fixture.Employment.CreateContext();
        DateTime? checkIn = earlierCheckout ? fixture.Clock.Now.UtcDateTime : null;
        var checkOut = fixture.Clock.Now.UtcDateTime.AddHours(-1);
        var exception = await Assert.ThrowsAsync<PostgresException>(() => context.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE smart_pool.employee_shifts SET check_in_time = {checkIn}, check_out_time = {checkOut} WHERE id = {fixture.AssignmentId}"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, exception.SqlState);
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 10, 19, 2, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class AttendanceFixture(StaffEmploymentFixture employment) : IAsyncDisposable
    {
        public StaffEmploymentFixture Employment { get; } = employment;
        public Guid EmployeeId => Employment.AttachedStaffUserId;
        public Guid AssignmentId { get; } = Guid.NewGuid();
        private Guid ShiftId { get; } = Guid.NewGuid();
        public TestClock Clock { get; } = new();
        public static async Task<AttendanceFixture> CreateAsync(bool overnight = false)
        {
            var fixture = new AttendanceFixture(await StaffEmploymentFixture.CreateAsync());
            await using var context = fixture.Employment.CreateContext();
            context.Shifts.Add(new Shift { Id = fixture.ShiftId, Name = "Attendance test", StartTime = new TimeOnly(overnight ? 22 : 8, 0), EndTime = new TimeOnly(overnight ? 6 : 17, 0), IsActive = true });
            context.EmployeeShifts.Add(new EmployeeShift { Id = fixture.AssignmentId, EmployeeId = fixture.EmployeeId, ShiftId = fixture.ShiftId, WorkDate = new DateOnly(2026, 10, 19), Status = "Scheduled" });
            await context.SaveChangesAsync();
            return fixture;
        }
        public async Task AttendAsync(bool checkIn, Guid? ownerId = null)
        {
            await using var context = Employment.CreateContext();
            await Employment.CreateOperations(context, Clock).RecordAttendanceAsync(new RecordAttendanceCommand
            {
                Id = AssignmentId,
                CheckIn = checkIn,
                OwnerId = ownerId ?? EmployeeId,
                Method = "QR",
                PerformedByUserId = EmployeeId
            }, default);
        }
        public async Task ManualAttendAsync(bool checkIn)
        {
            await using var context = Employment.CreateContext();
            await Employment.CreateOperations(context, Clock).RecordAttendanceAsync(new RecordAttendanceCommand
            {
                Id = AssignmentId,
                CheckIn = checkIn,
                Method = "Manual",
                Reason = "  QR unavailable  ",
                PerformedByUserId = Employment.EligibleAdminUserId
            }, default);
        }
        public async ValueTask DisposeAsync()
        {
            await using (var context = Employment.CreateContext())
            {
                await context.AttendanceLogs.Where(log => log.EmployeeShiftId == AssignmentId).ExecuteDeleteAsync();
                await context.EmployeeShifts.Where(s => s.Id == AssignmentId).ExecuteDeleteAsync();
                await context.Shifts.Where(s => s.Id == ShiftId).ExecuteDeleteAsync();
            }
            await Employment.DisposeAsync();
        }
    }
}
