using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LinguaCoach.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDescriptionToGeneratedMediaAsset : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "source_text",
                table: "generated_media_assets",
                type: "text",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "text");

            migrationBuilder.AddColumn<string>(
                name: "description",
                table: "generated_media_assets",
                type: "text",
                nullable: true);

            // Backfill: pre-existing manual uploads had no Description column and overloaded
            // SourceText to hold it instead (see GeneratedMediaAsset.cs's 2026-09-04 doc comment).
            // AI-generated rows are untouched — their SourceText is a real generation prompt, not
            // a description, so backfilling it here would just duplicate the prompt into a field
            // meant to hold something different.
            migrationBuilder.Sql(
                "UPDATE generated_media_assets SET description = source_text " +
                "WHERE provider = 'Manual Upload' AND description IS NULL AND source_text IS NOT NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "description",
                table: "generated_media_assets");

            migrationBuilder.AlterColumn<string>(
                name: "source_text",
                table: "generated_media_assets",
                type: "text",
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "text",
                oldNullable: true);
        }
    }
}
