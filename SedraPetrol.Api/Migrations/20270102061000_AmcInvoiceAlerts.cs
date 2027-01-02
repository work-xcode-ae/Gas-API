using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SedraPetrol.Api.Migrations
{
    /// <inheritdoc />
    public partial class AmcInvoiceAlerts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "last_reminder_on",
                table: "amc_payment_schedule",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "period_end",
                table: "amc_payment_schedule",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "period_start",
                table: "amc_payment_schedule",
                type: "date",
                nullable: true);

            // existing databases (on a new one these tables are still empty and DataSeeder adds the same rows)
            migrationBuilder.Sql(@"
INSERT INTO lookup_value (lookup_type_id, code, name_en, name_ar, sort_order, is_active, is_deleted)
SELECT t.id, N'cancelled', N'Cancelled', N'ملغاة', 50, 1, 0 FROM lookup_type t
WHERE t.code = N'AMC_PAYMENT_STATUS' AND NOT EXISTS (SELECT 1 FROM lookup_value v WHERE v.lookup_type_id = t.id AND v.code = N'cancelled');

INSERT INTO notification_rule (event_code, role_id, is_deleted)
SELECT N'amc.invoice_due', r.id, 0 FROM role r
WHERE r.code IN (N'ADMIN', N'MANAGER') AND r.is_deleted = 0
  AND EXISTS (SELECT 1 FROM notification_rule)
  AND NOT EXISTS (SELECT 1 FROM notification_rule x WHERE x.event_code = N'amc.invoice_due');");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM notification_rule WHERE event_code = N'amc.invoice_due';");

            migrationBuilder.DropColumn(
                name: "last_reminder_on",
                table: "amc_payment_schedule");

            migrationBuilder.DropColumn(
                name: "period_end",
                table: "amc_payment_schedule");

            migrationBuilder.DropColumn(
                name: "period_start",
                table: "amc_payment_schedule");
        }
    }
}
