namespace LinguaCoach.Application.Exercises;

/// <summary>
/// On-demand AI audit of an Exercise (2026-08-13) — mirrors
/// <see cref="Lessons.ILessonAiReviewService"/>'s shape/taxonomy exactly, scoped to Exercise's own
/// content (Form.io schema text, embedded images, answer key sanity) plus its parent Lesson's
/// context for CEFR/skill fit — never reaches into other Exercises or other Lessons (that
/// cross-entity check is <c>Modules.IModuleAiReviewService</c>'s job, consistent with the same
/// audit-scoping split Exercise/Lesson/Module already follow elsewhere in this app).
/// </summary>
public interface IExerciseAiReviewService
{
    /// <summary>Runs a fresh review and persists it as the Exercise's latest
    /// (<see cref="Domain.Entities.Exercise.RecordAiReview"/> — overwrites any previous review).
    /// Throws <see cref="ExerciseAiReviewException"/> if the Exercise doesn't exist or the
    /// underlying AI call fails.</summary>
    Task<ExerciseAiReviewResult> ReviewAsync(Guid exerciseId, CancellationToken ct = default);
}

/// <summary>One issue (or a clean "nothing to report" affirmation) the AI reviewer flagged.</summary>
public sealed record ExerciseAiReviewFinding(
    /// <summary>"Content" | "Media" | "Structure" | "Style" | "Pedagogy".</summary>
    string Category,
    /// <summary>"Critical" | "Warning" | "Suggestion".</summary>
    string Severity,
    string Summary,
    string? Detail);

public sealed record ExerciseAiReviewResult(
    Guid ExerciseId,
    /// <summary>"Pass" | "NeedsWork" | "Fail" — the reviewer's overall verdict.</summary>
    string Verdict,
    IReadOnlyList<ExerciseAiReviewFinding> Findings,
    string Provider,
    string? Model,
    DateTimeOffset ReviewedAtUtc);

public sealed class ExerciseAiReviewException(string message) : Exception(message);

/// <summary>
/// Proposes a targeted fix for one AI Review finding (2026-08-13) — mirrors
/// <see cref="Lessons.ILessonAiFixService"/>'s preview-then-apply-via-existing-update-path shape.
/// Exercise's editable content is Title/Description/its Form.io schema (not free HTML), so the
/// proposal returns a complete corrected <see cref="ExerciseAiFixProposal.FormSchemaJson"/>
/// instead of a body diff. No separate "apply" endpoint exists — applying reuses the existing
/// <c>PUT /api/admin/exercises/{id}</c> update path.
/// </summary>
public interface IExerciseAiFixService
{
    /// <summary>Throws <see cref="ExerciseAiFixException"/> if the Exercise doesn't exist, the
    /// underlying AI call/response fails, or the returned schema isn't valid JSON.</summary>
    Task<ExerciseAiFixProposal> ProposeFixAsync(
        Guid exerciseId, ExerciseAiReviewFinding finding, CancellationToken ct = default);

    /// <summary>2026-08-13 — generates (but does not persist) what the Exercise's existing embedded
    /// audio would sound like with <paramref name="script"/>, via the same TTS pipeline
    /// <c>IGeneratedMediaAssetService.RegeneratePreviewAsync</c> uses for Lesson media. Resolves the
    /// asset from the Exercise's schema-embedded `&lt;audio src&gt;` — throws
    /// <see cref="ExerciseAiFixException"/> if the Exercise has no audio, has more than one distinct
    /// audio asset (ambiguous — no automation offered), or the asset can't be resolved/generated.</summary>
    Task<ExerciseAiFixAudioPreview> PreviewAudioFixAsync(Guid exerciseId, string script, CancellationToken ct = default);

    /// <summary>2026-08-13 — persists a previously-previewed audio regeneration to the SAME storage
    /// key/URL (the Exercise's schema never needs to change to pick up the new recording — mirrors
    /// <c>IGeneratedMediaAssetService.RegenerateConfirmAsync</c>'s in-place-replace contract exactly,
    /// per explicit product decision: "the new audio will replace the old one on confirm"), then
    /// applies <paramref name="request"/>'s schema/scoring via the same update path "Apply this fix"
    /// uses. One atomic admin action instead of two. Throws <see cref="ExerciseAiFixException"/> if
    /// the Exercise or asset no longer exists, or the schema/scoring fail the same consistency check
    /// <see cref="ProposeFixAsync"/> enforces (defense in depth against a stale/tampered request).</summary>
    Task<ExerciseDto> ConfirmAudioFixAsync(Guid exerciseId, ExerciseAiFixAudioConfirmRequest request, CancellationToken ct = default);

    /// <summary>2026-08-14 — "Fix All with AI": resolves EVERY current AI Review finding on the
    /// Exercise in one AI call and materializes the result as a brand-new, separate Exercise row
    /// (never edits the original) — including generating audio (from scratch, for an Exercise that
    /// never had any, or regenerated in full for one that already did) when the fix needs new
    /// spoken content, since a coherent full-exercise rewrite can safely narrate the WHOLE fixed
    /// schema rather than trying to patch an existing recording word-for-word (the constraint
    /// <see cref="ProposeFixAsync"/>'s single-finding path can't get around). The new Exercise is
    /// created archived (hidden from the normal Exercises list) until
    /// <see cref="ConfirmFullFixAsync"/> or <see cref="DiscardFullFixAsync"/> is called. Throws
    /// <see cref="ExerciseAiFixException"/> if the Exercise doesn't exist, findings is empty, the AI
    /// call/response fails, the returned schema/scoring aren't internally consistent, or the
    /// Exercise already embeds more than one distinct audio clip (ambiguous which one a fix would
    /// even replace — the one remaining unsupported case, mirrors
    /// <see cref="PreviewAudioFixAsync"/>'s same restriction).</summary>
    Task<ExerciseFullFixProposal> ProposeFullFixAsync(
        Guid exerciseId, IReadOnlyList<ExerciseAiReviewFinding> findings, CancellationToken ct = default);

    /// <summary>Accepts a previously-proposed full fix: repoints every Module that links the
    /// original Exercise to the draft, archives the original (soft-delete, same as any other
    /// archive — never breaks history), unarchives the draft, and carries over the original's
    /// Approved review status onto the draft if it had one (so a live Module doesn't regress to
    /// PendingReview just because its Exercise was swapped). Throws
    /// <see cref="ExerciseAiFixException"/> if either Exercise no longer exists.</summary>
    Task<ExerciseDto> ConfirmFullFixAsync(Guid originalExerciseId, Guid draftExerciseId, CancellationToken ct = default);

    /// <summary>Rejects a previously-proposed full fix: permanently deletes the still-archived
    /// draft Exercise (never linked to any Module — safe to hard-delete) and best-effort deletes
    /// any audio asset generated for it. Throws <see cref="ExerciseAiFixException"/> if the draft
    /// no longer exists or was already confirmed (no longer archived).</summary>
    Task DiscardFullFixAsync(Guid draftExerciseId, CancellationToken ct = default);
}

/// <summary>Result of <see cref="IExerciseAiFixService.ProposeFullFixAsync"/> — a complete, already
/// -persisted (but archived/hidden) replacement Exercise ready for the admin to review before
/// confirming the swap.</summary>
public sealed record ExerciseFullFixProposal(
    Guid OriginalExerciseId,
    ExerciseDto DraftExercise,
    /// <summary>The AI's plan, in its own words — what it changed across every finding and why.</summary>
    string Explanation,
    /// <summary>True when the fix required regenerating this Exercise's audio from scratch.</summary>
    bool AudioRegenerated,
    string Provider,
    string? Model,
    /// <summary>2026-08-14 — self-verification result: true only when the draft was re-reviewed
    /// with the same on-demand AI Review every Exercise gets and it came back clean (no findings).
    /// False if the re-review still found something (see <see cref="RemainingFindings"/>) or the
    /// re-review itself couldn't be run (e.g. AI unavailable) — the admin should treat a false here
    /// as "not independently confirmed", not as "still broken" in that second case.</summary>
    bool AllIssuesResolved,
    /// <summary>Findings the draft's own re-review still found after generation (and one automatic
    /// corrective retry). Empty when <see cref="AllIssuesResolved"/> is true or the re-review
    /// couldn't be run.</summary>
    IReadOnlyList<ExerciseAiReviewFinding> RemainingFindings);

public sealed record ExerciseAiFixProposal(
    Guid ExerciseId,
    /// <summary>The AI's plan, in its own words — what it changed/why, or (when
    /// <see cref="RequiresManualWork"/> is true) what a human needs to do instead. Shown to the
    /// admin as "Plan" before they decide to apply anything.</summary>
    string Explanation,
    string Title,
    string? Description,
    /// <summary>Complete, valid Form.io schema JSON — not a diff. Validated well-formed before
    /// this proposal is returned. Unchanged from the Exercise's current schema when
    /// <see cref="RequiresManualWork"/> is true.</summary>
    string FormSchemaJson,
    /// <summary>2026-08-13 — matches <c>LinguaCoach.Application.Placement.ScoringRulesDocument</c>'s
    /// JSON shape (component key → rule). Guaranteed by <see cref="IExerciseAiFixService"/> to
    /// have a scoring rule for every scorable component in <see cref="FormSchemaJson"/> — never
    /// null/stale relative to the schema, closing the exact gap that once let "add more questions"
    /// silently produce unscored orphan questions. Unchanged from the Exercise's current scoring
    /// when <see cref="RequiresManualWork"/> is true.</summary>
    string ScoringRulesJson,
    /// <summary>2026-08-13 — true when this finding genuinely can't be fixed by rewriting
    /// text/schema alone (most commonly: a listening Exercise is too short/narrow, but adding more
    /// questions would require new audio content the AI has no way to actually produce or verify
    /// matches real recorded speech). When true, FormSchemaJson/ScoringRulesJson are returned
    /// unchanged and Explanation describes what a human needs to do instead — the admin UI should
    /// not offer "Apply" for a manual-work proposal, only show the plan.</summary>
    bool RequiresManualWork,
    /// <summary>2026-08-13 — only set when RequiresManualWork is true and the reason is
    /// audio-dependent content: a concrete draft of what the replacement/extended recording
    /// should say, so a human isn't starting from nothing — either the AI's own proposal (if it
    /// declined honestly), or synthesized from the specific new content it tried to add before the
    /// deterministic guardrail rejected the schema change. Always AI-drafted and unverified —
    /// shown to the admin as a starting point to edit, never auto-applied to any audio.</summary>
    string? SuggestedAudioScript,
    string Provider,
    string? Model,
    /// <summary>2026-08-13 — set alongside <see cref="SuggestedAudioScript"/> only when the AI's
    /// own (otherwise-discarded) schema/scoring changes were themselves internally consistent
    /// (well-formed JSON, every scorable component scored and vice versa) — i.e. the ONLY thing
    /// blocking auto-apply was the audio guardrail, not a second problem with the schema itself.
    /// When set, the admin can accept <see cref="SuggestedAudioScript"/> (as-is or edited), have
    /// the backend regenerate the Exercise's existing audio asset to match, and apply this pending
    /// schema/scoring in the same action via <see cref="IExerciseAiFixService.ConfirmAudioFixAsync"/>
    /// — closing the loop instead of stopping at manual work. Null whenever the model's discarded
    /// proposal wasn't safely reusable (e.g. it also failed the schema/scoring consistency check),
    /// in which case the admin still gets <see cref="SuggestedAudioScript"/> as a manual starting
    /// point but no one-click apply.</summary>
    string? PendingFormSchemaJson = null,
    string? PendingScoringRulesJson = null);

public sealed class ExerciseAiFixException(string message) : Exception(message);

/// <summary>Result of <see cref="IExerciseAiFixService.PreviewAudioFixAsync"/> — an unpersisted
/// preview of what the Exercise's existing audio asset would sound like with the given script,
/// exactly mirroring <c>RegeneratePreviewResultDto</c>'s "nothing written until confirm" contract.</summary>
public sealed record ExerciseAiFixAudioPreview(Guid AssetId, string DataUrl, string ContentType);

/// <summary>Confirms a previously-previewed audio regeneration and applies the paired
/// pending schema/scoring in one action — see <see cref="IExerciseAiFixService.ConfirmAudioFixAsync"/>.</summary>
public sealed record ExerciseAiFixAudioConfirmRequest(
    Guid AssetId,
    /// <summary>The exact preview output from <see cref="IExerciseAiFixService.PreviewAudioFixAsync"/>
    /// — never re-generated at confirm time, so confirming never double-bills the AI provider.</summary>
    string DataUrl,
    string Script,
    string FormSchemaJson,
    string ScoringRulesJson);
