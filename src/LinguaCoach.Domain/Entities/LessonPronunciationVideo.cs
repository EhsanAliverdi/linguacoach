using LinguaCoach.Domain.Common;
using LinguaCoach.Domain.Enums;

namespace LinguaCoach.Domain.Entities;

/// <summary>
/// 2026-08-17 — one row per (Lesson, sound) pair, the actual work queue
/// <c>PronunciationVideoGenerationJob</c> (Phase 4) drains. Created whenever a pronunciation
/// Lesson's <see cref="Lesson.TargetSoundsJson"/> is set (by the one-off AI enrichment pass, or an
/// admin's manual edit) — one row per distinct sound — never by the generation job itself, so "what
/// needs a video" and "generate the video" stay separate concerns: the job only ever advances a
/// row's <see cref="Status"/>, it never decides a new row should exist.
///
/// Deliberately NOT a join to <see cref="GeneratedMediaAsset"/> until generation succeeds — a
/// Pending/Generating/Failed row has no asset yet, only once Generated does
/// <see cref="GeneratedMediaAssetId"/> get set. This is also the join the Lesson detail page uses
/// to show "3/3 sound videos generated" without re-deriving that from Lesson body HTML.
/// </summary>
public sealed class LessonPronunciationVideo : BaseEntity
{
    public Guid LessonId { get; private set; }
    public string Ipa { get; private set; } = string.Empty;
    public string ExampleWord { get; private set; } = string.Empty;
    public PronunciationVideoStatus Status { get; private set; }
    public Guid? GeneratedMediaAssetId { get; private set; }
    public string? FailureReason { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    private LessonPronunciationVideo() { }

    public LessonPronunciationVideo(Guid lessonId, string ipa, string exampleWord)
    {
        if (lessonId == Guid.Empty)
            throw new ArgumentException("LessonId must not be empty.", nameof(lessonId));
        if (string.IsNullOrWhiteSpace(ipa))
            throw new ArgumentException("Ipa is required.", nameof(ipa));
        if (string.IsNullOrWhiteSpace(exampleWord))
            throw new ArgumentException("ExampleWord is required.", nameof(exampleWord));

        LessonId = lessonId;
        Ipa = ipa.Trim();
        ExampleWord = exampleWord.Trim();
        Status = PronunciationVideoStatus.Pending;
        UpdatedAtUtc = DateTime.UtcNow;
    }

    public void MarkGenerating()
    {
        Status = PronunciationVideoStatus.Generating;
        FailureReason = null;
        UpdatedAtUtc = DateTime.UtcNow;
    }

    public void MarkGenerated(Guid generatedMediaAssetId)
    {
        if (generatedMediaAssetId == Guid.Empty)
            throw new ArgumentException("GeneratedMediaAssetId must not be empty.", nameof(generatedMediaAssetId));
        Status = PronunciationVideoStatus.Generated;
        GeneratedMediaAssetId = generatedMediaAssetId;
        FailureReason = null;
        UpdatedAtUtc = DateTime.UtcNow;
    }

    public void MarkFailed(string reason)
    {
        Status = PronunciationVideoStatus.Failed;
        FailureReason = string.IsNullOrWhiteSpace(reason) ? "Unknown failure." : reason.Trim();
        UpdatedAtUtc = DateTime.UtcNow;
    }

    /// <summary>Resets a Failed (or Generated, for a manual "regenerate") row back to Pending so
    /// the batch job picks it up again next tick — an admin's "Retry"/"Regenerate" action, or the
    /// one-off requeue after a transient provider outage clears.</summary>
    public void Requeue()
    {
        Status = PronunciationVideoStatus.Pending;
        FailureReason = null;
        UpdatedAtUtc = DateTime.UtcNow;
    }

    /// <summary>Admin's explicit "Delete video" action — distinct from <see cref="Requeue"/>,
    /// which keeps this row's <see cref="GeneratedMediaAssetId"/> link intact (so a stale video
    /// keeps showing until a retry succeeds). This clears the link outright and resets to Pending,
    /// so the batch job generates a brand new video next tick and nothing stale is shown in the
    /// meantime. The caller is responsible for deleting the now-unlinked
    /// <c>GeneratedMediaAsset</c> itself (this entity has no reference to
    /// <c>IGeneratedMediaAssetService</c>).</summary>
    public void ClearVideo()
    {
        Status = PronunciationVideoStatus.Pending;
        GeneratedMediaAssetId = null;
        FailureReason = null;
        UpdatedAtUtc = DateTime.UtcNow;
    }
}
