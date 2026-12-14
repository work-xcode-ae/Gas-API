using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SedraPetrol.Api.Migrations
{
    /// <inheritdoc />
    public partial class RefillingRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "request_type",
                table: "refill_request",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "building");

            migrationBuilder.CreateTable(
                name: "gas_station",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    branch_id = table.Column<long>(type: "bigint", nullable: false),
                    code = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    name_ar = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    name_en = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    city_id = table.Column<long>(type: "bigint", nullable: true),
                    address = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    contact_name = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: true),
                    contact_phone = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true),
                    notes = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    is_active = table.Column<bool>(type: "bit", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, defaultValueSql: "SYSDATETIMEOFFSET()"),
                    created_by = table.Column<long>(type: "bigint", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    updated_by = table.Column<long>(type: "bigint", nullable: true),
                    is_deleted = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_gas_station", x => x.id);
                    table.ForeignKey(
                        name: "FK_gas_station_branch_branch_id",
                        column: x => x.branch_id,
                        principalTable: "branch",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_gas_station_city_city_id",
                        column: x => x.city_id,
                        principalTable: "city",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "refill_alert",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    tank_id = table.Column<long>(type: "bigint", nullable: false),
                    building_id = table.Column<long>(type: "bigint", nullable: true),
                    branch_id = table.Column<long>(type: "bigint", nullable: true),
                    status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    level_litres = table.Column<decimal>(type: "decimal(14,3)", precision: 14, scale: 3, nullable: true),
                    level_pct = table.Column<decimal>(type: "decimal(6,2)", precision: 6, scale: 2, nullable: true),
                    noc_valid = table.Column<bool>(type: "bit", nullable: false),
                    noc_expiry = table.Column<DateOnly>(type: "date", nullable: true),
                    istifa_valid = table.Column<bool>(type: "bit", nullable: false),
                    istifa_expiry = table.Column<DateOnly>(type: "date", nullable: true),
                    reason = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: true),
                    detected_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    checked_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    sent_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    resolved_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    resolution = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: true),
                    refill_request_id = table.Column<long>(type: "bigint", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, defaultValueSql: "SYSDATETIMEOFFSET()"),
                    created_by = table.Column<long>(type: "bigint", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    updated_by = table.Column<long>(type: "bigint", nullable: true),
                    is_deleted = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_refill_alert", x => x.id);
                    table.ForeignKey(
                        name: "FK_refill_alert_asset_tank_tank_id",
                        column: x => x.tank_id,
                        principalTable: "asset_tank",
                        principalColumn: "asset_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "gas_station_tank",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    gas_station_id = table.Column<long>(type: "bigint", nullable: false),
                    tank_id = table.Column<long>(type: "bigint", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, defaultValueSql: "SYSDATETIMEOFFSET()"),
                    created_by = table.Column<long>(type: "bigint", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    updated_by = table.Column<long>(type: "bigint", nullable: true),
                    is_deleted = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_gas_station_tank", x => x.id);
                    table.ForeignKey(
                        name: "FK_gas_station_tank_asset_tank_tank_id",
                        column: x => x.tank_id,
                        principalTable: "asset_tank",
                        principalColumn: "asset_id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_gas_station_tank_gas_station_gas_station_id",
                        column: x => x.gas_station_id,
                        principalTable: "gas_station",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_refill_request_type",
                table: "refill_request",
                column: "request_type");

            migrationBuilder.CreateIndex(
                name: "IX_gas_station_branch_id",
                table: "gas_station",
                column: "branch_id");

            migrationBuilder.CreateIndex(
                name: "IX_gas_station_city_id",
                table: "gas_station",
                column: "city_id");

            migrationBuilder.CreateIndex(
                name: "ux_gas_station_code",
                table: "gas_station",
                column: "code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_gas_station_tank_station",
                table: "gas_station_tank",
                column: "gas_station_id");

            migrationBuilder.CreateIndex(
                name: "ux_gas_station_tank_tank",
                table: "gas_station_tank",
                column: "tank_id",
                unique: true,
                filter: "[is_deleted] = 0");

            migrationBuilder.CreateIndex(
                name: "ix_refill_alert_building",
                table: "refill_alert",
                column: "building_id");

            migrationBuilder.CreateIndex(
                name: "ix_refill_alert_status_sent",
                table: "refill_alert",
                columns: new[] { "status", "sent_at" });

            migrationBuilder.CreateIndex(
                name: "ix_refill_alert_tank_open",
                table: "refill_alert",
                columns: new[] { "tank_id", "resolved_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "gas_station_tank");

            migrationBuilder.DropTable(
                name: "refill_alert");

            migrationBuilder.DropTable(
                name: "gas_station");

            migrationBuilder.DropIndex(
                name: "ix_refill_request_type",
                table: "refill_request");

            migrationBuilder.DropColumn(
                name: "request_type",
                table: "refill_request");
        }
    }
}
