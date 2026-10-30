using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace campusfix.HostelFixMigrations
{
    /// <inheritdoc />
    public partial class AddHostelIssueWorkflowFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "AssignedAt",
                table: "Issues",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AssignedByUserId",
                table: "Issues",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AssignedToUserId",
                table: "Issues",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Block",
                table: "Issues",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "CompletedAt",
                table: "Issues",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CompletionImagePath",
                table: "Issues",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CompletionNotes",
                table: "Issues",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "HostelId",
                table: "Issues",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "LocationType",
                table: "Issues",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "Reference",
                table: "Issues",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "SubmittedByUserId",
                table: "Issues",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "UpdatedAt",
                table: "Issues",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "VerifiedAt",
                table: "Issues",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "VerifiedByUserId",
                table: "Issues",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AssignedAt",
                table: "Issues");

            migrationBuilder.DropColumn(
                name: "AssignedByUserId",
                table: "Issues");

            migrationBuilder.DropColumn(
                name: "AssignedToUserId",
                table: "Issues");

            migrationBuilder.DropColumn(
                name: "Block",
                table: "Issues");

            migrationBuilder.DropColumn(
                name: "CompletedAt",
                table: "Issues");

            migrationBuilder.DropColumn(
                name: "CompletionImagePath",
                table: "Issues");

            migrationBuilder.DropColumn(
                name: "CompletionNotes",
                table: "Issues");

            migrationBuilder.DropColumn(
                name: "HostelId",
                table: "Issues");

            migrationBuilder.DropColumn(
                name: "LocationType",
                table: "Issues");

            migrationBuilder.DropColumn(
                name: "Reference",
                table: "Issues");

            migrationBuilder.DropColumn(
                name: "SubmittedByUserId",
                table: "Issues");

            migrationBuilder.DropColumn(
                name: "UpdatedAt",
                table: "Issues");

            migrationBuilder.DropColumn(
                name: "VerifiedAt",
                table: "Issues");

            migrationBuilder.DropColumn(
                name: "VerifiedByUserId",
                table: "Issues");
        }
    }
}
