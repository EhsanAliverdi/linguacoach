using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LinguaCoach.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPronunciationVideoTargetSounds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "target_sounds_json",
                table: "lessons",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "lesson_pronunciation_videos",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    lesson_id = table.Column<Guid>(type: "uuid", nullable: false),
                    ipa = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    example_word = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    generated_media_asset_id = table.Column<Guid>(type: "uuid", nullable: true),
                    failure_reason = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    updated_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    created_at = table.Column<DateTime>(type: "timestamp with time zone", nullable: false, defaultValueSql: "now()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_lesson_pronunciation_videos", x => x.id);
                    table.ForeignKey(
                        name: "FK_lesson_pronunciation_videos_generated_media_assets_generate~",
                        column: x => x.generated_media_asset_id,
                        principalTable: "generated_media_assets",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_lesson_pronunciation_videos_lessons_lesson_id",
                        column: x => x.lesson_id,
                        principalTable: "lessons",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_lesson_pronunciation_videos_generated_media_asset_id",
                table: "lesson_pronunciation_videos",
                column: "generated_media_asset_id");

            migrationBuilder.CreateIndex(
                name: "ix_lesson_pronunciation_videos_lesson",
                table: "lesson_pronunciation_videos",
                column: "lesson_id");

            migrationBuilder.CreateIndex(
                name: "ix_lesson_pronunciation_videos_status",
                table: "lesson_pronunciation_videos",
                column: "status");

            migrationBuilder.CreateIndex(
                name: "ux_lesson_pronunciation_videos_lesson_ipa",
                table: "lesson_pronunciation_videos",
                columns: new[] { "lesson_id", "ipa" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "lesson_pronunciation_videos");

            migrationBuilder.DropColumn(
                name: "target_sounds_json",
                table: "lessons");
        }
    }
}
