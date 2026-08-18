using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LinguaCoach.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddManuallyReviewedFlag : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "manually_reviewed",
                table: "skill_graph_nodes",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "manually_reviewed",
                table: "modules",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "manually_reviewed",
                table: "lessons",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "manually_reviewed",
                table: "generated_media_assets",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "manually_reviewed",
                table: "exercises",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "manually_reviewed",
                table: "skill_graph_nodes");

            migrationBuilder.DropColumn(
                name: "manually_reviewed",
                table: "modules");

            migrationBuilder.DropColumn(
                name: "manually_reviewed",
                table: "lessons");

            migrationBuilder.DropColumn(
                name: "manually_reviewed",
                table: "generated_media_assets");

            migrationBuilder.DropColumn(
                name: "manually_reviewed",
                table: "exercises");
        }
    }
}
