using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SedraPetrol.Api.Migrations
{
    /// <inheritdoc />
    public partial class ContractSigningSettlement : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "settlement_account_name",
                table: "contract_supply_spec",
                type: "nvarchar(150)",
                maxLength: 150,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "settlement_bank_name",
                table: "contract_supply_spec",
                type: "nvarchar(150)",
                maxLength: 150,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "settlement_iban",
                table: "contract_supply_spec",
                type: "nvarchar(34)",
                maxLength: 34,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_signed",
                table: "contract",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<long>(
                name: "signed_marked_by",
                table: "contract",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "signed_on",
                table: "contract",
                type: "date",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "settlement_account_name",
                table: "contract_supply_spec");

            migrationBuilder.DropColumn(
                name: "settlement_bank_name",
                table: "contract_supply_spec");

            migrationBuilder.DropColumn(
                name: "settlement_iban",
                table: "contract_supply_spec");

            migrationBuilder.DropColumn(
                name: "is_signed",
                table: "contract");

            migrationBuilder.DropColumn(
                name: "signed_marked_by",
                table: "contract");

            migrationBuilder.DropColumn(
                name: "signed_on",
                table: "contract");
        }
    }
}
