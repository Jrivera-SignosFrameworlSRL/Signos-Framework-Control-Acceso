using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SenseFace.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class RemoveInOutStatus : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "InOutStatus",
                table: "AttendanceLogs");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "InOutStatus",
                table: "AttendanceLogs",
                type: "int",
                nullable: false,
                defaultValue: 0);
        }
    }
}
