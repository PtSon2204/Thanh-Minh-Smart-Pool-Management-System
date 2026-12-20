using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using SmartPool.Application.Common.Models;
using SmartPool.Application.Features.ManageStaffs;
using SmartPool.Application.Features.ManageStaffs.LeaveRequests;
using SmartPool.Domain.Entities;
using SmartPool.Infrastructure.Persistence.Repositories.WaterQuality;

namespace SmartPool.Infrastructure.Persistence.Repositories.Staff;

public sealed partial class StaffOperations
{
    public async Task<StaffLeaveRequestResponse> SubmitStaffLeaveRequestAsync(
        SubmitStaffLeaveRequestCommand request, CancellationToken cancellationToken)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var employeeExists = await context.Employees.AnyAsync(item => item.UserId == request.EmployeeId, cancellationToken);
        if (!employeeExists) throw new StaffForbiddenException("Chỉ nhân viên hợp lệ mới có thể gửi yêu cầu Nghỉ/Bận.");

        List<EmployeeShift> shifts;
        DateOnly requestedDate;
        if (request.Scope == "Shift")
        {
            var shift = await context.EmployeeShifts.FromSqlInterpolated($"SELECT * FROM smart_pool.employee_shifts WHERE id = {request.EmployeeShiftId} AND employee_id = {request.EmployeeId} FOR SHARE")
                .Include(item => item.Shift)
                .SingleOrDefaultAsync(cancellationToken)
                ?? throw new KeyNotFoundException("Không tìm thấy ca làm việc thuộc nhân viên đang đăng nhập.");
            if (shift.Status != "Scheduled")
                throw new StaffConflictException("Chỉ có thể gửi yêu cầu cho ca đang được lên lịch.");
            shifts = [shift];
            requestedDate = shift.WorkDate;
        }
        else
        {
            requestedDate = request.Date!.Value;
            shifts = await context.EmployeeShifts.FromSqlInterpolated($"SELECT * FROM smart_pool.employee_shifts WHERE employee_id = {request.EmployeeId} AND work_date = {requestedDate} AND status = 'Scheduled' ORDER BY id FOR SHARE")
                .Include(item => item.Shift)
                .ToListAsync(cancellationToken);
            if (shifts.Count == 0)
                throw new StaffConflictException("Ngày đã chọn không có ca đang được lên lịch.");
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        if (shifts.Any(item => item.CheckInTime != null ||
            StaffAttendanceTiming.Interval(item.WorkDate, item.Shift).Start <= now))
            throw new StaffConflictException("Chỉ có thể xin nghỉ ca chưa bắt đầu.");

        var requestEntity = new StaffLeaveRequest
        {
            Id = Guid.NewGuid(),
            EmployeeId = request.EmployeeId,
            Scope = request.Scope,
            RequestedDate = requestedDate,
            EmployeeShiftIdsJson = JsonSerializer.Serialize(shifts.Select(item => item.Id)),
            Reason = request.Reason.Trim(),
            Status = "Pending",
            CreatedAtUtc = timeProvider.GetUtcNow().UtcDateTime
        };
        context.StaffLeaveRequests.Add(requestEntity);
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return await WithShiftDetailsAsync(ToLeaveRequestResponse(requestEntity, null), cancellationToken);
    }

    public async Task<PagedResponse<StaffLeaveRequestResponse>> ListMyStaffLeaveRequestsAsync(
        ListMyStaffLeaveRequestsQuery request, CancellationToken cancellationToken)
    {
        var query = context.StaffLeaveRequests.AsNoTracking()
            .Where(item => item.EmployeeId == request.EmployeeId);
        var total = await query.CountAsync(cancellationToken);
        var page = Normalize(request.PageIndex, request.PageSize);
        var rows = await query.OrderByDescending(item => item.CreatedAtUtc).ThenByDescending(item => item.Id)
            .Skip((page.Page - 1) * page.PageSize).Take(page.PageSize).ToListAsync(cancellationToken);
        return new PagedResponse<StaffLeaveRequestResponse>
        {
            Items = await WithShiftDetailsAsync(rows.Select(item => ToLeaveRequestResponse(item, null)).ToList(), cancellationToken),
            TotalCount = total, PageIndex = page.Page, PageSize = page.PageSize
        };
    }

    public async Task<PagedResponse<StaffLeaveRequestResponse>> ListStaffLeaveRequestsAsync(
        ListStaffLeaveRequestsQuery request, CancellationToken cancellationToken)
    {
        var query = context.StaffLeaveRequests.AsNoTracking().AsQueryable();
        if (request.Status is not null) query = query.Where(item => item.Status == request.Status);
        if (request.Date.HasValue) query = query.Where(item => item.RequestedDate == request.Date.Value);
        if (request.FromDate.HasValue) query = query.Where(item => item.RequestedDate >= request.FromDate.Value);
        if (request.ToDate.HasValue) query = query.Where(item => item.RequestedDate <= request.ToDate.Value);
        if (request.EmployeeId.HasValue) query = query.Where(item => item.EmployeeId == request.EmployeeId.Value);
        var total = await query.CountAsync(cancellationToken);
        var page = Normalize(request.PageIndex, request.PageSize);
        var rows = await query.OrderByDescending(item => item.Status == "Pending")
            .ThenByDescending(item => item.CreatedAtUtc).ThenByDescending(item => item.Id)
            .Skip((page.Page - 1) * page.PageSize).Take(page.PageSize)
            .Join(context.Employees.AsNoTracking().Include(employee => employee.User).ThenInclude(user => user.UserProfile),
                leave => leave.EmployeeId, employee => employee.UserId,
                (leave, employee) => new
                {
                    Leave = leave,
                    EmployeeName = employee.User.UserProfile != null && !string.IsNullOrWhiteSpace(employee.User.UserProfile.FullName)
                        ? employee.User.UserProfile.FullName : employee.User.Username
                })
            .ToListAsync(cancellationToken);
        return new PagedResponse<StaffLeaveRequestResponse>
        {
            Items = await WithShiftDetailsAsync(rows.Select(item => ToLeaveRequestResponse(item.Leave, item.EmployeeName)).ToList(), cancellationToken),
            TotalCount = total, PageIndex = page.Page, PageSize = page.PageSize
        };
    }

    public async Task<StaffLeaveRequestResponse> DecideStaffLeaveRequestAsync(
        DecideStaffLeaveRequestCommand request, CancellationToken cancellationToken)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
        var item = await context.StaffLeaveRequests.FromSqlInterpolated($"SELECT * FROM smart_pool.staff_leave_requests WHERE id = {request.Id} FOR UPDATE")
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException("Không tìm thấy yêu cầu Nghỉ/Bận.");
        await context.Entry(item).ReloadAsync(cancellationToken);

        var desiredStatus = request.Decision == "Reject" ? "Rejected" : "Approved";
        if (item.Status == desiredStatus)
        {
            await transaction.CommitAsync(cancellationToken);
            return await WithShiftDetailsAsync(ToLeaveRequestResponse(item, null), cancellationToken);
        }
        if (item.Status != "Pending")
            throw new StaffConflictException("Yêu cầu đã được xử lý bằng một quyết định khác.");
        StaffScheduleTaskChanges? taskChanges = null;
        if (request.Decision == "Approve")
        {
            var ids = JsonSerializer.Deserialize<Guid[]>(item.EmployeeShiftIdsJson) ?? [];
            if (ids.Length == 0 || ids.Distinct().Count() != ids.Length || item.Scope == "Shift" && ids.Length != 1)
                throw new StaffConflictException("Phạm vi yêu cầu không hợp lệ.");
            var references = await context.EmployeeShifts.AsNoTracking().Where(x => ids.Contains(x.Id)).ToListAsync(cancellationToken);
            if (references.Count != ids.Length || references.Any(x => x.EmployeeId != item.EmployeeId || x.WorkDate != item.RequestedDate))
                throw new StaffConflictException("Ca làm việc không còn thuộc phạm vi yêu cầu.");
            await LockEmployeesAsync([item.EmployeeId], cancellationToken);
            var taskOperations = new WaterQualityOperations(context, timeProvider);
            await taskOperations.LockScheduleTaskRangeAsync(item.RequestedDate, item.RequestedDate, [item.EmployeeId], cancellationToken);
            var sources = new List<EmployeeShift>();
            foreach (var id in ids.Order())
            {
                var source = await ReadLockedCancellationSourceAsync(id, cancellationToken);
                if (source.EmployeeId != item.EmployeeId || source.WorkDate != item.RequestedDate)
                    throw new StaffConflictException("Ca làm việc không còn thuộc phạm vi yêu cầu.");
                if (!await HasConfirmedReplacementAsync(source, cancellationToken))
                    await CancelLockedAssignmentAsync(source, item.Reason, request.ActorId, item.Id, cancellationToken);
                else
                    source.StaffLeaveRequestId = item.Id;
                // Confirmed replacements are already handled. Do not touch the replacement's task assignment.
                sources.Add(source);
            }
            var plan = await taskOperations.PlanScheduleTaskChangeAsync(sources, null, false, cancellationToken);
            await taskOperations.ApplyScheduleTaskChangeAsync(plan, request.ActorId, cancellationToken);
            taskChanges = plan.Result;
        }

        item.Status = desiredStatus;
        item.DecisionActorId = request.ActorId;
        item.DecisionAtUtc = timeProvider.GetUtcNow().UtcDateTime;
        await context.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return await WithShiftDetailsAsync(ToLeaveRequestResponse(item, null) with { TaskChanges = taskChanges }, cancellationToken);
    }

    private sealed record LeaveShiftInfo(string ShiftName, TimeOnly StartTime, TimeOnly EndTime, DateOnly WorkDate);

    private async Task<List<StaffLeaveRequestResponse>> WithShiftDetailsAsync(
        List<StaffLeaveRequestResponse> items, CancellationToken cancellationToken)
    {
        var ids = items.SelectMany(item => item.EmployeeShiftIds).Distinct().ToArray();
        var shifts = ids.Length == 0
            ? new Dictionary<Guid, LeaveShiftInfo>()
            : await context.EmployeeShifts.AsNoTracking().Where(item => ids.Contains(item.Id))
                .Select(item => new { item.Id, item.WorkDate, item.Shift.Name, item.Shift.StartTime, item.Shift.EndTime })
                .ToDictionaryAsync(item => item.Id,
                    item => new LeaveShiftInfo(item.Name, item.StartTime, item.EndTime, item.WorkDate), cancellationToken);
        return items.Select(item => item with
        {
            Shifts = item.EmployeeShiftIds.Select(id => shifts.TryGetValue(id, out var shift)
                ? new StaffLeaveShiftView(id, shift.ShiftName, shift.StartTime, shift.EndTime, shift.WorkDate)
                : new StaffLeaveShiftView(id, null, null, null, null)).ToList()
        }).ToList();
    }

    private async Task<StaffLeaveRequestResponse> WithShiftDetailsAsync(
        StaffLeaveRequestResponse item, CancellationToken cancellationToken) =>
        (await WithShiftDetailsAsync([item], cancellationToken))[0];

    private static StaffLeaveRequestResponse ToLeaveRequestResponse(StaffLeaveRequest item, string? employeeName) =>
        new(item.Id, item.EmployeeId, employeeName, item.Scope, item.RequestedDate,
            JsonSerializer.Deserialize<Guid[]>(item.EmployeeShiftIdsJson) ?? [], item.Reason, item.Status, item.CreatedAtUtc,
            item.DecisionActorId, item.DecisionAtUtc);
}
