using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace campusfix.PostgreSqlMigrations
{
    /// <inheritdoc />
    public partial class AddWorkerJobType : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "JobType",
                table: "AspNetUsers",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "JobType",
                table: "AspNetUsers");
        }
    }
}
