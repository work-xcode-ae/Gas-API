using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SedraPetrol.Api.Migrations
{
    /// <summary>
    /// Floor names (G, GF, M, P1, B1, PH, R …): unit.floor_label + unit.floor_sort.
    /// Existing units keep their floor: 0 → G, −n → Bn, n → "n"; sort = floor_no × 100 (same rule as Common/FloorName).
    /// </summary>
    public partial class FloorNames : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "floor_label",
                table: "unit",
                type: "nvarchar(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "floor_sort",
                table: "unit",
                type: "int",
                nullable: true);

            migrationBuilder.Sql(@"
UPDATE unit SET
    floor_label = CASE WHEN floor_no = 0 THEN N'G'
                       WHEN floor_no < 0 THEN N'B' + CAST(-floor_no AS nvarchar(5))
                       ELSE CAST(floor_no AS nvarchar(5)) END,
    floor_sort  = floor_no * 100
WHERE floor_no IS NOT NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "floor_label", table: "unit");
            migrationBuilder.DropColumn(name: "floor_sort", table: "unit");
        }
    }
}
