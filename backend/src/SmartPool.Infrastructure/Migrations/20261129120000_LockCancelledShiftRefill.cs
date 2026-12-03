using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using SmartPool.Infrastructure.Persistence.DbContext;

namespace SmartPool.Infrastructure.Migrations;

[DbContext(typeof(SmartPoolDbContext))]
[Migration("20261129120000_LockCancelledShiftRefill")]
public sealed class LockCancelledShiftRefill : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(name: "refill_closed", schema: "smart_pool", table: "employee_shifts",
            type: "boolean", nullable: false, defaultValue: false);
        migrationBuilder.Sql("UPDATE smart_pool.employee_shifts SET refill_closed = TRUE WHERE status = 'Cancelled'");
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(name: "refill_closed", schema: "smart_pool", table: "employee_shifts");
}
