namespace SmartPool.Domain.Entities;

public class ClassAttendance
{
    public Guid Id { get; set; }

    public Guid SessionId { get; set; }

    public Guid RegistrationId { get; set; }

    public string? ImageUrl { get; set; }

    public string? ProgressNote { get; set; }

    public string Status { get; set; } = null!;

    // Null means the system marked an unattended student absent.
    public Guid? SubmittedByUserId { get; set; }

    public DateTime SubmittedAt { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public virtual ClassSession Session { get; set; } = null!;

    public virtual ClassRegistration Registration { get; set; } = null!;

    public virtual User? SubmittedByUser { get; set; }

}
