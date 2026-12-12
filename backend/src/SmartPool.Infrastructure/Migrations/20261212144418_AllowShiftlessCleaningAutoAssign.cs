using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartPool.Infrastructure.Migrations;

/// <inheritdoc />
public partial class AllowShiftlessCleaningAutoAssign : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_pool_duty_schedules_assigned_shift",
            schema: "smart_pool",
            table: "pool_duty_schedules");

        migrationBuilder.DropCheckConstraint(
            name: "ck_pool_duty_schedules_unassigned_cleaning",
            schema: "smart_pool",
            table: "pool_duty_schedules");

        migrationBuilder.AddCheckConstraint(
            name: "ck_pool_duty_schedules_assigned_shift",
            schema: "smart_pool",
            table: "pool_duty_schedules",
            sql: "task_type IS NULL OR task_type = 'Cleaning' OR assigned_employee_id IS NULL OR employee_shift_id IS NOT NULL");

        migrationBuilder.AddCheckConstraint(
            name: "ck_pool_duty_schedules_unassigned_cleaning",
            schema: "smart_pool",
            table: "pool_duty_schedules",
            sql: "task_type <> 'Cleaning' OR assigned_employee_id IS NULL OR due_at_utc IS NOT NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint(
            name: "ck_pool_duty_schedules_assigned_shift",
            schema: "smart_pool",
            table: "pool_duty_schedules");

        migrationBuilder.DropCheckConstraint(
            name: "ck_pool_duty_schedules_unassigned_cleaning",
            schema: "smart_pool",
            table: "pool_duty_schedules");

        migrationBuilder.AddCheckConstraint(
            name: "ck_pool_duty_schedules_assigned_shift",
            schema: "smart_pool",
            table: "pool_duty_schedules",
            sql: "task_type IS NULL OR assigned_employee_id IS NULL OR employee_shift_id IS NOT NULL");

        migrationBuilder.AddCheckConstraint(
            name: "ck_pool_duty_schedules_unassigned_cleaning",
            schema: "smart_pool",
            table: "pool_duty_schedules",
            sql: "task_type <> 'Cleaning' OR assigned_employee_id IS NULL OR (employee_shift_id IS NOT NULL AND due_at_utc IS NOT NULL)");
    }
}
