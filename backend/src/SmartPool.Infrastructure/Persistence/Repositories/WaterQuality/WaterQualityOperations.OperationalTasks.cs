using System.Net;
using System.Net.Mail;
using System.Text.Json;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using SmartPool.Application.Common.Models;
using SmartPool.Application.Common.Time;
using SmartPool.Application.Features.ManageEquipments.Inspections.DTOs;
using SmartPool.Application.Features.ManageWaterQuality.Dtos;
using SmartPool.Application.Features.ManageWaterQuality.OperationalTasks;
using SmartPool.Application.Features.ManageWaterQuality.Services;
using SmartPool.Application.Features.ManageStaffs;
using SmartPool.Domain.Entities;
using SmartPool.Infrastructure.Persistence.Repositories.Staff;
using SmartPool.Domain.Constants;

namespace SmartPool.Infrastructure.Persistence.Repositories.WaterQuality;

public sealed partial class WaterQualityOperations
{
    private static readonly TimeZoneInfo VietnamTimeZone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");
    private static readonly JsonSerializerOptions InspectionItemsJsonOptions = new() { PropertyNameCaseInsensitive = true };

    private async Task<WaterQualityLogDto> CreateTaskLinkedWaterQualityLogAsync(WaterQualityLog log,
        OperationalTaskExecutionAuthorization authorization, CancellationToken cancellationToken)
    {
        await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
        if (!log.InspectedBy.HasValue || log.InspectedBy.Value == Guid.Empty)
            throw new UnauthorizedAccessException("Không xác định được người thực hiện công việc.");
        var taskId = log.OperationalTaskId!.Value;
        var taskReference = await _context.PoolDutySchedules.AsNoTracking()
            .Where(item => item.Id == taskId && item.TaskType != null)
            .Select(item => new { item.AssignedEmployeeId, item.ShiftId })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException("Không tìm thấy công việc đã phân công.");
        if (taskReference.AssignedEmployeeId.HasValue)
            await _context.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT user_id FROM smart_pool.employees WHERE user_id = {taskReference.AssignedEmployeeId.Value} FOR UPDATE", cancellationToken);
        if (taskReference.ShiftId.HasValue)
            await _context.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT id FROM smart_pool.shifts WHERE id = {taskReference.ShiftId.Value} FOR UPDATE", cancellationToken);
        await _context.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT id FROM smart_pool.employee_shifts WHERE id = (SELECT employee_shift_id FROM smart_pool.pool_duty_schedules WHERE id = {taskId}) FOR UPDATE", cancellationToken);
        await _context.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT id FROM smart_pool.pool_duty_schedules WHERE id = {taskId} FOR UPDATE", cancellationToken);
        var task = await _context.PoolDutySchedules.Include(item => item.Shift)
            .SingleOrDefaultAsync(item => item.Id == taskId && item.TaskType != null, cancellationToken)
            ?? throw new KeyNotFoundException("Không tìm thấy công việc đã phân công.");
        if (task.Status is "Cancelled" or "Completed")
            throw new ValidationException("Công việc đã kết thúc và không thể nhận thêm kết quả.");
        if (authorization.IsAdmin)
        {
            if (!authorization.AdminExecutionConfirmed || !authorization.ExpectedTaskRevision.HasValue ||
                task.Revision != authorization.ExpectedTaskRevision.Value ||
                task.AssignedEmployeeId != authorization.ExpectedAssigneeId)
                throw new InvalidOperationException("Công việc đã thay đổi hoặc Admin chưa xác nhận. Hãy làm mới và xác nhận lại.");
        }
        else if (!authorization.IsLifeguard || !task.AssignedEmployeeId.HasValue ||
                  task.AssignedEmployeeId != log.InspectedBy ||
                  (task.TaskType != PoolDutyTaskTypes.Cleaning && !task.EmployeeShiftId.HasValue))
        {
            throw new UnauthorizedAccessException("Chỉ nhân viên được phân công mới có thể nộp kết quả công việc.");
        }
        else if ((authorization.ExpectedTaskRevision.HasValue && task.Revision != authorization.ExpectedTaskRevision.Value) ||
                 (authorization.ExpectedAssigneeId.HasValue && task.AssignedEmployeeId != authorization.ExpectedAssigneeId))
        {
            throw new InvalidOperationException("Công việc đã thay đổi. Hãy làm mới và xác nhận lại.");
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var today = VietnamTimeBoundary.GetDate(_timeProvider);
        if (task.TaskType == PoolDutyTaskTypes.Measurement && task.DutyDate < today)
            throw new ValidationException("Công việc đo nước của ngày trước đó đã qua ngày và được bỏ qua.");
        if (task.TaskType == PoolDutyTaskTypes.Measurement && task.ScheduledAtUtc.HasValue && now < task.ScheduledAtUtc.Value)
            throw new ValidationException("Chưa đến giờ thực hiện công việc đo.");
        if (!authorization.IsAdmin && task.TaskType != PoolDutyTaskTypes.Cleaning)
        {
            var assignmentTime = task.TaskType == PoolDutyTaskTypes.Measurement &&
                task.ScheduledAtUtc.HasValue && now >= task.ScheduledAtUtc.Value && now < TaskPerformanceTime(task, now)
                ? TaskPerformanceTime(task, now) : now;
            var activeAssignment = await FindEligibleShiftsAsync(assignmentTime, task.AssignedEmployeeId, task.ShiftId, cancellationToken);
            if (!activeAssignment.Any(item => item.Id == task.EmployeeShiftId))
                throw new UnauthorizedAccessException("Chỉ có thể nộp kết quả trong ca làm đã được phân công.");
        }

        if (task.TaskType == PoolDutyTaskTypes.Measurement)
        {
            if (task.WaterQualityLogId.HasValue)
                throw new ValidationException("Công việc đo này đã có kết quả. Làm mới danh sách công việc.");
            task.Status = "Completed";
            task.WaterQualityLogId = log.Id;
        }
        else if (task.TaskType == PoolDutyTaskTypes.Cleaning)
        {
            if (task.Status != "InProgress" && !(authorization.IsAdmin && task.Status == "Unassigned"))
                throw new ValidationException("Công việc xử lý nước chưa được phân công hoặc chưa bắt đầu.");
            task.WaterQualityLogId = log.Id;
            task.Status = log.Status == "WithinLimits" ? "Completed" : task.Status;
            if (!string.IsNullOrWhiteSpace(log.Recommendation))
                task.Notes = ClipTaskNotes(log.Recommendation);
        }
        else
        {
            throw new ValidationException("Loại công việc này không nhận kết quả đo chất lượng nước.");
        }

        task.LastExecutedBy = log.InspectedBy;
        task.LastExecutedAtUtc = now;
        task.LastExecutionAssigneeId = task.AssignedEmployeeId;
        task.LastExecutionWasAdminOverride = authorization.IsAdmin;
        task.Revision++;
        task.UpdatedBy = log.InspectedBy;
        task.UpdatedAt = now;
        _context.WaterQualityLogs.Add(log);

        if (task.TaskType == PoolDutyTaskTypes.Measurement
            && (log.Status is WaterQualityConstants.StatusWarning or WaterQualityConstants.StatusDanger))
        {
            await QueueSameDayCleaningFollowUpAsync(log, task.AssignedEmployeeId, today, now, cancellationToken);
        }
        else if (task.TaskType == PoolDutyTaskTypes.Cleaning
                 && (log.Status is WaterQualityConstants.StatusWarning or WaterQualityConstants.StatusDanger))
        {
            var content = $"Kết quả đo lại ngày {task.DutyDate:dd/MM/yyyy} vượt ngưỡng an toàn ({log.Status}). Công việc xử lý nước vẫn đang mở; cần tiếp tục xử lý và đo lại.";
            await QueueAdminTaskNoticeAsync(task, log.Id, content, cancellationToken, "Cảnh báo kết quả đo lại nước");
        }

        var createdTrendDuty = await ApplyThreeDayTrendDutyIfNeededAsync(log, now, cancellationToken);

        await _context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        var created = await _context.WaterQualityLogs.AsNoTracking()
            .Include(item => item.Inspector).ThenInclude(item => item!.UserProfile)
            .Include(item => item.Equipment)
            .SingleAsync(item => item.Id == log.Id, cancellationToken);
        var dto = MapToDto(created);
        ApplyTrendDutyToDto(dto, createdTrendDuty.Analysis, createdTrendDuty.GeneratedDuty);
        return dto;
    }

    public async Task<PagedResponse<PoolDutyScheduleDto>> GetOperationalTasksAsync(
        GetOperationalTasksQuery query, CancellationToken cancellationToken)
    {
        await SkipExpiredPastMeasurementTasksAsync(cancellationToken);

        var dbQuery = _context.PoolDutySchedules.AsNoTracking()
            .Where(item => item.TaskType != null)
            .Include(item => item.Shift)
            .Include(item => item.AssignedEmployee).ThenInclude(item => item!.UserProfile)
            .Include(item => item.AssignedEmployee).ThenInclude(item => item!.Role)
            .Include(item => item.WaterQualityLog)
            .AsQueryable();

        if (query.TaskId.HasValue) dbQuery = dbQuery.Where(item => item.Id == query.TaskId.Value);
        if (query.EmployeeId.HasValue) dbQuery = dbQuery.Where(item => item.AssignedEmployeeId == query.EmployeeId);
        if (query.FromDate.HasValue) dbQuery = dbQuery.Where(item => item.DutyDate >= query.FromDate.Value);
        if (query.ToDate.HasValue) dbQuery = dbQuery.Where(item => item.DutyDate <= query.ToDate.Value);
        if (!string.IsNullOrWhiteSpace(query.TaskType)) dbQuery = dbQuery.Where(item => item.TaskType == query.TaskType);
        if (!string.IsNullOrWhiteSpace(query.Status)) dbQuery = dbQuery.Where(item => item.Status == query.Status);

        var (page, pageSize) = Normalize(query.PageIndex, query.PageSize);
        var total = await dbQuery.CountAsync(cancellationToken);
        var tasks = await dbQuery
            .OrderBy(item => item.Status == "Completed" || item.Status == "Cancelled" ? 1 : 0)
            .ThenBy(item => item.DutyDate).ThenBy(item => item.ScheduledAtUtc)
            .ThenBy(item => item.Id).Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync(cancellationToken);
        var inspectionIds = tasks.Where(item => item.DailyInspectionId.HasValue)
            .Select(item => item.DailyInspectionId!.Value).ToArray();
        var inspections = await _context.DailyInspections.AsNoTracking()
            .Where(item => inspectionIds.Contains(item.Id))
            .Select(item => new
            {
                item.Id,
                item.OverallStatus,
                item.InspectionTime
            })
            .ToDictionaryAsync(item => item.Id, cancellationToken);
        var items = tasks.Select(task =>
        {
            var dto = MapToPoolDutyDto(task);
            if (task.DailyInspectionId.HasValue && inspections.TryGetValue(task.DailyInspectionId.Value, out var inspection))
            {
                dto.DailyInspectionId = inspection.Id;
                dto.DailyInspectionStatus = inspection.OverallStatus;
                dto.DailyInspectionAt = inspection.InspectionTime;
            }
            return dto;
        }).ToList();
        return new PagedResponse<PoolDutyScheduleDto>
        {
            Items = items,
            TotalCount = total,
            PageIndex = page,
            PageSize = pageSize
        };
    }

    public async Task<IReadOnlyList<PoolDutyMeasurementRecurrenceDto>> GetMeasurementRecurrencesAsync(
        CancellationToken cancellationToken)
    {
        var recurrences = await _context.PoolDutyMeasurementRecurrences.AsNoTracking()
            .OrderByDescending(item => item.IsActive).ThenBy(item => item.NextOccurrenceDate).ThenBy(item => item.Id)
            .ToListAsync(cancellationToken);
        var shiftIds = recurrences.Select(item => item.ShiftId).Distinct().ToArray();
        var employeeIds = recurrences.Where(item => item.PreferredEmployeeId.HasValue)
            .Select(item => item.PreferredEmployeeId!.Value).Distinct().ToArray();
        var shifts = await _context.Shifts.AsNoTracking().Where(item => shiftIds.Contains(item.Id))
            .ToDictionaryAsync(item => item.Id, cancellationToken);
        var employees = await _context.Users.AsNoTracking().Where(item => employeeIds.Contains(item.Id))
            .Select(item => new { item.Id, Name = item.UserProfile != null && !string.IsNullOrWhiteSpace(item.UserProfile.FullName)
                ? item.UserProfile.FullName : item.Username ?? "Nhân viên" })
            .ToDictionaryAsync(item => item.Id, item => item.Name, cancellationToken);
        return recurrences.Select(item => new PoolDutyMeasurementRecurrenceDto(item.Id, item.AnchorDate,
            item.NextOccurrenceDate, item.ScheduledTime, item.ShiftId, shifts.GetValueOrDefault(item.ShiftId)?.Name ?? "Ca không còn tồn tại",
            item.PreferredEmployeeId, item.PreferredEmployeeId.HasValue
                ? employees.GetValueOrDefault(item.PreferredEmployeeId.Value) ?? "Nhân viên không còn tồn tại" : "Tự động phân công",
            item.IsActive, item.CreatedAtUtc, item.UpdatedAtUtc)).ToList();
    }

    public async Task<OperationalTaskWeekConfigurationDto?> GetOperationalTaskWeekConfigurationAsync(
        DateOnly weekStart, CancellationToken cancellationToken)
    {
        var monday = WeekMonday(weekStart);
        return await ReadOperationalTaskWeekAsync(monday, cancellationToken);
    }

    public async Task<int> EnsureChecklistTasksAsync(DateOnly date, CancellationToken cancellationToken)
    {
        var today = VietnamTimeBoundary.GetDate(_timeProvider);
        if (date != today)
            throw new InvalidOperationException("Chỉ có thể chuẩn bị công việc kiểm tra thiết bị cho ngày hiện tại.");

        return await EnsureOperationalTasksForRangeAsync(date, date, null, cancellationToken);
    }

    public async Task<EnsureOperationalTaskWeekResultDto> EnsureOperationalTaskWeekAsync(EnsureOperationalTaskWeekCommand command,
        CancellationToken cancellationToken)
    {
        if (command.ActorId == Guid.Empty)
            throw new InvalidOperationException("Không xác định được quản trị viên tạo công việc.");

        if (command.WeekStart == default)
            throw new InvalidOperationException("Chọn tuần cần chuẩn bị.");
        var today = VietnamTimeBoundary.GetDate(_timeProvider);
        var monday = WeekMonday(command.WeekStart);
        if (monday > DateOnly.MaxValue.AddDays(-6))
            throw new InvalidOperationException("Tuần đã chọn vượt quá ngày tối đa được hỗ trợ.");
        var sunday = monday.AddDays(6);
        if (sunday < today)
            throw new InvalidOperationException("Chỉ có thể chuẩn bị tuần hiện tại hoặc tuần tương lai.");

        var now = _timeProvider.GetUtcNow().UtcDateTime;

        await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
        await _context.Database.ExecuteSqlRawAsync(
            "SELECT pg_advisory_xact_lock(hashtextextended('pool-operational-task-materializer', 0))", cancellationToken);

        var configuration = await _context.PoolDutyMeasurementRecurrences
            .SingleOrDefaultAsync(item => item.WeekStart == monday, cancellationToken);
        if (configuration is null)
        {
            configuration = new PoolDutyMeasurementRecurrence
            {
                Id = Guid.NewGuid(),
                WeekStart = monday,
                CreatedBy = command.ActorId,
                CreatedAtUtc = now
            };
            _context.PoolDutyMeasurementRecurrences.Add(configuration);
        }
        // A null preference represents automatic weekly preparation, not the legacy 0/3/6 rule.
        configuration.AnchorDate = monday;
        configuration.NextOccurrenceDate = monday;
        configuration.ScheduledTime = FixedShifts.Afternoon.AllowedFromTime;
        configuration.ShiftId = FixedShifts.Morning.Id;
        configuration.PreferredEmployeeId = null;
        configuration.IsActive = true;
        configuration.UpdatedAtUtc = now;

        var materialized = await MaterializeOperationalTasksForRangeAsync(monday, sunday, command.ActorId,
            [configuration], cancellationToken);
        await _context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        var summary = await ReadOperationalTaskWeekAsync(monday, cancellationToken);
        return new EnsureOperationalTaskWeekResultDto(monday, materialized.CreatedCount, materialized.ExistingCount,
            materialized.AssignedCount, summary.UnassignedCount, summary.Tasks, summary.Warnings);
    }

    public async Task CompleteOperationalChecklistTaskAsync(DailyInspection inspection,
        OperationalTaskExecutionAuthorization authorization, CancellationToken cancellationToken)
    {
        var taskId = inspection.OperationalTaskId
            ?? throw new InvalidOperationException("Công việc kiểm tra thiết bị không hợp lệ.");
        if (_context.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Nộp checklist gắn với công việc cần một giao dịch.");

        var taskReference = await _context.PoolDutySchedules.AsNoTracking()
            .Where(item => item.Id == taskId && item.TaskType == PoolDutyTaskTypes.EquipmentChecklist)
            .Select(item => new { item.AssignedEmployeeId, item.PreferredEmployeeId, item.ShiftId })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException("Không tìm thấy công việc kiểm tra thiết bị.");
        var employeeIds = new[] { taskReference.AssignedEmployeeId, taskReference.PreferredEmployeeId }
            .Where(item => item.HasValue).Select(item => item!.Value).Distinct().Order().ToArray();
        foreach (var employeeId in employeeIds)
            await _context.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT user_id FROM smart_pool.employees WHERE user_id = {employeeId} FOR UPDATE", cancellationToken);
        if (taskReference.ShiftId.HasValue)
            await _context.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT id FROM smart_pool.shifts WHERE id = {taskReference.ShiftId.Value} FOR UPDATE", cancellationToken);
        foreach (var employeeId in employeeIds)
            await _context.Database.ExecuteSqlInterpolatedAsync($"""
                SELECT id FROM smart_pool.employee_shifts WHERE employee_id = {employeeId}
                ORDER BY id FOR UPDATE
                """, cancellationToken);
        await _context.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT id FROM smart_pool.pool_duty_schedules WHERE id = {taskId} FOR UPDATE", cancellationToken);

        var task = _context.PoolDutySchedules.Local.SingleOrDefault(item => item.Id == taskId);
        if (task is null)
            task = await _context.PoolDutySchedules.SingleAsync(item => item.Id == taskId, cancellationToken);
        else
            await _context.Entry(task).ReloadAsync(cancellationToken);

        if (task.TaskType != PoolDutyTaskTypes.EquipmentChecklist ||
            task.DutyDate != inspection.InspectionDate ||
            task.InspectionWindow != (inspection.ShiftId == FixedShifts.Morning.Id
                ? PoolDutyInspectionWindows.Morning : PoolDutyInspectionWindows.Afternoon))
            throw new ValidationException("Công việc không khớp ngày hoặc khung giờ kiểm tra.");
        if (task.Status is "Completed" or "Cancelled")
            throw new InvalidOperationException("Công việc đã kết thúc. Hãy làm mới danh sách.");
        if (task.Revision != authorization.ExpectedTaskRevision ||
            task.AssignedEmployeeId != authorization.ExpectedAssigneeId)
            throw new InvalidOperationException("Công việc đã thay đổi. Hãy làm mới và xác nhận lại.");

        if (authorization.IsAdmin)
        {
            if (!authorization.AdminExecutionConfirmed)
                throw new InvalidOperationException("Admin phải xác nhận trước khi nộp công việc.");
        }
        else
        {
            if (!authorization.IsLifeguard || task.AssignedEmployeeId != inspection.InspectorId ||
                !task.EmployeeShiftId.HasValue || !task.ScheduledAtUtc.HasValue || !task.DueAtUtc.HasValue)
                throw new UnauthorizedAccessException("Chỉ nhân viên được phân công mới có thể nộp kết quả công việc.");

            var candidates = await FindEligibleShiftsAsync(TaskPerformanceTime(task,
                    _timeProvider.GetUtcNow().UtcDateTime), inspection.InspectorId, null, cancellationToken);
            var assignment = candidates.SingleOrDefault(item => item.Id == task.EmployeeShiftId.Value);
            if (assignment is null || assignment.ShiftId != task.ShiftId)
                throw new UnauthorizedAccessException("Ca làm được phân công không còn đủ điều kiện cho công việc này.");
            var interval = StaffAttendanceTiming.Interval(assignment.WorkDate, assignment.Shift);
            if (interval.Start > TaskPerformanceTime(task, _timeProvider.GetUtcNow().UtcDateTime) || interval.End < task.DueAtUtc.Value)
                throw new UnauthorizedAccessException("Ca làm được phân công không bao phủ khung kiểm tra.");
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        task.LastExecutedBy = inspection.InspectorId;
        task.LastExecutedAtUtc = now;
        task.LastExecutionAssigneeId = task.AssignedEmployeeId;
        task.LastExecutionWasAdminOverride = authorization.IsAdmin;
        task.DailyInspectionId = inspection.Id;
        task.Status = "Completed";
        task.Revision++;
        task.UpdatedBy = inspection.InspectorId;
        task.UpdatedAt = now;

        try
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new ValidationException("Ca kiểm tra đã có biên bản. Hãy làm mới danh sách.");
        }
    }

    private async Task<int> EnsureOperationalTasksForRangeAsync(DateOnly fromDate, DateOnly toDate,
        Guid? actorId, CancellationToken cancellationToken)
    {
        await SkipExpiredPastMeasurementTasksAsync(cancellationToken);

        var today = VietnamTimeBoundary.GetDate(_timeProvider);
        var effectiveFrom = fromDate < today ? today : fromDate;
        if (effectiveFrom > toDate)
            return 0;

        await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
        await _context.Database.ExecuteSqlRawAsync(
            "SELECT pg_advisory_xact_lock(hashtextextended('pool-operational-task-materializer', 0))", cancellationToken);
        var configurations = await _context.PoolDutyMeasurementRecurrences.AsNoTracking()
                .Where(item => item.IsActive && item.PreferredEmployeeId == null && item.WeekStart.HasValue && item.WeekStart.Value >= WeekMonday(fromDate) &&
                    item.WeekStart.Value <= WeekMonday(toDate))
                .OrderBy(item => item.WeekStart).ToListAsync(cancellationToken);
        var materialized = await MaterializeOperationalTasksForRangeAsync(effectiveFrom, toDate, actorId,
            configurations, cancellationToken);
        await _context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return materialized.CreatedCount;
    }

    private static DateOnly WeekMonday(DateOnly date) => date.AddDays(-((int)date.DayOfWeek + 6) % 7);

    public async Task<IReadOnlyList<PoolDutyEligibleEmployeeDto>> GetOperationalTaskAssigneesAsync(
        Guid taskId, CancellationToken cancellationToken)
    {
        var task = await _context.PoolDutySchedules.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == taskId && item.TaskType != null, cancellationToken)
            ?? throw new KeyNotFoundException("Không tìm thấy công việc.");
        if (task.Status is "Completed" or "Cancelled") return [];
        var atUtc = TaskPerformanceTime(task, _timeProvider.GetUtcNow().UtcDateTime);
        var requiredShiftId = task.TaskType == PoolDutyTaskTypes.Cleaning ? null : task.ShiftId;
        var candidates = await FindEligibleShiftsAsync(atUtc, null, requiredShiftId, cancellationToken);
        if (task.TaskType == PoolDutyTaskTypes.EquipmentChecklist && task.ScheduledAtUtc.HasValue && task.DueAtUtc.HasValue)
        {
            candidates = candidates.Where(item =>
            {
                var interval = StaffAttendanceTiming.Interval(item.WorkDate, item.Shift);
                return interval.Start <= atUtc && interval.End >= task.DueAtUtc.Value;
            }).ToList();
        }
        return candidates.Select(item => new PoolDutyEligibleEmployeeDto
        {
            EmployeeId = item.EmployeeId,
            Name = !string.IsNullOrWhiteSpace(item.Employee.User.UserProfile?.FullName)
                ? item.Employee.User.UserProfile.FullName : item.Employee.User.Username ?? "Nhân viên",
            EmployeeShiftId = item.Id,
            ShiftId = item.ShiftId,
            ShiftName = item.Shift.Name,
            ShiftStartTime = item.Shift.StartTime,
            ShiftEndTime = item.Shift.EndTime
        }).ToList();
    }

    public async Task<DailyInspectionDto?> GetOperationalTaskChecklistResultAsync(Guid taskId, Guid? employeeId,
        CancellationToken cancellationToken)
    {
        var task = await _context.PoolDutySchedules.AsNoTracking()
            .Where(item => item.Id == taskId && item.TaskType == PoolDutyTaskTypes.EquipmentChecklist)
            .Select(item => new { item.AssignedEmployeeId, item.DailyInspectionId })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException("Không tìm thấy công việc kiểm tra thiết bị.");
        if (employeeId.HasValue && task.AssignedEmployeeId != employeeId.Value)
            throw new UnauthorizedAccessException("Chỉ nhân viên được phân công mới có thể xem kết quả checklist này.");

        var inspection = await _context.DailyInspections.AsNoTracking()
            .Include(item => item.Inspector).ThenInclude(item => item!.UserProfile)
            .SingleOrDefaultAsync(item => item.Id == task.DailyInspectionId, cancellationToken);
        if (inspection is null) return null;

        List<DailyInspectionItemDto> items;
        try
        {
            items = JsonSerializer.Deserialize<List<DailyInspectionItemDto>>(
                inspection.ItemsJson, InspectionItemsJsonOptions) ?? [];
        }
        catch (JsonException)
        {
            items = [];
        }

        return new DailyInspectionDto
        {
            Id = inspection.Id,
            InspectorId = inspection.InspectorId,
            InspectorName = inspection.Inspector?.UserProfile?.FullName ?? inspection.Inspector?.Username ?? "Nhân viên",
            ShiftId = inspection.ShiftId ?? Guid.Empty,
            ShiftName = inspection.ShiftId.HasValue ? FixedShifts.FindById(inspection.ShiftId.Value)?.Name ?? "Ca trực" : "Chưa phân ca",
            InspectionDate = inspection.InspectionDate,
            InspectionTime = inspection.InspectionTime,
            OverallStatus = inspection.OverallStatus,
            TotalItems = items.Count,
            IssuesCount = items.Count(item => !item.IsPassed),
            Notes = inspection.Notes,
            Items = items
        };
    }

    public async Task<bool> StopMeasurementRecurrenceAsync(StopMeasurementRecurrenceCommand command,
        CancellationToken cancellationToken)
    {
        await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
        await _context.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT id FROM smart_pool.pool_duty_measurement_recurrences WHERE id = {command.RecurrenceId} FOR UPDATE", cancellationToken);
        var recurrence = await _context.PoolDutyMeasurementRecurrences
            .SingleOrDefaultAsync(item => item.Id == command.RecurrenceId, cancellationToken);
        if (recurrence is null) throw new KeyNotFoundException("Không tìm thấy lịch đo định kỳ.");
        if (recurrence.WeekStart.HasValue)
            throw new StaffConflictException("Cấu hình đo của tuần là bất biến và không thể dừng hoặc thay đổi.");
        if (!recurrence.IsActive) return false;
        recurrence.IsActive = false;
        recurrence.UpdatedAtUtc = _timeProvider.GetUtcNow().UtcDateTime;
        await _context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<PoolDutyScheduleDto> AssignOperationalTaskAsync(AssignOperationalTaskCommand command,
        CancellationToken cancellationToken)
    {
        await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
        var taskReference = await _context.PoolDutySchedules.AsNoTracking()
            .Where(item => item.Id == command.TaskId && item.TaskType != null)
            .Select(item => new { item.Id, item.TaskType, item.DutyDate, item.ShiftId, item.AssignedEmployeeId, item.PreferredEmployeeId })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException("Không tìm thấy công việc.");
        var assignmentReference = await _context.EmployeeShifts.AsNoTracking()
            .Where(item => item.Id == command.EmployeeShiftId && item.EmployeeId == command.EmployeeId)
            .Select(item => new { item.EmployeeId, item.ShiftId, item.WorkDate })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException("Ca đã chọn không tồn tại.");
        var employeeIds = new[] { command.EmployeeId, taskReference.AssignedEmployeeId, taskReference.PreferredEmployeeId }
            .Where(item => item.HasValue).Select(item => item!.Value).Distinct().Order().ToArray();
        foreach (var employeeId in employeeIds)
            await _context.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT user_id FROM smart_pool.employees WHERE user_id = {employeeId} FOR UPDATE", cancellationToken);
        foreach (var shiftId in new[] { taskReference.ShiftId, assignmentReference.ShiftId }
            .Where(item => item.HasValue).Select(item => item!.Value).Distinct().Order())
            await _context.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT id FROM smart_pool.shifts WHERE id = {shiftId} FOR UPDATE", cancellationToken);
        foreach (var employeeId in employeeIds)
        {
            await _context.Database.ExecuteSqlInterpolatedAsync($"""
                SELECT id FROM smart_pool.employee_shifts WHERE employee_id = {employeeId}
                ORDER BY id FOR UPDATE
                """, cancellationToken);
        }
        foreach (var employeeId in employeeIds)
        {
            await _context.Database.ExecuteSqlInterpolatedAsync($"""
                SELECT id FROM smart_pool.pool_duty_schedules WHERE assigned_employee_id = {employeeId}
                ORDER BY id FOR UPDATE
                """, cancellationToken);
        }
        await _context.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT id FROM smart_pool.pool_duty_schedules WHERE id = {command.TaskId} FOR UPDATE", cancellationToken);
        var task = await _context.PoolDutySchedules.Include(item => item.Shift).Include(item => item.AssignedEmployee)
            .ThenInclude(item => item!.UserProfile)
            .SingleOrDefaultAsync(item => item.Id == command.TaskId && item.TaskType != null, cancellationToken)
            ?? throw new KeyNotFoundException("Không tìm thấy công việc.");
        if (task.Status == "Cancelled" || task.Status == "Completed")
            throw new InvalidOperationException("Không thể phân công công việc đã kết thúc.");
        if (task.TaskType == PoolDutyTaskTypes.Measurement && task.DutyDate < VietnamTimeBoundary.GetDate(_timeProvider))
            throw new InvalidOperationException("Công việc đo nước của ngày cũ đã qua ngày và được bỏ qua.");
        if (task.Revision != command.ExpectedRevision)
        {
            if (task.AssignedEmployeeId == command.EmployeeId && task.EmployeeShiftId == command.EmployeeShiftId)
                return MapToPoolDutyDto(task);
            throw new InvalidOperationException("Công việc đã thay đổi. Hãy làm mới danh sách.");
        }

        var candidate = (await FindEligibleShiftsAsync(TaskPerformanceTime(task, _timeProvider.GetUtcNow().UtcDateTime),
                command.EmployeeId, task.TaskType == PoolDutyTaskTypes.Cleaning ? null : task.ShiftId, cancellationToken))
            .Where(item => task.TaskType != PoolDutyTaskTypes.EquipmentChecklist ||
                (task.ScheduledAtUtc.HasValue && task.DueAtUtc.HasValue &&
                  StaffAttendanceTiming.Interval(item.WorkDate, item.Shift).Start <= TaskPerformanceTime(task, _timeProvider.GetUtcNow().UtcDateTime) &&
                 StaffAttendanceTiming.Interval(item.WorkDate, item.Shift).End >= task.DueAtUtc.Value))
            .SingleOrDefault(item => item.Id == command.EmployeeShiftId)
            ?? throw new InvalidOperationException("Nhân viên phải là cứu hộ đang làm việc và có ca hợp lệ tại giờ công việc.");

        var oldEmployeeId = task.AssignedEmployeeId;
        task.AssignedEmployeeId = candidate.EmployeeId;
        task.PreferredEmployeeId = candidate.EmployeeId;
        task.EmployeeShiftId = candidate.Id;
        task.ShiftId = candidate.ShiftId;
        task.UnassignedReason = null;
        task.Status = task.TaskType == PoolDutyTaskTypes.Cleaning ? "InProgress" : "Scheduled";
        task.DueAtUtc = task.TaskType == PoolDutyTaskTypes.Cleaning
            ? StaffAttendanceTiming.Interval(candidate.WorkDate, candidate.Shift).End : task.DueAtUtc;
        task.Revision++;
        task.UpdatedBy = command.ActorId;
        task.UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime;
        var operationId = Guid.NewGuid();
        await QueueTaskNoticeAsync(task, operationId, candidate.EmployeeId, candidate.Employee.User.Email,
            "Bạn được phân công công việc", TaskMessage(task, candidate.Employee.User.UserProfile?.FullName ?? candidate.Employee.User.Username), cancellationToken);
        if (oldEmployeeId.HasValue && oldEmployeeId.Value != candidate.EmployeeId)
        {
            var oldUser = await _context.Users.AsNoTracking().SingleOrDefaultAsync(item => item.Id == oldEmployeeId.Value, cancellationToken);
            if (oldUser is not null)
                await QueueTaskNoticeAsync(task, operationId, oldUser.Id, oldUser.Email, "Công việc đã được chuyển",
                    $"Công việc ngày {task.DutyDate:dd/MM/yyyy} đã được chuyển cho nhân viên khác.", cancellationToken);
        }
        await _context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return MapToPoolDutyDto(task);
    }

    public async Task<PoolDutyScheduleDto> CancelOperationalTaskAsync(CancelOperationalTaskCommand command,
        CancellationToken cancellationToken)
    {
        await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
        var taskReference = await _context.PoolDutySchedules.AsNoTracking()
            .Where(item => item.Id == command.TaskId && item.TaskType != null)
            .Select(item => new { item.Id, item.AssignedEmployeeId, item.PreferredEmployeeId, item.ShiftId })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException("Không tìm thấy công việc.");
        foreach (var employeeId in new[] { taskReference.AssignedEmployeeId, taskReference.PreferredEmployeeId }
            .Where(item => item.HasValue).Select(item => item!.Value).Distinct().Order())
        {
            await _context.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT user_id FROM smart_pool.employees WHERE user_id = {employeeId} FOR UPDATE", cancellationToken);
        }
        if (taskReference.ShiftId.HasValue)
            await _context.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT id FROM smart_pool.shifts WHERE id = {taskReference.ShiftId.Value} FOR UPDATE", cancellationToken);
        foreach (var employeeId in new[] { taskReference.AssignedEmployeeId, taskReference.PreferredEmployeeId }
            .Where(item => item.HasValue).Select(item => item!.Value).Distinct().Order())
        {
            await _context.Database.ExecuteSqlInterpolatedAsync($"""
                SELECT id FROM smart_pool.employee_shifts WHERE employee_id = {employeeId}
                ORDER BY id FOR UPDATE
                """, cancellationToken);
            await _context.Database.ExecuteSqlInterpolatedAsync($"""
                SELECT id FROM smart_pool.pool_duty_schedules WHERE assigned_employee_id = {employeeId}
                ORDER BY id FOR UPDATE
                """, cancellationToken);
        }
        await _context.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT id FROM smart_pool.pool_duty_schedules WHERE id = {command.TaskId} FOR UPDATE", cancellationToken);
        var task = await _context.PoolDutySchedules.Include(item => item.Shift).Include(item => item.AssignedEmployee)
            .ThenInclude(item => item!.UserProfile)
            .SingleOrDefaultAsync(item => item.Id == command.TaskId && item.TaskType != null, cancellationToken)
            ?? throw new KeyNotFoundException("Không tìm thấy công việc.");
        if (task.Status == "Cancelled") return MapToPoolDutyDto(task);
        if (task.Revision != command.ExpectedRevision) throw new InvalidOperationException("Công việc đã thay đổi. Hãy làm mới danh sách.");
        if (task.Status == "Completed") throw new InvalidOperationException("Không thể hủy công việc đã hoàn thành.");

        task.Status = "Cancelled";
        task.Revision++;
        task.UpdatedBy = command.ActorId;
        task.UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime;
        if (task.AssignedEmployee is not null)
            await QueueTaskNoticeAsync(task, Guid.NewGuid(), task.AssignedEmployeeId, task.AssignedEmployee.Email,
                "Công việc đã được hủy", $"Công việc ngày {task.DutyDate:dd/MM/yyyy} đã được hủy bởi quản trị viên.", cancellationToken);
        await _context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return MapToPoolDutyDto(task);
    }

    public async Task MaterializeDueOperationalTasksAsync(CancellationToken cancellationToken)
    {
        var today = VietnamTimeBoundary.GetDate(_timeProvider);
        await EnsureOperationalTasksForRangeAsync(today, today, null, cancellationToken);
        await QueueDueOperationalTaskNoticesAsync(cancellationToken);
    }

    private async Task QueueDueOperationalTaskNoticesAsync(CancellationToken cancellationToken)
    {
        var today = VietnamTimeBoundary.GetDate(_timeProvider);
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
        var dueTasks = await _context.PoolDutySchedules.FromSqlInterpolated($"""
            SELECT * FROM smart_pool.pool_duty_schedules
            WHERE task_type IS NOT NULL
                AND duty_date >= {today}
                AND due_notice_sent_at_utc IS NULL
                AND scheduled_at_utc <= {now}
                AND status NOT IN ('Completed', 'Cancelled')
            ORDER BY scheduled_at_utc, id
            FOR UPDATE SKIP LOCKED
            """).ToListAsync(cancellationToken);

        foreach (var task in dueTasks)
        {
            task.DueNoticeSentAtUtc = now;
            if (task.AssignedEmployeeId.HasValue)
            {
                var employee = await _context.Users.AsNoTracking().Include(item => item.UserProfile)
                    .SingleAsync(item => item.Id == task.AssignedEmployeeId.Value, cancellationToken);
                var existingDelivery = await _context.StaffScheduleDeliveries.AnyAsync(item =>
                    item.OperationId == task.Id && item.RecipientId == employee.Id && item.Channel == "EMAIL",
                    cancellationToken);
                if (!existingDelivery)
                    await QueueTaskNoticeAsync(task, task.Id, employee.Id, employee.Email,
                        "Đến giờ thực hiện công việc", TaskMessage(task, employee.UserProfile?.FullName ?? employee.Username),
                        cancellationToken);
            }
            else
            {
                await QueueAdminTaskNoticeAsync(task, task.Id,
                    $"Đã đến giờ thực hiện công việc ngày {task.DutyDate:dd/MM/yyyy}; công việc chưa được phân công.",
                    cancellationToken);
            }
        }

        await _context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private async Task<PoolDutySchedule> QueueSameDayCleaningFollowUpAsync(
        WaterQualityLog log,
        Guid? preferredEmployeeId,
        DateOnly today,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        var eligibleEmployeeId = preferredEmployeeId.HasValue && preferredEmployeeId.Value != Guid.Empty
            ? preferredEmployeeId.Value
            : (Guid?)null;
        var isEligibleLifeguard = eligibleEmployeeId.HasValue && await _context.Employees.AsNoTracking()
            .AnyAsync(item => item.UserId == eligibleEmployeeId.Value
                && item.Status == "Working"
                && item.User.IsDeleted != true
                && item.User.Status != null
                && item.User.Status.ToUpper() == "ACTIVE"
                && item.User.Role != null
                && item.User.Role.Name.ToUpper() == "LIFEGUARD", cancellationToken);
        var currentShift = isEligibleLifeguard
            ? await FindEligibleShiftAsync(eligibleEmployeeId!.Value, today, nowUtc, null, cancellationToken)
            : null;
        var assignedEmployeeId = isEligibleLifeguard ? eligibleEmployeeId : null;
        var afternoonEndUtc = LocalToUtc(today, FixedShifts.Afternoon.EndTime);
        var dueAt = !isEligibleLifeguard
            ? (DateTime?)null
            : currentShift is not null
                ? StaffAttendanceTiming.Interval(currentShift.WorkDate, currentShift.Shift).End
                : nowUtc < afternoonEndUtc
                    ? afternoonEndUtc
                    : LocalToUtc(today, new TimeOnly(23, 59, 59));

        var followUp = new PoolDutySchedule
        {
            Id = Guid.NewGuid(),
            TaskType = PoolDutyTaskTypes.Cleaning,
            DutyDate = today,
            ShiftId = currentShift?.ShiftId,
            EmployeeShiftId = currentShift?.Id,
            AssignedEmployeeId = assignedEmployeeId,
            PreferredEmployeeId = assignedEmployeeId,
            TriggerWaterQualityLogId = log.Id,
            ScheduledAtUtc = nowUtc,
            DueAtUtc = dueAt,
            Status = isEligibleLifeguard ? "InProgress" : "Unassigned",
            UnassignedReason = null,
            AssignmentType = "Auto",
            Notes = ClipTaskNotes(log.Recommendation),
            Revision = 1,
            CreatedBy = log.InspectedBy,
            CreatedAt = nowUtc,
            UpdatedAt = nowUtc
        };
        _context.PoolDutySchedules.Add(followUp);

        if (!isEligibleLifeguard)
        {
            var content = $"Kết quả đo ngày {today:dd/MM/yyyy} là {log.Status}. Cần phân công công việc xử lý nước.";
            await QueueAdminTaskNoticeAsync(followUp, followUp.Id, content, cancellationToken);
        }
        else
        {
            var employee = await _context.Users.AsNoTracking()
                .Include(item => item.UserProfile)
                .SingleAsync(item => item.Id == eligibleEmployeeId!.Value, cancellationToken);
            await QueueTaskNoticeAsync(followUp, followUp.Id, employee.Id, employee.Email,
                "Cần xử lý chất lượng nước",
                TaskMessage(followUp, employee.UserProfile?.FullName ?? employee.Username),
                cancellationToken);
        }

        return followUp;
    }

    // Khóa theo ngày nghiệp vụ để hai phiếu đo độc lập gần như đồng thời không cùng thấy "chưa có task" rồi cùng tạo.
    // Khóa giữ đến hết transaction của phiếu đo; chỉ PostgreSQL mới có advisory lock.
    private async Task AcquireWaterQualityCleaningLockAsync(DateOnly dutyDate, CancellationToken cancellationToken)
    {
        if (!_context.Database.IsRelational()) return;
        await _context.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({$"water-quality-cleaning:{dutyDate:yyyy-MM-dd}"}, 0))",
            cancellationToken);
    }

    // Cleaning luôn gắn với một phiếu đo kích hoạt (ràng buộc ck_pool_duty_schedules_task_links),
    // nên điều kiện TriggerWaterQualityLogId != null xác định đúng task xử lý chất lượng nước.
    private Task<bool> HasOpenWaterQualityCleaningAsync(DateOnly dutyDate, CancellationToken cancellationToken) =>
        _context.PoolDutySchedules.AsNoTracking().AnyAsync(item =>
            item.TaskType == PoolDutyTaskTypes.Cleaning
            && item.TriggerWaterQualityLogId != null
            && item.DutyDate == dutyDate
            && (item.Status == "Scheduled" || item.Status == "InProgress" || item.Status == "Unassigned"),
            cancellationToken);

    private async Task<EmployeeShift?> FindEligibleShiftAsync(Guid? employeeId, DateOnly date, DateTime atUtc,
        Guid? shiftId, CancellationToken cancellationToken)
    {
        return (await FindEligibleShiftsAsync(atUtc, employeeId, shiftId, cancellationToken))
            .FirstOrDefault(item => item.WorkDate <= date && item.WorkDate >= date.AddDays(-1));
    }

    private async Task<List<EmployeeShift>> FindEligibleShiftsAsync(DateTime atUtc, Guid? employeeId, Guid? shiftId,
        CancellationToken cancellationToken)
    {
        var localDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTime.SpecifyKind(atUtc, DateTimeKind.Utc), VietnamTimeZone));
        var candidates = await _context.EmployeeShifts.Include(item => item.Employee).ThenInclude(item => item.User)
            .ThenInclude(item => item!.Role).Include(item => item.Employee).ThenInclude(item => item.User)
            .ThenInclude(item => item!.UserProfile).Include(item => item.Shift)
            .Where(item => item.Status != "Cancelled" && item.WorkDate >= localDate.AddDays(-1) && item.WorkDate <= localDate &&
                (!employeeId.HasValue || item.EmployeeId == employeeId.Value) &&
                (!shiftId.HasValue || item.ShiftId == shiftId.Value) &&
                item.Employee.Status == "Working" && item.Employee.User.IsDeleted != true && item.Employee.User.Status != null &&
                item.Employee.User.Status.ToUpper() == "ACTIVE" && item.Employee.User.Role != null &&
                item.Employee.User.Role.Name.ToUpper() == "LIFEGUARD" && item.Shift.IsActive == true)
            .OrderBy(item => item.WorkDate).ThenBy(item => item.Shift.StartTime).ThenBy(item => item.EmployeeId)
            .ToListAsync(cancellationToken);
        return candidates.Where(item =>
        {
            var interval = StaffAttendanceTiming.Interval(item.WorkDate, item.Shift);
            return atUtc >= interval.Start && atUtc < interval.End;
        }).ToList();
    }

    private async Task QueueAdminTaskNoticeAsync(PoolDutySchedule task, Guid operationId, string content,
        CancellationToken cancellationToken, string title = "Cần phân công công việc")
    {
        var admins = await _context.Users.AsNoTracking().Where(item => item.IsDeleted != true && item.Status != null &&
            item.Status.ToUpper() == "ACTIVE" && item.Role != null && item.Role.Name.ToUpper() == "ADMIN")
            .Select(item => new { item.Id, item.Email }).ToListAsync(cancellationToken);
        var existingDeliveries = await _context.StaffScheduleDeliveries.AsNoTracking()
            .Where(item => item.OperationId == operationId && item.Channel == "EMAIL")
            .Select(item => item.RecipientId).ToListAsync(cancellationToken);
        foreach (var admin in admins)
            if (!existingDeliveries.Contains(admin.Id))
                AddTaskNotice(task, operationId, null, admin.Id, admin.Email, title, content);
    }

    private Task QueueTaskNoticeAsync(PoolDutySchedule task, Guid operationId, Guid? employeeId,
        string? email, string title, string content, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!employeeId.HasValue)
            throw new InvalidOperationException("Email công việc được gửi cho người nhận gắn với nhân viên.");
        AddTaskNotice(task, operationId, employeeId, employeeId.Value, email, title, content);
        return Task.CompletedTask;
    }

    private void AddTaskNotice(PoolDutySchedule task, Guid operationId, Guid? employeeId, Guid recipientId,
        string? email, string title, string content)
    {
        _context.Notifications.Add(new Notification
        {
            Id = Guid.NewGuid(),
            UserId = recipientId,
            Title = title,
            Content = content,
            Type = "STAFF_TASK",
            IsRead = false,
            CreatedAt = _timeProvider.GetUtcNow().UtcDateTime
        });
        var validEmail = !string.IsNullOrWhiteSpace(email) && MailAddress.TryCreate(email, out var address) && address?.Address == email;
        var path = $"/admin/staff/tasks?taskId={task.Id:D}";
        _context.StaffScheduleDeliveries.Add(new StaffScheduleDelivery
        {
            OperationId = operationId,
            EmployeeId = employeeId,
            RecipientId = recipientId,
            Channel = "EMAIL",
            RecipientEmail = email ?? "",
            Subject = title,
            HtmlBody = $"<p>{WebUtility.HtmlEncode(content)}</p><p><a href=\"{WebUtility.HtmlEncode(path)}\">Mở công việc</a></p>",
            Status = validEmail ? "Pending" : "Failed",
            AttemptCount = validEmail ? 0 : 3,
            CreatedAtUtc = _timeProvider.GetUtcNow().UtcDateTime,
            LastErrorCode = validEmail ? null : "RECIPIENT_EMAIL_INVALID"
        });
    }

    private async Task SkipExpiredPastMeasurementTasksAsync(CancellationToken cancellationToken)
    {
        var today = VietnamTimeBoundary.GetDate(_timeProvider);
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        if (_context.Database.IsRelational())
        {
            await _context.PoolDutySchedules
                .Where(item => item.TaskType == PoolDutyTaskTypes.Measurement
                    && item.DutyDate < today
                    && !item.WaterQualityLogId.HasValue
                    && (item.Status == "Scheduled" || item.Status == "Unassigned" || item.Status == "InProgress"))
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(item => item.Status, "Cancelled")
                    .SetProperty(item => item.UnassignedReason, (string?)null)
                    .SetProperty(item => item.DueNoticeSentAtUtc, item => item.DueNoticeSentAtUtc ?? now)
                    .SetProperty(item => item.Notes, item => string.IsNullOrWhiteSpace(item.Notes)
                        ? "Đã qua ngày — bỏ qua do không đo trong ngày."
                        : item.Notes)
                    .SetProperty(item => item.Revision, item => item.Revision + 1)
                    .SetProperty(item => item.UpdatedAt, now),
                    cancellationToken);
            return;
        }

        var staleTasks = await _context.PoolDutySchedules
            .Where(item => item.TaskType == PoolDutyTaskTypes.Measurement
                && item.DutyDate < today
                && !item.WaterQualityLogId.HasValue
                && (item.Status == "Scheduled" || item.Status == "Unassigned" || item.Status == "InProgress"))
            .ToListAsync(cancellationToken);
        if (staleTasks.Count == 0) return;

        foreach (var task in staleTasks)
        {
            task.Status = "Cancelled";
            task.UnassignedReason = null;
            task.DueNoticeSentAtUtc ??= now;
            if (string.IsNullOrWhiteSpace(task.Notes))
                task.Notes = "Đã qua ngày — bỏ qua do không đo trong ngày.";
            task.Revision++;
            task.UpdatedAt = now;
        }

        await _context.SaveChangesAsync(cancellationToken);
    }

    private async Task<PoolDutyMeasurementRecurrenceDto> MapRecurrenceAsync(PoolDutyMeasurementRecurrence recurrence,
        CancellationToken cancellationToken)
    {
        var shift = await _context.Shifts.AsNoTracking().SingleOrDefaultAsync(item => item.Id == recurrence.ShiftId, cancellationToken);
        var employee = await _context.Users.AsNoTracking().Where(item => item.Id == recurrence.PreferredEmployeeId)
            .Select(item => item.UserProfile != null && !string.IsNullOrWhiteSpace(item.UserProfile.FullName)
                ? item.UserProfile.FullName : item.Username ?? "Nhân viên").SingleOrDefaultAsync(cancellationToken);
        return new(recurrence.Id, recurrence.AnchorDate, recurrence.NextOccurrenceDate, recurrence.ScheduledTime,
            recurrence.ShiftId, shift?.Name ?? "Ca không còn tồn tại", recurrence.PreferredEmployeeId,
            employee ?? "Nhân viên không còn tồn tại", recurrence.IsActive, recurrence.CreatedAtUtc, recurrence.UpdatedAtUtc);
    }

    private static bool TimeIsWithinShift(TimeOnly time, Shift shift) => shift.EndTime > shift.StartTime
        ? time >= shift.StartTime && time < shift.EndTime
        : time >= shift.StartTime || time < shift.EndTime;

    private static DateTime LocalToUtc(DateOnly date, TimeOnly time) =>
        TimeZoneInfo.ConvertTimeToUtc(date.ToDateTime(time, DateTimeKind.Unspecified), VietnamTimeZone);

    private static DateTime TaskPerformanceTime(PoolDutySchedule task, DateTime nowUtc)
    {
        if (task.TaskType is PoolDutyTaskTypes.Cleaning) return nowUtc;
        var window = task.ShiftId.HasValue ? FixedShifts.FindById(task.ShiftId.Value) : null;
        window ??= task.InspectionWindow == PoolDutyInspectionWindows.Afternoon ? FixedShifts.Afternoon : FixedShifts.Morning;
        var shiftStart = LocalToUtc(task.DutyDate, window.StartTime);
        // Scheduling precedes the working shift; eligibility still refers to the original shift.
        return task.ScheduledAtUtc == shiftStart.AddMinutes(-30) ? shiftStart : task.ScheduledAtUtc ?? shiftStart;
    }

    private static string TaskMessage(PoolDutySchedule task, string? employeeName) =>
        $"{employeeName?.Trim() ?? "Nhân viên"}, bạn được giao {(task.TaskType == PoolDutyTaskTypes.Measurement ? "đo chất lượng nước" : task.TaskType == PoolDutyTaskTypes.Cleaning ? "xử lý chất lượng nước" : "kiểm tra thiết bị")} ngày {task.DutyDate:dd/MM/yyyy}.";

    private static string? ClipTaskNotes(string? recommendation)
    {
        if (string.IsNullOrWhiteSpace(recommendation)) return null;
        var trimmed = recommendation.Trim();
        return trimmed.Length <= 490 ? trimmed : trimmed[..487] + "...";
    }
}
