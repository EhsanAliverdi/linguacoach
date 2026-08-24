using LinguaCoach.Application.AdminRepair;

namespace LinguaCoach.Application.Lessons;

// ── Phase H3 — Lesson foundation. A reviewable teaching/explanation block generated from
// (or authored about) one or more published Resource Bank rows — the "Learn" half of a future
// Module (Resource Bank Item → Lesson/Activity → Module, see
// docs/architecture/product-model-realignment-h0.md). Nothing here creates an Activity or Module
// row, assigns anything to a student, or auto-publishes — every Lesson starts pending review
// and only an explicit admin approve/reject changes that. ──

public sealed record LessonResourceLinkDto(
    Guid LinkId,
    string ResourceType,
    Guid ResourceId,
    string Role,
    string? SnapshotTitle,
    string? ContentFingerprint
);

public sealed record LessonDto(
    Guid Id,
    string Title,
    string Body,
    string ExamplesJson,
    string CommonMistakesJson,
    string RememberJson,
    string? UsageNotes,
    string? CefrLevel,
    string? Skill,
    string? Subskill,
    string ContextTagsJson,
    string FocusTagsJson,
    int? DifficultyBand,
    int? EstimatedMinutes,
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
    IReadOnlyList<LessonResourceLinkDto> Links,
    bool IsArchived = false,
    string? AiReviewVerdict = null,
    string? AiReviewFindingsJson = null,
    DateTimeOffset? AiReviewedAtUtc = null,
    string? AiReviewProvider = null,
    string? AiReviewModel = null,
    Guid? SkillGraphNodeId = null,
    bool ManuallyReviewed = false
);

public sealed record ListLessonsQuery(
    int Page = 1,
    int PageSize = 20,
    string? Status = null,
    string? CefrLevel = null,
    string? Skill = null,
    string? Subskill = null,
    string? ContextTag = null,
    string? FocusTag = null,
    int? DifficultyBand = null,
    string? Search = null,
    string? ResourceType = null,
    Guid? ResourceId = null,
    bool? ManuallyReviewed = null
);

public sealed record LessonListResult(IReadOnlyList<LessonDto> Items, int TotalCount);

public interface IAdminLessonListQuery
{
    Task<LessonListResult> HandleAsync(ListLessonsQuery query, CancellationToken ct = default);
}

public sealed record GetLessonQuery(Guid Id);

public interface IAdminLessonGetQuery
{
    Task<LessonDto?> HandleAsync(GetLessonQuery query, CancellationToken ct = default);
}

/// <summary>2026-08-10 — every Exercise is generated from (and mandatorily linked to via
/// <c>Exercise.LessonId</c>) exactly one Lesson; a Module bundling them for delivery is a separate,
/// later concept. Surfaces that direct link on the Lesson detail page so an admin can see and
/// navigate to what practice already exists for this Lesson.</summary>
public sealed record LessonLinkedExerciseDto(
    Guid Id, string Title, string ActivityType, string ReviewStatus, bool IsArchived,
    /// <summary>Carried alongside the summary fields so both the Lesson detail page's list and
    /// the PDF export (2026-08-10 — "lesson and exercises are part of the PDF too") can use one
    /// already-loaded response, rather than a summary list plus N per-exercise detail fetches.</summary>
    string? Description = null,
    string? Instructions = null,
    /// <summary>The raw Form.io schema (2026-08-10) — the same JSON `FormioRendererComponent`
    /// renders live for a student/admin preview. The PDF export walks its `components` tree
    /// itself (questions, options, passages) rather than showing only the Instructions/
    /// Description summary, so "the full exercise" actually appears in the exported PDF.</summary>
    string? FormSchemaJson = null,
    /// <summary>2026-08-24 — surfaced on the Lesson detail page's Linked Exercises table so an
    /// admin can tell which of a Lesson's Exercises still need a human pass, same flag/meaning as
    /// Exercise.ManuallyReviewed used everywhere else (audit lists, skill-graph nodes).</summary>
    bool ManuallyReviewed = false);

public interface ILessonLinkedExercisesQuery
{
    Task<IReadOnlyList<LessonLinkedExerciseDto>> HandleAsync(Guid lessonId, CancellationToken ct = default);
}

/// <summary>One resource to link a Lesson to. <paramref name="ResourceType"/> is one of
/// "Vocabulary"/"Grammar"/"ReadingReference"/"ReadingPassage" (matches
/// <c>UnifiedResourceBankItemType</c>'s member names 1:1).</summary>
public sealed record LessonResourceLinkInput(string ResourceType, Guid ResourceId, string Role);

public sealed record CreateLessonCommand(
    string Title,
    string Body,
    string? CefrLevel,
    string? Skill,
    string? Subskill,
    IReadOnlyList<string>? ContextTags,
    IReadOnlyList<string>? FocusTags,
    IReadOnlyList<string>? Examples,
    IReadOnlyList<string>? CommonMistakes,
    string? UsageNotes,
    int? DifficultyBand,
    int? EstimatedMinutes,
    IReadOnlyList<LessonResourceLinkInput>? Links,
    Guid? CreatedByUserId,
    IReadOnlyList<string>? Remember = null
);

public interface IAdminCreateLessonHandler
{
    Task<LessonDto> HandleAsync(CreateLessonCommand command, CancellationToken ct = default);
}

public sealed record UpdateLessonCommand(
    Guid Id,
    string Title,
    string Body,
    IReadOnlyList<string>? Examples,
    IReadOnlyList<string>? CommonMistakes,
    string? UsageNotes,
    string? CefrLevel,
    string? Skill,
    string? Subskill,
    IReadOnlyList<string>? ContextTags,
    IReadOnlyList<string>? FocusTags,
    int? DifficultyBand,
    int? EstimatedMinutes,
    IReadOnlyList<string>? Remember = null
);

public interface IAdminUpdateLessonHandler
{
    Task<LessonDto> HandleAsync(UpdateLessonCommand command, CancellationToken ct = default);
}

public sealed record ApproveLessonCommand(Guid Id, Guid? ReviewedByUserId, string? Notes = null);

public interface IAdminApproveLessonHandler
{
    Task<LessonDto> HandleAsync(ApproveLessonCommand command, CancellationToken ct = default);
}

public sealed record RejectLessonCommand(Guid Id, string Reason, Guid? ReviewedByUserId);

public interface IAdminRejectLessonHandler
{
    Task<LessonDto> HandleAsync(RejectLessonCommand command, CancellationToken ct = default);
}

public sealed record SetLessonManuallyReviewedCommand(Guid Id, bool Value);

public interface IAdminSetLessonManuallyReviewedHandler
{
    Task<LessonDto> HandleAsync(SetLessonManuallyReviewedCommand command, CancellationToken ct = default);
}

// ── Phase K6 — admin archive/unarchive (soft-delete), mirroring ResourceBankItem's
// ArchiveResourceBankItemsCommand pattern. Bulk is continue-on-error per id. ──

public sealed record ArchiveLessonsCommand(IReadOnlyList<Guid> Ids);
public sealed record UnarchiveLessonsCommand(IReadOnlyList<Guid> Ids);

public sealed record LessonArchiveItemResult(Guid Id, bool Success, string? Error);

public sealed record LessonArchiveResult(
    int RequestedCount,
    int SucceededCount,
    int FailedCount,
    IReadOnlyList<LessonArchiveItemResult> Items);

public interface ILessonArchiveHandler
{
    Task<LessonArchiveResult> ArchiveAsync(ArchiveLessonsCommand command, CancellationToken ct = default);
    Task<LessonArchiveResult> UnarchiveAsync(UnarchiveLessonsCommand command, CancellationToken ct = default);
}

// ── Phase K8 — "diagnose then AI-repair" for a Lesson missing core teaching content. ──

public sealed record LessonRepairResult(
    LessonDto Item,
    IReadOnlyList<DiagnosticIssue> IssuesFixed,
    IReadOnlyList<DiagnosticIssue> IssuesRemaining,
    string? ProviderName,
    string? ModelName);

public interface ILessonRepairService
{
    Task<IReadOnlyList<DiagnosticIssue>> DiagnoseAsync(Guid id, CancellationToken ct = default);
    Task<LessonRepairResult> RepairAsync(Guid id, CancellationToken ct = default);
    Task<IssuesSummary> GetIssuesSummaryAsync(CancellationToken ct = default);
    Task<BulkRepairResult> RepairAllAsync(CancellationToken ct = default);
    Task<IReadOnlyList<RepairableItemSummary>> ListWithIssuesAsync(CancellationToken ct = default);
}

public sealed class LessonValidationException : Exception
{
    public LessonValidationException(string message) : base(message) { }
}

// ── Content-quality validation (2026-08-07, Starter/A1 audit) — deterministic (no AI) checks
// that would have caught the "Daniel Cole" lesson/media mismatch (docs/reviews/
// 2026-08-07-starter-a1-full-audit-and-batch-plan.md): a Lesson's teaching text discussed one
// scenario while its attached audio was about something else entirely. Distinct from
// ILessonRepairService (which diagnoses *missing* content) — this validates *consistency* of
// content that already exists.
//
// 2026-08-13 — Lesson-only now. The cross-entity half of the original bug (a linked Exercise's
// answer key not traceable to the Lesson's transcript) moved to
// LinguaCoach.Application.Modules.IModuleContentQualityValidator, scoped to Lesson+Exercise pairs
// actually linked into the same Module — see that interface's own doc comment. ──

public static class LessonContentQualityCodes
{
    public const string ScoredContentInLessonBody = "scored_content_in_lesson_body";
    public const string TranscriptScriptMismatch = "transcript_script_mismatch";
}

public sealed record LessonContentQualityIssue(
    Guid LessonId,
    string LessonTitle,
    string Code,
    string Message);

public interface ILessonContentQualityValidator
{
    /// <summary>Scans every non-archived Lesson. Deterministic and read-only — never mutates
    /// anything, never calls AI. Intended for an admin audit view and CI-style regression
    /// tests, not blocking publication by itself (see the Step 13 admin-gate follow-up in the
    /// audit doc for wiring this into the publish path).</summary>
    Task<IReadOnlyList<LessonContentQualityIssue>> ValidateAllAsync(CancellationToken ct = default);
}
