using SmartPool.Application.Features.ManageWaterQuality.Dtos;

namespace SmartPool.Application.Features.ManageStaffs;

public sealed record StaffTaskAssignmentChange(Guid TaskId, Guid? PreviousEmployeeId,
    Guid? AssignedEmployeeId, Guid? EmployeeShiftId, string Status, long Revision,
    string? TaskName = null, string? PreviousEmployeeName = null, string? AssignedEmployeeName = null);

public sealed record StaffScheduleTaskChanges(
    IReadOnlyList<StaffTaskAssignmentChange> Tasks,
    IReadOnlyList<OperationalTaskStaffingWarningDto> Warnings);
