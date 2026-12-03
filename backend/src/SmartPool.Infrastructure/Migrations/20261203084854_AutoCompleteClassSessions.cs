using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartPool.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AutoCompleteClassSessions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "submitted_by_user_id",
                schema: "smart_pool",
                table: "class_attendances",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.Sql("""
                UPDATE smart_pool.class_attendances
                SET status = 'Verified'
                WHERE status = 'Approved' AND image_url IS NOT NULL;
                """);

            migrationBuilder.AddCheckConstraint(
                name: "ck_class_attendances_status",
                schema: "smart_pool",
                table: "class_attendances",
                sql: "status IN ('Verified', 'Absent')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_class_sessions_status",
                schema: "smart_pool",
                table: "class_sessions",
                sql: "status IN ('Scheduled', 'Completed', 'Cancelled')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM smart_pool.class_attendances WHERE submitted_by_user_id IS NULL) THEN
                        RAISE EXCEPTION 'Cannot make submitted_by_user_id required while system-marked attendances exist';
                    END IF;
                END $$;
                """);

            migrationBuilder.AlterColumn<Guid>(
                name: "submitted_by_user_id",
                schema: "smart_pool",
                table: "class_attendances",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.DropCheckConstraint(
                name: "ck_class_attendances_status",
                schema: "smart_pool",
                table: "class_attendances");

            migrationBuilder.DropCheckConstraint(
                name: "ck_class_sessions_status",
                schema: "smart_pool",
                table: "class_sessions");
        }
    }
}
