using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace campusfix.HostelFixMigrations
{
    /// <inheritdoc />
    public partial class AddRoomAndIssueRoomFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "RoomNumber",
                table: "Issues",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RoomNumber",
                table: "AspNetUsers",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "RoomNumber",
                table: "Issues");

            migrationBuilder.DropColumn(
                name: "RoomNumber",
                table: "AspNetUsers");
        }
    }
}
