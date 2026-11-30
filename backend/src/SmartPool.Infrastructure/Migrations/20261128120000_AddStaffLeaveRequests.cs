using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SmartPool.Infrastructure.Persistence.DbContext;

namespace SmartPool.Infrastructure.Migrations;

[DbContext(typeof(SmartPoolDbContext))]
[Migration("20261128120000_AddStaffLeaveRequests")]
public sealed class AddStaffLeaveRequests : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "staff_leave_requests",
            schema: "smart_pool",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false, defaultValueSql: "uuid_generate_v4()"),
                employee_id = table.Column<Guid>(type: "uuid", nullable: false),
                scope = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                requested_date = table.Column<DateOnly>(type: "date", nullable: false),
                employee_shift_ids_json = table.Column<string>(type: "jsonb", nullable: false),
                reason = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false, defaultValue: "Pending"),
                created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()"),
                decision_actor_id = table.Column<Guid>(type: "uuid", nullable: true),
                decision_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("staff_leave_requests_pkey", x => x.id);
                table.ForeignKey("staff_leave_requests_employee_id_fkey", x => x.employee_id,
                    principalSchema: "smart_pool", principalTable: "employees", principalColumn: "user_id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("staff_leave_requests_decision_actor_id_fkey", x => x.decision_actor_id,
                    principalSchema: "smart_pool", principalTable: "users", principalColumn: "id", onDelete: ReferentialAction.Restrict);
                table.CheckConstraint("ck_staff_leave_requests_decision", "(status = 'Pending' AND decision_actor_id IS NULL AND decision_at_utc IS NULL) OR (status <> 'Pending' AND decision_actor_id IS NOT NULL AND decision_at_utc IS NOT NULL)");
                table.CheckConstraint("ck_staff_leave_requests_reason", "btrim(reason) <> ''");
                table.CheckConstraint("ck_staff_leave_requests_scope", "scope IN ('Shift','Day')");
                table.CheckConstraint("ck_staff_leave_requests_shift_ids", "jsonb_typeof(employee_shift_ids_json) = 'array' AND jsonb_array_length(employee_shift_ids_json) > 0");
                table.CheckConstraint("ck_staff_leave_requests_status", "status IN ('Pending','Approved','Rejected')");
            });

        migrationBuilder.CreateIndex("IX_staff_leave_requests_EmployeeId_CreatedAtUtc", "staff_leave_requests",
            new[] { "employee_id", "created_at_utc" }, schema: "smart_pool");
        migrationBuilder.CreateIndex("IX_staff_leave_requests_Status_RequestedDate", "staff_leave_requests",
            new[] { "status", "requested_date" }, schema: "smart_pool");
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropTable(name: "staff_leave_requests", schema: "smart_pool");
}
