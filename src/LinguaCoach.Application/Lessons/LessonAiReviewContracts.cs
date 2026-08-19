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
    /// AI call fails.
    /// <paramref name="exercisesLessonId"/> (2026-08-17): which Lesson's linked Exercises to show
    /// the reviewer, when it differs from <paramref name="lessonId"/> — needed because
    /// <c>LessonAiFixService.ProposeFullFixAsync</c>'s self-verification review runs against an
    /// unconfirmed draft Lesson whose id no Exercise points to yet (repointing only happens on
    /// confirm); without this, every Lesson that already has Exercises would get a false "no
    /// Exercises linked" finding on every Fix All. Defaults to <paramref name="lessonId"/> for the
    /// normal, non-draft review path.</summary>
    Task<LessonAiReviewResult> ReviewAsync(Guid lessonId, Guid? exercisesLessonId = null, CancellationToken ct = default);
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

    /// <summary>2026-08-17 — "Fix All with AI": resolves EVERY current AI Review finding on the
    /// Lesson in one AI call and materializes the result as a brand-new, separate Lesson row —
    /// never edits the original — including generating audio/image media when the fix needs it.
    /// A finding that needs new video is left unresolved in
    /// <see cref="LessonFullFixProposal.RemainingFindings"/> — no video generation provider exists
    /// anywhere in the app, so it is surfaced for manual follow-up rather than attempted. The new
    /// Lesson is created archived; call <see cref="ConfirmFullFixAsync"/> or
    /// <see cref="DiscardFullFixAsync"/> to resolve it. Throws <see cref="LessonAiFixException"/>
    /// if <paramref name="findings"/> is empty or the Lesson doesn't exist.</summary>
    Task<LessonFullFixProposal> ProposeFullFixAsync(
        Guid lessonId, IReadOnlyList<LessonAiReviewFinding> findings, CancellationToken ct = default);

    /// <summary>Accepts a previously-proposed full fix: repoints every <c>ModuleLessonLink</c> and
    /// every <c>Exercise.LessonId</c> that referenced the original Lesson to the draft, hands off
    /// the original's <c>SkillGraphNodeId</c> assignment (if any) to the draft, archives the
    /// original, unarchives the draft, and carries over the original's Approved status if it had
    /// one. Does NOT repoint <c>LessonResourceLink</c> — those rows are provenance of the
    /// ORIGINAL content, not the AI-fixed replacement's (mirrors
    /// <c>IExerciseAiFixService.ConfirmFullFixAsync</c>'s identical non-repointing of
    /// <c>ExerciseResourceLink</c>).</summary>
    Task<LessonDto> ConfirmFullFixAsync(Guid originalLessonId, Guid draftLessonId, CancellationToken ct = default);

    /// <summary>Rejects a previously-proposed full fix: permanently deletes the still-archived
    /// draft Lesson (never linked to any Module/Exercise — safe to hard-delete) and best-effort
    /// deletes any media asset generated for it. Throws <see cref="LessonAiFixException"/> if the
    /// draft is already live (not archived).</summary>
    Task DiscardFullFixAsync(Guid draftLessonId, CancellationToken ct = default);
}

/// <summary>Result of <see cref="ILessonAiFixService.ProposeFullFixAsync"/> — the "Existing" vs
/// "Proposed" pair an admin compares side by side before confirming or discarding.</summary>
public sealed record LessonFullFixProposal(
    Guid OriginalLessonId,
    LessonDto DraftLesson,
    /// <summary>What changed and why, in the AI's own words.</summary>
    string Explanation,
    /// <summary>True if audio and/or image media was generated/replaced as part of this fix.</summary>
    bool MediaRegenerated,
    string Provider,
    string? Model,
    /// <summary>True only if the self-verification re-review came back "Pass" (or left only
    /// Suggestion-severity and/or video-skip findings) — i.e. nothing actionable remains.</summary>
    bool AllIssuesResolved,
    /// <summary>Findings still open after the fix — non-empty when a retry limit was hit or a
    /// finding needed video (never attempted).</summary>
    IReadOnlyList<LessonAiReviewFinding> RemainingFindings);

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
