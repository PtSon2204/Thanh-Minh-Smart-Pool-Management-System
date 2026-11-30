using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using SmartPool.Domain.Entities;

namespace SmartPool.Infrastructure.Persistence.Configurations;

public sealed class StaffLeaveRequestConfiguration : IEntityTypeConfiguration<StaffLeaveRequest>
{
    public void Configure(EntityTypeBuilder<StaffLeaveRequest> entity)
    {
        entity.ToTable("staff_leave_requests", "smart_pool", table =>
        {
            table.HasCheckConstraint("ck_staff_leave_requests_scope", "scope IN ('Shift','Day')");
            table.HasCheckConstraint("ck_staff_leave_requests_status", "status IN ('Pending','Approved','Rejected')");
            table.HasCheckConstraint("ck_staff_leave_requests_decision", "(status = 'Pending' AND decision_actor_id IS NULL AND decision_at_utc IS NULL) OR (status <> 'Pending' AND decision_actor_id IS NOT NULL AND decision_at_utc IS NOT NULL)");
            table.HasCheckConstraint("ck_staff_leave_requests_shift_ids", "jsonb_typeof(employee_shift_ids_json) = 'array' AND jsonb_array_length(employee_shift_ids_json) > 0");
            table.HasCheckConstraint("ck_staff_leave_requests_reason", "btrim(reason) <> ''");
        });

        entity.HasKey(item => item.Id).HasName("staff_leave_requests_pkey");
        entity.Property(item => item.Id).HasDefaultValueSql("uuid_generate_v4()").HasColumnName("id");
        entity.Property(item => item.EmployeeId).HasColumnName("employee_id");
        entity.Property(item => item.Scope).HasMaxLength(16).HasColumnName("scope");
        entity.Property(item => item.RequestedDate).HasColumnName("requested_date");
        entity.Property(item => item.EmployeeShiftIdsJson).HasColumnType("jsonb").HasColumnName("employee_shift_ids_json");
        entity.Property(item => item.Reason).HasMaxLength(2000).HasColumnName("reason");
        entity.Property(item => item.Status).HasMaxLength(16).HasDefaultValue("Pending").HasColumnName("status");
        entity.Property(item => item.CreatedAtUtc).HasDefaultValueSql("now()").HasColumnName("created_at_utc");
        entity.Property(item => item.DecisionActorId).HasColumnName("decision_actor_id");
        entity.Property(item => item.DecisionAtUtc).HasColumnName("decision_at_utc");
        entity.HasIndex(item => new { item.EmployeeId, item.CreatedAtUtc });
        entity.HasIndex(item => new { item.Status, item.RequestedDate });
        entity.HasOne(item => item.Employee).WithMany().HasForeignKey(item => item.EmployeeId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("staff_leave_requests_employee_id_fkey");
        entity.HasOne<User>().WithMany().HasForeignKey(item => item.DecisionActorId)
            .OnDelete(DeleteBehavior.Restrict).HasConstraintName("staff_leave_requests_decision_actor_id_fkey");
    }
}
