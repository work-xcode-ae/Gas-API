using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SedraPetrol.Api.Migrations
{
    /// <inheritdoc />
    public partial class OpenEndedContracts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "deposit_before_system",
                table: "contract_supply_spec",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "deposit_method",
                table: "contract_supply_spec",
                type: "nvarchar(30)",
                maxLength: 30,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "deposit_reference",
                table: "contract_supply_spec",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "deposit_before_system",
                table: "contract_supply_spec");

            migrationBuilder.DropColumn(
                name: "deposit_method",
                table: "contract_supply_spec");

            migrationBuilder.DropColumn(
                name: "deposit_reference",
                table: "contract_supply_spec");
        }
    }
}
