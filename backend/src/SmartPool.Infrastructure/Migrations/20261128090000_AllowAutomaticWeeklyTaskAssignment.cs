using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SmartPool.Infrastructure.Persistence.DbContext;

namespace SmartPool.Infrastructure.Migrations;

[DbContext(typeof(SmartPoolDbContext))]
[Migration("20261128090000_AllowAutomaticWeeklyTaskAssignment")]
public sealed class AllowAutomaticWeeklyTaskAssignment : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AlterColumn<Guid>(name: "preferred_employee_id", schema: "smart_pool",
            table: "pool_duty_measurement_recurrences", type: "uuid", nullable: true,
            oldClrType: typeof(Guid), oldType: "uuid");

    // PostgreSQL rejects this rollback while automatic (null-preference) rows remain.
    // Do not invent an employee or delete preparation history to make rollback succeed.
    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.AlterColumn<Guid>(name: "preferred_employee_id", schema: "smart_pool",
            table: "pool_duty_measurement_recurrences", type: "uuid", nullable: false,
            oldClrType: typeof(Guid), oldType: "uuid", oldNullable: true);
}
