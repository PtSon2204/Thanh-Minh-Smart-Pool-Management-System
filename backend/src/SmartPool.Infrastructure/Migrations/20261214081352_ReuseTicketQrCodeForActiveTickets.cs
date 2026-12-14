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
            migrationBuilder.DropIndex(
                name: "tickets_qr_code_key",
                schema: "smart_pool",
                table: "tickets");

            migrationBuilder.CreateIndex(
                name: "tickets_qr_code_active_key",
                schema: "smart_pool",
                table: "tickets",
                column: "qr_code",
                unique: true,
                filter: "COALESCE(is_deleted, false) = false AND lower(status) = 'active'");

            migrationBuilder.CreateIndex(
                name: "tickets_qr_code_idx",
                schema: "smart_pool",
                table: "tickets",
                column: "qr_code");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "tickets_qr_code_active_key",
                schema: "smart_pool",
                table: "tickets");

            migrationBuilder.DropIndex(
                name: "tickets_qr_code_idx",
                schema: "smart_pool",
                table: "tickets");

            migrationBuilder.CreateIndex(
                name: "tickets_qr_code_key",
                schema: "smart_pool",
                table: "tickets",
                column: "qr_code",
                unique: true);
        }
    }
}
