using Microsoft.EntityFrameworkCore;
using SmartPool.Application.Features.ManageStaffs;
using SmartPool.Application.Features.ManageStaffs.WorkPatterns;
using SmartPool.Domain.Entities;

namespace SmartPool.Infrastructure.Persistence.Repositories.Staff;

public sealed partial class StaffOperations
{
    private async Task<EmployeeShift> ReadLockedCancellationSourceAsync(Guid id, CancellationToken ct)
    {
        var assignment = await context.EmployeeShifts.Include(x => x.Shift).SingleOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new KeyNotFoundException("Không tìm thấy lịch làm việc.");
        await context.Entry(assignment).ReloadAsync(ct);
        return assignment;
    }

    private async Task CancelLockedAssignmentAsync(EmployeeShift assignment, string? reason,
        Guid? actorId, Guid? leaveRequestId, CancellationToken ct)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var normalizedReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        if (assignment.Status != "Scheduled" || assignment.CheckInTime.HasValue || assignment.CheckOutTime.HasValue)
            throw new StaffConflictException("Chỉ có thể hủy lịch chưa chấm công.");
        var changed = await context.EmployeeShifts.Where(x => x.Id == assignment.Id && x.Status == "Scheduled" &&
            x.CheckInTime == null && x.CheckOutTime == null).ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Status, "Cancelled").SetProperty(x => x.UpdatedAt, now)
                .SetProperty(x => x.CancellationReason, normalizedReason).SetProperty(x => x.CancelledBy, actorId)
                .SetProperty(x => x.CancelledAtUtc, now).SetProperty(x => x.StaffLeaveRequestId, leaveRequestId), ct);
        if (changed != 1) throw new StaffConflictException("Chỉ có thể hủy lịch đang được lên kế hoạch.");
        await context.Entry(assignment).ReloadAsync(ct);
    }

    private async Task<bool> HasConfirmedReplacementAsync(EmployeeShift source, CancellationToken ct)
    {
        if (source.Status != "Cancelled" || source.CheckInTime.HasValue || source.CheckOutTime.HasValue) return false;
        var receipts = await context.StaffScheduleChanges.AsNoTracking().Where(x => x.Kind == "Replace" &&
            x.EmployeeId == source.EmployeeId && x.WorkDate == source.WorkDate && x.AppliedVersion != null &&
            x.OperationId != null && x.ResponseJson != null && x.DestinationShiftId == source.ShiftId).ToListAsync(ct);
        return receipts.Any(x => ScheduleDeserialize<Guid[]>(x.SourceAssignmentIdsJson!).SequenceEqual(new[] { source.Id }) &&
            ScheduleDeserialize<StaffShiftReplacementResult>(x.ResponseJson!) is var result && result.Status == "completed" &&
            result.SourceAssignmentId == source.Id && result.OriginalEmployeeId == source.EmployeeId &&
            result.WorkDate == source.WorkDate && result.ShiftId == source.ShiftId && result.OperationId == x.OperationId &&
            result.ReplacementEmployeeId == x.DestinationEmployeeId && result.ReplacementAssignmentId.HasValue);
    }
}
