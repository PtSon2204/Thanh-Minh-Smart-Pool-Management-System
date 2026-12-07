using Microsoft.EntityFrameworkCore;
using SmartPool.Application.Features.ManageWaterQuality.OperationalTasks;
using SmartPool.Domain.Entities;
using SmartPool.Infrastructure.Persistence.Repositories.WaterQuality;
using SmartPool.IntegrationTests.ManageStaffs;
using SmartPool.Domain.Constants;

namespace SmartPool.IntegrationTests;

public sealed class OperationalTaskExecutionIntegrationTests
{
    [Fact]
    public async Task Generated_measurement_supports_scheduled_pre_shift_time_without_relaxing_submission_guards()
    {
        await using var fixture = await StaffWorkPatternTestFixture.CreateAsync();
        var context = fixture.Context;
        var monday = new DateOnly(2092, 3, 3);
        monday = monday.AddDays(-((int)monday.DayOfWeek + 6) % 7);
        var user = await context.Users.SingleAsync(item => item.Id == fixture.EmployeeId);
        user.RoleId = await context.Roles.Where(item => item.Name == "LIFEGUARD").Select(item => item.Id).FirstAsync();
        await context.SaveChangesAsync();
        await fixture.AddAssignmentAsync(monday, FixedShifts.Afternoon.Id);
        var operations = new WaterQualityOperations(context, fixture.Clock);
        var request = new EnsureOperationalTaskWeekCommand(monday) { ActorId = fixture.AdminId };
        var prepared = await operations.EnsureOperationalTaskWeekAsync(request, default);
        var measurement = Assert.Single(prepared.Tasks, item => item.DutyDate == monday && item.TaskType == PoolDutyTaskTypes.Measurement);
        var checklist = Assert.Single(prepared.Tasks, item => item.DutyDate == monday && item.TaskType == PoolDutyTaskTypes.EquipmentChecklist &&
            item.ShiftId == FixedShifts.Afternoon.Id);
        Assert.Contains(await operations.GetOperationalTaskAssigneesAsync(checklist.Id, default),
            item => item.EmployeeId == fixture.EmployeeId && item.ShiftId == FixedShifts.Afternoon.Id);
        var authorization = new OperationalTaskExecutionAuthorization(false, true, false, measurement.Revision, fixture.EmployeeId);
        var scheduled = measurement.ScheduledAtUtc!.Value;
        fixture.Clock.Now = new DateTimeOffset(scheduled.AddSeconds(-1));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => operations.CreateWaterQualityLogAsync(
            CreateLog(measurement.Id, fixture.EmployeeId, fixture.Clock.Now.UtcDateTime, "WithinLimits"), default, authorization));
        fixture.Clock.Now = new DateTimeOffset(monday.ToDateTime(FixedShifts.Afternoon.EndTime), TimeSpan.FromHours(7));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => operations.CreateWaterQualityLogAsync(
            CreateLog(measurement.Id, fixture.EmployeeId, fixture.Clock.Now.UtcDateTime, "WithinLimits"), default, authorization));
        fixture.Clock.Now = new DateTimeOffset(scheduled);
        await Assert.ThrowsAsync<InvalidOperationException>(() => operations.CreateWaterQualityLogAsync(
            CreateLog(measurement.Id, fixture.EmployeeId, scheduled, "WithinLimits"), default,
            authorization with { ExpectedTaskRevision = measurement.Revision - 1 }));
        var log = CreateLog(measurement.Id, fixture.EmployeeId, scheduled, "WithinLimits");
        await operations.CreateWaterQualityLogAsync(log, default, authorization);
        var repeated = await operations.EnsureOperationalTaskWeekAsync(request, default);
        var saved = Assert.Single(repeated.Tasks, item => item.Id == measurement.Id);
        Assert.Equal("Completed", saved.Status);
        Assert.Equal(log.Id, saved.WaterQualityLogId);
        Assert.Equal(fixture.EmployeeId, saved.AssignedEmployeeId);
        Assert.Equal(1, await context.WaterQualityLogs.CountAsync(item => item.OperationalTaskId == measurement.Id));
    }

    [Fact]
    public async Task Confirmed_admin_completes_unassigned_measurement_and_records_actor_audit()
    {
        await using var fixture = await StaffWorkPatternTestFixture.CreateAsync();
        var context = fixture.Context;
        var now = fixture.Clock.GetUtcNow().UtcDateTime;
        var task = CreateUnassignedMeasurementTask(fixture, now);
        var log = CreateLog(task.Id, fixture.AdminId, now, "WithinLimits");
        context.PoolDutySchedules.Add(task);
        await context.SaveChangesAsync();

        try
        {
            var operations = new WaterQualityOperations(context, fixture.Clock);
            await operations.CreateWaterQualityLogAsync(log, default,
                new OperationalTaskExecutionAuthorization(true, false, true, task.Revision, null));

            var savedTask = await context.PoolDutySchedules.AsNoTracking().SingleAsync(item => item.Id == task.Id);
            var savedLog = await context.WaterQualityLogs.AsNoTracking().SingleAsync(item => item.Id == log.Id);
            Assert.Equal("Completed", savedTask.Status);
            Assert.Null(savedTask.AssignedEmployeeId);
            Assert.Equal(2, savedTask.Revision);
            Assert.Equal(fixture.AdminId, savedLog.InspectedBy);
            Assert.Equal(fixture.AdminId, savedTask.LastExecutedBy);
            Assert.Null(savedTask.LastExecutionAssigneeId);
            Assert.True(savedTask.LastExecutionWasAdminOverride);
            Assert.Equal(log.Id, savedTask.WaterQualityLogId);
        }
        finally
        {
            context.ChangeTracker.Clear();
            var logs = await context.WaterQualityLogs.Where(item => item.Id == log.Id).ToListAsync();
            var savedTask = await context.PoolDutySchedules.SingleAsync(item => item.Id == task.Id);
            context.WaterQualityLogs.RemoveRange(logs);
            await context.SaveChangesAsync();
            context.PoolDutySchedules.Remove(savedTask);
            await context.SaveChangesAsync();
        }
    }

    [Theory]
    [InlineData(false, 1L)]
    [InlineData(true, 0L)]
    public async Task Admin_cannot_execute_without_confirmation_or_with_stale_revision(
        bool confirmed, long expectedRevision)
    {
        await using var fixture = await StaffWorkPatternTestFixture.CreateAsync();
        var context = fixture.Context;
        var now = fixture.Clock.GetUtcNow().UtcDateTime;
        var task = CreateUnassignedMeasurementTask(fixture, now);
        task.Revision = 2;
        context.PoolDutySchedules.Add(task);
        await context.SaveChangesAsync();

        try
        {
            var operations = new WaterQualityOperations(context, fixture.Clock);
            await Assert.ThrowsAsync<InvalidOperationException>(() => operations.CreateWaterQualityLogAsync(
                CreateLog(task.Id, fixture.AdminId, now, "WithinLimits"), default,
                new OperationalTaskExecutionAuthorization(true, false, confirmed, expectedRevision, null)));
            Assert.False(await context.WaterQualityLogs.AnyAsync(item => item.OperationalTaskId == task.Id));
            var savedTask = await context.PoolDutySchedules.AsNoTracking().SingleAsync(item => item.Id == task.Id);
            Assert.Null(savedTask.LastExecutedBy);
        }
        finally
        {
            context.ChangeTracker.Clear();
            var savedTask = await context.PoolDutySchedules.SingleAsync(item => item.Id == task.Id);
            context.PoolDutySchedules.Remove(savedTask);
            await context.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task Admin_unsafe_measurement_keeps_original_assignee_on_cleaning_task()
    {
        await using var fixture = await StaffWorkPatternTestFixture.CreateAsync();
        var context = fixture.Context;
        var now = fixture.Clock.GetUtcNow().UtcDateTime;
        var lifeguardRoleId = await context.Roles.AsNoTracking()
            .Where(item => item.Name.ToUpper() == "LIFEGUARD" && item.IsDeleted != true)
            .Select(item => item.Id).FirstAsync();
        var lifeguardId = Guid.NewGuid();
        var suffix = Guid.NewGuid().ToString("N");
        var lifeguard = new User
        {
            Id = lifeguardId,
            Username = $"task-execution-{suffix}",
            Email = $"task-execution-{suffix}@example.test",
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
            User = lifeguard,
            JoinDate = fixture.Today,
            Status = "Working",
            CreatedAt = now,
            UpdatedAt = now
        };
        var assignment = new EmployeeShift
        {
            Id = Guid.NewGuid(),
            EmployeeId = lifeguardId,
            ShiftId = fixture.AfternoonShiftId,
            WorkDate = fixture.Today,
            Status = "Scheduled",
            CreatedAt = now,
            UpdatedAt = now
        };
        var task = CreateUnassignedMeasurementTask(fixture, now);
        task.AssignedEmployeeId = lifeguardId;
        task.PreferredEmployeeId = lifeguardId;
        task.EmployeeShiftId = assignment.Id;
        task.ShiftId = fixture.AfternoonShiftId;
        task.Status = "Scheduled";
        task.Revision = 3;
        var log = CreateLog(task.Id, fixture.AdminId, now, "Warning");
        context.Users.Add(lifeguard);
        context.Employees.Add(employee);
        context.EmployeeShifts.Add(assignment);
        context.PoolDutySchedules.Add(task);
        await context.SaveChangesAsync();

        try
        {
            var operations = new WaterQualityOperations(context, fixture.Clock);
            await operations.CreateWaterQualityLogAsync(log, default,
                new OperationalTaskExecutionAuthorization(true, false, true, task.Revision, lifeguardId));

            var savedTask = await context.PoolDutySchedules.AsNoTracking().SingleAsync(item => item.Id == task.Id);
            var followUp = await context.PoolDutySchedules.AsNoTracking()
                .SingleAsync(item => item.TriggerWaterQualityLogId == log.Id);
            Assert.Equal(lifeguardId, savedTask.AssignedEmployeeId);
            Assert.Equal(fixture.AdminId, savedTask.LastExecutedBy);
            Assert.Equal(lifeguardId, savedTask.LastExecutionAssigneeId);
            Assert.True(savedTask.LastExecutionWasAdminOverride);
            Assert.Equal(lifeguardId, followUp.AssignedEmployeeId);
            Assert.Equal(assignment.Id, followUp.EmployeeShiftId);
            Assert.Equal("InProgress", followUp.Status);
        }
        finally
        {
            context.ChangeTracker.Clear();
            var followUps = await context.PoolDutySchedules
                .Where(item => item.TriggerWaterQualityLogId == log.Id).ToListAsync();
            var logs = await context.WaterQualityLogs.Where(item => item.Id == log.Id).ToListAsync();
            var savedTask = await context.PoolDutySchedules.SingleAsync(item => item.Id == task.Id);
            var deliveries = await context.StaffScheduleDeliveries
                .Where(item => followUps.Select(followUp => followUp.Id).Contains(item.OperationId)).ToListAsync();
            var notifications = await context.Notifications.Where(item => item.UserId == lifeguardId).ToListAsync();
            context.StaffScheduleDeliveries.RemoveRange(deliveries);
            context.Notifications.RemoveRange(notifications);
            await context.SaveChangesAsync();
            context.PoolDutySchedules.RemoveRange(followUps);
            await context.SaveChangesAsync();
            context.WaterQualityLogs.RemoveRange(logs);
            await context.SaveChangesAsync();
            context.ChangeTracker.Clear();
            var taskToDelete = await context.PoolDutySchedules.SingleAsync(item => item.Id == task.Id);
            var assignmentToDelete = await context.EmployeeShifts.SingleAsync(item => item.Id == assignment.Id);
            var employeeToDelete = await context.Employees.SingleAsync(item => item.UserId == lifeguardId);
            var userToDelete = await context.Users.SingleAsync(item => item.Id == lifeguardId);
            context.PoolDutySchedules.Remove(taskToDelete);
            context.EmployeeShifts.Remove(assignmentToDelete);
            context.Employees.Remove(employeeToDelete);
            context.Users.Remove(userToDelete);
            await context.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task Confirmed_admin_completes_unassigned_checklist_with_actor_audit()
    {
        await using var fixture = await StaffWorkPatternTestFixture.CreateAsync();
        var context = fixture.Context;
        var now = fixture.Clock.GetUtcNow().UtcDateTime;
        var date = new DateOnly(2070, 1, 1).AddDays(Random.Shared.Next(0, 365 * 20));
        await EnsureFixedShiftAsync(context, FixedShifts.Morning);
        var task = new PoolDutySchedule
        {
            Id = Guid.NewGuid(),
            TaskType = PoolDutyTaskTypes.EquipmentChecklist,
            InspectionWindow = PoolDutyInspectionWindows.Morning,
            DutyDate = date,
            ScheduledAtUtc = date.ToDateTime(new TimeOnly(6, 0), DateTimeKind.Utc),
            DueAtUtc = date.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc),
            Status = "Unassigned",
            UnassignedReason = "ADMIN_ASSIGNMENT_REQUIRED",
            Revision = 4,
            CreatedBy = fixture.AdminId,
            CreatedAt = now,
            UpdatedAt = now
        };
        var inspection = new DailyInspection
        {
            Id = Guid.NewGuid(),
            InspectorId = fixture.AdminId,
            ShiftId = FixedShifts.Morning.Id,
            OperationalTaskId = task.Id,
            InspectionDate = date,
            InspectionTime = now,
            ItemsJson = "[]",
            OverallStatus = "Passed",
            CreatedAt = now,
            UpdatedAt = now
        };
        context.PoolDutySchedules.Add(task);
        await context.SaveChangesAsync();

        try
        {
            await using var transaction = await context.Database.BeginTransactionAsync();
            context.DailyInspections.Add(inspection);
            var operations = new WaterQualityOperations(context, fixture.Clock);
            await operations.CompleteOperationalChecklistTaskAsync(inspection,
                new OperationalTaskExecutionAuthorization(true, false, true, task.Revision, null), default);
            await transaction.CommitAsync();

            context.ChangeTracker.Clear();
            var savedTask = await context.PoolDutySchedules.AsNoTracking().SingleAsync(item => item.Id == task.Id);
            var savedInspection = await context.DailyInspections.AsNoTracking().SingleAsync(item => item.Id == inspection.Id);
            Assert.Equal("Completed", savedTask.Status);
            Assert.Null(savedTask.AssignedEmployeeId);
            Assert.Equal(5, savedTask.Revision);
            Assert.Equal(fixture.AdminId, savedInspection.InspectorId);
            Assert.Equal(fixture.AdminId, savedTask.LastExecutedBy);
            Assert.Null(savedTask.LastExecutionAssigneeId);
            Assert.True(savedTask.LastExecutionWasAdminOverride);
            Assert.Equal(inspection.Id, savedTask.DailyInspectionId);
        }
        finally
        {
            context.ChangeTracker.Clear();
            var inspections = await context.DailyInspections.Where(item => item.Id == inspection.Id).ToListAsync();
            var savedTask = await context.PoolDutySchedules.SingleAsync(item => item.Id == task.Id);
            savedTask.DailyInspectionId = null;
            await context.SaveChangesAsync();
            context.DailyInspections.RemoveRange(inspections);
            await context.SaveChangesAsync();
            context.PoolDutySchedules.Remove(savedTask);
            await context.SaveChangesAsync();
        }
    }

    [Theory]
    [InlineData(false, 4L)]
    [InlineData(true, 3L)]
    public async Task Checklist_rejects_unconfirmed_or_stale_admin_execution(bool confirmed, long expectedRevision)
    {
        await using var fixture = await StaffWorkPatternTestFixture.CreateAsync();
        var context = fixture.Context;
        var now = fixture.Clock.GetUtcNow().UtcDateTime;
        var date = new DateOnly(2070, 1, 1).AddDays(Random.Shared.Next(0, 365 * 20));
        await EnsureFixedShiftAsync(context, FixedShifts.Morning);
        var task = new PoolDutySchedule
        {
            Id = Guid.NewGuid(),
            TaskType = PoolDutyTaskTypes.EquipmentChecklist,
            InspectionWindow = PoolDutyInspectionWindows.Morning,
            DutyDate = date,
            ScheduledAtUtc = date.ToDateTime(new TimeOnly(6, 0), DateTimeKind.Utc),
            DueAtUtc = date.ToDateTime(new TimeOnly(12, 0), DateTimeKind.Utc),
            Status = "Unassigned",
            UnassignedReason = "ADMIN_ASSIGNMENT_REQUIRED",
            Revision = 4,
            CreatedBy = fixture.AdminId,
            CreatedAt = now,
            UpdatedAt = now
        };
        var inspection = new DailyInspection
        {
            Id = Guid.NewGuid(),
            InspectorId = fixture.AdminId,
            ShiftId = FixedShifts.Morning.Id,
            OperationalTaskId = task.Id,
            InspectionDate = date,
            InspectionTime = now,
            ItemsJson = "[]",
            OverallStatus = "Passed",
            CreatedAt = now,
            UpdatedAt = now
        };
        context.PoolDutySchedules.Add(task);
        await context.SaveChangesAsync();

        try
        {
            var operations = new WaterQualityOperations(context, fixture.Clock);
            await using var transaction = await context.Database.BeginTransactionAsync();
            context.DailyInspections.Add(inspection);
            await Assert.ThrowsAsync<InvalidOperationException>(() => operations.CompleteOperationalChecklistTaskAsync(
                inspection, new OperationalTaskExecutionAuthorization(true, false, confirmed, expectedRevision, null), default));
            await transaction.RollbackAsync();
            context.ChangeTracker.Clear();
            Assert.False(await context.DailyInspections.AnyAsync(item => item.Id == inspection.Id));
            var savedTask = await context.PoolDutySchedules.AsNoTracking().SingleAsync(item => item.Id == task.Id);
            Assert.Null(savedTask.LastExecutedBy);
        }
        finally
        {
            context.ChangeTracker.Clear();
            var savedTask = await context.PoolDutySchedules.SingleAsync(item => item.Id == task.Id);
            context.PoolDutySchedules.Remove(savedTask);
            await context.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task Three_day_deteriorating_trend_within_limits_schedules_next_day_duty_only()
    {
        await using var fixture = await StaffWorkPatternTestFixture.CreateAsync();
        var context = fixture.Context;
        var now = fixture.Clock.GetUtcNow().UtcDateTime;
        var dayMinus2 = new WaterQualityLog
        {
            Id = Guid.NewGuid(),
            InspectedBy = fixture.AdminId,
            InspectionTime = fixture.Today.AddDays(-2).ToDateTime(new TimeOnly(2, 0), DateTimeKind.Utc),
            PhValue = 7.7m,
            FreeChlorineMgL = 1.8m,
            IsWaterClear = true,
            Status = "WithinLimits",
            CreatedAt = now
        };
        var dayMinus1 = new WaterQualityLog
        {
            Id = Guid.NewGuid(),
            InspectedBy = fixture.AdminId,
            InspectionTime = fixture.Today.AddDays(-1).ToDateTime(new TimeOnly(2, 0), DateTimeKind.Utc),
            PhValue = 7.5m,
            FreeChlorineMgL = 1.8m,
            IsWaterClear = true,
            Status = "WithinLimits",
            CreatedAt = now
        };
        var todayLog = new WaterQualityLog
        {
            Id = Guid.NewGuid(),
            InspectedBy = fixture.AdminId,
            InspectionTime = now,
            PhValue = 7.3m,
            FreeChlorineMgL = 1.8m,
            IsWaterClear = true,
            Status = "WithinLimits",
            CreatedAt = now
        };
        context.WaterQualityLogs.AddRange(dayMinus2, dayMinus1);
        await context.SaveChangesAsync();

        try
        {
            var operations = new WaterQualityOperations(context, fixture.Clock);
            var created = await operations.CreateWaterQualityLogAsync(todayLog, default, null);

            Assert.True(created.ThreeDayTrendDetected);
            Assert.NotNull(created.GeneratedNextDayDutyId);
            Assert.Equal(fixture.Today.AddDays(1), created.GeneratedNextDayDutyDate);

            var duties = await context.PoolDutySchedules.AsNoTracking()
                .Where(item => item.TriggerWaterQualityLogId == todayLog.Id)
                .ToListAsync();
            var nextDayDuty = Assert.Single(duties);
            Assert.Null(nextDayDuty.TaskType);
            Assert.Equal(fixture.Today.AddDays(1), nextDayDuty.DutyDate);
            Assert.Equal("Unassigned", nextDayDuty.Status);
        }
        finally
        {
            context.ChangeTracker.Clear();
            var generatedDuties = await context.PoolDutySchedules
                .Where(item => item.TriggerWaterQualityLogId == todayLog.Id).ToListAsync();
            context.PoolDutySchedules.RemoveRange(generatedDuties);
            await context.SaveChangesAsync();
            var logIds = new[] { dayMinus2.Id, dayMinus1.Id, todayLog.Id };
            var logs = await context.WaterQualityLogs.Where(item => logIds.Contains(item.Id)).ToListAsync();
            context.WaterQualityLogs.RemoveRange(logs);
            await context.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task Three_day_deteriorating_trend_with_danger_handles_same_day_without_next_day_duty()
    {
        await using var fixture = await StaffWorkPatternTestFixture.CreateAsync();
        var context = fixture.Context;
        var now = fixture.Clock.GetUtcNow().UtcDateTime;
        var dayMinus2 = new WaterQualityLog
        {
            Id = Guid.NewGuid(),
            InspectedBy = fixture.AdminId,
            InspectionTime = fixture.Today.AddDays(-2).ToDateTime(new TimeOnly(2, 0), DateTimeKind.Utc),
            PhValue = 7.7m,
            FreeChlorineMgL = 1.8m,
            IsWaterClear = true,
            Status = "WithinLimits",
            CreatedAt = now
        };
        var dayMinus1 = new WaterQualityLog
        {
            Id = Guid.NewGuid(),
            InspectedBy = fixture.AdminId,
            InspectionTime = fixture.Today.AddDays(-1).ToDateTime(new TimeOnly(2, 0), DateTimeKind.Utc),
            PhValue = 7.5m,
            FreeChlorineMgL = 1.8m,
            IsWaterClear = true,
            Status = "WithinLimits",
            CreatedAt = now
        };
        var todayDangerLog = new WaterQualityLog
        {
            Id = Guid.NewGuid(),
            InspectedBy = fixture.AdminId,
            InspectionTime = now,
            PhValue = 6.5m,
            FreeChlorineMgL = 1.8m,
            IsWaterClear = true,
            Status = "Danger",
            CreatedAt = now
        };
        context.WaterQualityLogs.AddRange(dayMinus2, dayMinus1);
        await context.SaveChangesAsync();

        try
        {
            var operations = new WaterQualityOperations(context, fixture.Clock);
            var created = await operations.CreateWaterQualityLogAsync(todayDangerLog, default, null);

            Assert.True(created.ThreeDayTrendDetected);
            Assert.Null(created.GeneratedNextDayDutyId);
            Assert.Null(created.GeneratedNextDayDutyDate);

            var duties = await context.PoolDutySchedules.AsNoTracking()
                .Where(item => item.TriggerWaterQualityLogId == todayDangerLog.Id)
                .ToListAsync();
            var cleaningDuty = Assert.Single(duties);
            Assert.Equal(PoolDutyTaskTypes.Cleaning, cleaningDuty.TaskType);
            Assert.Equal(fixture.Today, cleaningDuty.DutyDate);
            Assert.Equal("Unassigned", cleaningDuty.Status);

            var nextDayTrendExists = await context.PoolDutySchedules.AsNoTracking()
                .AnyAsync(item => item.TaskType == null && item.DutyDate == fixture.Today.AddDays(1)
                    && item.TriggerWaterQualityLogId == todayDangerLog.Id);
            Assert.False(nextDayTrendExists);

            var analytics = await operations.GetWaterQualityAnalyticsAsync(
                new SmartPool.Application.Features.ManageWaterQuality.Queries.GetWaterQualityAnalytics.GetWaterQualityAnalyticsQuery
                {
                    FromDate = dayMinus2.InspectionTime.AddHours(-1),
                    ToDate = now.AddHours(1)
                }, default);
            Assert.NotNull(analytics.LatestLog);
            Assert.Equal(todayDangerLog.Id, analytics.LatestLog!.Id);
            Assert.Equal("Danger", analytics.LatestLog.Status);
            Assert.NotNull(analytics.ThreeDayTrend);
            Assert.True(analytics.ThreeDayTrend!.IsDeteriorating);
            Assert.True(analytics.ThreeDayTrend.RequiresImmediateHandling);
            Assert.Null(analytics.ThreeDayTrend.NextDayDutyDate);
        }
        finally
        {
            context.ChangeTracker.Clear();
            var duties = await context.PoolDutySchedules
                .Where(item => item.TriggerWaterQualityLogId == todayDangerLog.Id).ToListAsync();
            var dutyIds = duties.Select(item => item.Id).ToArray();
            var deliveries = await context.StaffScheduleDeliveries
                .Where(item => dutyIds.Contains(item.OperationId)).ToListAsync();
            var notifications = await context.Notifications
                .Where(item => item.CreatedAt == now && item.Type == "STAFF_TASK").ToListAsync();
            context.StaffScheduleDeliveries.RemoveRange(deliveries);
            context.Notifications.RemoveRange(notifications);
            await context.SaveChangesAsync();
            context.PoolDutySchedules.RemoveRange(duties);
            await context.SaveChangesAsync();
            var logIds = new[] { dayMinus2.Id, dayMinus1.Id, todayDangerLog.Id };
            var logs = await context.WaterQualityLogs.Where(item => logIds.Contains(item.Id)).ToListAsync();
            context.WaterQualityLogs.RemoveRange(logs);
            await context.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task Three_day_deteriorating_task_linked_danger_measurement_handles_today_without_next_day_duty()
    {
        await using var fixture = await StaffWorkPatternTestFixture.CreateAsync();
        var context = fixture.Context;
        var now = fixture.Clock.GetUtcNow().UtcDateTime;
        var lifeguardRoleId = await context.Roles.AsNoTracking()
            .Where(item => item.Name.ToUpper() == "LIFEGUARD" && item.IsDeleted != true)
            .Select(item => item.Id).FirstAsync();
        var lifeguardId = Guid.NewGuid();
        var suffix = Guid.NewGuid().ToString("N");
        var lifeguard = new User
        {
            Id = lifeguardId,
            Username = $"wq-trend-lg-{suffix}",
            Email = $"wq-trend-lg-{suffix}@example.test",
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
            User = lifeguard,
            JoinDate = fixture.Today,
            Status = "Working",
            CreatedAt = now,
            UpdatedAt = now
        };
        var assignment = new EmployeeShift
        {
            Id = Guid.NewGuid(),
            EmployeeId = lifeguardId,
            ShiftId = fixture.AfternoonShiftId,
            WorkDate = fixture.Today,
            Status = "Scheduled",
            CreatedAt = now,
            UpdatedAt = now
        };
        var task = CreateUnassignedMeasurementTask(fixture, now);
        task.AssignedEmployeeId = lifeguardId;
        task.PreferredEmployeeId = lifeguardId;
        task.EmployeeShiftId = assignment.Id;
        task.ShiftId = fixture.AfternoonShiftId;
        task.Status = "Scheduled";
        task.Revision = 1;

        var dayMinus2 = new WaterQualityLog
        {
            Id = Guid.NewGuid(),
            InspectedBy = lifeguardId,
            InspectionTime = fixture.Today.AddDays(-2).ToDateTime(new TimeOnly(2, 0), DateTimeKind.Utc),
            PhValue = 7.7m,
            FreeChlorineMgL = 1.8m,
            IsWaterClear = true,
            Status = "WithinLimits",
            CreatedAt = now
        };
        var dayMinus1 = new WaterQualityLog
        {
            Id = Guid.NewGuid(),
            InspectedBy = lifeguardId,
            InspectionTime = fixture.Today.AddDays(-1).ToDateTime(new TimeOnly(2, 0), DateTimeKind.Utc),
            PhValue = 7.5m,
            FreeChlorineMgL = 1.8m,
            IsWaterClear = true,
            Status = "WithinLimits",
            CreatedAt = now
        };
        var log = new WaterQualityLog
        {
            Id = Guid.NewGuid(),
            OperationalTaskId = task.Id,
            InspectedBy = lifeguardId,
            InspectionTime = now,
            PhValue = 6.5m,
            FreeChlorineMgL = 1.8m,
            IsWaterClear = true,
            Status = "Danger",
            CreatedAt = now
        };

        context.Users.Add(lifeguard);
        context.Employees.Add(employee);
        context.EmployeeShifts.Add(assignment);
        context.PoolDutySchedules.Add(task);
        context.WaterQualityLogs.AddRange(dayMinus2, dayMinus1);
        await context.SaveChangesAsync();

        try
        {
            var operations = new WaterQualityOperations(context, fixture.Clock);
            var created = await operations.CreateWaterQualityLogAsync(log, default,
                new OperationalTaskExecutionAuthorization(false, true, false, null, null));

            Assert.True(created.ThreeDayTrendDetected);
            Assert.Null(created.GeneratedNextDayDutyId);
            Assert.Null(created.GeneratedNextDayDutyDate);

            var duties = await context.PoolDutySchedules.AsNoTracking()
                .Where(item => item.TriggerWaterQualityLogId == log.Id)
                .ToListAsync();
            var cleaningDuty = Assert.Single(duties);
            Assert.Equal(PoolDutyTaskTypes.Cleaning, cleaningDuty.TaskType);
            Assert.Equal(fixture.Today, cleaningDuty.DutyDate);
            Assert.Equal("InProgress", cleaningDuty.Status);
            Assert.Equal(lifeguardId, cleaningDuty.AssignedEmployeeId);
        }
        finally
        {
            context.ChangeTracker.Clear();
            var followUps = await context.PoolDutySchedules
                .Where(item => item.TriggerWaterQualityLogId == log.Id).ToListAsync();
            var deliveries = await context.StaffScheduleDeliveries
                .Where(item => followUps.Select(f => f.Id).Contains(item.OperationId)).ToListAsync();
            var notifications = await context.Notifications.Where(item => item.UserId == lifeguardId).ToListAsync();
            context.StaffScheduleDeliveries.RemoveRange(deliveries);
            context.Notifications.RemoveRange(notifications);
            await context.SaveChangesAsync();
            context.PoolDutySchedules.RemoveRange(followUps);
            await context.SaveChangesAsync();
            var logIds = new[] { dayMinus2.Id, dayMinus1.Id, log.Id };
            var logs = await context.WaterQualityLogs.Where(item => logIds.Contains(item.Id)).ToListAsync();
            var savedTask = await context.PoolDutySchedules.SingleAsync(item => item.Id == task.Id);
            savedTask.WaterQualityLogId = null;
            await context.SaveChangesAsync();
            context.WaterQualityLogs.RemoveRange(logs);
            await context.SaveChangesAsync();
            context.PoolDutySchedules.Remove(savedTask);
            await context.SaveChangesAsync();
            context.ChangeTracker.Clear();
            var assignmentToDelete = await context.EmployeeShifts.SingleAsync(item => item.Id == assignment.Id);
            var employeeToDelete = await context.Employees.SingleAsync(item => item.UserId == lifeguardId);
            var userToDelete = await context.Users.SingleAsync(item => item.Id == lifeguardId);
            context.EmployeeShifts.Remove(assignmentToDelete);
            context.Employees.Remove(employeeToDelete);
            context.Users.Remove(userToDelete);
            await context.SaveChangesAsync();
        }
    }

    private static PoolDutySchedule CreateUnassignedMeasurementTask(StaffWorkPatternTestFixture fixture, DateTime now) =>
        new()
        {
            Id = Guid.NewGuid(),
            TaskType = PoolDutyTaskTypes.Measurement,
            DutyDate = fixture.Today,
            ScheduledAtUtc = now.AddMinutes(-1),
            Status = "Unassigned",
            UnassignedReason = "NO_ELIGIBLE_WORK_SHIFT",
            Revision = 1,
            CreatedBy = fixture.AdminId,
            CreatedAt = now,
            UpdatedAt = now
        };

    private static WaterQualityLog CreateLog(Guid taskId, Guid actorId, DateTime now, string status) => new()
    {
        Id = Guid.NewGuid(),
        OperationalTaskId = taskId,
        InspectedBy = actorId,
        InspectionTime = now,
        PhValue = status == "Warning" ? 7.0m : 7.4m,
        FreeChlorineMgL = status == "Warning" ? 0.2m : 1.8m,
        IsWaterClear = true,
        Status = status,
        CreatedAt = now
    };

    private static async Task EnsureFixedShiftAsync(SmartPool.Infrastructure.Persistence.DbContext.SmartPoolDbContext context,
        FixedShiftDefinition definition)
    {
        if (await context.Shifts.AnyAsync(item => item.Id == definition.Id)) return;
        context.Shifts.Add(new Shift
        {
            Id = definition.Id,
            Name = definition.Name,
            StartTime = definition.StartTime,
            EndTime = definition.EndTime,
            IsActive = true
        });
        await context.SaveChangesAsync();
    }
}
