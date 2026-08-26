using System.Text.Json;
using LinguaCoach.Application.AdminRepair;

namespace LinguaCoach.Application.Exercises;

// ── Phase H4 — Activity foundation. A reviewable, editable practice task design generated from
// (or authored about) one or more published Resource Bank rows, optionally linked to a Learn
// Item — the "Practice" half of a future Module (Resource Bank Item → Lesson/Activity →
// Module, see docs/architecture/product-model-realignment-h0.md). Distinct from the existing
// runtime LearningActivity (per-student delivery record) — see Exercise's doc comment.
// The legacy ActivityTemplate Form.io pilot this used to be contrasted against was removed in
// Phase I2A; see docs/reviews/2026-07-10-phase-i2a-practice-gym-legacy-deletion-review.md.
// Nothing here creates a Module row, assigns anything to a student, or auto-publishes — every
// Activity starts pending review and only an explicit admin approve/reject changes that. ──

public sealed record ExerciseResourceLinkDto(
    Guid LinkId,
    string ResourceType,
    Guid ResourceId,
    string Role,
    string? SnapshotTitle,
    string? ContentFingerprint
);

public sealed record ExerciseDto(
    Guid Id,
    string Title,
    string? Description,
    string Instructions,
    string ActivityType,
    string? PatternKey,
    string RendererType,
    string? FormSchemaJson,
    string? AnswerKeyJson,
    string? ScoringRulesJson,
    string? FeedbackPlanJson,
    string? CefrLevel,
    string? Skill,
    string? Subskill,
    string ContextTagsJson,
    string FocusTagsJson,
    int? DifficultyBand,
    int? EstimatedMinutes,
    Guid LessonId,
    string SourceMode,
    string? GenerationProvider,
    string? GenerationModel,
    string ReviewStatus,
    Guid? CreatedByUserId,
    Guid? ReviewedByUserId,
    DateTimeOffset? ApprovedAtUtc,
    DateTimeOffset? RejectedAtUtc,
    string? RejectionReason,
    string? ReviewNotes,
    DateTime CreatedAt,
    DateTime UpdatedAtUtc,
    IReadOnlyList<ExerciseResourceLinkDto> Links,
    /// <summary>Phase J4 — whether this activity type/content shape would be launchable to a
    /// student once approved, per <see cref="ExerciseLaunch.ExerciseLaunchEligibility.EvaluateContentSupport"/>.
    /// Independent of this Exercise's own current review status — a draft can be
    /// <c>CanLaunchOnceApproved = false</c> (e.g. "short_answer" has no auto-scoring path yet)
    /// while still being a legitimate, reviewable, approvable draft; this only tells the admin
    /// honestly whether it will ever reach a student, so they aren't surprised later.</summary>
    bool CanLaunchOnceApproved = true,
    string? LaunchUnsupportedReason = null,
    bool IsArchived = false,
    /// <summary>2026-08-12 — see <see cref="Domain.Entities.Exercise.AuthoringSchemaJson"/>. Seeds
    /// the admin edit page's Form.io builder (with quiz annotations) when present; falls back to
    /// FormSchemaJson for Exercises authored before this field existed.</summary>
    string? AuthoringSchemaJson = null,
    /// <summary>2026-08-13 — the latest on-demand AI Review's outcome (see
    /// <see cref="Domain.Entities.Exercise.AiReviewVerdict"/>). Null until the first review runs.</summary>
    string? AiReviewVerdict = null,
    string? AiReviewFindingsJson = null,
    DateTimeOffset? AiReviewedAtUtc = null,
    string? AiReviewProvider = null,
    string? AiReviewModel = null,
    bool ManuallyReviewed = false
);

public sealed record ListExercisesQuery(
    int Page = 1,
    int PageSize = 20,
    string? Status = null,
    string? ActivityType = null,
    string? RendererType = null,
    string? CefrLevel = null,
    string? Skill = null,
    string? Subskill = null,
    string? ContextTag = null,
    string? FocusTag = null,
    int? DifficultyBand = null,
    Guid? LessonId = null,
    string? Search = null,
    bool? ManuallyReviewed = null
);

public sealed record ExerciseListResult(IReadOnlyList<ExerciseDto> Items, int TotalCount);

public interface IAdminExerciseListQuery
{
    Task<ExerciseListResult> HandleAsync(ListExercisesQuery query, CancellationToken ct = default);
}

public sealed record GetExerciseQuery(Guid Id);

public interface IAdminExerciseGetQuery
{
    Task<ExerciseDto?> HandleAsync(GetExerciseQuery query, CancellationToken ct = default);
}

/// <summary>One resource to link an Activity to. <paramref name="ResourceType"/> is one of
/// "Vocabulary"/"Grammar"/"ReadingReference"/"ReadingPassage" (matches
/// <c>UnifiedResourceBankItemType</c>'s member names 1:1, same convention as
/// <c>LessonResourceLinkInput</c>).</summary>
public sealed record ExerciseResourceLinkInput(string ResourceType, Guid ResourceId, string Role);

public sealed record CreateExerciseCommand(
    string Title,
    string Instructions,
    string ActivityType,
    string RendererType,
    string? Description,
    string? PatternKey,
    string? FormSchemaJson,
    string? AnswerKeyJson,
    string? ScoringRulesJson,
    string? FeedbackPlanJson,
    string? CefrLevel,
    string? Skill,
    string? Subskill,
    IReadOnlyList<string>? ContextTags,
    IReadOnlyList<string>? FocusTags,
    int? DifficultyBand,
    int? EstimatedMinutes,
    Guid LessonId,
    IReadOnlyList<ExerciseResourceLinkInput>? Links,
    Guid? CreatedByUserId
);

public interface IAdminCreateExerciseHandler
{
    Task<ExerciseDto> HandleAsync(CreateExerciseCommand command, CancellationToken ct = default);
}

/// <summary>2026-08-25 — "Import Exercise from JSON" at the Lesson's Linked Exercises level:
/// creates a brand-new Exercise (SourceMode=Imported) from a previously-exported
/// ExerciseExportJson file (see admin-exercise.models.ts), then immediately auto-links it into
/// this Lesson's Module — exactly like <see cref="LessonExerciseBatchGenerationService"/> does
/// for generated Exercises — so an imported Exercise behaves identically to a generated one from
/// that point on (same review/approve flow, same Module membership). Always takes
/// <see cref="AuthoringSchemaJson"/> (never a raw FormSchemaJson/ScoringRulesJson pair) and splits
/// it via <c>IFormIoQuizSchemaSplitter</c>, same as <see cref="IAdminUpdateExerciseHandler"/>.</summary>
public sealed record ImportExerciseCommand(
    Guid LessonId,
    string Title,
    string ActivityType,
    string RendererType,
    string? Description,
    string AuthoringSchemaJson,
    string? CefrLevel,
    string? Skill,
    string? Subskill,
    IReadOnlyList<string>? ContextTags,
    IReadOnlyList<string>? FocusTags,
    int? DifficultyBand,
    int? EstimatedMinutes,
    Guid? CreatedByUserId
);

public sealed record ImportExerciseResult(ExerciseDto Exercise, Guid ModuleId, string ModuleReviewRoute);

public interface IAdminImportExerciseHandler
{
    Task<ImportExerciseResult> HandleAsync(ImportExerciseCommand command, CancellationToken ct = default);
}

// ── 2026-08-26 — "Export/Import Exercises" batch, at the Lesson's Linked Exercises level.
// Export returns every non-archived Exercise linked to a Lesson in the same round-trippable shape
// as the single-Exercise export (see ExerciseExportJson in admin-exercise.models.ts). Import takes
// that same shape back: an item carrying an ExerciseId that still exists is updated in place
// (same field set/derivation as IAdminUpdateExerciseHandler); an item with no ExerciseId, or one
// that no longer resolves to a real Exercise, is created fresh and Module-linked, exactly like
// IAdminImportExerciseHandler. The frontend shows an admin-confirmed before/after preview before
// calling this — nothing here is a "preview", every call here persists. ──────────────────────────

public sealed record ExerciseExportItemDto(
    Guid ExerciseId,
    string Title,
    string? Description,
    string ActivityType,
    string RendererType,
    string AuthoringSchemaJson,
    string? CefrLevel,
    string? Skill,
    string? Subskill,
    IReadOnlyList<string> ContextTags,
    IReadOnlyList<string> FocusTags,
    int? DifficultyBand,
    int? EstimatedMinutes
);

public sealed record ExportLessonExercisesQuery(Guid LessonId);

public sealed record LessonExercisesExportResult(Guid LessonId, IReadOnlyList<ExerciseExportItemDto> Exercises);

public interface IAdminExportLessonExercisesQuery
{
    Task<LessonExercisesExportResult> HandleAsync(ExportLessonExercisesQuery query, CancellationToken ct = default);
}

/// <summary>One batch-import row. <see cref="ExerciseId"/> null/not-found ⇒ create; found ⇒ update
/// that Exercise in place (its existing LessonId/Module links are left untouched — only newly
/// created rows get auto-linked into <see cref="ImportExercisesBatchCommand.LessonId"/>'s
/// Module).</summary>
public sealed record ImportExerciseBatchItemCommand(
    Guid? ExerciseId,
    string Title,
    string ActivityType,
    string RendererType,
    string? Description,
    string AuthoringSchemaJson,
    string? CefrLevel,
    string? Skill,
    string? Subskill,
    IReadOnlyList<string>? ContextTags,
    IReadOnlyList<string>? FocusTags,
    int? DifficultyBand,
    int? EstimatedMinutes
);

public sealed record ImportExercisesBatchCommand(
    Guid LessonId,
    IReadOnlyList<ImportExerciseBatchItemCommand> Items,
    Guid? CreatedByUserId
);

public sealed record ImportExerciseBatchItemResult(Guid ExerciseId, string Title, string Action, ExerciseDto Exercise);

public sealed record ImportExercisesBatchResult(
    Guid ModuleId,
    string ModuleReviewRoute,
    IReadOnlyList<ImportExerciseBatchItemResult> Items
);

public interface IAdminImportExercisesBatchHandler
{
    Task<ImportExercisesBatchResult> HandleAsync(ImportExercisesBatchCommand command, CancellationToken ct = default);
}

public sealed record UpdateExerciseCommand(
    Guid Id,
    string Title,
    string? Description,
    string? FormSchemaJson,
    string? AnswerKeyJson,
    string? ScoringRulesJson,
    string? FeedbackPlanJson,
    string? CefrLevel,
    string? Skill,
    string? Subskill,
    IReadOnlyList<string>? ContextTags,
    IReadOnlyList<string>? FocusTags,
    int? DifficultyBand,
    int? EstimatedMinutes,
    /// <summary>2026-08-12 — when set, this is the admin-authored schema (with inline "quiz"
    /// annotations from the builder's Quiz tab) and takes priority over <see cref="FormSchemaJson"/>/
    /// <see cref="ScoringRulesJson"/> above: <see cref="IAdminUpdateExerciseHandler"/> splits it via
    /// <c>IFormIoQuizSchemaSplitter</c> into the student-safe schema + scoring rules, exactly like
    /// <c>AdminUpdatePlacementItemHandler</c>. Null keeps the old pass-through behavior (e.g. for
    /// non-Formio renderer types, or callers that never touched the builder).</summary>
    string? AuthoringSchemaJson = null
);

public interface IAdminUpdateExerciseHandler
{
    Task<ExerciseDto> HandleAsync(UpdateExerciseCommand command, CancellationToken ct = default);
}

public sealed record ApproveExerciseCommand(Guid Id, Guid? ReviewedByUserId, string? Notes = null);

public interface IAdminApproveExerciseHandler
{
    Task<ExerciseDto> HandleAsync(ApproveExerciseCommand command, CancellationToken ct = default);
}

public sealed record RejectExerciseCommand(Guid Id, string Reason, Guid? ReviewedByUserId);

public interface IAdminRejectExerciseHandler
{
    Task<ExerciseDto> HandleAsync(RejectExerciseCommand command, CancellationToken ct = default);
}

public sealed record SetExerciseManuallyReviewedCommand(Guid Id, bool Value);

public interface IAdminSetExerciseManuallyReviewedHandler
{
    Task<ExerciseDto> HandleAsync(SetExerciseManuallyReviewedCommand command, CancellationToken ct = default);
}

// ── Phase K6 — admin archive/unarchive (soft-delete), mirroring ResourceBankItem's
// ArchiveResourceBankItemsCommand pattern. Bulk is continue-on-error per id. ──

public sealed record ArchiveExercisesCommand(IReadOnlyList<Guid> Ids);
public sealed record UnarchiveExercisesCommand(IReadOnlyList<Guid> Ids);

public sealed record ExerciseArchiveItemResult(Guid Id, bool Success, string? Error);

public sealed record ExerciseArchiveResult(
    int RequestedCount,
    int SucceededCount,
    int FailedCount,
    IReadOnlyList<ExerciseArchiveItemResult> Items);

public interface IExerciseArchiveHandler
{
    Task<ExerciseArchiveResult> ArchiveAsync(ArchiveExercisesCommand command, CancellationToken ct = default);
    Task<ExerciseArchiveResult> UnarchiveAsync(UnarchiveExercisesCommand command, CancellationToken ct = default);
}

// ── Phase K7 — admin "preview as a learner" for a standalone Exercise (not via a Module). Scores
// a preview submission using the exact same ComponentAnswerScorer logic the real student runtime
// and Module preview use. Never creates a LearningActivity/ActivityAttempt. ──

public sealed record ExercisePreviewComponentResult(
    string ComponentKey, bool IsCorrect, double PointsEarned, double MaxPoints,
    /// <summary>2026-08-13 — see FormIo.ComponentFeedbackResolver. Null only when the answer is
    /// correct and no CorrectFeedback was authored; always non-null when incorrect.</summary>
    string? Feedback = null);

public sealed record ExercisePreviewSubmitRequest(Guid ExerciseId, Dictionary<string, JsonElement> Answers);

public sealed record ExercisePreviewSubmitResult(
    bool Scored,
    string? UnscorableReason,
    double? ScorePercent,
    bool? AllCorrect,
    IReadOnlyList<ExercisePreviewComponentResult> Components,
    string? FeedbackMessage);

public interface IAdminExercisePreviewSubmitHandler
{
    Task<ExercisePreviewSubmitResult> HandleAsync(ExercisePreviewSubmitRequest request, CancellationToken ct = default);
}

// ── Phase K8 — "diagnose then AI-repair" for an Exercise. Deliberately narrow: only fills
// missing Description/Instructions (safe descriptive text). Never touches FormSchemaJson,
// AnswerKeyJson, or ScoringRulesJson — those are correctness-critical and flagged, not
// auto-fixed, mirroring AiExerciseGenerationService's "never AI-supplied answer" principle. ──

public sealed record ExerciseRepairResult(
    ExerciseDto Item,
    IReadOnlyList<DiagnosticIssue> IssuesFixed,
    IReadOnlyList<DiagnosticIssue> IssuesRemaining,
    string? ProviderName,
    string? ModelName);

public interface IExerciseRepairService
{
    Task<IReadOnlyList<DiagnosticIssue>> DiagnoseAsync(Guid id, CancellationToken ct = default);
    Task<ExerciseRepairResult> RepairAsync(Guid id, CancellationToken ct = default);
    Task<IssuesSummary> GetIssuesSummaryAsync(CancellationToken ct = default);
    Task<BulkRepairResult> RepairAllAsync(CancellationToken ct = default);
    Task<IReadOnlyList<RepairableItemSummary>> ListWithIssuesAsync(CancellationToken ct = default);
}

public sealed class ExerciseValidationException : Exception
{
    public ExerciseValidationException(string message) : base(message) { }
}
