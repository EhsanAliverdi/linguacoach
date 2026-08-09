namespace LinguaCoach.Application.Lessons;

/// <summary>
/// On-demand AI audit of a Lesson (2026-08-10) — reviews content accuracy, embedded media (via a
/// vision-capable model, not just presence-checking), structural completeness, style, and
/// pedagogical soundness ("does this actually teach something"). Distinct from
/// <see cref="ILessonContentQualityValidator"/> (deterministic, code-based checks run automatically
/// against every Lesson) — this is a human-triggered, AI-judged, holistic review an admin runs when
/// they want a second opinion before/after approving a Lesson.
/// </summary>
public interface ILessonAiReviewService
{
    /// <summary>Runs a fresh review and persists it as the Lesson's latest
    /// (<see cref="Domain.Entities.Lesson.RecordAiReview"/> — overwrites any previous review).
    /// Throws <see cref="LessonAiReviewException"/> if the Lesson doesn't exist or the underlying
    /// AI call fails.</summary>
    Task<LessonAiReviewResult> ReviewAsync(Guid lessonId, CancellationToken ct = default);
}

/// <summary>One issue (or a clean "nothing to report" affirmation) the AI reviewer flagged.</summary>
public sealed record LessonAiReviewFinding(
    /// <summary>"Content" | "Media" | "Structure" | "Style" | "Pedagogy".</summary>
    string Category,
    /// <summary>"Critical" | "Warning" | "Suggestion".</summary>
    string Severity,
    string Summary,
    string? Detail);

public sealed record LessonAiReviewResult(
    Guid LessonId,
    /// <summary>"Pass" | "NeedsWork" | "Fail" — the reviewer's overall verdict.</summary>
    string Verdict,
    IReadOnlyList<LessonAiReviewFinding> Findings,
    string Provider,
    string? Model,
    DateTimeOffset ReviewedAtUtc);

public sealed class LessonAiReviewException(string message) : Exception(message);
