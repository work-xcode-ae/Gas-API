using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SedraPetrol.Api.Migrations
{
    /// <inheritdoc />
    public partial class MobileAppV1 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "customer_account",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    tenant_id = table.Column<long>(type: "bigint", nullable: false),
                    password_hash = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    is_enabled = table.Column<bool>(type: "bit", nullable: false),
                    changed_by = table.Column<long>(type: "bigint", nullable: true),
                    changed_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    last_login_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    failed_logins = table.Column<int>(type: "int", nullable: false),
                    locked_until = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    code_hash = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: true),
                    code_expires_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    code_attempts = table.Column<int>(type: "int", nullable: false),
                    code_sent_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    codes_in_window = table.Column<int>(type: "int", nullable: false),
                    code_window_start = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_customer_account", x => x.id);
                    table.ForeignKey(
                        name: "FK_customer_account_party_customer_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "party_customer",
                        principalColumn: "party_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "customer_session",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    account_id = table.Column<long>(type: "bigint", nullable: false),
                    token_hash = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    previous_token_hash = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    rotated_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    revoked_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_customer_session", x => x.id);
                    table.ForeignKey(
                        name: "FK_customer_session_customer_account_account_id",
                        column: x => x.account_id,
                        principalTable: "customer_account",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ux_customer_account_tenant",
                table: "customer_account",
                column: "tenant_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_customer_session_account",
                table: "customer_session",
                column: "account_id");

            migrationBuilder.CreateIndex(
                name: "ix_customer_session_previous",
                table: "customer_session",
                column: "previous_token_hash");

            migrationBuilder.CreateIndex(
                name: "ux_customer_session_token",
                table: "customer_session",
                column: "token_hash",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "customer_session");

            migrationBuilder.DropTable(
                name: "customer_account");
        }
    }
}
