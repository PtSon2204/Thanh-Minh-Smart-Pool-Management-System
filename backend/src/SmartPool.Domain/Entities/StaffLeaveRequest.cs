namespace SmartPool.Domain.Entities;

public sealed class StaffLeaveRequest
{
    public Guid Id { get; set; }
    public Guid EmployeeId { get; set; }
    public string Scope { get; set; } = null!;
    public DateOnly RequestedDate { get; set; }
    public string EmployeeShiftIdsJson { get; set; } = "[]";
    public string Reason { get; set; } = null!;
    public string Status { get; set; } = "Pending";
    public DateTime CreatedAtUtc { get; set; }
    public Guid? DecisionActorId { get; set; }
    public DateTime? DecisionAtUtc { get; set; }
    public Employee Employee { get; set; } = null!;
}
