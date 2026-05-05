using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SenseFace.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddIsEnrolmentMaster : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsEnrolmentMaster",
                table: "Devices",
                type: "bit",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IsEnrolmentMaster",
                table: "Devices");
        }
    }
}
