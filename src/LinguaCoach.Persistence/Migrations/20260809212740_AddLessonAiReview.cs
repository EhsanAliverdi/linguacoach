using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LinguaCoach.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddLessonAiReview : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ai_review_findings_json",
                table: "lessons",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ai_review_model",
                table: "lessons",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ai_review_provider",
                table: "lessons",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ai_review_verdict",
                table: "lessons",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ai_reviewed_at_utc",
                table: "lessons",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ai_review_findings_json",
                table: "lessons");

            migrationBuilder.DropColumn(
                name: "ai_review_model",
                table: "lessons");

            migrationBuilder.DropColumn(
                name: "ai_review_provider",
                table: "lessons");

            migrationBuilder.DropColumn(
                name: "ai_review_verdict",
                table: "lessons");

            migrationBuilder.DropColumn(
                name: "ai_reviewed_at_utc",
                table: "lessons");
        }
    }
}
