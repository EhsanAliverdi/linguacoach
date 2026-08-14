namespace LinguaCoach.Application.Modules;

/// <summary>
/// On-demand AI audit of a Module (2026-08-13) — mirrors <see cref="Lessons.ILessonAiReviewService"/>'s
/// shape/taxonomy exactly, but is deliberately the cross-entity one: it pulls every linked,
/// non-archived Lesson's content and every linked, non-archived Exercise's content and judges
/// whether the WHOLE bundle works together as a coherent practice unit — topic/CEFR/skill
/// coherence, and whether the Exercises actually practice what the Lesson(s) teach. Consistent
/// with the same "Module is the entity that bundles Lesson+Exercise together" scoping decision
/// <c>Modules.IModuleContentQualityValidator</c> already follows for its own deterministic check.
/// </summary>
public interface IModuleAiReviewService
{
    /// <summary>Runs a fresh review and persists it as the Module's latest
    /// (<see cref="Domain.Entities.Module.RecordAiReview"/> — overwrites any previous review).
    /// Throws <see cref="ModuleAiReviewException"/> if the Module doesn't exist or the underlying
    /// AI call fails.</summary>
    Task<ModuleAiReviewResult> ReviewAsync(Guid moduleId, CancellationToken ct = default);
}

/// <summary>One issue (or a clean "nothing to report" affirmation) the AI reviewer flagged.</summary>
public sealed record ModuleAiReviewFinding(
    /// <summary>"Content" | "Media" | "Structure" | "Style" | "Pedagogy".</summary>
    string Category,
    /// <summary>"Critical" | "Warning" | "Suggestion".</summary>
    string Severity,
    string Summary,
    string? Detail);

public sealed record ModuleAiReviewResult(
    Guid ModuleId,
    /// <summary>"Pass" | "NeedsWork" | "Fail" — the reviewer's overall verdict.</summary>
    string Verdict,
    IReadOnlyList<ModuleAiReviewFinding> Findings,
    string Provider,
    string? Model,
    DateTimeOffset ReviewedAtUtc);

public sealed class ModuleAiReviewException(string message) : Exception(message);

/// <summary>
/// Proposes a targeted fix for one AI Review finding (2026-08-13) — mirrors
/// <see cref="Lessons.ILessonAiFixService"/>'s preview-then-apply-via-existing-update-path shape.
/// Deliberately the smallest fix scope of the three entities: a Module's only AI-editable text is
/// Title/Description/FeedbackPlanJson — which Lessons/Exercises are linked can never be
/// AI-"fixed" here (a wrong/missing link finding is never offered a Fix-with-AI button, same
/// exclusion pattern Lesson uses for Media findings). No separate "apply" endpoint exists —
/// applying reuses the existing <c>PUT /api/admin/modules/{id}</c> update path.
/// </summary>
public interface IModuleAiFixService
{
    /// <summary>Throws <see cref="ModuleAiFixException"/> if the Module doesn't exist or the
    /// underlying AI call/response fails.</summary>
    Task<ModuleAiFixProposal> ProposeFixAsync(
        Guid moduleId, ModuleAiReviewFinding finding, CancellationToken ct = default);
}

public sealed record ModuleAiFixProposal(
    Guid ModuleId,
    /// <summary>What changed and why, in the AI's own words — shown to the admin alongside the
    /// proposed fields so they can judge the fix before applying it.</summary>
    string Explanation,
    string Title,
    string? Description,
    string? FeedbackPlanJson,
    string Provider,
    string? Model);

public sealed class ModuleAiFixException(string message) : Exception(message);
