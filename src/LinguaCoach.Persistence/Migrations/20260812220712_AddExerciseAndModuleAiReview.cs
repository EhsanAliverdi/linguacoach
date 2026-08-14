using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LinguaCoach.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddExerciseAndModuleAiReview : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ai_review_findings_json",
                table: "modules",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ai_review_model",
                table: "modules",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ai_review_provider",
                table: "modules",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ai_review_verdict",
                table: "modules",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ai_reviewed_at_utc",
                table: "modules",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ai_review_findings_json",
                table: "exercises",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ai_review_model",
                table: "exercises",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ai_review_provider",
                table: "exercises",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ai_review_verdict",
                table: "exercises",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ai_reviewed_at_utc",
                table: "exercises",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ai_review_findings_json",
                table: "modules");

            migrationBuilder.DropColumn(
                name: "ai_review_model",
                table: "modules");

            migrationBuilder.DropColumn(
                name: "ai_review_provider",
                table: "modules");

            migrationBuilder.DropColumn(
                name: "ai_review_verdict",
                table: "modules");

            migrationBuilder.DropColumn(
                name: "ai_reviewed_at_utc",
                table: "modules");

            migrationBuilder.DropColumn(
                name: "ai_review_findings_json",
                table: "exercises");

            migrationBuilder.DropColumn(
                name: "ai_review_model",
                table: "exercises");

            migrationBuilder.DropColumn(
                name: "ai_review_provider",
                table: "exercises");

            migrationBuilder.DropColumn(
                name: "ai_review_verdict",
                table: "exercises");

            migrationBuilder.DropColumn(
                name: "ai_reviewed_at_utc",
                table: "exercises");
        }
    }
}
