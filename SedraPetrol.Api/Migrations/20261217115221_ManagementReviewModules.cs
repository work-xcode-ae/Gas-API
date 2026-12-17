using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SedraPetrol.Api.Migrations
{
    /// <inheritdoc />
    public partial class ManagementReviewModules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "hold_reason",
                table: "refill_request",
                type: "nvarchar(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_auto",
                table: "refill_request",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "on_hold",
                table: "refill_request",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "address",
                table: "premises_restaurant_spec",
                type: "nvarchar(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "area",
                table: "premises_restaurant_spec",
                type: "nvarchar(150)",
                maxLength: 150,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "city_id",
                table: "premises_restaurant_spec",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "street",
                table: "premises_restaurant_spec",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "supply_mode",
                table: "premises_restaurant_spec",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "tank");

            migrationBuilder.AlterColumn<long>(
                name: "building_id",
                table: "premises",
                type: "bigint",
                nullable: true,
                oldClrType: typeof(long),
                oldType: "bigint");

            migrationBuilder.CreateTable(
                name: "cylinder_delivery",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    branch_id = table.Column<long>(type: "bigint", nullable: false),
                    premises_id = table.Column<long>(type: "bigint", nullable: false),
                    delivery_no = table.Column<string>(type: "nvarchar(30)", maxLength: 30, nullable: false),
                    delivery_date = table.Column<DateOnly>(type: "date", nullable: false),
                    vehicle_id = table.Column<long>(type: "bigint", nullable: true),
                    driver_id = table.Column<long>(type: "bigint", nullable: true),
                    received_by = table.Column<string>(type: "nvarchar(150)", maxLength: 150, nullable: true),
                    notes = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    invoice_id = table.Column<long>(type: "bigint", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, defaultValueSql: "SYSDATETIMEOFFSET()"),
                    created_by = table.Column<long>(type: "bigint", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    updated_by = table.Column<long>(type: "bigint", nullable: true),
                    is_deleted = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_cylinder_delivery", x => x.id);
                    table.ForeignKey(
                        name: "FK_cylinder_delivery_asset_vehicle_vehicle_id",
                        column: x => x.vehicle_id,
                        principalTable: "asset_vehicle",
                        principalColumn: "asset_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_cylinder_delivery_branch_branch_id",
                        column: x => x.branch_id,
                        principalTable: "branch",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_cylinder_delivery_driver_driver_id",
                        column: x => x.driver_id,
                        principalTable: "driver",
                        principalColumn: "party_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_cylinder_delivery_invoice_invoice_id",
                        column: x => x.invoice_id,
                        principalTable: "invoice",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_cylinder_delivery_premises_premises_id",
                        column: x => x.premises_id,
                        principalTable: "premises",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "employee_pay",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    employee_id = table.Column<long>(type: "bigint", nullable: false),
                    basic_salary = table.Column<decimal>(type: "decimal(14,2)", precision: 14, scale: 2, nullable: false),
                    housing_allowance = table.Column<decimal>(type: "decimal(14,2)", precision: 14, scale: 2, nullable: false),
                    transport_allowance = table.Column<decimal>(type: "decimal(14,2)", precision: 14, scale: 2, nullable: false),
                    other_allowance = table.Column<decimal>(type: "decimal(14,2)", precision: 14, scale: 2, nullable: false),
                    commission_pct = table.Column<decimal>(type: "decimal(6,3)", precision: 6, scale: 3, nullable: false),
                    annual_leave_days = table.Column<decimal>(type: "decimal(6,2)", precision: 6, scale: 2, nullable: false),
                    leave_balance_opening = table.Column<decimal>(type: "decimal(7,2)", precision: 7, scale: 2, nullable: false),
                    leave_balance_date = table.Column<DateOnly>(type: "date", nullable: true),
                    notes = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, defaultValueSql: "SYSDATETIMEOFFSET()"),
                    created_by = table.Column<long>(type: "bigint", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    updated_by = table.Column<long>(type: "bigint", nullable: true),
                    is_deleted = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_employee_pay", x => x.id);
                    table.ForeignKey(
                        name: "FK_employee_pay_employee_employee_id",
                        column: x => x.employee_id,
                        principalTable: "employee",
                        principalColumn: "party_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "employee_record",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    employee_id = table.Column<long>(type: "bigint", nullable: false),
                    record_type = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    record_date = table.Column<DateOnly>(type: "date", nullable: false),
                    end_date = table.Column<DateOnly>(type: "date", nullable: true),
                    leave_type = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: true),
                    days = table.Column<decimal>(type: "decimal(7,2)", precision: 7, scale: 2, nullable: true),
                    amount = table.Column<decimal>(type: "decimal(14,2)", precision: 14, scale: 2, nullable: true),
                    reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, defaultValueSql: "SYSDATETIMEOFFSET()"),
                    created_by = table.Column<long>(type: "bigint", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    updated_by = table.Column<long>(type: "bigint", nullable: true),
                    is_deleted = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_employee_record", x => x.id);
                    table.ForeignKey(
                        name: "FK_employee_record_employee_employee_id",
                        column: x => x.employee_id,
                        principalTable: "employee",
                        principalColumn: "party_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "premises_cylinder",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    premises_id = table.Column<long>(type: "bigint", nullable: false),
                    size_id = table.Column<long>(type: "bigint", nullable: false),
                    price = table.Column<decimal>(type: "decimal(14,2)", precision: 14, scale: 2, nullable: false),
                    opening_qty = table.Column<int>(type: "int", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, defaultValueSql: "SYSDATETIMEOFFSET()"),
                    created_by = table.Column<long>(type: "bigint", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    updated_by = table.Column<long>(type: "bigint", nullable: true),
                    is_deleted = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_premises_cylinder", x => x.id);
                    table.ForeignKey(
                        name: "FK_premises_cylinder_lookup_value_size_id",
                        column: x => x.size_id,
                        principalTable: "lookup_value",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_premises_cylinder_premises_premises_id",
                        column: x => x.premises_id,
                        principalTable: "premises",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "tanker_movement",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    vehicle_id = table.Column<long>(type: "bigint", nullable: false),
                    movement_type = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    movement_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    litres = table.Column<decimal>(type: "decimal(14,3)", precision: 14, scale: 3, nullable: false),
                    vendor_id = table.Column<long>(type: "bigint", nullable: true),
                    amount = table.Column<decimal>(type: "decimal(14,2)", precision: 14, scale: 2, nullable: true),
                    reference = table.Column<string>(type: "nvarchar(60)", maxLength: 60, nullable: true),
                    notes = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, defaultValueSql: "SYSDATETIMEOFFSET()"),
                    created_by = table.Column<long>(type: "bigint", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    updated_by = table.Column<long>(type: "bigint", nullable: true),
                    is_deleted = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_tanker_movement", x => x.id);
                    table.ForeignKey(
                        name: "FK_tanker_movement_asset_vehicle_vehicle_id",
                        column: x => x.vehicle_id,
                        principalTable: "asset_vehicle",
                        principalColumn: "asset_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_tanker_movement_party_vendor_vendor_id",
                        column: x => x.vendor_id,
                        principalTable: "party_vendor",
                        principalColumn: "party_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "cylinder_delivery_line",
                columns: table => new
                {
                    id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    delivery_id = table.Column<long>(type: "bigint", nullable: false),
                    size_id = table.Column<long>(type: "bigint", nullable: false),
                    delivered_qty = table.Column<int>(type: "int", nullable: false),
                    returned_qty = table.Column<int>(type: "int", nullable: false),
                    unit_price = table.Column<decimal>(type: "decimal(14,2)", precision: 14, scale: 2, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, defaultValueSql: "SYSDATETIMEOFFSET()"),
                    created_by = table.Column<long>(type: "bigint", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    updated_by = table.Column<long>(type: "bigint", nullable: true),
                    is_deleted = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_cylinder_delivery_line", x => x.id);
                    table.ForeignKey(
                        name: "FK_cylinder_delivery_line_cylinder_delivery_delivery_id",
                        column: x => x.delivery_id,
                        principalTable: "cylinder_delivery",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_cylinder_delivery_line_lookup_value_size_id",
                        column: x => x.size_id,
                        principalTable: "lookup_value",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_premises_restaurant_spec_city_id",
                table: "premises_restaurant_spec",
                column: "city_id");

            migrationBuilder.CreateIndex(
                name: "IX_cylinder_delivery_branch_id",
                table: "cylinder_delivery",
                column: "branch_id");

            migrationBuilder.CreateIndex(
                name: "IX_cylinder_delivery_driver_id",
                table: "cylinder_delivery",
                column: "driver_id");

            migrationBuilder.CreateIndex(
                name: "IX_cylinder_delivery_invoice_id",
                table: "cylinder_delivery",
                column: "invoice_id");

            migrationBuilder.CreateIndex(
                name: "ix_cylinder_delivery_premises",
                table: "cylinder_delivery",
                columns: new[] { "premises_id", "delivery_date" });

            migrationBuilder.CreateIndex(
                name: "IX_cylinder_delivery_vehicle_id",
                table: "cylinder_delivery",
                column: "vehicle_id");

            migrationBuilder.CreateIndex(
                name: "ux_cylinder_delivery_no",
                table: "cylinder_delivery",
                column: "delivery_no",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_cylinder_delivery_line_delivery",
                table: "cylinder_delivery_line",
                column: "delivery_id");

            migrationBuilder.CreateIndex(
                name: "IX_cylinder_delivery_line_size_id",
                table: "cylinder_delivery_line",
                column: "size_id");

            migrationBuilder.CreateIndex(
                name: "ux_employee_pay_employee",
                table: "employee_pay",
                column: "employee_id",
                unique: true,
                filter: "[is_deleted] = 0");

            migrationBuilder.CreateIndex(
                name: "ix_employee_record_employee",
                table: "employee_record",
                columns: new[] { "employee_id", "record_type", "record_date" });

            migrationBuilder.CreateIndex(
                name: "IX_premises_cylinder_size_id",
                table: "premises_cylinder",
                column: "size_id");

            migrationBuilder.CreateIndex(
                name: "ux_premises_cylinder_size",
                table: "premises_cylinder",
                columns: new[] { "premises_id", "size_id" },
                unique: true,
                filter: "[is_deleted] = 0");

            migrationBuilder.CreateIndex(
                name: "ix_tanker_movement_vehicle",
                table: "tanker_movement",
                columns: new[] { "vehicle_id", "movement_at" });

            migrationBuilder.CreateIndex(
                name: "IX_tanker_movement_vendor_id",
                table: "tanker_movement",
                column: "vendor_id");

            migrationBuilder.AddForeignKey(
                name: "FK_premises_restaurant_spec_city_city_id",
                table: "premises_restaurant_spec",
                column: "city_id",
                principalTable: "city",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_premises_restaurant_spec_city_city_id",
                table: "premises_restaurant_spec");

            migrationBuilder.DropTable(
                name: "cylinder_delivery_line");

            migrationBuilder.DropTable(
                name: "employee_pay");

            migrationBuilder.DropTable(
                name: "employee_record");

            migrationBuilder.DropTable(
                name: "premises_cylinder");

            migrationBuilder.DropTable(
                name: "tanker_movement");

            migrationBuilder.DropTable(
                name: "cylinder_delivery");

            migrationBuilder.DropIndex(
                name: "IX_premises_restaurant_spec_city_id",
                table: "premises_restaurant_spec");

            migrationBuilder.DropColumn(
                name: "hold_reason",
                table: "refill_request");

            migrationBuilder.DropColumn(
                name: "is_auto",
                table: "refill_request");

            migrationBuilder.DropColumn(
                name: "on_hold",
                table: "refill_request");

            migrationBuilder.DropColumn(
                name: "address",
                table: "premises_restaurant_spec");

            migrationBuilder.DropColumn(
                name: "area",
                table: "premises_restaurant_spec");

            migrationBuilder.DropColumn(
                name: "city_id",
                table: "premises_restaurant_spec");

            migrationBuilder.DropColumn(
                name: "street",
                table: "premises_restaurant_spec");

            migrationBuilder.DropColumn(
                name: "supply_mode",
                table: "premises_restaurant_spec");

            migrationBuilder.AlterColumn<long>(
                name: "building_id",
                table: "premises",
                type: "bigint",
                nullable: false,
                defaultValue: 0L,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldNullable: true);
        }
    }
}
