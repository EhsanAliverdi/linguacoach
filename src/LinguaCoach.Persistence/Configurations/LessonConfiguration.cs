using LinguaCoach.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace LinguaCoach.Persistence.Configurations;

internal sealed class LessonConfiguration : IEntityTypeConfiguration<Lesson>
{
    public void Configure(EntityTypeBuilder<Lesson> builder)
    {
        builder.ToTable("lessons");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id");
        builder.Property(e => e.CreatedAt).HasColumnName("created_at").IsRequired()
            .HasDefaultValueSql("now()");
        builder.Property(e => e.UpdatedAtUtc).HasColumnName("updated_at_utc").IsRequired();

        builder.Property(e => e.Title).HasColumnName("title").HasMaxLength(300).IsRequired();
        builder.Property(e => e.Body).HasColumnName("body").IsRequired();
        builder.Property(e => e.ExamplesJson).HasColumnName("examples_json").HasDefaultValue("[]").IsRequired();
        builder.Property(e => e.CommonMistakesJson).HasColumnName("common_mistakes_json").HasDefaultValue("[]").IsRequired();
        builder.Property(e => e.RememberJson).HasColumnName("remember_json").HasDefaultValue("[]").IsRequired();
        builder.Property(e => e.TargetSoundsJson).HasColumnName("target_sounds_json");
        builder.Property(e => e.UsageNotes).HasColumnName("usage_notes");

        builder.Property(e => e.CefrLevel).HasColumnName("cefr_level").HasMaxLength(10);
        builder.Property(e => e.Skill).HasColumnName("skill").HasMaxLength(100);
        builder.Property(e => e.Subskill).HasColumnName("subskill").HasMaxLength(128);
        builder.Property(e => e.ContextTagsJson).HasColumnName("context_tags_json").HasDefaultValue("[]").IsRequired();
        builder.Property(e => e.FocusTagsJson).HasColumnName("focus_tags_json").HasDefaultValue("[]").IsRequired();
        builder.Property(e => e.DifficultyBand).HasColumnName("difficulty_band");
        builder.Property(e => e.EstimatedMinutes).HasColumnName("estimated_minutes");

        builder.Property(e => e.SourceMode).HasColumnName("source_mode").HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(e => e.GenerationProvider).HasColumnName("generation_provider").HasMaxLength(100);
        builder.Property(e => e.GenerationModel).HasColumnName("generation_model").HasMaxLength(100);

        builder.Property(e => e.ReviewStatus).HasColumnName("review_status").HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(e => e.CreatedByUserId).HasColumnName("created_by_user_id");
        builder.Property(e => e.ReviewedByUserId).HasColumnName("reviewed_by_user_id");
        builder.Property(e => e.ApprovedAtUtc).HasColumnName("approved_at_utc");
        builder.Property(e => e.RejectedAtUtc).HasColumnName("rejected_at_utc");
        builder.Property(e => e.RejectionReason).HasColumnName("rejection_reason");
        builder.Property(e => e.ReviewNotes).HasColumnName("review_notes");
        builder.Property(e => e.IsArchived).HasColumnName("is_archived").IsRequired().HasDefaultValue(false);
        builder.Property(e => e.ManuallyReviewed).HasColumnName("manually_reviewed").IsRequired().HasDefaultValue(false);
        builder.Property(e => e.SkillGraphNodeId).HasColumnName("skill_graph_node_id");

        builder.Property(e => e.AiReviewVerdict).HasColumnName("ai_review_verdict").HasMaxLength(32);
        builder.Property(e => e.AiReviewFindingsJson).HasColumnName("ai_review_findings_json");
        builder.Property(e => e.AiReviewedAtUtc).HasColumnName("ai_reviewed_at_utc");
        builder.Property(e => e.AiReviewProvider).HasColumnName("ai_review_provider").HasMaxLength(100);
        builder.Property(e => e.AiReviewModel).HasColumnName("ai_review_model").HasMaxLength(100);

        builder.HasIndex(e => e.ReviewStatus).HasDatabaseName("ix_lessons_review_status");
        builder.HasIndex(e => e.CefrLevel).HasDatabaseName("ix_lessons_cefr_level");
        builder.HasIndex(e => e.Skill).HasDatabaseName("ix_lessons_skill");
        builder.HasIndex(e => e.Subskill).HasDatabaseName("ix_lessons_subskill");
        builder.HasIndex(e => e.CreatedAt).HasDatabaseName("ix_lessons_created_at");

        // 2026-08-03 — a leaf may have at most one Lesson. Filtered (not a plain unique index) so
        // any Lesson still unassigned (SkillGraphNodeId null — legacy admin/AI authoring flows
        // that haven't linked to a leaf yet) never collides with another unassigned row.
        builder.HasIndex(e => e.SkillGraphNodeId)
            .HasDatabaseName("ix_lessons_skill_graph_node_id_unique")
            .IsUnique()
            .HasFilter("skill_graph_node_id IS NOT NULL");

        builder.HasOne<SkillGraphNode>()
            .WithMany()
            .HasForeignKey(e => e.SkillGraphNodeId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
