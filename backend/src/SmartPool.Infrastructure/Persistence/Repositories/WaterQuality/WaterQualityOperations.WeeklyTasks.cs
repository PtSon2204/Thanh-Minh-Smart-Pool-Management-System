using Microsoft.EntityFrameworkCore;
using SmartPool.Application.Features.ManageStaffs;
using SmartPool.Application.Features.ManageWaterQuality.Dtos;
using SmartPool.Application.Features.ManageWaterQuality.OperationalTasks;
using SmartPool.Domain.Constants;
using SmartPool.Domain.Entities;
using SmartPool.Infrastructure.Persistence.Repositories.Staff;

namespace SmartPool.Infrastructure.Persistence.Repositories.WaterQuality;

public sealed partial class WaterQualityOperations
{
    private async Task<(int CreatedCount, int ExistingCount, int AssignedCount)> MaterializeOperationalTasksForRangeAsync(
        DateOnly fromDate, DateOnly toDate, Guid? actorId,
        IReadOnlyCollection<PoolDutyMeasurementRecurrence> configurations, CancellationToken cancellationToken)
    {
        // Follow the execution path's employee -> shift -> assignment -> task row-lock order.
        // The existing materializer advisory lock serializes preparation and worker calls.
        await _context.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT user_id FROM smart_pool.employees
            WHERE user_id IN (SELECT employee_id FROM smart_pool.employee_shifts WHERE work_date BETWEEN {fromDate} AND {toDate})
               OR user_id IN (SELECT assigned_employee_id FROM smart_pool.pool_duty_schedules WHERE duty_date BETWEEN {fromDate} AND {toDate})
            ORDER BY user_id FOR UPDATE
            """, cancellationToken);
        await _context.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT id FROM smart_pool.shifts
            WHERE id IN ({FixedShifts.Morning.Id}, {FixedShifts.Afternoon.Id})
               OR id IN (SELECT shift_id FROM smart_pool.pool_duty_schedules WHERE duty_date BETWEEN {fromDate} AND {toDate})
            ORDER BY id FOR UPDATE
            """, cancellationToken);
        await _context.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT id FROM smart_pool.employee_shifts WHERE work_date BETWEEN {fromDate} AND {toDate}
            ORDER BY employee_id, id FOR UPDATE
            """, cancellationToken);
        await _context.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT id FROM smart_pool.pool_duty_schedules WHERE duty_date BETWEEN {fromDate} AND {toDate}
            ORDER BY assigned_employee_id, id FOR UPDATE
            """, cancellationToken);

        var tasks = await _context.PoolDutySchedules.Where(item => item.DutyDate >= fromDate && item.DutyDate <= toDate &&
            (item.TaskType == PoolDutyTaskTypes.EquipmentChecklist || item.TaskType == PoolDutyTaskTypes.Measurement))
            .ToListAsync(cancellationToken);
        foreach (var task in tasks) await _context.Entry(task).ReloadAsync(cancellationToken);
        var shifts = await ReadWorkingShiftsAsync(fromDate, toDate, cancellationToken);
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var created = 0;
        var existing = 0;
        var assigned = 0;

        for (var date = fromDate; date <= toDate; date = date.AddDays(1))
        {
            var recurrence = configurations.SingleOrDefault(item => item.WeekStart == WeekMonday(date) &&
                item.IsActive && item.PreferredEmployeeId == null);
            foreach (var window in FixedShifts.All)
            {
                var slotTasks = new List<PoolDutySchedule>();
                // Measurement gets first choice only among tasks that need an assignment.
                var types = window.Id == FixedShifts.Afternoon.Id && recurrence is not null
                    ? new[] { PoolDutyTaskTypes.Measurement, PoolDutyTaskTypes.EquipmentChecklist }
                    : new[] { PoolDutyTaskTypes.EquipmentChecklist };
                foreach (var type in types)
                {
                    var matches = tasks.Where(item => item.DutyDate == date && item.TaskType == type &&
                        (type == PoolDutyTaskTypes.Measurement || item.InspectionWindow == InspectionWindow(window))).ToList();
                    if (matches.Count > 1)
                        throw new StaffConflictException($"Có công việc UAT trùng ngày {date:dd/MM/yyyy}, loại {type}. Cần đối soát trước khi chuẩn bị tuần.");
                    var task = matches.SingleOrDefault();
                    if (task is not null && type == PoolDutyTaskTypes.Measurement && !HasTaskResult(task) &&
                        task.Status != "Cancelled" && task.ShiftId.HasValue && task.ShiftId != window.Id)
                        throw new StaffConflictException($"Công việc đo UAT {task.Id} không thuộc ca chiều. Cần đối soát trước khi chuẩn bị tuần.");
                    if (task is not null) existing++;
                    if (task is null && now >= LocalToUtc(date, window.EndTime)) continue;
                    if (task is null && type == PoolDutyTaskTypes.EquipmentChecklist &&
                        await _context.DailyInspections.AsNoTracking().AnyAsync(item => item.InspectionDate == date &&
                            item.ShiftId == window.Id, cancellationToken)) continue;
                    if (task is null)
                    {
                        task = new PoolDutySchedule
                        {
                            Id = Guid.NewGuid(), TaskType = type, DutyDate = date, ShiftId = window.Id,
                            InspectionWindow = type == PoolDutyTaskTypes.EquipmentChecklist ? InspectionWindow(window) : null,
                            ScheduledAtUtc = LocalToUtc(date, window.StartTime).AddMinutes(-30),
                            DueAtUtc = type == PoolDutyTaskTypes.EquipmentChecklist ? LocalToUtc(date, window.EndTime) : null,
                            MeasurementRecurrenceId = type == PoolDutyTaskTypes.Measurement ? recurrence!.Id : null,
                            Status = "Unassigned", AssignmentType = "Auto", Revision = 1,
                            CreatedBy = actorId ?? recurrence?.CreatedBy, CreatedAt = now, UpdatedAt = now
                        };
                        tasks.Add(task);
                        _context.PoolDutySchedules.Add(task);
                        created++;
                    }
                    slotTasks.Add(task);
                }

                if (now >= LocalToUtc(date, window.EndTime)) continue;
                var candidates = shifts.Where(item => item.WorkDate == date && item.ShiftId == window.Id &&
                    item.Employee.User.Role!.Name.Equals("LIFEGUARD", StringComparison.OrdinalIgnoreCase) &&
                    CoversRecurringShift(item, window, date)).ToList();
                var reserved = slotTasks.Where(task => HasTaskResult(task) || HasValidAssignment(task, candidates))
                    .Where(task => task.AssignedEmployeeId.HasValue).Select(task => task.AssignedEmployeeId!.Value).ToHashSet();

                foreach (var task in slotTasks)
                {
                    if (HasTaskResult(task) || task.Status == "Cancelled" || HasValidAssignment(task, candidates)) continue;
                    var available = candidates.Where(item => !reserved.Contains(item.EmployeeId)).ToList();
                    var candidate = available.Count == 0 ? null : available[Random.Shared.Next(available.Count)];
                    var oldEmployeeId = task.AssignedEmployeeId;
                    var changed = task.AssignedEmployeeId != candidate?.EmployeeId || task.EmployeeShiftId != candidate?.Id;
                    task.AssignedEmployeeId = candidate?.EmployeeId;
                    task.PreferredEmployeeId = candidate?.EmployeeId;
                    task.EmployeeShiftId = candidate?.Id;
                    task.ShiftId = window.Id;
                    task.Status = candidate is null ? "Unassigned" : "Scheduled";
                    task.UnassignedReason = candidate is null ? "NO_ELIGIBLE_WORK_SHIFT" : null;
                    if (candidate is not null) reserved.Add(candidate.EmployeeId);
                    if (!changed) continue;
                    task.Revision++;
                    task.UpdatedBy = actorId;
                    task.UpdatedAt = now;
                    var operationId = Guid.NewGuid();
                    if (candidate is not null)
                    {
                        assigned++;
                        await QueueTaskNoticeAsync(task, operationId, candidate.EmployeeId, candidate.Employee.User.Email,
                            "Bạn được phân công công việc", TaskMessage(task, candidate.Employee.User.UserProfile?.FullName ?? candidate.Employee.User.Username), cancellationToken);
                    }
                    if (oldEmployeeId.HasValue && oldEmployeeId != candidate?.EmployeeId)
                    {
                        var oldUser = await _context.Users.AsNoTracking().SingleOrDefaultAsync(item => item.Id == oldEmployeeId, cancellationToken);
                        if (oldUser is not null)
                            await QueueTaskNoticeAsync(task, operationId, oldUser.Id, oldUser.Email, "Công việc đã được chuyển",
                                $"Phân công công việc ngày {task.DutyDate:dd/MM/yyyy} đã thay đổi.", cancellationToken);
                    }
                }
            }
        }
        return (created, existing, assigned);
    }

    private async Task<List<EmployeeShift>> ReadWorkingShiftsAsync(DateOnly from, DateOnly to, CancellationToken cancellationToken) =>
        await _context.EmployeeShifts.AsNoTracking().Include(item => item.Shift)
            .Include(item => item.Employee).ThenInclude(item => item.User).ThenInclude(item => item.Role)
            .Include(item => item.Employee).ThenInclude(item => item.User).ThenInclude(item => item.UserProfile)
            .Where(item => item.WorkDate >= from && item.WorkDate <= to && item.Status != "Cancelled" &&
                item.Employee.Status == "Working" && item.Employee.User.IsDeleted != true &&
                item.Employee.User.Status != null && item.Employee.User.Status.ToUpper() == "ACTIVE" &&
                item.Employee.User.Role != null && item.Shift.IsActive == true)
            .ToListAsync(cancellationToken);

    private static bool HasTaskResult(PoolDutySchedule task) =>
        task.Status == "Completed" || task.WaterQualityLogId.HasValue || task.DailyInspectionId.HasValue;

    private static bool HasValidAssignment(PoolDutySchedule task, List<EmployeeShift> candidates) =>
        (task.Status is "Scheduled" or "InProgress") && candidates.Any(item =>
            item.Id == task.EmployeeShiftId && item.EmployeeId == task.AssignedEmployeeId &&
            (!task.ShiftId.HasValue || task.ShiftId == item.ShiftId));

    private static string InspectionWindow(FixedShiftDefinition window) => window.Id == FixedShifts.Morning.Id
        ? PoolDutyInspectionWindows.Morning : PoolDutyInspectionWindows.Afternoon;

    private static bool CoversRecurringShift(EmployeeShift assignment, FixedShiftDefinition window, DateOnly date)
    {
        var interval = StaffAttendanceTiming.Interval(assignment.WorkDate, assignment.Shift);
        return interval.Start <= LocalToUtc(date, window.StartTime) && interval.End >= LocalToUtc(date, window.EndTime);
    }

    private async Task<OperationalTaskWeekConfigurationDto> ReadOperationalTaskWeekAsync(DateOnly monday, CancellationToken cancellationToken)
    {
        var sunday = monday.AddDays(6);
        var recurrenceId = await _context.PoolDutyMeasurementRecurrences.AsNoTracking().Where(item => item.WeekStart == monday)
            .Select(item => (Guid?)item.Id).SingleOrDefaultAsync(cancellationToken);
        var tasks = await _context.PoolDutySchedules.AsNoTracking().Include(item => item.Shift)
            .Include(item => item.AssignedEmployee).ThenInclude(item => item!.UserProfile)
            .Where(item => item.DutyDate >= monday && item.DutyDate <= sunday &&
                (item.TaskType == PoolDutyTaskTypes.Measurement || item.TaskType == PoolDutyTaskTypes.EquipmentChecklist))
            .OrderBy(item => item.DutyDate).ThenBy(item => item.ScheduledAtUtc).ThenBy(item => item.Id).ToListAsync(cancellationToken);
        var shifts = await ReadWorkingShiftsAsync(monday, sunday, cancellationToken);
        var warnings = new List<OperationalTaskStaffingWarningDto>();
        var missing = 0;
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        for (var date = monday; date <= sunday; date = date.AddDays(1))
        foreach (var window in FixedShifts.All)
        {
            if (now >= LocalToUtc(date, window.EndTime)) continue;
            var slot = tasks.Where(item => item.DutyDate == date && (item.TaskType == PoolDutyTaskTypes.Measurement
                ? window.Id == FixedShifts.Afternoon.Id : item.InspectionWindow == InspectionWindow(window))).ToList();
            missing += Math.Max(0, (window.Id == FixedShifts.Afternoon.Id ? 2 : 1) - slot.Count);
            var staff = shifts.Where(item => item.WorkDate == date && item.ShiftId == window.Id && CoversRecurringShift(item, window, date)).ToList();
            var lifeguards = staff.Where(item => item.Employee.User.Role!.Name.Equals("LIFEGUARD", StringComparison.OrdinalIgnoreCase))
                .Select(item => item.EmployeeId).Distinct().Count();
            var salesOrAdmins = staff.Where(item => new[] { "SALES", "ADMIN" }.Contains(item.Employee.User.Role!.Name.ToUpperInvariant()))
                .Select(item => item.EmployeeId).Distinct().Count();
            var unassigned = slot.Where(item => item.Status == "Unassigned").Select(item => item.Id).ToArray();
            if (lifeguards < 2 || salesOrAdmins < 1 || unassigned.Length > 0)
                warnings.Add(new(date, window.Id, window.Name, salesOrAdmins, lifeguards, unassigned));
        }
        return new(recurrenceId, monday, tasks.Count, missing, tasks.Count(item => item.Status == "Unassigned"),
            tasks.Select(MapToPoolDutyDto).ToList(), warnings);
    }
}
