using Microsoft.EntityFrameworkCore;
using SmartPool.Application.Features.ManageStaffs;
using SmartPool.Application.Features.ManageWaterQuality.Dtos;
using SmartPool.Domain.Constants;
using SmartPool.Domain.Entities;
using SmartPool.Infrastructure.Persistence.Repositories.Staff;

namespace SmartPool.Infrastructure.Persistence.Repositories.WaterQuality;

public sealed partial class WaterQualityOperations
{
    // Caller owns the schedule transaction. Use the existing materializer lock and row order,
    // before reading plans, so submission and manual assignment serialize with schedule changes.
    internal async Task LockScheduleTaskRangeAsync(DateOnly from, DateOnly through,
        IReadOnlyCollection<Guid> additionalEmployees, CancellationToken ct)
    {
        await _context.Database.ExecuteSqlRawAsync(
            "SELECT pg_advisory_xact_lock(hashtextextended('pool-operational-task-materializer', 0))", ct);
        var employees = await _context.EmployeeShifts.AsNoTracking().Where(x => x.WorkDate >= from && x.WorkDate <= through)
            .Select(x => x.EmployeeId).Union(_context.PoolDutySchedules.Where(x => x.DutyDate >= from && x.DutyDate <= through && x.AssignedEmployeeId.HasValue)
                .Select(x => x.AssignedEmployeeId!.Value)).ToListAsync(ct);
        foreach (var id in employees.Concat(additionalEmployees).Distinct().Order())
            // Block employee changes without blocking the FK checks of ordinary schedule inserts.
            await _context.Database.ExecuteSqlInterpolatedAsync($"SELECT user_id FROM smart_pool.employees WHERE user_id = {id} FOR NO KEY UPDATE", ct);
        // Work-pattern changes hold employee rows before taking shift advisories.
        // Keep those advisories before assignment rows as that path also requires.
        var shiftIds = await _context.EmployeeShifts.AsNoTracking().Where(x => x.WorkDate >= from && x.WorkDate <= through)
            .Select(x => x.ShiftId).Union(_context.PoolDutySchedules.Where(x => x.DutyDate >= from && x.DutyDate <= through && x.ShiftId.HasValue)
                .Select(x => x.ShiftId!.Value)).ToListAsync(ct);
        foreach (var id in shiftIds.Distinct().Order())
            await _context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({$"shift:{id}"}, 0))", ct);
        await _context.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT id FROM smart_pool.shifts WHERE id IN
                (SELECT shift_id FROM smart_pool.employee_shifts WHERE work_date BETWEEN {from} AND {through})
                OR id IN (SELECT shift_id FROM smart_pool.pool_duty_schedules WHERE duty_date BETWEEN {from} AND {through})
            ORDER BY id FOR UPDATE
            """, ct);
        await _context.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT id FROM smart_pool.employee_shifts WHERE work_date BETWEEN {from} AND {through}
            ORDER BY employee_id, id FOR UPDATE
            """, ct);
        await _context.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT id FROM smart_pool.pool_duty_schedules WHERE duty_date BETWEEN {from} AND {through}
            ORDER BY assigned_employee_id, id FOR UPDATE
            """, ct);
    }

    internal static bool IsRecurringTask(PoolDutySchedule task) =>
        task.TaskType is PoolDutyTaskTypes.Measurement or PoolDutyTaskTypes.EquipmentChecklist;

    internal static bool IsOpenRecurringTask(PoolDutySchedule task) =>
        IsRecurringTask(task) && !HasTaskResult(task) && task.Status != "Cancelled";

    internal static string TaskTypeLabel(string? taskType) => taskType switch
    {
        PoolDutyTaskTypes.Measurement => "Đo chất lượng nước",
        PoolDutyTaskTypes.EquipmentChecklist => "Kiểm tra thiết bị",
        PoolDutyTaskTypes.Cleaning => "Xử lý chất lượng nước",
        _ => "Công việc ca trực",
    };

    internal sealed record ScheduleTaskPlan(StaffScheduleTaskChanges Result,
        IReadOnlyList<(PoolDutySchedule Task, EmployeeShift? Candidate)> Assignments);

    private sealed record PendingTaskChange(Guid TaskId, string? TaskType, Guid? PreviousEmployeeId,
        Guid? AssignedEmployeeId, Guid? EmployeeShiftId, string Status, long Revision);

    internal async Task<ScheduleTaskPlan> PlanScheduleTaskChangeAsync(IReadOnlyList<EmployeeShift> sources,
        EmployeeShift? replacement, bool fillUnassigned, CancellationToken ct)
    {
        var changes = new List<PendingTaskChange>();
        var assignments = new List<(PoolDutySchedule, EmployeeShift?)>();
        var warnings = new List<OperationalTaskStaffingWarningDto>();
        foreach (var slot in sources.GroupBy(x => new { x.WorkDate, x.ShiftId }).OrderBy(x => x.Key.WorkDate).ThenBy(x => x.Key.ShiftId))
        {
            var date = slot.Key.WorkDate;
            var shiftId = slot.Key.ShiftId;
            var shift = await _context.Shifts.AsNoTracking().SingleAsync(x => x.Id == shiftId, ct);
            var staff = await ReadWorkingShiftsAsync(date, date, ct);
            staff = staff.Where(x => x.ShiftId == shiftId && (fillUnassigned || !sources.Any(s => s.Id == x.Id))).ToList();
            if (replacement is not null && replacement.WorkDate == date && replacement.ShiftId == shiftId && !staff.Any(x => x.Id == replacement.Id))
                staff.Add(replacement);
            var candidates = staff.Where(x => x.Employee.Status == "Working" && x.Employee.User.IsDeleted != true &&
                string.Equals(x.Employee.User.Status, "ACTIVE", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(x.Employee.User.Role?.Name, "LIFEGUARD", StringComparison.OrdinalIgnoreCase) && shift.IsActive == true)
                .OrderBy(x => x.EmployeeId).ThenBy(x => x.Id).ToList();
            var tasks = await _context.PoolDutySchedules.Where(x => x.DutyDate == date && x.ShiftId == shiftId).ToListAsync(ct);
            foreach (var task in tasks) await _context.Entry(task).ReloadAsync(ct);
            var affected = tasks.Where(x => IsOpenRecurringTask(x) && (fillUnassigned
                ? x.Status == "Unassigned" && !x.AssignedEmployeeId.HasValue && !x.EmployeeShiftId.HasValue
                : sources.Any(s => s.Id == x.EmployeeShiftId && s.EmployeeId == x.AssignedEmployeeId)))
                .OrderBy(x => x.TaskType == PoolDutyTaskTypes.Measurement ? 0 : 1).ThenBy(x => x.Id).ToList();
            var reserved = tasks.Except(affected).Where(x => IsRecurringTask(x) &&
                (HasTaskResult(x) || HasValidAssignment(x, candidates))).Where(x => x.AssignedEmployeeId.HasValue)
                .Select(x => x.AssignedEmployeeId!.Value).ToHashSet();
            var end = StaffAttendanceTiming.Interval(date, shift).End;
            foreach (var task in affected)
            {
                var available = candidates.Where(x => !reserved.Contains(x.EmployeeId)).ToList();
                EmployeeShift? candidate = null;
                if (_timeProvider.GetUtcNow().UtcDateTime < end && available.Count > 0)
                {
                    candidate = available.FirstOrDefault(x => x.Id == replacement?.Id) ??
                        available[new Random(task.Id.GetHashCode()).Next(available.Count)];
                    reserved.Add(candidate.EmployeeId);
                }
                if (candidate is null && fillUnassigned) continue;
                assignments.Add((task, candidate));
                changes.Add(new(task.Id, task.TaskType, task.AssignedEmployeeId, candidate?.EmployeeId, candidate?.Id,
                    candidate is null ? "Unassigned" : "Scheduled", task.Revision + 1));
            }
            var slotChanges = changes.Where(x => tasks.Any(t => t.Id == x.TaskId)).ToList();
            var unassigned = tasks.Where(x => IsOpenRecurringTask(x) &&
                (slotChanges.Any(c => c.TaskId == x.Id) ? slotChanges.Single(c => c.TaskId == x.Id).AssignedEmployeeId is null : x.Status == "Unassigned"))
                .Select(x => x.Id).ToArray();
            var lifeguards = candidates.Select(x => x.EmployeeId).Distinct().Count();
            var sales = staff.Where(x => x.Employee.Status == "Working" && x.Employee.User.IsDeleted != true &&
                string.Equals(x.Employee.User.Status, "ACTIVE", StringComparison.OrdinalIgnoreCase) &&
                new[] { "SALES", "ADMIN" }.Contains(x.Employee.User.Role?.Name?.ToUpperInvariant()) && shift.IsActive == true)
                .Select(x => x.EmployeeId).Distinct().Count();
            if (lifeguards < 2 || sales < 1 || unassigned.Length > 0)
                warnings.Add(new(date, shiftId, shift.Name, sales, lifeguards, unassigned));
        }
        var employeeIds = changes.SelectMany(item => new[] { item.PreviousEmployeeId, item.AssignedEmployeeId })
            .Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToArray();
        var employeeNames = employeeIds.Length == 0
            ? new Dictionary<Guid, string?>()
            : await _context.Users.AsNoTracking().Where(user => employeeIds.Contains(user.Id))
                .Select(user => new
                {
                    user.Id,
                    Name = user.UserProfile != null && !string.IsNullOrWhiteSpace(user.UserProfile.FullName)
                        ? user.UserProfile.FullName : user.Username
                })
                .ToDictionaryAsync(user => user.Id, user => user.Name, ct);
        var namedChanges = changes.Select(item => new StaffTaskAssignmentChange(
            item.TaskId, item.PreviousEmployeeId, item.AssignedEmployeeId, item.EmployeeShiftId,
            item.Status, item.Revision, TaskTypeLabel(item.TaskType),
            item.PreviousEmployeeId.HasValue ? employeeNames.GetValueOrDefault(item.PreviousEmployeeId.Value) : null,
            item.AssignedEmployeeId.HasValue ? employeeNames.GetValueOrDefault(item.AssignedEmployeeId.Value) : null)).ToList();
        return new(new(namedChanges, warnings), assignments);
    }

    internal async Task ApplyScheduleTaskChangeAsync(ScheduleTaskPlan plan, Guid? actorId, CancellationToken ct)
    {
        foreach (var (task, candidate) in plan.Assignments)
        {
            var previous = task.AssignedEmployeeId;
            task.AssignedEmployeeId = candidate?.EmployeeId;
            task.PreferredEmployeeId = candidate?.EmployeeId;
            task.EmployeeShiftId = candidate?.Id;
            task.Status = candidate is null ? "Unassigned" : "Scheduled";
            task.UnassignedReason = candidate is null ? "NO_ELIGIBLE_WORK_SHIFT" : null;
            task.Revision++;
            task.UpdatedBy = actorId;
            task.UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime;
            var operation = Guid.NewGuid();
            if (candidate is not null)
                await QueueTaskNoticeAsync(task, operation, candidate.EmployeeId, candidate.Employee.User.Email,
                    "Bạn được phân công công việc", TaskMessage(task, candidate.Employee.User.UserProfile?.FullName ?? candidate.Employee.User.Username), ct);
            if (previous.HasValue && previous != candidate?.EmployeeId)
            {
                var user = await _context.Users.AsNoTracking().SingleAsync(x => x.Id == previous, ct);
                await QueueTaskNoticeAsync(task, operation, user.Id, user.Email, "Công việc đã được chuyển",
                    $"Phân công công việc ngày {task.DutyDate:dd/MM/yyyy} đã thay đổi.", ct);
            }
        }
    }
}
