namespace LinguaCoach.Application.Lessons;

/// <summary>
/// 2026-08-17 — Phase 3 of the video-support plan (see
/// docs/architecture/2026-08-17-video-media-support.md). Identifies the distinct pronunciation
/// sounds a Lesson teaches (<see cref="Domain.Entities.Lesson.TargetSoundsJson"/>) and reconciles
/// the <see cref="Domain.Entities.LessonPronunciationVideo"/> work-queue rows that drive Phase 4's
/// batch video generation — one row per sound. Deliberately preview-then-save, mirroring every
/// other AI-proposal flow in this app (Lesson/Exercise AI Fix): the AI extraction never writes
/// anything on its own, so an admin can review/correct the sound list (fix a wrong IPA symbol, drop
/// a sound that isn't really distinct) before any video generation actually spends money.
/// </summary>
public interface ILessonPronunciationSoundService
{
    /// <summary>AI-extracts the distinct sounds a pronunciation Lesson teaches from its Title/Body
    /// — preview only, writes nothing. Throws <see cref="LessonPronunciationSoundException"/> if
    /// the Lesson doesn't exist or the AI call/response fails.</summary>
    Task<IReadOnlyList<TargetSoundDto>> ProposeTargetSoundsAsync(Guid lessonId, CancellationToken ct = default);

    /// <summary>Persists an (admin-reviewed, possibly AI-proposed, possibly hand-edited) sound
    /// list: sets <see cref="Domain.Entities.Lesson.TargetSoundsJson"/> and reconciles
    /// <see cref="Domain.Entities.LessonPronunciationVideo"/> rows — creates a new Pending row for
    /// any sound not already tracked, by IPA symbol. A sound removed from the list has its row
    /// deleted ONLY if that row is still Pending (never Generating/Generated/Failed — a completed
    /// or in-flight generation is never silently discarded by an edit here; an admin manages those
    /// through the Phase 4 UI instead). Throws <see cref="LessonPronunciationSoundException"/> if
    /// the Lesson doesn't exist or <paramref name="sounds"/> has a duplicate IPA symbol.</summary>
    Task<IReadOnlyList<LessonPronunciationVideoDto>> SaveTargetSoundsAsync(
        Guid lessonId, IReadOnlyList<TargetSoundDto> sounds, CancellationToken ct = default);

    /// <summary>Lists the current work-queue rows for a Lesson, in the order its
    /// <see cref="Domain.Entities.Lesson.TargetSoundsJson"/> lists them (rows for a sound no longer
    /// in that list, if any survive per the deletion rule above, are appended after).</summary>
    Task<IReadOnlyList<LessonPronunciationVideoDto>> ListForLessonAsync(Guid lessonId, CancellationToken ct = default);

    /// <summary>Requeues a Failed (or Generated, for a manual re-generate) row back to Pending so
    /// Phase 4's batch job picks it up again next tick. Throws
    /// <see cref="LessonPronunciationSoundException"/> if the row doesn't exist.</summary>
    Task<LessonPronunciationVideoDto> RetryAsync(Guid videoId, CancellationToken ct = default);

    /// <summary>Admin's explicit "Delete video" action — clears this row's attached video (if
    /// any) and deletes the underlying <c>GeneratedMediaAsset</c>/storage file, resetting the row
    /// to Pending so the batch job generates a fresh one next tick. Distinct from removing the
    /// sound entirely via <see cref="SaveTargetSoundsAsync"/> (which the sound's ipa/exampleWord
    /// row survives here). Throws <see cref="LessonPronunciationSoundException"/> if the row
    /// doesn't exist.</summary>
    Task<LessonPronunciationVideoDto> DeleteVideoAsync(Guid videoId, CancellationToken ct = default);

    /// <summary>Manually uploads (or replaces) this row's video, bypassing AI generation
    /// entirely — the admin's "Upload video" action, usable on any row regardless of its current
    /// <see cref="LessonPronunciationVideoDto.Status"/> (Pending/Failed included, not just
    /// Generated). If the row already has a <see cref="LessonPronunciationVideoDto.GeneratedMediaAssetId"/>,
    /// replaces that asset's file in place (same storage key/URL); otherwise registers the upload
    /// as a new asset and marks the row Generated. Throws
    /// <see cref="LessonPronunciationSoundException"/> if the row doesn't exist.</summary>
    Task<LessonPronunciationVideoDto> UploadVideoAsync(
        Guid videoId, Stream fileStream, string contentType, CancellationToken ct = default);

    /// <summary>Lists every Lesson with at least one Failed (or, if requested, still-Pending)
    /// pronunciation video row — backs the Lesson Audit page's "Pronunciation videos" section.</summary>
    Task<IReadOnlyList<LessonPronunciationVideoDto>> ListNeedingAttentionAsync(CancellationToken ct = default);
}

public sealed record TargetSoundDto(string Ipa, string ExampleWord);

public sealed record LessonPronunciationVideoDto(
    Guid Id,
    Guid LessonId,
    string Ipa,
    string ExampleWord,
    /// <summary>"Pending" | "Generating" | "Generated" | "Failed".</summary>
    string Status,
    string? VideoUrl,
    string? FailureReason,
    DateTime UpdatedAtUtc,
    /// <summary>Null from <see cref="ILessonPronunciationSoundService.ListForLessonAsync"/> (the
    /// caller already knows which Lesson) — populated only by
    /// <see cref="ILessonPronunciationSoundService.ListNeedingAttentionAsync"/>, which spans
    /// Lessons and needs it for display.</summary>
    string? LessonTitle = null,
    /// <summary>Null unless <see cref="Status"/> is "Generated". The Media Library asset id
    /// backing <see cref="VideoUrl"/> — lets the admin UI reuse
    /// <c>IGeneratedMediaAssetService.ReplaceFileAsync</c> directly to swap in a manually-uploaded
    /// video for this line, the same "Edit"/"replace" affordance every other embedded media
    /// already has.</summary>
    Guid? GeneratedMediaAssetId = null);

public sealed class LessonPronunciationSoundException(string message) : Exception(message);
