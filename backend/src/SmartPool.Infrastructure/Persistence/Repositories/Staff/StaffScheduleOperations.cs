using Microsoft.EntityFrameworkCore;
using Npgsql;
using SmartPool.Application.Common.Models;
using SmartPool.Application.Common.Time;
using SmartPool.Application.Features.ManageStaffs;
using SmartPool.Application.Features.ManageStaffs.Commands.AssignShift;
using SmartPool.Application.Features.ManageStaffs.Commands.CancelShiftAssignment;
using SmartPool.Application.Features.ManageStaffs.Commands.RecordAttendance;
using SmartPool.Application.Features.ManageStaffs.Queries.GetSchedule;
using SmartPool.Application.Features.ManageStaffs.WorkPatterns;
using System.Text.Json;
using SmartPool.Domain.Entities;
using SmartPool.Infrastructure.Persistence.Repositories.WaterQuality;

namespace SmartPool.Infrastructure.Persistence.Repositories.Staff
{

public sealed partial class StaffOperations
{
    public async Task<PagedResponse<GetScheduleResponse>> GetScheduleAsync(GetScheduleQuery request, CancellationToken cancellationToken)
    {
        if (request.RequireEmployee && (request.EmployeeId is null || !await context.Employees.AsNoTracking().AnyAsync(item => item.UserId == request.EmployeeId, cancellationToken)))
            throw new StaffForbiddenException("Bạn không có quyền xem lịch làm việc này.");
        var query = context.EmployeeShifts.AsNoTracking().Include(item => item.ScheduleChange).Include(item => item.Shift).Include(item => item.Employee).ThenInclude(employee => employee.User).ThenInclude(user => user.UserProfile).AsQueryable();
        if (request.EmployeeId is not null) query = query.Where(item => item.EmployeeId == request.EmployeeId);
        if (request.Date is not null) query = query.Where(item => item.WorkDate == request.Date);
        if (request.FromDate is not null) query = query.Where(item => item.WorkDate >= request.FromDate);
        if (request.ToDate is not null) query = query.Where(item => item.WorkDate <= request.ToDate);
        if (!string.IsNullOrWhiteSpace(request.Status)) query = query.Where(item => item.Status == request.Status);
        var total = await query.CountAsync(cancellationToken); var page = Normalize(request.PageIndex, request.PageSize);
        var rows = await query.OrderBy(item => item.WorkDate).ThenBy(item => item.Shift.StartTime).ThenBy(item => item.EmployeeId).ThenBy(item => item.ShiftId).ThenBy(item => item.Id).Skip((page.Page - 1) * page.PageSize).Take(page.PageSize).ToListAsync(cancellationToken);
        return new PagedResponse<GetScheduleResponse> { Items = mapper.Map<List<GetScheduleResponse>>(rows), TotalCount = total, PageIndex = page.Page, PageSize = page.PageSize };
    }

    public async Task<AssignShiftResponse> AssignShiftAsync(AssignShiftCommand request, CancellationToken cancellationToken)
    {
        var today = VietnamTimeBoundary.GetDate(timeProvider);
        if (request.WorkDate < today || request.WorkDate == today && !request.CancelledAssignmentId.HasValue)
            throw new StaffConflictException("Chỉ có thể phân công ca từ ngày mai trở đi.");
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await LockEmployeesAsync([request.EmployeeId], cancellationToken);
        var taskOperations = new WaterQualityOperations(context, timeProvider);
        if (request.CancelledAssignmentId.HasValue)
        {
            await RequireOnboardingAdminAsync(request.ActorId ?? Guid.Empty, cancellationToken);
            await taskOperations.LockScheduleTaskRangeAsync(request.WorkDate, request.WorkDate, [request.EmployeeId], cancellationToken);
            var source = await context.EmployeeShifts.AsNoTracking().Include(x => x.Shift)
                .Include(x => x.Employee).ThenInclude(x => x.User).ThenInclude(x => x.Role)
                .SingleOrDefaultAsync(x => x.Id == request.CancelledAssignmentId, cancellationToken);
            if (source is null || source.Status != "Cancelled" || source.CheckInTime.HasValue || source.CheckOutTime.HasValue ||
                source.CancelledAtUtc is null || string.IsNullOrWhiteSpace(source.CancellationReason) ||
                source.WorkDate != request.WorkDate || source.ShiftId != request.ShiftId || source.EmployeeId == request.EmployeeId ||
                timeProvider.GetUtcNow().UtcDateTime >= StaffAttendanceTiming.Interval(source.WorkDate, source.Shift).End)
                throw new StaffConflictException("Ca nguồn không hợp lệ để bổ sung nhân viên sau hủy.");
            var sourceRole = source.Employee.User.Role?.Name;
            var targetRole = await EligibleEmployees().Where(x => x.UserId == request.EmployeeId)
                .Select(x => x.User.Role == null ? null : x.User.Role.Name).SingleOrDefaultAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(sourceRole) || string.IsNullOrWhiteSpace(targetRole) ||
                !string.Equals(sourceRole, targetRole, StringComparison.OrdinalIgnoreCase))
                throw new StaffConflictException("Nhân viên bổ sung phải có cùng vai trò với nhân viên đã hủy ca.");
            var claimed = await context.EmployeeShifts
                .Where(x => x.Id == request.CancelledAssignmentId && x.Status == "Cancelled" && !x.RefillClosed)
                .ExecuteUpdateAsync(setters => setters.SetProperty(x => x.RefillClosed, true), cancellationToken);
            if (claimed == 0)
                throw new StaffConflictException("Ca đã hủy đã khóa bổ sung nhân viên.");
        }
        else
            await LockShiftAsync(request.ShiftId, cancellationToken);
        var employee = await EligibleEmployees().AsNoTracking()
            .FirstOrDefaultAsync(item => item.UserId == request.EmployeeId, cancellationToken);
        if (employee is null) throw new KeyNotFoundException("Không tìm thấy nhân viên đang làm việc.");
        var patterns = await AppliedPatterns.AsNoTracking().Where(x => x.EmployeeId == request.EmployeeId).ToListAsync(cancellationToken);
        if (!ContractCoversAssignment(patterns, request.WorkDate))
            throw new StaffConflictException("Ngày phân công không thuộc thời hạn hợp đồng có hiệu lực.");
        var shift = await context.Shifts.FirstOrDefaultAsync(item => item.Id == request.ShiftId && item.IsActive == true, cancellationToken);
        if (shift is null) throw new KeyNotFoundException("Không tìm thấy ca làm việc đang hoạt động.");
        var assignments = await context.EmployeeShifts.Include(item => item.Shift).Where(item => item.EmployeeId == request.EmployeeId && item.WorkDate >= request.WorkDate.AddDays(-1) && item.WorkDate <= request.WorkDate.AddDays(1) && item.Status != "Cancelled").ToListAsync(cancellationToken);
        if (assignments.Any(item => Overlaps(request.WorkDate, shift, item.WorkDate, item.Shift))) throw new StaffConflictException("Ca làm việc bị trùng với lịch đã phân công.");
        var assignment = new EmployeeShift { Id = Guid.NewGuid(), EmployeeId = request.EmployeeId, ShiftId = request.ShiftId, WorkDate = request.WorkDate, Status = "Scheduled", CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow, Shift = shift };
        context.EmployeeShifts.Add(assignment);
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (IsExactTupleViolation(exception))
        {
            throw new StaffConflictException("Phân công này đã tồn tại.");
        }
        var response = mapper.Map<AssignShiftResponse>(assignment);
        if (request.CancelledAssignmentId.HasValue)
        {
            var plan = await taskOperations.PlanScheduleTaskChangeAsync([assignment], null, true, cancellationToken);
            await taskOperations.ApplyScheduleTaskChangeAsync(plan, request.ActorId, cancellationToken);
            response.TaskChanges = plan.Result;
            await context.SaveChangesAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return response;
    }

    public async Task<CancelShiftAssignmentResponse> CancelAssignmentAsync(CancelShiftAssignmentCommand request, CancellationToken cancellationToken)
    {
        var reference = await GetAssignmentAsync(request.Id, cancellationToken)
            ?? throw new KeyNotFoundException("Không tìm thấy lịch làm việc.");
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        await LockEmployeesAsync([reference.EmployeeId], cancellationToken);
        var tasks = new WaterQualityOperations(context, timeProvider);
        await tasks.LockScheduleTaskRangeAsync(reference.WorkDate, reference.WorkDate, [reference.EmployeeId], cancellationToken);
        var assignment = await ReadLockedCancellationSourceAsync(reference.Id, cancellationToken);
        if (assignment.EmployeeId != reference.EmployeeId || assignment.ShiftId != reference.ShiftId || assignment.WorkDate != reference.WorkDate)
            throw new StaffConflictException("Ca làm việc đã thay đổi. Hãy tải lại lịch.");
        await CancelLockedAssignmentAsync(assignment, request.Reason, request.ActorId, null, cancellationToken);
        var plan = await tasks.PlanScheduleTaskChangeAsync([assignment], null, false, cancellationToken);
        await tasks.ApplyScheduleTaskChangeAsync(plan, request.ActorId, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        var response = mapper.Map<CancelShiftAssignmentResponse>(assignment);
        response.TaskChanges = plan.Result;
        return response;
    }

    public async Task<RecordAttendanceResponse> RecordAttendanceAsync(RecordAttendanceCommand request, CancellationToken cancellationToken)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var assignment = await GetAssignmentAsync(request.Id, cancellationToken);
        if (assignment is null) throw new KeyNotFoundException("Không tìm thấy lịch làm việc.");
        if (request.OwnerId is not null && assignment.EmployeeId != request.OwnerId) throw new StaffForbiddenException("Bạn không có quyền chấm công cho lịch này.");
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var isManual = request.Method == "Manual";
        if (isManual)
        {
            var workDay = VietnamTimeBoundary.GetUtcDayBounds(assignment.WorkDate);
            if (now < workDay.StartUtc || now >= workDay.EndUtc)
                throw new StaffConflictException("Chỉ có thể chấm công thủ công cho ngày làm việc hiện tại.");
        }
        if (isManual && !request.CheckIn && (assignment.CheckInTime is null || assignment.CheckInTime >= now))
            throw new StaffConflictException("Giờ ra ca phải sau giờ vào ca.");
        if (request.CheckIn && !StaffAttendanceTiming.CanCheckIn(assignment, now, attendanceQrSettings.CheckInEarlyMinutes))
            throw new StaffConflictException($"Chỉ có thể check-in từ {attendanceQrSettings.CheckInEarlyMinutes} phút trước giờ bắt đầu đến trước giờ kết thúc ca.");
        if (!request.CheckIn && !StaffAttendanceTiming.CanCheckOut(assignment, now))
            throw new StaffConflictException("Chỉ có thể check-out từ giờ kết thúc ca sau khi đã check-in.");
        var changed = request.CheckIn
            ? await context.EmployeeShifts.Where(item => item.Id == request.Id && item.Status == "Scheduled" && item.CheckInTime == null && item.CheckOutTime == null && item.Employee.Status == "Working" && item.Employee.User.IsDeleted != true && item.Employee.User.Status != null && EF.Functions.ILike(item.Employee.User.Status, "ACTIVE")).ExecuteUpdateAsync(setters => setters.SetProperty(item => item.Status, "Present").SetProperty(item => item.CheckInTime, now).SetProperty(item => item.CheckInMethod, request.Method).SetProperty(item => item.UpdatedAt, now), cancellationToken)
            : await context.EmployeeShifts.Where(item => item.Id == request.Id && item.Status == "Present" && item.CheckInTime != null && item.CheckOutTime == null).ExecuteUpdateAsync(setters => setters.SetProperty(item => item.Status, "Completed").SetProperty(item => item.CheckOutTime, now).SetProperty(item => item.CheckOutMethod, request.Method).SetProperty(item => item.UpdatedAt, now), cancellationToken);
        if (changed == 0) throw new StaffConflictException(request.CheckIn ? "Không thể check-in lịch này." : "Cần check-in trước khi check-out.");
        context.AttendanceLogs.Add(new AttendanceLog
        {
            Id = Guid.NewGuid(),
            EmployeeShiftId = assignment.Id,
            Action = request.CheckIn ? "CheckIn" : "CheckOut",
            Method = request.Method,
            PerformedByUserId = request.PerformedByUserId,
            PerformedAtUtc = now,
            Reason = request.Method == "Manual" ? request.Reason!.Trim() : null,
            BeforeCheckInTime = assignment.CheckInTime,
            BeforeCheckOutTime = assignment.CheckOutTime,
            BeforeCheckInMethod = assignment.CheckInMethod,
            BeforeCheckOutMethod = assignment.CheckOutMethod,
            BeforeStatus = assignment.Status,
            AfterCheckInTime = request.CheckIn ? now : assignment.CheckInTime,
            AfterCheckOutTime = request.CheckIn ? assignment.CheckOutTime : now,
            AfterCheckInMethod = request.CheckIn ? request.Method : assignment.CheckInMethod,
            AfterCheckOutMethod = request.CheckIn ? assignment.CheckOutMethod : request.Method,
            AfterStatus = request.CheckIn ? "Present" : "Completed"
        });
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return mapper.Map<RecordAttendanceResponse>((await GetAssignmentAsync(request.Id, cancellationToken))!);
    }

    private async Task<EmployeeShift?> GetAssignmentAsync(Guid id, CancellationToken cancellationToken) => await context.EmployeeShifts.AsNoTracking().Include(item => item.Shift).FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
    private IQueryable<Employee> EligibleEmployees() => context.Employees.Where(item =>
        item.Status == "Working" && item.User.IsDeleted != true && item.User.Status != null &&
        EF.Functions.ILike(item.User.Status, "ACTIVE") && item.User.Role != null && item.User.Role.IsDeleted != true &&
        (EF.Functions.ILike(item.User.Role.Name, "SALES") ||
         EF.Functions.ILike(item.User.Role.Name, "LIFEGUARD") ||
         EF.Functions.ILike(item.User.Role.Name, "ADMIN")));
    private static bool ContractCoversAssignment(IReadOnlyCollection<StaffScheduleChange> patterns, DateOnly date)
    {
        // Legacy employees without contract revisions retain their existing scheduling behavior.
        if (patterns.Count == 0) return true;
        var revision = patterns.Where(x => x.EffectiveFrom <= date)
            .OrderByDescending(x => x.EffectiveFrom).ThenByDescending(x => x.AppliedVersion).FirstOrDefault();
        if (revision?.ContractJson is null) return false;
        try
        {
            var contract = ScheduleDeserialize<ContractTerms>(revision.ContractJson);
            return contract is not null && contract.StartDate != default && contract.EndDate >= contract.StartDate &&
                date >= contract.StartDate && date <= contract.EndDate;
        }
        catch (JsonException) { return false; }
    }
    private async Task LockEmployeesAsync(IEnumerable<Guid> employeeIds, CancellationToken cancellationToken)
    {
        foreach (var employeeId in employeeIds.Distinct().Order())
            await context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({employeeId.ToString()}, 0))", cancellationToken);
    }
    private async Task LockShiftAsync(Guid shiftId, CancellationToken cancellationToken)
    {
        var lockKey = $"shift:{shiftId}";
        await context.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", cancellationToken);
    }
    private static bool IsExactTupleViolation(DbUpdateException exception) =>
        exception.InnerException is PostgresException postgresException &&
        postgresException.SqlState == PostgresErrorCodes.UniqueViolation &&
        postgresException.ConstraintName == "ux_employee_shifts_employee_id_shift_id_work_date";
    private static bool Overlaps(DateOnly firstDate, Shift firstShift, DateOnly secondDate, Shift secondShift) { var first = StaffAttendanceTiming.Interval(firstDate, firstShift); var second = StaffAttendanceTiming.Interval(secondDate, secondShift); return first.Start < second.End && second.Start < first.End; }
}
}
