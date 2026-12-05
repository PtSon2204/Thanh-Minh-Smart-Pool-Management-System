using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartPool.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class RegisteringSwimClassStatus : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE smart_pool.swim_classes
                SET status = 'Registering', updated_at = now()
                WHERE status = 'Active' AND registration_end_at > now();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE smart_pool.swim_classes
                SET status = 'Active', updated_at = now()
                WHERE status = 'Registering';
                """);
        }
    }
}
