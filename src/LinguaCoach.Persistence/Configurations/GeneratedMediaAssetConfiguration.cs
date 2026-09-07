using LinguaCoach.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace LinguaCoach.Persistence.Configurations;

internal sealed class GeneratedMediaAssetConfiguration : IEntityTypeConfiguration<GeneratedMediaAsset>
{
    public void Configure(EntityTypeBuilder<GeneratedMediaAsset> builder)
    {
        builder.ToTable("generated_media_assets");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id");
        builder.Property(e => e.CreatedAt).HasColumnName("created_at").IsRequired()
            .HasDefaultValueSql("now()");
        builder.Property(e => e.UpdatedAtUtc).HasColumnName("updated_at_utc").IsRequired();

        builder.Property(e => e.MediaType).HasColumnName("media_type").HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(e => e.SourceText).HasColumnName("source_text");
        builder.Property(e => e.Content).HasColumnName("content");
        builder.Property(e => e.Description).HasColumnName("description");
        builder.Property(e => e.TagsJson).HasColumnName("tags_json").HasDefaultValue("[]").IsRequired();
        builder.Property(e => e.StorageKey).HasColumnName("storage_key").HasMaxLength(500).IsRequired();
        builder.Property(e => e.ContentType).HasColumnName("content_type").HasMaxLength(100).IsRequired();
        builder.Property(e => e.Provider).HasColumnName("provider").HasMaxLength(50).IsRequired();
        builder.Property(e => e.Model).HasColumnName("model").HasMaxLength(200);
        builder.Property(e => e.Voice).HasColumnName("voice").HasMaxLength(100);
        builder.Property(e => e.DurationMs).HasColumnName("duration_ms");
        builder.Property(e => e.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(e => e.CreatedByUserId).HasColumnName("created_by_user_id");
        builder.Property(e => e.ManuallyReviewed).HasColumnName("manually_reviewed").IsRequired().HasDefaultValue(false);
        builder.Property(e => e.PromptMode).HasColumnName("prompt_mode").IsRequired().HasDefaultValue(false);

        builder.HasIndex(e => e.MediaType).HasDatabaseName("ix_generated_media_assets_media_type");
        builder.HasIndex(e => e.Status).HasDatabaseName("ix_generated_media_assets_status");
        builder.HasIndex(e => e.CreatedAt).HasDatabaseName("ix_generated_media_assets_created_at");
    }
}
