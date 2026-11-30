using MediatR;

namespace SmartPool.Application.Features.ManageStaffs.Commands.AssignShift
{
    public sealed class AssignShiftCommand : IRequest<AssignShiftResponse>
    {
        public Guid EmployeeId { get; set; }
        public Guid ShiftId { get; set; }
        public DateOnly WorkDate { get; set; }
        public Guid? CancelledAssignmentId { get; set; }
        [System.Text.Json.Serialization.JsonIgnore] public Guid? ActorId { get; set; }
    }
}
