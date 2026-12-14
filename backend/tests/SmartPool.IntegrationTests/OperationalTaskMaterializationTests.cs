using Microsoft.EntityFrameworkCore;
using SmartPool.Application.Features.ManageWaterQuality.OperationalTasks;
using SmartPool.Domain.Constants;
using SmartPool.Domain.Entities;
using SmartPool.Infrastructure.Persistence.Repositories.WaterQuality;
using SmartPool.IntegrationTests.ManageStaffs;

namespace SmartPool.IntegrationTests;

public sealed class OperationalTaskMaterializationTests
{
    [Fact]
    public async Task Ensure_week_generates_daily_tasks_and_preserves_cancelled_tasks_and_assignments()
    {
        // Keep this week away from real-time API workers and date-based fixtures.
        await using var fixture = await StaffWorkPatternTestFixture.CreateAsync(
            new DateTimeOffset(2093, 3, 2, 0, 0, 0, TimeSpan.Zero));
        var context = fixture.Context;
        var now = fixture.Clock.GetUtcNow().UtcDateTime;
        var monday = fixture.Today.AddDays(28);
        monday = monday.AddDays(-((int)monday.DayOfWeek + 6) % 7);
        var anchor = monday;
        var sunday = anchor.AddDays(6);
        var lifeguardRoleId = await context.Roles.AsNoTracking()
            .Where(item => item.Name.ToUpper() == "LIFEGUARD" && item.IsDeleted != true)
            .Select(item => item.Id).FirstAsync();
        var lifeguardId = Guid.NewGuid();
        var suffix = Guid.NewGuid().ToString("N");
        var user = new User
        {
            Id = lifeguardId,
            Username = $"materialize-{suffix}",
            Email = $"materialize-{suffix}@example.test",
            Phone = $"09{Random.Shared.Next(10_000_000, 99_999_999)}",
            RoleId = lifeguardRoleId,
            Status = "Active",
            IsDeleted = false,
            PasswordHash = "synthetic-test-only",
            CreatedAt = now,
            UpdatedAt = now
        };
        var employee = new Employee
        {
            UserId = lifeguardId,
            User = user,
            JoinDate = fixture.Today,
            Status = "Working",
            CreatedAt = now,
            UpdatedAt = now
        };
        var cancelledLegacyTask = new PoolDutySchedule
        {
            Id = Guid.NewGuid(),
            TaskType = PoolDutyTaskTypes.Measurement,
            DutyDate = sunday,
            ShiftId = FixedShifts.Morning.Id,
            ScheduledAtUtc = LocalUtc(sunday, FixedShifts.Morning.StartTime).AddMinutes(-30),
            Status = "Cancelled",
            Revision = 2,
            PreferredEmployeeId = lifeguardId,
            CreatedBy = fixture.AdminId,
            CreatedAt = now,
            UpdatedAt = now
        };
        context.Users.Add(user);
        context.Employees.Add(employee);
        context.PoolDutySchedules.Add(cancelledLegacyTask);
        await context.SaveChangesAsync();

        try
        {
            var operations = new WaterQualityOperations(context, fixture.Clock);
            var currentMonday = fixture.Today.AddDays(-((int)fixture.Today.DayOfWeek + 6) % 7);
            var pastAnchorRequest = new EnsureOperationalTaskWeekCommand(currentMonday.AddDays(-7)) { ActorId = fixture.AdminId };
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                operations.EnsureOperationalTaskWeekAsync(pastAnchorRequest, default));

            var secondLifeguardId = await fixture.AddReplacementEmployeeAsync();
            var secondUser = await context.Users.SingleAsync(item => item.Id == secondLifeguardId);
            secondUser.RoleId = lifeguardRoleId;
            await context.SaveChangesAsync();
            for (var date = monday; date <= sunday; date = date.AddDays(1))
            {
                await fixture.AddAssignmentAsync(date, FixedShifts.Morning.Id, employeeId: lifeguardId);
                await fixture.AddAssignmentAsync(date, FixedShifts.Morning.Id, employeeId: secondLifeguardId);
                await fixture.AddAssignmentAsync(date, FixedShifts.Afternoon.Id, employeeId: lifeguardId);
                await fixture.AddAssignmentAsync(date, FixedShifts.Afternoon.Id, employeeId: secondLifeguardId);
                await fixture.AddAssignmentAsync(date, FixedShifts.Morning.Id);
            }
            var request = new EnsureOperationalTaskWeekCommand(monday) { ActorId = fixture.AdminId };
            var first = await operations.EnsureOperationalTaskWeekAsync(request, default);
            var assignments = first.Tasks.ToDictionary(item => item.Id, item => (item.AssignedEmployeeId, item.EmployeeShiftId, item.Revision));
            var repeated = await operations.EnsureOperationalTaskWeekAsync(request with { WeekStart = monday.AddDays(2) }, default);
            var checklistCount = await context.PoolDutySchedules.AsNoTracking()
                .CountAsync(item => item.TaskType == PoolDutyTaskTypes.EquipmentChecklist &&
                    item.DutyDate >= anchor && item.DutyDate <= sunday);
            var measurementTasks = await context.PoolDutySchedules.AsNoTracking()
                .Where(item => item.TaskType == PoolDutyTaskTypes.Measurement &&
                    item.DutyDate >= anchor && item.DutyDate <= sunday)
                .OrderBy(item => item.DutyDate).ToListAsync();

            Assert.Equal(20, first.CreatedCount);
            Assert.Equal(1, first.ExistingCount);
            Assert.Equal(0, first.UnassignedCount);
            Assert.Equal(20, first.AssignedCount);
            Assert.Equal(monday, first.WeekStart);
            Assert.Equal(14, checklistCount);
            Assert.Equal(7, measurementTasks.Count);
            Assert.All(first.Tasks, item =>
            {
                var window = FixedShifts.FindById(item.ShiftId!.Value)!;
                Assert.Equal(LocalUtc(item.DutyDate, window.StartTime).AddMinutes(-30), item.ScheduledAtUtc);
                if (item.Status != "Cancelled") Assert.NotNull(item.EmployeeShiftId);
            });
            foreach (var day in first.Tasks.Where(item => item.ShiftId == FixedShifts.Morning.Id && item.Status != "Cancelled").GroupBy(item => item.DutyDate))
                Assert.Equal(day.Count(), day.Select(item => item.AssignedEmployeeId).Distinct().Count());
            Assert.All(first.Warnings, warning => Assert.Equal(FixedShifts.Afternoon.Id, warning.ShiftId));
            Assert.Equal("Cancelled", await context.PoolDutySchedules.AsNoTracking()
                .Where(item => item.Id == cancelledLegacyTask.Id).Select(item => item.Status).SingleAsync());
            Assert.Equal(0, repeated.CreatedCount);
            Assert.Equal(21, repeated.ExistingCount);
            Assert.Equal(0, repeated.AssignedCount);
            Assert.All(repeated.Tasks, item => Assert.Equal(assignments[item.Id], (item.AssignedEmployeeId, item.EmployeeShiftId, item.Revision)));
            Assert.Equal(1, await context.PoolDutyMeasurementRecurrences.AsNoTracking()
                .CountAsync(item => item.WeekStart == monday));
            Assert.Equal(21, await context.PoolDutySchedules.AsNoTracking()
                .CountAsync(item => item.TaskType != null && item.DutyDate >= anchor && item.DutyDate <= sunday));
        }
        finally
        {
            var configuration = await context.PoolDutyMeasurementRecurrences
                .SingleOrDefaultAsync(item => item.WeekStart == monday);
            var configurationId = configuration?.Id;
            var taskRows = await context.PoolDutySchedules.Where(item =>
                (configurationId.HasValue && item.MeasurementRecurrenceId == configurationId.Value) ||
                item.Id == cancelledLegacyTask.Id ||
                (item.TaskType == PoolDutyTaskTypes.EquipmentChecklist && item.DutyDate >= anchor && item.DutyDate <= sunday))
                .ToListAsync();
            context.PoolDutySchedules.RemoveRange(taskRows);
            await context.SaveChangesAsync();
            context.EmployeeShifts.RemoveRange(await context.EmployeeShifts
                .Where(item => item.WorkDate >= monday && item.WorkDate <= sunday).ToListAsync());
            context.StaffScheduleDeliveries.RemoveRange(await context.StaffScheduleDeliveries
                .Where(item => item.RecipientId == lifeguardId).ToListAsync());
            context.Notifications.RemoveRange(await context.Notifications.Where(item => item.UserId == lifeguardId).ToListAsync());
            await context.SaveChangesAsync();
            if (configuration is not null) context.PoolDutyMeasurementRecurrences.Remove(configuration);
            context.Employees.Remove(employee);
            context.Users.Remove(user);
            await context.SaveChangesAsync();
        }
    }

    private static DateTime LocalUtc(DateOnly date, TimeOnly time) =>
        new DateTimeOffset(date.ToDateTime(time), TimeSpan.FromHours(7)).UtcDateTime;

    [Fact]
    public async Task Single_lifeguard_prioritizes_measurement_but_does_not_revoke_a_valid_checklist()
    {
        await using var fixture = await StaffWorkPatternTestFixture.CreateAsync();
        var context = fixture.Context;
        var monday = new DateOnly(2090, 1, 2);
        monday = monday.AddDays(-((int)monday.DayOfWeek + 6) % 7);
        var roleId = await context.Roles.Where(item => item.Name == "LIFEGUARD").Select(item => item.Id).FirstAsync();
        var user = await context.Users.SingleAsync(item => item.Id == fixture.EmployeeId);
        user.RoleId = roleId;
        await context.SaveChangesAsync();
        var firstAssignment = await fixture.AddAssignmentAsync(monday, FixedShifts.Morning.Id);
        var nextAssignment = await fixture.AddAssignmentAsync(monday.AddDays(1), FixedShifts.Morning.Id);
        var existingChecklist = new PoolDutySchedule
        {
            Id = Guid.NewGuid(), DutyDate = monday.AddDays(1), ShiftId = FixedShifts.Morning.Id,
            TaskType = PoolDutyTaskTypes.EquipmentChecklist, InspectionWindow = PoolDutyInspectionWindows.Morning,
            ScheduledAtUtc = LocalUtc(monday.AddDays(1), FixedShifts.Morning.StartTime).AddMinutes(-30),
            DueAtUtc = LocalUtc(monday.AddDays(1), FixedShifts.Morning.EndTime),
            AssignedEmployeeId = fixture.EmployeeId, EmployeeShiftId = nextAssignment.Id,
            Status = "Scheduled", Revision = 4, CreatedAt = fixture.Clock.GetUtcNow().UtcDateTime,
            UpdatedAt = fixture.Clock.GetUtcNow().UtcDateTime
        };
        context.PoolDutySchedules.Add(existingChecklist);
        await context.SaveChangesAsync();
        var operations = new WaterQualityOperations(context, fixture.Clock);
        var result = await operations.EnsureOperationalTaskWeekAsync(new(monday) { ActorId = fixture.AdminId }, default);

        var firstMorning = result.Tasks.Where(item => item.DutyDate == monday && item.ShiftId == FixedShifts.Morning.Id).ToList();
        Assert.Equal(fixture.EmployeeId, Assert.Single(firstMorning, item => item.TaskType == PoolDutyTaskTypes.Measurement).AssignedEmployeeId);
        Assert.Equal("Unassigned", Assert.Single(firstMorning, item => item.TaskType == PoolDutyTaskTypes.EquipmentChecklist).Status);
        Assert.Equal("Unassigned", Assert.Single(result.Tasks, item => item.DutyDate == monday.AddDays(1) && item.TaskType == PoolDutyTaskTypes.Measurement).Status);
        var preserved = Assert.Single(result.Tasks, item => item.Id == existingChecklist.Id);
        Assert.Equal(fixture.EmployeeId, preserved.AssignedEmployeeId);
        Assert.Equal(4, preserved.Revision);
        Assert.Equal(19, result.UnassignedCount);
        Assert.Contains(result.Warnings, item => item.Date == monday && item.LifeguardCount == 1 && item.SalesOrAdminCount == 0);

        // Filling new work must not move either valid assignment.
        var additionalId = await fixture.AddReplacementEmployeeAsync();
        var additionalUser = await context.Users.SingleAsync(item => item.Id == additionalId);
        additionalUser.RoleId = roleId;
        await context.SaveChangesAsync();
        await fixture.AddAssignmentAsync(monday, FixedShifts.Morning.Id, employeeId: additionalId);
        var repeated = await operations.EnsureOperationalTaskWeekAsync(new(monday) { ActorId = fixture.AdminId }, default);
        Assert.Equal(0, repeated.CreatedCount);
        Assert.Equal(1, repeated.AssignedCount);
        Assert.Equal(additionalId, Assert.Single(repeated.Tasks, item => item.DutyDate == monday &&
            item.ShiftId == FixedShifts.Morning.Id && item.TaskType == PoolDutyTaskTypes.EquipmentChecklist).AssignedEmployeeId);
        Assert.Equal(fixture.EmployeeId, Assert.Single(repeated.Tasks, item => item.DutyDate == monday && item.TaskType == PoolDutyTaskTypes.Measurement).AssignedEmployeeId);
        firstAssignment.Status = "Cancelled";
        await context.SaveChangesAsync();
        var corrected = await operations.EnsureOperationalTaskWeekAsync(new(monday) { ActorId = fixture.AdminId }, default);
        var invalidated = Assert.Single(corrected.Tasks, item => item.DutyDate == monday && item.TaskType == PoolDutyTaskTypes.Measurement);
        Assert.Null(invalidated.AssignedEmployeeId);
        Assert.Null(invalidated.EmployeeShiftId);
        Assert.Equal("Unassigned", invalidated.Status);
        Assert.Equal(additionalId, Assert.Single(corrected.Tasks, item => item.DutyDate == monday &&
            item.ShiftId == FixedShifts.Morning.Id && item.TaskType == PoolDutyTaskTypes.EquipmentChecklist).AssignedEmployeeId);
    }

    [Fact]
    public async Task Current_week_skips_ended_shifts_and_concurrent_worker_does_not_duplicate_tasks()
    {
        var date = new DateOnly(2091, 2, 5);
        var monday = date.AddDays(-((int)date.DayOfWeek + 6) % 7);
        date = monday.AddDays(2);
        await using var fixture = await StaffWorkPatternTestFixture.CreateAsync(new DateTimeOffset(
            LocalUtc(date, FixedShifts.Morning.EndTime).AddMinutes(1)));
        await using var secondContext = new SmartPool.Infrastructure.Persistence.DbContext.SmartPoolDbContext(
            await IntegrationTestDatabase.CreateOptionsAsync());
        var first = new WaterQualityOperations(fixture.Context, fixture.Clock);
        var second = new WaterQualityOperations(secondContext, fixture.Clock);
        var request = new EnsureOperationalTaskWeekCommand(monday) { ActorId = fixture.AdminId };
        var responses = await Task.WhenAll(first.EnsureOperationalTaskWeekAsync(request, default),
            second.EnsureOperationalTaskWeekAsync(request, default));
        // Wednesday morning has ended; the afternoon keeps one EquipmentChecklist task; Thursday through Sunday have three each.
        Assert.Equal(13, responses.Sum(item => item.CreatedCount));
        Assert.All(responses, response => Assert.DoesNotContain(response.Tasks,
            item => item.DutyDate < date || (item.DutyDate == date && item.ShiftId == FixedShifts.Morning.Id)));
        await Task.WhenAll(first.MaterializeDueOperationalTasksAsync(default), second.EnsureOperationalTaskWeekAsync(request, default));
        var rows = await fixture.Context.PoolDutySchedules.AsNoTracking()
            .Where(item => item.DutyDate >= monday && item.DutyDate <= monday.AddDays(6)).ToListAsync();
        Assert.Equal(13, rows.Count);
        Assert.Equal(rows.Count, rows.Select(item => (item.DutyDate, item.ShiftId, item.TaskType)).Distinct().Count());
        var summary = await first.GetOperationalTaskWeekConfigurationAsync(monday, default);
        Assert.Equal(0, summary!.MissingCount);
        Assert.Equal(13, summary.UnassignedCount);
    }

    [Fact]
    public async Task Due_notice_is_queued_once_and_cancelled_task_is_skipped()
    {
        var dutyDate = new DateOnly(1900, 1, 1).AddDays(Random.Shared.Next(1, 365));
        var utcNow = new DateTimeOffset(dutyDate.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc));
        await using var fixture = await StaffWorkPatternTestFixture.CreateAsync(utcNow);
        var context = fixture.Context;
        var now = fixture.Clock.GetUtcNow().UtcDateTime;
        var taskIds = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };
        var tasks = new[]
        {
            new PoolDutySchedule
            {
                Id = taskIds[0], TaskType = PoolDutyTaskTypes.EquipmentChecklist,
                InspectionWindow = PoolDutyInspectionWindows.Morning, DutyDate = fixture.Today,
                ScheduledAtUtc = now.AddHours(-4), DueAtUtc = now.AddHours(-1),
                Status = "Unassigned", UnassignedReason = "ADMIN_ASSIGNMENT_REQUIRED", Revision = 1,
                CreatedBy = fixture.AdminId, CreatedAt = now, UpdatedAt = now
            },
            new PoolDutySchedule
            {
                Id = taskIds[1], TaskType = PoolDutyTaskTypes.EquipmentChecklist,
                InspectionWindow = PoolDutyInspectionWindows.Afternoon, DutyDate = fixture.Today,
                ScheduledAtUtc = now.AddHours(-1), DueAtUtc = now.AddHours(-1),
                Status = "Unassigned", UnassignedReason = "ADMIN_ASSIGNMENT_REQUIRED", Revision = 1,
                CreatedBy = fixture.AdminId, CreatedAt = now, UpdatedAt = now
            },
            new PoolDutySchedule
            {
                Id = taskIds[2], TaskType = PoolDutyTaskTypes.Measurement, DutyDate = fixture.Today,
                ScheduledAtUtc = now.AddHours(-2), Status = "Cancelled", Revision = 1,
                CreatedBy = fixture.AdminId, CreatedAt = now, UpdatedAt = now
            }
        };
        context.PoolDutySchedules.AddRange(tasks);
        await context.SaveChangesAsync();

        try
        {
            var operations = new WaterQualityOperations(context, fixture.Clock);
            await operations.MaterializeDueOperationalTasksAsync(default);
            var dueDeliveries = await context.StaffScheduleDeliveries.AsNoTracking()
                .CountAsync(item => taskIds.Take(2).Contains(item.OperationId) && item.Channel == "EMAIL");
            var cancelledDeliveries = await context.StaffScheduleDeliveries.AsNoTracking()
                .CountAsync(item => item.OperationId == taskIds[2] && item.Channel == "EMAIL");
            Assert.All(tasks.Take(2), item => Assert.NotNull(item.DueNoticeSentAtUtc));
            Assert.Null(tasks[2].DueNoticeSentAtUtc);
            Assert.True(dueDeliveries > 0);
            Assert.Equal(0, cancelledDeliveries);

            await operations.MaterializeDueOperationalTasksAsync(default);
            var repeatedDueDeliveries = await context.StaffScheduleDeliveries.AsNoTracking()
                .CountAsync(item => taskIds.Take(2).Contains(item.OperationId) && item.Channel == "EMAIL");
            Assert.Equal(dueDeliveries, repeatedDueDeliveries);
        }
        finally
        {
            var deliveries = await context.StaffScheduleDeliveries
                .Where(item => taskIds.Contains(item.OperationId)).ToListAsync();
            context.StaffScheduleDeliveries.RemoveRange(deliveries);
            var notifications = await context.Notifications.Where(item =>
                item.Type == "STAFF_TASK" && item.CreatedAt == now).ToListAsync();
            context.Notifications.RemoveRange(notifications);
            context.PoolDutySchedules.RemoveRange(tasks);
            await context.SaveChangesAsync();
        }
    }
}
