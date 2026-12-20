using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;
using MediatR;
using SmartPool.API.Authorization;
using SmartPool.API.Controllers;
using SmartPool.Application.Features.ManageStaffs.LeaveRequests;
using SmartPool.Domain.Entities;
using SmartPool.Domain.Constants;
using SmartPool.Application.Features.ManageStaffs;
using SmartPool.Application.Features.ManageStaffs.Commands.AssignShift;
using SmartPool.Application.Features.ManageStaffs.Commands.CancelShiftAssignment;
using SmartPool.Application.Features.ManageWaterQuality.OperationalTasks;
using SmartPool.Infrastructure.Persistence.Repositories.WaterQuality;

namespace SmartPool.IntegrationTests.ManageStaffs;

public sealed class StaffLeaveRequestIntegrationTests
{
    [Fact]
    public async Task AdminListShowsAllStatusesAndPrioritizesPendingBeforePagination()
    {
        await using var f = await StaffWorkPatternTestFixture.CreateAsync();
        var now = f.Clock.GetUtcNow().UtcDateTime;
        var pendingShift = await f.AddAssignmentAsync(f.Today.AddDays(1), f.MorningShiftId);
        var approvedShift = await f.AddAssignmentAsync(f.Today.AddDays(2), f.MorningShiftId);
        var pending = new StaffLeaveRequest { Id = Guid.NewGuid(), EmployeeId = f.EmployeeId, Scope = "Day", RequestedDate = f.Today.AddDays(1), EmployeeShiftIdsJson = System.Text.Json.JsonSerializer.Serialize(new[] { pendingShift.Id }), Reason = "Test pending", Status = "Pending", CreatedAtUtc = now.AddMinutes(-2) };
        var approved = new StaffLeaveRequest { Id = Guid.NewGuid(), EmployeeId = f.EmployeeId, Scope = "Day", RequestedDate = f.Today.AddDays(2), EmployeeShiftIdsJson = System.Text.Json.JsonSerializer.Serialize(new[] { approvedShift.Id }), Reason = "Test approved", Status = "Approved", CreatedAtUtc = now, DecisionActorId = f.AdminId, DecisionAtUtc = now };
        f.Context.StaffLeaveRequests.AddRange(pending, approved);
        await f.Context.SaveChangesAsync();
        try
        {
            var first = await f.Operations.ListStaffLeaveRequestsAsync(new(EmployeeId: f.EmployeeId, PageIndex: 1, PageSize: 1), default);
            var second = await f.Operations.ListStaffLeaveRequestsAsync(new(EmployeeId: f.EmployeeId, PageIndex: 2, PageSize: 1), default);
            var filtered = await f.Operations.ListStaffLeaveRequestsAsync(new(Status: "Approved", EmployeeId: f.EmployeeId), default);
            Assert.Equal(2, first.TotalCount);
            Assert.Equal(pending.Id, Assert.Single(first.Items).Id);
            Assert.Equal(approved.Id, Assert.Single(second.Items).Id);
            Assert.Equal(approved.Id, Assert.Single(filtered.Items).Id);
        }
        finally
        {
            await f.Context.StaffLeaveRequests.Where(x => x.Id == pending.Id || x.Id == approved.Id).ExecuteDeleteAsync();
        }
    }
    [Fact]
    public async Task Submission_rejects_started_shift_and_accepts_future_shift()
    {
        await using var f = await StaffWorkPatternTestFixture.CreateAsync(new DateTimeOffset(2026, 11, 6, 8, 0, 0, TimeSpan.Zero));
        var started = await f.AddAssignmentAsync(f.Today, f.MorningShiftId);
        var error = await Assert.ThrowsAsync<StaffConflictException>(() => f.Operations.SubmitStaffLeaveRequestAsync(
            new SubmitStaffLeaveRequestCommand { EmployeeId = f.EmployeeId, Scope = "Shift", EmployeeShiftId = started.Id, Reason = "Started" }, default));
        Assert.Contains("chưa bắt đầu", error.Message);
        var future = await f.AddAssignmentAsync(f.Today.AddDays(1), f.MorningShiftId);
        var response = await f.Operations.SubmitStaffLeaveRequestAsync(
            new SubmitStaffLeaveRequestCommand { EmployeeId = f.EmployeeId, Scope = "Shift", EmployeeShiftId = future.Id, Reason = "Future" }, default);
        Assert.Equal("Pending", response.Status);
    }

    [Fact]
    public async Task InvalidLeaveDecisionIsRejectedBeforeMutation()
    {
        await using var f = await StaffWorkPatternTestFixture.CreateAsync();
        var date = f.Today.AddDays(3);
        var source = await f.AddAssignmentAsync(date, f.MorningShiftId);
        var request = await f.Operations.SubmitStaffLeaveRequestAsync(new SubmitStaffLeaveRequestCommand
            { EmployeeId = f.EmployeeId, Scope = "Shift", EmployeeShiftId = source.Id, Reason = "Invalid decision regression" }, default);
        var handler = new DecideStaffLeaveRequestHandler(f.Operations, new DecideStaffLeaveRequestValidator());
        await Assert.ThrowsAsync<ValidationException>(() => handler.Handle(new(request.Id, "Accept") { ActorId = f.AdminId }, default));
        Assert.Equal("Pending", (await f.Context.StaffLeaveRequests.AsNoTracking().SingleAsync(x => x.Id == request.Id)).Status);
        Assert.Equal("Scheduled", (await f.Context.EmployeeShifts.AsNoTracking().SingleAsync(x => x.Id == source.Id)).Status);
        var approved = await handler.Handle(new(request.Id, "Approve") { ActorId = f.AdminId }, default);
        Assert.Equal("Approved", approved.Status);
    }
    [Fact]
    public async Task B3_approval_does_not_hold_shift_advisory_while_waiting_for_work_pattern_employee_row()
    {
        await using var approver = await StaffWorkPatternTestFixture.CreateAsync();
        await using var patternWriter = await StaffWorkPatternTestFixture.CreateAsync();
        var date = new DateOnly(2094, 11, 8);
        var source = await approver.AddAssignmentAsync(date, FixedShifts.Morning.Id);
        await patternWriter.AddAssignmentAsync(date, FixedShifts.Morning.Id);
        var request = await approver.Operations.SubmitStaffLeaveRequestAsync(new SubmitStaffLeaveRequestCommand
        { EmployeeId = approver.EmployeeId, Scope = "Shift", EmployeeShiftId = source.Id, Reason = "Busy" }, default);
        await approver.Context.Database.OpenConnectionAsync();
        var pid = ((Npgsql.NpgsqlConnection)approver.Context.Database.GetDbConnection()).ProcessID;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var patternTransaction = await patternWriter.Context.Database.BeginTransactionAsync(timeout.Token);
        // Reproduce the existing work-pattern employee-row -> shift-advisory order.
        await patternWriter.Context.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT user_id FROM smart_pool.employees WHERE user_id = {patternWriter.EmployeeId} FOR UPDATE", timeout.Token);
        var approval = approver.Operations.DecideStaffLeaveRequestAsync(
            new(request.Id, "Approve") { ActorId = approver.AdminId }, timeout.Token);
        try
        {
            var waiting = false;
            var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
            while (!waiting && DateTimeOffset.UtcNow < deadline)
            {
                if (approval.IsCompleted) await approval;
                // pg_stat_activity is cached within this open transaction. Refresh each observation.
                await patternWriter.Context.Database.ExecuteSqlRawAsync("SELECT pg_stat_clear_snapshot()", timeout.Token);
                waiting = await patternWriter.Context.Database.SqlQuery<int>($"""
                    SELECT count(*)::int AS "Value" FROM pg_stat_activity WHERE pid = {pid}
                    AND wait_event_type = 'Lock' AND query LIKE '%employees%UPDATE%'
                    """).SingleAsync(timeout.Token) > 0;
                if (!waiting) await Task.Delay(20, timeout.Token);
            }
            Assert.True(waiting, "Approval did not wait on the held employee row.");
            using var shiftTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await patternWriter.Context.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({$"shift:{FixedShifts.Morning.Id}"}, 0))", shiftTimeout.Token);
            await patternTransaction.CommitAsync(timeout.Token);
            Assert.Equal("Approved", (await approval).Status);
        }
        catch
        {
            timeout.Cancel();
            await patternTransaction.RollbackAsync();
            try { await approval; } catch { }
            throw;
        }
    }

    [Fact]
    public async Task B3_approval_racing_submission_preserves_a_committed_result_or_invalidates_the_old_assignment()
    {
        var now = new DateTimeOffset(2094, 11, 6, 22, 45, 0, TimeSpan.Zero);
        await using var f = await StaffWorkPatternTestFixture.CreateAsync(now);
        await using var submitter = await StaffWorkPatternTestFixture.CreateAsync(now);
        await MakeLifeguard(f, f.EmployeeId);
        var source = await f.AddAssignmentAsync(f.Today, FixedShifts.Morning.Id);
        var measurement = Recurring(source, PoolDutyTaskTypes.Measurement);
        f.Context.PoolDutySchedules.Add(measurement);
        await f.Context.SaveChangesAsync();
        var request = await f.Operations.SubmitStaffLeaveRequestAsync(new SubmitStaffLeaveRequestCommand
        { Scope = "Shift", EmployeeId = f.EmployeeId, EmployeeShiftId = source.Id, Reason = "Busy" }, default);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var approval = f.Operations.DecideStaffLeaveRequestAsync(new(request.Id, "Approve") { ActorId = f.AdminId }, timeout.Token);
        var log = new WaterQualityLog
        {
            Id = Guid.NewGuid(), OperationalTaskId = measurement.Id, InspectedBy = f.EmployeeId,
            InspectionTime = now.UtcDateTime, CreatedAt = now.UtcDateTime, PhValue = 7.4m,
            FreeChlorineMgL = 1.8m, IsWaterClear = true, Status = "WithinLimits"
        };
        var submissionError = await Record.ExceptionAsync(() => new WaterQualityOperations(submitter.Context, submitter.Clock)
            .CreateWaterQualityLogAsync(log, timeout.Token,
                new OperationalTaskExecutionAuthorization(false, true, false, 1, f.EmployeeId)));
        Assert.Equal("Approved", (await approval).Status);
        f.Context.ChangeTracker.Clear();
        var saved = await f.Context.PoolDutySchedules.SingleAsync(x => x.Id == measurement.Id);
        if (submissionError is null)
        {
            Assert.Equal("Completed", saved.Status);
            Assert.Equal(f.EmployeeId, saved.AssignedEmployeeId);
            Assert.Equal(log.Id, saved.WaterQualityLogId);
        }
        else
        {
            Assert.True(submissionError is UnauthorizedAccessException or InvalidOperationException, submissionError.ToString());
            Assert.Equal("Unassigned", saved.Status);
            Assert.Null(saved.AssignedEmployeeId);
            Assert.False(await f.Context.WaterQualityLogs.AnyAsync(x => x.Id == log.Id));
        }
    }

    [Fact]
    public async Task B3_day_approval_uses_stored_ids_preserves_valid_checklist_and_replays_without_new_notices()
    {
        await using var f = await StaffWorkPatternTestFixture.CreateAsync();
        var date = new DateOnly(2094, 11, 1);
        await MakeLifeguard(f, f.EmployeeId);
        var morning = await f.AddAssignmentAsync(date, FixedShifts.Morning.Id);
        var afternoon = await f.AddAssignmentAsync(date, FixedShifts.Afternoon.Id);
        var request = await f.Operations.SubmitStaffLeaveRequestAsync(new SubmitStaffLeaveRequestCommand
        { EmployeeId = f.EmployeeId, Scope = "Day", Date = date, Reason = "Unavailable all day" }, default);
        var later = await f.AddAssignmentAsync(date, f.NightShiftId);
        var other = await f.AddReplacementEmployeeAsync();
        await MakeLifeguard(f, other);
        var otherMorning = await f.AddAssignmentAsync(date, FixedShifts.Morning.Id, employeeId: other);
        var measurement = Recurring(morning, PoolDutyTaskTypes.Measurement);
        var checklist = Recurring(otherMorning, PoolDutyTaskTypes.EquipmentChecklist);
        var afternoonTask = Recurring(afternoon, PoolDutyTaskTypes.EquipmentChecklist);
        f.Context.PoolDutySchedules.AddRange(measurement, checklist, afternoonTask);
        await f.Context.SaveChangesAsync();
        var approved = await f.Operations.DecideStaffLeaveRequestAsync(
            new(request.Id, "Approve") { ActorId = f.AdminId }, default);
        Assert.Equal("Approved", approved.Status);
        Assert.Equal(2, approved.TaskChanges!.Tasks.Count);
        Assert.All(approved.TaskChanges.Tasks, x => Assert.Equal("Unassigned", x.Status));
        Assert.NotEmpty(approved.TaskChanges.Warnings);
        await f.Context.Entry(morning).ReloadAsync();
        await f.Context.Entry(afternoon).ReloadAsync();
        Assert.Equal("Cancelled", morning.Status);
        Assert.Equal("Cancelled", afternoon.Status);
        Assert.Equal(request.Id, morning.StaffLeaveRequestId);
        Assert.Equal("Unavailable all day", morning.CancellationReason);
        Assert.Equal(f.AdminId, morning.CancelledBy);
        Assert.Equal("Scheduled", later.Status);
        Assert.Equal(other, checklist.AssignedEmployeeId);
        Assert.Equal(1, checklist.Revision);
        var notices = await f.Context.Notifications.CountAsync(x => x.UserId == f.EmployeeId);
        var replay = await f.Operations.DecideStaffLeaveRequestAsync(new(request.Id, "Approve") { ActorId = f.AdminId }, default);
        Assert.Equal(approved.DecisionAtUtc, replay.DecisionAtUtc);
        Assert.Equal(notices, await f.Context.Notifications.CountAsync(x => x.UserId == f.EmployeeId));
        await Assert.ThrowsAsync<StaffConflictException>(() => f.Operations.DecideStaffLeaveRequestAsync(
            new(request.Id, "Reject") { ActorId = f.AdminId }, default));
    }

    [Fact]
    public async Task RefillRejectsDifferentRole()
    {
        await using var f = await StaffWorkPatternTestFixture.CreateAsync(new DateTimeOffset(2094, 11, 4, 0, 0, 0, TimeSpan.Zero));
        var source = await f.AddAssignmentAsync(f.Today, FixedShifts.Morning.Id);
        var target = await f.AddReplacementEmployeeAsync();
        await MakeLifeguard(f, target);
        await f.Operations.CancelAssignmentAsync(new CancelShiftAssignmentCommand
        { Id = source.Id, Reason = "Absent", ActorId = f.AdminId }, default);
        await Assert.ThrowsAsync<StaffConflictException>(() => f.Operations.AssignShiftAsync(new AssignShiftCommand
        { EmployeeId = target, ShiftId = source.ShiftId, WorkDate = f.Today, CancelledAssignmentId = source.Id, ActorId = f.AdminId }, default));
        Assert.False(await f.Context.EmployeeShifts.AnyAsync(x => x.EmployeeId == target && x.ShiftId == source.ShiftId && x.WorkDate == f.Today));
        Assert.False((await f.Context.EmployeeShifts.AsNoTracking().SingleAsync(x => x.Id == source.Id)).RefillClosed);
    }

    [Fact]
    public async Task B3_day_approval_rolls_back_all_shifts_when_one_has_attendance()
    {
        await using var f = await StaffWorkPatternTestFixture.CreateAsync();
        var date = new DateOnly(2094, 11, 2);
        var first = await f.AddAssignmentAsync(date, f.MorningShiftId);
        var second = await f.AddAssignmentAsync(date, f.AfternoonShiftId);
        var request = await f.Operations.SubmitStaffLeaveRequestAsync(new SubmitStaffLeaveRequestCommand
        { EmployeeId = f.EmployeeId, Scope = "Day", Date = date, Reason = "Busy" }, default);
        second.Status = "Present";
        second.CheckInTime = f.Clock.GetUtcNow().UtcDateTime;
        await f.Context.SaveChangesAsync();
        await Assert.ThrowsAsync<StaffConflictException>(() => f.Operations.DecideStaffLeaveRequestAsync(
            new(request.Id, "Approve") { ActorId = f.AdminId }, default));
        f.Context.ChangeTracker.Clear();
        Assert.Equal("Scheduled", (await f.Context.EmployeeShifts.SingleAsync(x => x.Id == first.Id)).Status);
        Assert.Equal("Present", (await f.Context.EmployeeShifts.SingleAsync(x => x.Id == second.Id)).Status);
        Assert.Equal("Pending", (await f.Context.StaffLeaveRequests.SingleAsync(x => x.Id == request.Id)).Status);
    }

    [Fact]
    public async Task B3_cancellation_reassigns_open_tasks_preserves_completed_and_rejects_old_submission()
    {
        await using var f = await StaffWorkPatternTestFixture.CreateAsync();
        var date = new DateOnly(2094, 11, 3);
        await MakeLifeguard(f, f.EmployeeId);
        var source = await f.AddAssignmentAsync(date, FixedShifts.Morning.Id);
        var other = await f.AddReplacementEmployeeAsync();
        await MakeLifeguard(f, other);
        var target = await f.AddAssignmentAsync(date, FixedShifts.Morning.Id, employeeId: other);
        var measurement = Recurring(source, PoolDutyTaskTypes.Measurement);
        var completed = Recurring(source, PoolDutyTaskTypes.EquipmentChecklist);
        completed.Status = "Completed";
        f.Context.PoolDutySchedules.AddRange(measurement, completed);
        await f.Context.SaveChangesAsync();
        var response = await f.Operations.CancelAssignmentAsync(new CancelShiftAssignmentCommand
        { Id = source.Id, Reason = "Reported absence", ActorId = f.AdminId }, default);
        Assert.Equal("Reported absence", response.CancellationReason);
        var changed = Assert.Single(response.TaskChanges!.Tasks);
        Assert.Equal(other, changed.AssignedEmployeeId);
        Assert.Equal(target.Id, changed.EmployeeShiftId);
        Assert.Equal(f.EmployeeId, completed.AssignedEmployeeId);
        Assert.Equal(source.Id, completed.EmployeeShiftId);
        Assert.Equal(1, completed.Revision);
        f.Clock.Now = new DateTimeOffset(measurement.ScheduledAtUtc!.Value);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => new WaterQualityOperations(f.Context, f.Clock)
            .CreateWaterQualityLogAsync(new WaterQualityLog { Id = Guid.NewGuid(), OperationalTaskId = measurement.Id,
                InspectedBy = f.EmployeeId, Status = "WithinLimits" }, default,
                new OperationalTaskExecutionAuthorization(false, true, false, 1, f.EmployeeId)));
    }

    [Fact]
    public async Task B3_same_day_refill_requires_verified_cancelled_source_and_only_fills_unassigned_tasks()
    {
        await using var f = await StaffWorkPatternTestFixture.CreateAsync(new DateTimeOffset(2094, 11, 4, 0, 0, 0, TimeSpan.Zero));
        await MakeLifeguard(f, f.EmployeeId);
        var date = f.Today;
        var source = await f.AddAssignmentAsync(date, FixedShifts.Morning.Id);
        var task = Recurring(source, PoolDutyTaskTypes.Measurement);
        f.Context.PoolDutySchedules.Add(task);
        await f.Context.SaveChangesAsync();
        var other = await f.AddReplacementEmployeeAsync();
        await MakeLifeguard(f, other);
        await Assert.ThrowsAsync<StaffConflictException>(() => f.Operations.AssignShiftAsync(new AssignShiftCommand
        { EmployeeId = other, ShiftId = FixedShifts.Morning.Id, WorkDate = date }, default));
        await f.Operations.CancelAssignmentAsync(new CancelShiftAssignmentCommand
        { Id = source.Id, Reason = "Absent", ActorId = f.AdminId }, default);
        Assert.Equal("Unassigned", task.Status);
        var result = await f.Operations.AssignShiftAsync(new AssignShiftCommand
        { EmployeeId = other, ShiftId = FixedShifts.Morning.Id, WorkDate = date, CancelledAssignmentId = source.Id, ActorId = f.AdminId }, default);
        Assert.Equal(other, Assert.Single(result.TaskChanges!.Tasks).AssignedEmployeeId);
        Assert.Equal(result.Id, task.EmployeeShiftId);
        Assert.True((await f.Context.EmployeeShifts.AsNoTracking().SingleAsync(x => x.Id == source.Id)).RefillClosed);
        var another = await f.AddReplacementEmployeeAsync();
        await MakeLifeguard(f, another);
        await Assert.ThrowsAsync<StaffConflictException>(() => f.Operations.AssignShiftAsync(new AssignShiftCommand
        { EmployeeId = another, ShiftId = source.ShiftId, WorkDate = date, CancelledAssignmentId = source.Id, ActorId = f.AdminId }, default));
        Assert.False(await f.Context.EmployeeShifts.AsNoTracking().AnyAsync(x => x.EmployeeId == another && x.ShiftId == source.ShiftId && x.WorkDate == date));
    }

    [Fact]
    public async Task ConcurrentRefillsAllowOnlyOneEmployee()
    {
        var now = new DateTimeOffset(2094, 11, 4, 0, 0, 0, TimeSpan.Zero);
        await using var f = await StaffWorkPatternTestFixture.CreateAsync(now);
        await using var concurrent = await StaffWorkPatternTestFixture.CreateAsync(now);
        var source = await f.AddAssignmentAsync(f.Today, FixedShifts.Morning.Id);
        var first = await f.AddReplacementEmployeeAsync();
        var second = await f.AddReplacementEmployeeAsync();
        await f.Operations.CancelAssignmentAsync(new CancelShiftAssignmentCommand
        { Id = source.Id, Reason = "Absent", ActorId = f.AdminId }, default);
        async Task<bool> TryRefill(StaffWorkPatternTestFixture fixture, Guid employeeId)
        {
            try
            {
                await fixture.Operations.AssignShiftAsync(new AssignShiftCommand
                { EmployeeId = employeeId, ShiftId = source.ShiftId, WorkDate = f.Today, CancelledAssignmentId = source.Id, ActorId = f.AdminId }, default);
                return true;
            }
            catch (StaffConflictException) { return false; }
        }
        var outcomes = await Task.WhenAll(TryRefill(f, first), TryRefill(concurrent, second));
        Assert.Single(outcomes, success => success);
        Assert.Equal(1, await f.Context.EmployeeShifts.AsNoTracking().CountAsync(x =>
            (x.EmployeeId == first || x.EmployeeId == second) && x.ShiftId == source.ShiftId && x.WorkDate == f.Today));
    }

    private static async Task MakeLifeguard(StaffWorkPatternTestFixture f, Guid id)
    {
        var user = await f.Context.Users.SingleAsync(x => x.Id == id);
        user.RoleId = await f.Context.Roles.Where(x => x.Name == "LIFEGUARD").Select(x => x.Id).FirstAsync();
        await f.Context.SaveChangesAsync();
    }

    private static PoolDutySchedule Recurring(EmployeeShift source, string type) => new()
    {
        Id = Guid.NewGuid(), DutyDate = source.WorkDate, ShiftId = source.ShiftId, EmployeeShiftId = source.Id,
        AssignedEmployeeId = source.EmployeeId, PreferredEmployeeId = source.EmployeeId, TaskType = type,
        InspectionWindow = type == PoolDutyTaskTypes.EquipmentChecklist ?
            (source.ShiftId == FixedShifts.Morning.Id ? PoolDutyInspectionWindows.Morning : PoolDutyInspectionWindows.Afternoon) : null,
        ScheduledAtUtc = DateTime.SpecifyKind(source.WorkDate.ToDateTime(new TimeOnly(6, 0)).AddHours(-7).AddMinutes(-30), DateTimeKind.Utc),
        Status = "Scheduled", AssignmentType = "Auto", Revision = 1
    };

    [Fact]
    public async Task Submission_uses_the_authenticated_employee_instead_of_a_client_employee_id()
    {
        var authenticatedUserId = Guid.NewGuid();
        var sender = new LeaveRequestSender();
        var controller = new StaffsController(sender)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        [new Claim(ClaimTypes.NameIdentifier, authenticatedUserId.ToString())], "test"))
                }
            }
        };

        await controller.SubmitLeaveRequest(new SubmitStaffLeaveRequestCommand
        {
            EmployeeId = Guid.NewGuid(), Scope = "Day", Date = new DateOnly(2026, 12, 1), Reason = "Busy"
        }, default);

        Assert.NotNull(sender.Submission);
        Assert.Equal(authenticatedUserId, sender.Submission.EmployeeId);
    }

    [Fact]
    public void Admin_leave_routes_require_the_planned_role_and_permissions()
    {
        var controller = typeof(StaffsController);
        AssertRoutePermission(nameof(StaffsController.GetLeaveRequests), "permission:staff_schedule:read");
        AssertRoutePermission(nameof(StaffsController.DecideLeaveRequest), "permission:staff_schedule:update");

        void AssertRoutePermission(string method, string policy)
        {
            var attributes = controller.GetMethod(method)!.GetCustomAttributes(true);
            Assert.Contains(attributes, item => item is AuthorizeAttribute authorize && authorize.Policy == AuthorizationPolicies.AdminOnly);
            Assert.Contains(attributes, item => item is RequirePermissionAttribute permission && permission.Policy == policy);
        }
    }

    [Fact]
    public async Task Submission_resolves_owned_shift_ids_and_decisions_never_change_schedule_in_b2()
    {
        await using var fixture = await StaffWorkPatternTestFixture.CreateAsync();
        var day = fixture.Today.AddDays(1);
        var morning = await fixture.AddAssignmentAsync(day, fixture.MorningShiftId);
        var afternoon = await fixture.AddAssignmentAsync(day, fixture.AfternoonShiftId);
        Guid? foreignId = null;
        Guid? requestId = null;
        Guid? shiftRequestId = null;
        Guid? foreignRequestId = null;

        try
        {
            var dayRequest = new SubmitStaffLeaveRequestCommand
            {
                Scope = "Day", Date = day, Reason = "Unavailable all day", EmployeeId = fixture.EmployeeId
            };
            var invalid = new SubmitStaffLeaveRequestCommand
            {
                Scope = "Shift", EmployeeShiftId = morning.Id, Reason = "   ", EmployeeId = fixture.EmployeeId
            };
            await Assert.ThrowsAsync<ValidationException>(() => new SubmitStaffLeaveRequestValidator().ValidateAndThrowAsync(invalid));

            var response = await fixture.Operations.SubmitStaffLeaveRequestAsync(dayRequest, default);
            requestId = response.Id;
            Assert.Equal("Pending", response.Status);
            Assert.Equal(new[] { morning.Id, afternoon.Id }.Order().ToArray(), response.EmployeeShiftIds.Order().ToArray());
            var shiftResponse = await fixture.Operations.SubmitStaffLeaveRequestAsync(new SubmitStaffLeaveRequestCommand
            {
                Scope = "Shift", EmployeeShiftId = morning.Id, Reason = "Unavailable for morning", EmployeeId = fixture.EmployeeId
            }, default);
            shiftRequestId = shiftResponse.Id;
            Assert.Equal(day, shiftResponse.RequestedDate);
            Assert.Equal(new[] { morning.Id }, shiftResponse.EmployeeShiftIds);

            var foreignEmployeeId = await fixture.AddReplacementEmployeeAsync();
            var foreignShift = await fixture.AddAssignmentAsync(day, fixture.MorningShiftId, employeeId: foreignEmployeeId);
            foreignId = foreignShift.Id;
            await Assert.ThrowsAsync<KeyNotFoundException>(() => fixture.Operations.SubmitStaffLeaveRequestAsync(
                new SubmitStaffLeaveRequestCommand
                {
                    Scope = "Shift", EmployeeShiftId = foreignShift.Id, Reason = "Wrong owner", EmployeeId = fixture.EmployeeId
                }, default));
            var foreignResponse = await fixture.Operations.SubmitStaffLeaveRequestAsync(new SubmitStaffLeaveRequestCommand
            {
                Scope = "Shift", EmployeeShiftId = foreignShift.Id, Reason = "Foreign employee request", EmployeeId = foreignEmployeeId
            }, default);
            foreignRequestId = foreignResponse.Id;

            var ownPage = await fixture.Operations.ListMyStaffLeaveRequestsAsync(
                new ListMyStaffLeaveRequestsQuery { EmployeeId = fixture.EmployeeId, PageIndex = 1, PageSize = 10 }, default);
            Assert.Contains(ownPage.Items, item => item.Id == response.Id);
            Assert.Contains(ownPage.Items, item => item.Id == shiftResponse.Id);
            Assert.All(ownPage.Items, item => Assert.Equal(fixture.EmployeeId, item.EmployeeId));

            var adminPage = await fixture.Operations.ListStaffLeaveRequestsAsync(
                new ListStaffLeaveRequestsQuery(Status: "Pending", Date: day, EmployeeId: fixture.EmployeeId), default);
            var adminItem = Assert.Single(adminPage.Items, item => item.Id == response.Id);
            Assert.Equal("Synthetic schedule employee", adminItem.EmployeeName);
            Assert.Equal("Unavailable all day", adminItem.Reason);

            var rejected = await fixture.Operations.DecideStaffLeaveRequestAsync(
                new DecideStaffLeaveRequestCommand(response.Id, "Reject") { ActorId = fixture.AdminId }, default);
            Assert.Equal("Rejected", rejected.Status);
            var repeated = await fixture.Operations.DecideStaffLeaveRequestAsync(
                new DecideStaffLeaveRequestCommand(response.Id, "Reject") { ActorId = fixture.AdminId }, default);
            Assert.Equal("Rejected", repeated.Status);
            await Assert.ThrowsAsync<SmartPool.Application.Features.ManageStaffs.StaffConflictException>(() =>
                fixture.Operations.DecideStaffLeaveRequestAsync(
                    new DecideStaffLeaveRequestCommand(response.Id, "Approve") { ActorId = fixture.AdminId }, default));

            await fixture.Context.Entry(morning).ReloadAsync();
            await fixture.Context.Entry(afternoon).ReloadAsync();
            Assert.Equal("Scheduled", morning.Status);
            Assert.Equal("Scheduled", afternoon.Status);
            Assert.Null(morning.CheckInTime);
            Assert.Null(afternoon.CheckInTime);
        }
        finally
        {
            if (requestId.HasValue)
                await fixture.Context.StaffLeaveRequests.Where(item => item.Id == requestId.Value).ExecuteDeleteAsync();
            if (shiftRequestId.HasValue)
                await fixture.Context.StaffLeaveRequests.Where(item => item.Id == shiftRequestId.Value).ExecuteDeleteAsync();
            if (foreignRequestId.HasValue)
                await fixture.Context.StaffLeaveRequests.Where(item => item.Id == foreignRequestId.Value).ExecuteDeleteAsync();
            if (foreignId.HasValue)
            {
                var foreignShift = await fixture.Context.EmployeeShifts.SingleAsync(item => item.Id == foreignId.Value);
                var foreignEmployeeId = foreignShift.EmployeeId;
                await fixture.Context.EmployeeShifts.Where(item => item.Id == foreignId.Value).ExecuteDeleteAsync();
                await fixture.Context.Employees.Where(item => item.UserId == foreignEmployeeId).ExecuteDeleteAsync();
                await fixture.Context.UserProfiles.Where(item => item.UserId == foreignEmployeeId).ExecuteDeleteAsync();
                await fixture.Context.Users.Where(item => item.Id == foreignEmployeeId).ExecuteDeleteAsync();
            }
            await fixture.Context.EmployeeShifts.Where(item => item.Id == morning.Id || item.Id == afternoon.Id).ExecuteDeleteAsync();
        }
    }

    private sealed class LeaveRequestSender : ISender
    {
        public SubmitStaffLeaveRequestCommand? Submission { get; private set; }

        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            if (request is SubmitStaffLeaveRequestCommand command)
            {
                Submission = command;
                var response = new StaffLeaveRequestResponse(Guid.NewGuid(), command.EmployeeId, null, command.Scope,
                    command.Date ?? default, [], command.Reason, "Pending", DateTime.UtcNow, null, null);
                return Task.FromResult((TResponse)(object)response);
            }
            throw new InvalidOperationException("Unexpected request.");
        }

        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default) where TRequest : IRequest =>
            throw new InvalidOperationException("Unexpected request.");
        public Task<object?> Send(object request, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Unexpected request.");
        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Unexpected stream request.");
        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Unexpected stream request.");
    }
}
