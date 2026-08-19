using System.Text.Json.Nodes;
using LinguaCoach.Domain.Common;
using LinguaCoach.Domain.Constants;
using LinguaCoach.Domain.Enums;

namespace LinguaCoach.Domain.Entities;

/// <summary>
/// Phase H4 — a reviewable, editable practice task design: the "Practice" half of a future Module
/// (`Resource Bank Item → Lesson/Activity → Module`, see
/// docs/architecture/product-model-realignment-h0.md). Generated from one or more selected
/// published Resource Bank rows (see <see cref="ExerciseResourceLink"/>) or from an existing
/// <see cref="Lesson"/>, or authored manually. Always starts
/// <see cref="AdminReviewStatus.PendingReview"/> — nothing here is ever auto-published; a future
/// Module (Phase H5) is the eventual consumer, not built yet.
///
/// <b>Not the same as two existing entities with similar names:</b>
/// <list type="bullet">
/// <item><description><see cref="LearningActivity"/> is a per-student runtime/delivery record
/// (Today materialization, Practice Gym) — <see cref="Exercise"/> is a reusable design,
/// not tied to any student.</description></item>
/// <item><description><see cref="ActivityTemplate"/> is an existing admin-authored, AI-personalized
/// template already wired into the live Practice Gym Form.io pilot runtime
/// (<c>PracticeGymGenerationJob.TemplateMigratedPatternKeys</c>) — <see cref="Exercise"/>
/// is a new, separate H4 foundation-phase entity with Resource Bank/Lesson traceability that
/// <see cref="ActivityTemplate"/> does not have, and is deliberately NOT wired into any runtime
/// selection/delivery path in this phase.</description></item>
/// </list>
/// </summary>
public sealed class Exercise : BaseEntity
{
    public string Title { get; private set; } = string.Empty;
    public string? Description { get; private set; }

    /// <summary>e.g. "gap_fill", "multiple_choice_single", "short_answer" — see
    /// <see cref="Infrastructure.Lessons"/> sibling namespace's Activity generation service for
    /// the initial supported set. Free-text, not enum-constrained (mirrors
    /// <see cref="ActivityTemplate.ActivityType"/>'s convention) so future types don't need a
    /// migration.</summary>
    public string ActivityType { get; private set; } = string.Empty;

    /// <summary>Optional alignment to an existing <see cref="ExercisePatternDefinition"/> pattern
    /// key, for future runtime integration. Null for H4-generated drafts.</summary>
    public string? PatternKey { get; private set; }

    public ExerciseRendererType RendererType { get; private set; }

    /// <summary>Student-safe Form.io schema JSON — never contains a correct answer or scoring
    /// data (validated by <c>IFormIoSchemaValidationService</c> at generation/save time). Null for
    /// non-Formio renderer types.</summary>
    public string? FormSchemaJson { get; private set; }

    /// <summary>Backend-only, admin-readable summary of the correct answer(s) — denormalized from
    /// <see cref="ScoringRulesJson"/> for quick display, never sent to students. E.g.
    /// <c>{"word_answer":"resilient"}</c>.</summary>
    public string? AnswerKeyJson { get; private set; }

    /// <summary>Backend-only. Shape matches the existing shared
    /// <c>LinguaCoach.Application.Placement.ScoringRulesDocument</c> (component key →
    /// <c>ComponentScoringRule</c>) already used by placement/onboarding/reorder_paragraphs
    /// scoring, so a future runtime integration can reuse
    /// <c>LinguaCoach.Application.FormIo.ComponentAnswerScorer</c> as-is rather than inventing a
    /// second scoring format.</summary>
    public string? ScoringRulesJson { get; private set; }

    /// <summary>Backend-only static feedback plan, e.g.
    /// <c>{"correctFeedback":"...","incorrectFeedback":"..."}</c>. Never sent to students by H4
    /// itself — no runtime wiring exists yet.</summary>
    public string? FeedbackPlanJson { get; private set; }

    /// <summary>2026-08-12 — the admin-authored Form.io schema with inline per-component "quiz"
    /// annotations (correct answers set via the shared builder's Quiz tab), mirroring
    /// <see cref="PlacementItemDefinition.AuthoringSchemaJson"/>. Backend-only — never sent to
    /// students. <see cref="FormSchemaJson"/>/<see cref="ScoringRulesJson"/> are always derived
    /// from this via <c>IFormIoQuizSchemaSplitter.Split</c> when this is set; null for Exercises
    /// authored before this field existed (their FormSchemaJson/ScoringRulesJson stay
    /// independently correct — this is only the round-trippable "how the admin set them" record).</summary>
    public string? AuthoringSchemaJson { get; private set; }

    public string? CefrLevel { get; private set; }
    public string? Skill { get; private set; }
    public string? Subskill { get; private set; }
    public string ContextTagsJson { get; private set; } = "[]";
    public string FocusTagsJson { get; private set; } = "[]";
    public int? DifficultyBand { get; private set; }
    public int? EstimatedMinutes { get; private set; }

    /// <summary>The <see cref="Lesson"/> this Activity practices or assesses — mandatory since
    /// Phase 2 (2026-07-15 exercise pipeline boundary consolidation). Every Exercise, generated or
    /// manually authored, must have exactly one instructional parent Lesson; there is no supported
    /// path from Resource Bank items directly to an Exercise. <see cref="ExerciseResourceLink"/> is
    /// separate source provenance and does not replace this.</summary>
    public Guid LessonId { get; private set; }

    public ExerciseSourceMode SourceMode { get; private set; }

    /// <summary>"Deterministic" for the H4 draft composer, or an AI provider name once real AI
    /// generation is wired in (not implemented this phase).</summary>
    public string? GenerationProvider { get; private set; }
    public string? GenerationModel { get; private set; }

    public AdminReviewStatus ReviewStatus { get; private set; }
    public Guid? CreatedByUserId { get; private set; }
    public Guid? ReviewedByUserId { get; private set; }
    public DateTimeOffset? ApprovedAtUtc { get; private set; }
    public DateTimeOffset? RejectedAtUtc { get; private set; }
    public string? RejectionReason { get; private set; }
    public string? ReviewNotes { get; private set; }

    /// <summary>2026-08-13 — the outcome of the latest on-demand AI Review
    /// (<c>IExerciseAiReviewService</c>), mirroring <see cref="Lesson.AiReviewVerdict"/>. Only
    /// ever the *most recent* review — no history table, matching <see cref="ReviewNotes"/>'s own
    /// "latest value only" shape.</summary>
    public string? AiReviewVerdict { get; private set; }

    /// <summary>JSON array of `ExerciseAiReviewFinding` objects (category/severity/summary/detail)
    /// from the latest AI Review. Null until the first review runs.</summary>
    public string? AiReviewFindingsJson { get; private set; }

    public DateTimeOffset? AiReviewedAtUtc { get; private set; }
    public string? AiReviewProvider { get; private set; }
    public string? AiReviewModel { get; private set; }

    public DateTime UpdatedAtUtc { get; private set; }

    /// <summary>Phase K6 — admin-facing soft-delete, mirroring <see cref="ResourceBankItem.IsArchived"/>.
    /// Archived Exercises are excluded from the default admin list but the row and every link into
    /// it (ExerciseResourceLink, ModuleExerciseLink) stay intact — archiving never breaks a Module
    /// that already references this Exercise, it only hides the row.</summary>
    public bool IsArchived { get; private set; }

    /// <summary>Admin-facing "manually reviewed" flag — independent of <see cref="ReviewStatus"/>
    /// (the approve/reject workflow) and <see cref="AiReviewVerdict"/> (the AI Review outcome).
    /// Defaults false; only an explicit admin action via <see cref="SetManuallyReviewed"/> sets it.</summary>
    public bool ManuallyReviewed { get; private set; }

    private Exercise() { }

    public Exercise(
        string title,
        string instructions,
        string activityType,
        ExerciseRendererType rendererType,
        ExerciseSourceMode sourceMode,
        string? description = null,
        string? patternKey = null,
        string? formSchemaJson = null,
        string? answerKeyJson = null,
        string? scoringRulesJson = null,
        string? feedbackPlanJson = null,
        string? cefrLevel = null,
        string? skill = null,
        string? subskill = null,
        string contextTagsJson = "[]",
        string focusTagsJson = "[]",
        int? difficultyBand = null,
        int? estimatedMinutes = null,
        Guid lessonId = default,
        string? generationProvider = null,
        string? generationModel = null,
        Guid? createdByUserId = null)
    {
        ValidateAuthorableFields(title, activityType, cefrLevel, difficultyBand, estimatedMinutes, instructions);
        if (lessonId == Guid.Empty)
            throw new ArgumentException("LessonId is required — every Exercise must have a Lesson.", nameof(lessonId));

        Title = title.Trim();
        ActivityType = activityType.Trim();
        RendererType = rendererType;
        SourceMode = sourceMode;
        Description = description?.Trim();
        PatternKey = patternKey?.Trim();
        FormSchemaJson = EnsureInstructionsEmbedded(formSchemaJson, instructions);
        AnswerKeyJson = answerKeyJson;
        ScoringRulesJson = scoringRulesJson;
        FeedbackPlanJson = feedbackPlanJson;
        CefrLevel = cefrLevel?.Trim().ToUpperInvariant();
        Skill = skill?.Trim();
        Subskill = subskill?.Trim();
        ContextTagsJson = string.IsNullOrWhiteSpace(contextTagsJson) ? "[]" : contextTagsJson;
        FocusTagsJson = string.IsNullOrWhiteSpace(focusTagsJson) ? "[]" : focusTagsJson;
        DifficultyBand = difficultyBand;
        EstimatedMinutes = estimatedMinutes;
        LessonId = lessonId;
        GenerationProvider = generationProvider?.Trim();
        GenerationModel = generationModel?.Trim();
        CreatedByUserId = createdByUserId;
        ReviewStatus = AdminReviewStatus.PendingReview;
        UpdatedAtUtc = DateTime.UtcNow;
    }

    /// <summary>Edits draft content/metadata. Editing an Approved or Rejected Exercise resubmits
    /// it (moves <see cref="ReviewStatus"/> back to <see cref="AdminReviewStatus.PendingReview"/>)
    /// — an edit to already-approved content is exactly the case that needs a fresh look before it
    /// goes live to students again, not a reason to block the edit outright.
    ///
    /// 2026-08-13 — previously threw <see cref="InvalidOperationException"/> and required an
    /// explicit Reject first. That forced admins to reject an Exercise (losing its approval
    /// history/timestamps) just to fix a typo, and blocked the very case this session's Quiz-tab
    /// work exists for — correcting an approved Exercise's answer key. Every Approve/Reject click
    /// is still fully audited via ApprovedAtUtc/RejectedAtUtc/ReviewedByUserId regardless.
    ///
    /// 2026-08-13 — no longer takes a separate `instructions` parameter. Instructions text used to
    /// be a standalone stored field the student page rendered as its own paragraph, ABOVE the
    /// rendered Form.io schema — which already carries its own `key:"instructions"` content
    /// component (every Compose* generator in ExerciseGenerationService/AiExerciseGenerationService
    /// authors one), so students saw the same text twice. FormSchemaJson (edited directly via the
    /// Form.io builder, including that content component) is now the single source of truth — see
    /// <see cref="EnsureInstructionsEmbedded"/> for how the constructor still guarantees a
    /// newly-created Exercise gets one.</summary>
    public void UpdateDraft(
        string title,
        string? description,
        string? formSchemaJson,
        string? answerKeyJson,
        string? scoringRulesJson,
        string? feedbackPlanJson,
        string? cefrLevel,
        string? skill,
        string? subskill,
        string contextTagsJson,
        string focusTagsJson,
        int? difficultyBand,
        int? estimatedMinutes)
    {
        ValidateAuthorableFields(title, ActivityType, cefrLevel, difficultyBand, estimatedMinutes);

        Title = title.Trim();
        Description = description?.Trim();
        FormSchemaJson = formSchemaJson;
        AnswerKeyJson = answerKeyJson;
        ScoringRulesJson = scoringRulesJson;
        FeedbackPlanJson = feedbackPlanJson;
        CefrLevel = cefrLevel?.Trim().ToUpperInvariant();
        Skill = skill?.Trim();
        Subskill = subskill?.Trim();
        ContextTagsJson = string.IsNullOrWhiteSpace(contextTagsJson) ? "[]" : contextTagsJson;
        FocusTagsJson = string.IsNullOrWhiteSpace(focusTagsJson) ? "[]" : focusTagsJson;
        DifficultyBand = difficultyBand;
        EstimatedMinutes = estimatedMinutes;

        if (ReviewStatus is AdminReviewStatus.Rejected or AdminReviewStatus.Approved)
        {
            ReviewStatus = AdminReviewStatus.PendingReview;
            RejectionReason = null;
        }

        UpdatedAtUtc = DateTime.UtcNow;
    }

    /// <summary>Sets/clears the admin-authored schema record — see <see cref="AuthoringSchemaJson"/>.
    /// Separate from <see cref="UpdateDraft"/> since the handler computes the split
    /// FormSchemaJson/ScoringRulesJson first and passes both into the same save.</summary>
    public void SetAuthoringSchema(string? authoringSchemaJson)
    {
        AuthoringSchemaJson = authoringSchemaJson;
        UpdatedAtUtc = DateTime.UtcNow;
    }

    /// <summary>2026-08-13 backfill-only setter — corrects/enriches ScoringRulesJson (e.g. filling
    /// in per-component feedback from a pre-Quiz-tab Exercise's legacy whole-exercise
    /// FeedbackPlanJson, see ExerciseAuthoringSchemaBackfillSeeder) without UpdateDraft's
    /// review-status side effect of moving Approved/Rejected back to PendingReview — this corrects
    /// existing data, it isn't an admin edit that needs re-review.</summary>
    public void SetScoringRulesJson(string? scoringRulesJson)
    {
        ScoringRulesJson = scoringRulesJson;
        UpdatedAtUtc = DateTime.UtcNow;
    }

    /// <summary>2026-08-14 backfill-only setter — same shape/rationale as
    /// <see cref="SetScoringRulesJson"/> (corrects existing data without UpdateDraft's review-status
    /// side effect): fills in the denormalized AnswerKeyJson from data that already exists in
    /// ScoringRulesJson. Used by <c>ExerciseAnswerKeyBackfillSeeder</c> for rows where
    /// ScoringRulesJson was written directly (bypassing <c>IAdminUpdateExerciseHandler</c>'s own
    /// derivation — e.g. an AI Fix All draft created before that derivation existed), leaving
    /// AnswerKeyJson null even though real, already-verified answers exist right next to it.</summary>
    public void SetAnswerKeyJson(string? answerKeyJson)
    {
        AnswerKeyJson = answerKeyJson;
        UpdatedAtUtc = DateTime.UtcNow;
    }

    public void Approve(Guid? reviewedByUserId, string? notes = null)
    {
        ReviewStatus = AdminReviewStatus.Approved;
        ReviewedByUserId = reviewedByUserId;
        ApprovedAtUtc = DateTimeOffset.UtcNow;
        RejectedAtUtc = null;
        RejectionReason = null;
        if (notes is not null)
            ReviewNotes = notes.Trim();
        UpdatedAtUtc = DateTime.UtcNow;
    }

    public void Reject(string reason, Guid? reviewedByUserId)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException("Reason is required to reject an Activity.", nameof(reason));

        ReviewStatus = AdminReviewStatus.Rejected;
        ReviewedByUserId = reviewedByUserId;
        RejectedAtUtc = DateTimeOffset.UtcNow;
        RejectionReason = reason.Trim();
        UpdatedAtUtc = DateTime.UtcNow;
    }

    /// <summary>Records the outcome of an AI Review (2026-08-13) — an on-demand audit of this
    /// Exercise's content, run by <c>IExerciseAiReviewService</c>. Overwrites any previous review
    /// (only the latest is kept, mirroring <see cref="Lesson.RecordAiReview"/>'s shape). Allowed at
    /// any <see cref="ReviewStatus"/>, including Approved — this records metadata *about* the
    /// Exercise rather than changing its content, so it never reopens review.</summary>
    public void RecordAiReview(string verdict, string findingsJson, string provider, string? model)
    {
        if (string.IsNullOrWhiteSpace(verdict))
            throw new ArgumentException("Verdict is required.", nameof(verdict));
        if (string.IsNullOrWhiteSpace(findingsJson))
            throw new ArgumentException("FindingsJson is required.", nameof(findingsJson));
        if (string.IsNullOrWhiteSpace(provider))
            throw new ArgumentException("Provider is required.", nameof(provider));

        AiReviewVerdict = verdict.Trim();
        AiReviewFindingsJson = findingsJson;
        AiReviewProvider = provider.Trim();
        AiReviewModel = model?.Trim();
        AiReviewedAtUtc = DateTimeOffset.UtcNow;
        // Deliberately does not touch UpdatedAtUtc — see Lesson.RecordAiReview's own comment.
    }

    public void Archive()
    {
        IsArchived = true;
        UpdatedAtUtc = DateTime.UtcNow;
    }

    public void Unarchive()
    {
        IsArchived = false;
        UpdatedAtUtc = DateTime.UtcNow;
    }

    /// <summary>Sets/clears the admin "manually reviewed" flag. Deliberately not gated on
    /// <see cref="ReviewStatus"/> — it's independent tracking, not part of the approve/reject
    /// workflow.</summary>
    public void SetManuallyReviewed(bool value)
    {
        ManuallyReviewed = value;
        UpdatedAtUtc = DateTime.UtcNow;
    }

    /// <summary>2026-08-17 — Lesson Audit's "Fix All with AI" replace flow: repoints this
    /// Exercise's mandatory parent Lesson to the AI-fixed replacement Lesson once the admin
    /// confirms it, so every Exercise that practiced the faulty Lesson keeps practicing the fixed
    /// one instead of being left pointed at an archived row. Every other field is untouched — only
    /// which Lesson this Exercise belongs to changes.</summary>
    public void RepointLesson(Guid newLessonId)
    {
        if (newLessonId == Guid.Empty)
            throw new ArgumentException("LessonId must not be empty.", nameof(newLessonId));
        LessonId = newLessonId;
    }

    /// <summary><paramref name="instructions"/> is only validated on Create (the constructor
    /// passes it — every new Exercise needs some seed instructions text to embed into its schema,
    /// see <see cref="EnsureInstructionsEmbedded"/>); <see cref="UpdateDraft"/> omits it entirely
    /// since it no longer takes a separate instructions value — see that method's own doc comment.</summary>
    private static void ValidateAuthorableFields(
        string title, string activityType,
        string? cefrLevel, int? difficultyBand, int? estimatedMinutes, string? instructions = null)
    {
        if (string.IsNullOrWhiteSpace(title))
            throw new ArgumentException("Title is required.", nameof(title));
        if (instructions is not null && string.IsNullOrWhiteSpace(instructions))
            throw new ArgumentException("Instructions is required.", nameof(instructions));
        if (string.IsNullOrWhiteSpace(activityType))
            throw new ArgumentException("ActivityType is required.", nameof(activityType));
        if (cefrLevel is not null && !CefrLevelConstants.IsValid(cefrLevel))
            throw new ArgumentException($"Invalid CEFR level '{cefrLevel}'. Must be one of: {string.Join(", ", CefrLevelConstants.All)}.", nameof(cefrLevel));
        if (difficultyBand is < 1 or > 5)
            throw new ArgumentOutOfRangeException(nameof(difficultyBand), "DifficultyBand must be between 1 and 5.");
        if (estimatedMinutes is < 0)
            throw new ArgumentOutOfRangeException(nameof(estimatedMinutes), "EstimatedMinutes must be >= 0.");
    }

    /// <summary>2026-08-13 — ensures the schema has a `key:"instructions"` content component
    /// (idempotent: a no-op if one already exists, which every current Compose* generator already
    /// authors) so a newly-created Exercise's instructions text lives in exactly one place —
    /// FormSchemaJson — instead of a separate stored field the student page rendered a second time.
    /// Malformed/non-object schemas are left untouched (ExerciseRepairService/the schema
    /// validator's territory, not this constructor's).</summary>
    private static string? EnsureInstructionsEmbedded(string? formSchemaJson, string instructions)
    {
        if (string.IsNullOrWhiteSpace(formSchemaJson)) return formSchemaJson;

        try
        {
            if (JsonNode.Parse(formSchemaJson) is not JsonObject root || root["components"] is not JsonArray components)
                return formSchemaJson;

            var alreadyPresent = components.Any(c =>
                c is JsonObject co && co["key"] is JsonValue kv && kv.TryGetValue<string>(out var k) && k == "instructions");
            if (alreadyPresent) return formSchemaJson;

            var escaped = System.Net.WebUtility.HtmlEncode(instructions.Trim());
            components.Insert(0, new JsonObject
            {
                ["type"] = "content",
                ["key"] = "instructions",
                ["html"] = $"<p>{escaped}</p>",
            });
            return root.ToJsonString();
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException)
        {
            return formSchemaJson;
        }
    }
}
