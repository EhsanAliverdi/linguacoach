using LinguaCoach.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace LinguaCoach.Persistence.Configurations;

internal sealed class LessonPronunciationVideoConfiguration : IEntityTypeConfiguration<LessonPronunciationVideo>
{
    public void Configure(EntityTypeBuilder<LessonPronunciationVideo> builder)
    {
        builder.ToTable("lesson_pronunciation_videos");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id");
        builder.Property(e => e.CreatedAt).HasColumnName("created_at").IsRequired()
            .HasDefaultValueSql("now()");

        builder.Property(e => e.LessonId).HasColumnName("lesson_id").IsRequired();
        builder.Property(e => e.Ipa).HasColumnName("ipa").HasMaxLength(50).IsRequired();
        builder.Property(e => e.ExampleWord).HasColumnName("example_word").HasMaxLength(100).IsRequired();
        builder.Property(e => e.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(e => e.GeneratedMediaAssetId).HasColumnName("generated_media_asset_id");
        builder.Property(e => e.FailureReason).HasColumnName("failure_reason").HasMaxLength(2000);
        builder.Property(e => e.UpdatedAtUtc).HasColumnName("updated_at_utc").IsRequired();

        builder.HasOne<Lesson>()
            .WithMany()
            .HasForeignKey(e => e.LessonId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne<GeneratedMediaAsset>()
            .WithMany()
            .HasForeignKey(e => e.GeneratedMediaAssetId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(e => e.LessonId).HasDatabaseName("ix_lesson_pronunciation_videos_lesson");
        builder.HasIndex(e => e.Status).HasDatabaseName("ix_lesson_pronunciation_videos_status");
        // One row per distinct sound within a Lesson — a re-run of the enrichment pass or an
        // admin re-adding the same sound must not create a duplicate work-queue entry.
        builder.HasIndex(e => new { e.LessonId, e.Ipa }).IsUnique()
            .HasDatabaseName("ux_lesson_pronunciation_videos_lesson_ipa");
    }
}
