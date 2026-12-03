using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SmartPool.Infrastructure.Persistence.DbContext;

namespace SmartPool.Infrastructure.Migrations;

[DbContext(typeof(SmartPoolDbContext))]
[Migration("20261128150000_AddShiftCancellationAudit")]
public sealed class AddShiftCancellationAudit : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(name: "cancellation_reason", schema: "smart_pool", table: "employee_shifts",
            type: "character varying(2000)", maxLength: 2000, nullable: true);
        migrationBuilder.AddColumn<Guid>(name: "cancelled_by", schema: "smart_pool", table: "employee_shifts", type: "uuid", nullable: true);
        migrationBuilder.AddColumn<DateTime>(name: "cancelled_at_utc", schema: "smart_pool", table: "employee_shifts", type: "timestamp with time zone", nullable: true);
        migrationBuilder.AddColumn<Guid>(name: "staff_leave_request_id", schema: "smart_pool", table: "employee_shifts", type: "uuid", nullable: true);
        migrationBuilder.CreateIndex(name: "IX_employee_shifts_cancelled_by", schema: "smart_pool", table: "employee_shifts", column: "cancelled_by");
        migrationBuilder.CreateIndex(name: "IX_employee_shifts_staff_leave_request_id", schema: "smart_pool", table: "employee_shifts", column: "staff_leave_request_id");
        migrationBuilder.AddForeignKey(name: "FK_employee_shifts_users_cancelled_by", schema: "smart_pool", table: "employee_shifts",
            column: "cancelled_by", principalSchema: "smart_pool", principalTable: "users", principalColumn: "id", onDelete: ReferentialAction.Restrict);
        migrationBuilder.AddForeignKey(name: "FK_employee_shifts_staff_leave_requests_staff_leave_request_id", schema: "smart_pool", table: "employee_shifts",
            column: "staff_leave_request_id", principalSchema: "smart_pool", principalTable: "staff_leave_requests", principalColumn: "id", onDelete: ReferentialAction.Restrict);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(name: "FK_employee_shifts_users_cancelled_by", schema: "smart_pool", table: "employee_shifts");
        migrationBuilder.DropForeignKey(name: "FK_employee_shifts_staff_leave_requests_staff_leave_request_id", schema: "smart_pool", table: "employee_shifts");
        migrationBuilder.DropIndex(name: "IX_employee_shifts_cancelled_by", schema: "smart_pool", table: "employee_shifts");
        migrationBuilder.DropIndex(name: "IX_employee_shifts_staff_leave_request_id", schema: "smart_pool", table: "employee_shifts");
        foreach (var name in new[] { "cancellation_reason", "cancelled_by", "cancelled_at_utc", "staff_leave_request_id" })
            migrationBuilder.DropColumn(name: name, schema: "smart_pool", table: "employee_shifts");
    }
}
