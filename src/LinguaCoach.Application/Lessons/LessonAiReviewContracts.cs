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

/// <summary>
/// Proposes a targeted fix for one AI Review finding (2026-08-10) — an admin picks a finding from
/// a completed review and asks the AI to correct just that issue. Deliberately preview-only: this
/// never writes to the Lesson itself. Applying a proposal reuses the existing Lesson update path
/// (<c>PUT /api/admin/lessons/{id}</c>, already allowed at any ReviewStatus per the 2026-08-10
/// "allow direct edits on Approved Lessons" change) — an admin reviews the proposal, optionally
/// tweaks it, and saves it exactly like any other manual edit. No separate "apply" endpoint exists.
/// </summary>
public interface ILessonAiFixService
{
    /// <summary>Throws <see cref="LessonAiFixException"/> if the Lesson doesn't exist or the
    /// underlying AI call/response fails. Embedded media (images/audio) is stripped from what the
    /// AI sees and spliced back onto the proposal unchanged — this fixes text content, never
    /// media.</summary>
    Task<LessonAiFixProposal> ProposeFixAsync(
        Guid lessonId, LessonAiReviewFinding finding, CancellationToken ct = default);
}

public sealed record LessonAiFixProposal(
    Guid LessonId,
    /// <summary>What changed and why, in the AI's own words — shown to the admin alongside the
    /// proposed fields so they can judge the fix before applying it.</summary>
    string Explanation,
    string Title,
    string Body,
    IReadOnlyList<string> Examples,
    IReadOnlyList<string> CommonMistakes,
    IReadOnlyList<string> Remember,
    string? UsageNotes,
    string Provider,
    string? Model);

public sealed class LessonAiFixException(string message) : Exception(message);
