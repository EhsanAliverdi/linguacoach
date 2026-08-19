namespace LinguaCoach.Application.Lessons;

/// <summary>
/// 2026-08-17 — Phase 4 of the video-support plan (see
/// docs/architecture/2026-08-17-video-media-support.md): drains the
/// <see cref="Domain.Entities.LessonPronunciationVideo"/> work queue Phase 3 populates. Called by
/// <c>PronunciationVideoGenerationJob</c> (Quartz, every 5 minutes) with a small bounded batch —
/// the job's own polling interval provides the loop, mirroring
/// <c>IImportPackageProcessingService.ProcessPendingAsync</c>'s identical shape.
/// </summary>
public interface ILessonPronunciationVideoGenerationService
{
    /// <summary>Finds up to <paramref name="maxVideos"/> <c>Pending</c> rows, generates each via
    /// Veo, and on success both marks the row <c>Generated</c> AND embeds the video into its
    /// Lesson's body (idempotently, via a per-sound marker comment — same
    /// <c>Lesson.AttachGeneratedMedia</c> mechanism <c>LessonMediaGapFillService</c> already uses).
    /// A failure marks the row <c>Failed</c> with a reason and moves on to the next row rather than
    /// aborting the whole batch — one bad prompt/timeout must never block every other pending
    /// video.</summary>
    Task<IReadOnlyList<PronunciationVideoGenerationOutcome>> ProcessPendingAsync(int maxVideos, CancellationToken ct = default);
}

public sealed record PronunciationVideoGenerationOutcome(
    Guid LessonPronunciationVideoId, Guid LessonId, string Ipa, bool Succeeded, string? FailureReason);
