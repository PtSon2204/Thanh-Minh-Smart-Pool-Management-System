using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SmartPool.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class ReuseTicketQrCodeForActiveTickets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ALTER TABLE smart_pool.tickets
                    DROP CONSTRAINT IF EXISTS tickets_qr_code_key;

                DROP INDEX IF EXISTS smart_pool.tickets_qr_code_key;

                CREATE UNIQUE INDEX IF NOT EXISTS tickets_qr_code_active_key
                    ON smart_pool.tickets (qr_code)
                    WHERE COALESCE(is_deleted, false) = false AND lower(status) = 'active';

                CREATE INDEX IF NOT EXISTS tickets_qr_code_idx
                    ON smart_pool.tickets (qr_code);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP INDEX IF EXISTS smart_pool.tickets_qr_code_active_key;

                DROP INDEX IF EXISTS smart_pool.tickets_qr_code_idx;

                CREATE UNIQUE INDEX IF NOT EXISTS tickets_qr_code_key
                    ON smart_pool.tickets (qr_code);
                """);
        }
    }
}
