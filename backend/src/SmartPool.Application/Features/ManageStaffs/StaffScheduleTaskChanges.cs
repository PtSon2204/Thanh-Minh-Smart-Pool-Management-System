using SmartPool.Application.Features.ManageWaterQuality.Dtos;

namespace SmartPool.Application.Features.ManageStaffs;

public sealed record StaffTaskAssignmentChange(Guid TaskId, Guid? PreviousEmployeeId,
    Guid? AssignedEmployeeId, Guid? EmployeeShiftId, string Status, long Revision);

public sealed record StaffScheduleTaskChanges(
    IReadOnlyList<StaffTaskAssignmentChange> Tasks,
    IReadOnlyList<OperationalTaskStaffingWarningDto> Warnings);
