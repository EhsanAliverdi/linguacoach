using LinguaCoach.Domain.Common;
using LinguaCoach.Domain.Constants;
using LinguaCoach.Domain.Enums;

namespace LinguaCoach.Domain.Entities;

/// <summary>
/// Phase H3 — a reviewable teaching/explanation block: the "Learn" half of a future Module
/// (<c>Resource Bank Item → Lesson/Activity → Module</c>, see
/// docs/architecture/product-model-realignment-h0.md). Generated from one or more selected
/// published Resource Bank rows (see <see cref="LessonResourceLink"/> for traceability) or
/// authored manually. Always starts <see cref="AdminReviewStatus.PendingReview"/> — nothing here
/// is ever auto-published; a future Module (Phase H5) is the eventual consumer, not built yet.
/// Reuses <see cref="AdminReviewStatus"/> rather than a new status enum, mirroring
/// <see cref="ActivityTemplate"/>/<see cref="ResourceCandidate"/>'s existing review-status
/// convention.
/// </summary>
public sealed class Lesson : BaseEntity
{
    public string Title { get; private set; } = string.Empty;
    public string Body { get; private set; } = string.Empty;

    /// <summary>JSON array of example strings.</summary>
    public string ExamplesJson { get; private set; } = "[]";

    /// <summary>JSON array of common-mistake strings.</summary>
    public string CommonMistakesJson { get; private set; } = "[]";

    /// <summary>2026-08-11 — JSON array of "key takeaway" recap strings, shown as its own
    /// student-facing section (mirroring <see cref="ExamplesJson"/>/<see cref="CommonMistakesJson"/>).
    /// Added after several Lessons were found with an inline "Remember:" recap list baked into
    /// <see cref="Body"/> prose — that pattern class (a recap list an admin/AI naturally wants to
    /// write) deserved the same structured treatment Examples/CommonMistakes already got, rather
    /// than staying free-form prose that only ever lived in Body.</summary>
    public string RememberJson { get; private set; } = "[]";

    /// <summary>2026-08-17 — JSON array of <c>{ ipa, exampleWord }</c> objects: the distinct sounds
    /// this pronunciation Lesson teaches, e.g. <c>[{"ipa":"/dʒ/","exampleWord":"job"}]</c>. Drives
    /// "one pronunciation video per sound" (a Lesson covering 3 sounds gets 3
    /// <see cref="LessonPronunciationVideo"/> rows). Populated by a one-off AI enrichment pass over
    /// existing pronunciation Lessons, admin-editable afterward — deliberately structured rather
    /// than parsed from free-text Title/Body each time (those only ever say things like "Sounds
    /// /dʒ/, /tʃ/, and /ʃ/" — regex-extracting IPA symbols on the fly is fragile and gives an admin
    /// nothing to review/correct before a video generation actually spends money). Null/empty for
    /// every non-pronunciation Lesson.</summary>
    public string? TargetSoundsJson { get; private set; }
    public string? UsageNotes { get; private set; }

    public string? CefrLevel { get; private set; }
    public string? Skill { get; private set; }
    public string? Subskill { get; private set; }
    public string ContextTagsJson { get; private set; } = "[]";
    public string FocusTagsJson { get; private set; } = "[]";
    public int? DifficultyBand { get; private set; }
    public int? EstimatedMinutes { get; private set; }

    public LessonSourceMode SourceMode { get; private set; }

    /// <summary>"Deterministic" for the H3 draft composer, or an AI provider name once real AI
    /// generation is wired in (see docs — not implemented this phase).</summary>
    public string? GenerationProvider { get; private set; }
    public string? GenerationModel { get; private set; }

    public AdminReviewStatus ReviewStatus { get; private set; }
    public Guid? CreatedByUserId { get; private set; }
    public Guid? ReviewedByUserId { get; private set; }
    public DateTimeOffset? ApprovedAtUtc { get; private set; }
    public DateTimeOffset? RejectedAtUtc { get; private set; }
    public string? RejectionReason { get; private set; }
    public string? ReviewNotes { get; private set; }

    public DateTime UpdatedAtUtc { get; private set; }

    /// <summary>Phase K6 — admin-facing soft-delete, mirroring <see cref="ResourceBankItem.IsArchived"/>.
    /// Archived Lessons are excluded from the default admin list but the row and every link into it
    /// (LessonResourceLink, ModuleLessonLink, Exercise.LessonId) stay intact — archiving never
    /// breaks an Exercise/Module that already references this Lesson, it only hides the row.</summary>
    public bool IsArchived { get; private set; }

    /// <summary>Admin-facing "manually reviewed" flag — independent of <see cref="ReviewStatus"/>
    /// (the approve/reject workflow) and <see cref="AiReviewVerdict"/> (the AI Review outcome).
    /// Defaults false; only an explicit admin action via <see cref="SetManuallyReviewed"/> sets it.</summary>
    public bool ManuallyReviewed { get; private set; }

    /// <summary>2026-08-03 leaf/lesson/module clarification — the <see cref="Entities.SkillGraphNode"/>
    /// leaf this Lesson is the canonical explanation for. Nullable (not a constructor parameter)
    /// deliberately: Lesson is also created by admin/AI authoring flows
    /// (<c>LessonCommandHandlers</c>, <c>IGenerateLessonFromResourcesHandler</c>) that build content
    /// from source material before any target leaf is decided — linking to a leaf has always been a
    /// separate, later step there (historically only reachable indirectly via
    /// <c>Module</c>/<see cref="ModuleSkillGraphNodeLink"/>). <see cref="AssignToLeaf"/> is the
    /// direct link; a leaf may have at most one Lesson (enforced by a partial unique index on this
    /// column, see <c>LessonConfiguration</c>), but is not required to have one at construction
    /// time. The curated content pipeline (<c>RichContentSeeder</c>) always assigns this
    /// immediately, so every leaf it creates has exactly one Lesson in practice.</summary>
    public Guid? SkillGraphNodeId { get; private set; }

    /// <summary>2026-08-10 — the latest AI Review's outcome ("Pass" / "NeedsWork" / "Fail"), or
    /// null if this Lesson has never been reviewed. Only ever the *most recent* review — there is
    /// no history table, matching <see cref="ReviewNotes"/>'s own "latest value only" shape.</summary>
    public string? AiReviewVerdict { get; private set; }

    /// <summary>JSON array of <c>LessonAiReviewFinding</c> objects (category/severity/summary/
    /// detail) from the latest AI Review. Null until the first review runs.</summary>
    public string? AiReviewFindingsJson { get; private set; }

    public DateTimeOffset? AiReviewedAtUtc { get; private set; }
    public string? AiReviewProvider { get; private set; }
    public string? AiReviewModel { get; private set; }

    private Lesson() { }

    /// <summary>Links this Lesson to the leaf it explains. One-way and set-once by convention —
    /// throws if already assigned to a *different* leaf (re-assigning to the same leaf is a
    /// harmless no-op, so a re-run seeder doesn't need to check first). Mirrors
    /// <see cref="Entities.SkillGraphNode.AssignParent"/>'s own single-purpose mutator shape.</summary>
    public void AssignToLeaf(Guid skillGraphNodeId)
    {
        if (skillGraphNodeId == Guid.Empty)
            throw new ArgumentException("SkillGraphNodeId must not be empty.", nameof(skillGraphNodeId));
        if (SkillGraphNodeId.HasValue && SkillGraphNodeId.Value != skillGraphNodeId)
            throw new InvalidOperationException(
                $"Lesson '{Title}' is already assigned to a different leaf ({SkillGraphNodeId}); a Lesson may belong to only one leaf.");

        SkillGraphNodeId = skillGraphNodeId;
        UpdatedAtUtc = DateTime.UtcNow;
    }

    /// <summary>2026-08-17 — Lesson Audit's "Fix All with AI" replace flow: clears this Lesson's
    /// leaf assignment so the replacement draft can claim it via <see cref="AssignToLeaf"/>
    /// without violating the partial unique index on <c>skill_graph_node_id</c> (it is not scoped
    /// to non-archived rows, so two Lessons can never hold the same non-null leaf id at once, even
    /// briefly, even if one of them is archived). Always safe — releasing an unset leaf is a
    /// harmless no-op.</summary>
    public void ReleaseLeafAssignment()
    {
        if (SkillGraphNodeId is null)
            return;
        SkillGraphNodeId = null;
        UpdatedAtUtc = DateTime.UtcNow;
    }

    public Lesson(
        string title,
        string body,
        LessonSourceMode sourceMode,
        string? cefrLevel = null,
        string? skill = null,
        string? subskill = null,
        string contextTagsJson = "[]",
        string focusTagsJson = "[]",
        string examplesJson = "[]",
        string commonMistakesJson = "[]",
        string? usageNotes = null,
        int? difficultyBand = null,
        int? estimatedMinutes = null,
        string? generationProvider = null,
        string? generationModel = null,
        Guid? createdByUserId = null,
        string rememberJson = "[]")
    {
        ValidateAuthorableFields(title, body, cefrLevel, difficultyBand, estimatedMinutes);

        Title = title.Trim();
        Body = body.Trim();
        SourceMode = sourceMode;
        CefrLevel = cefrLevel?.Trim().ToUpperInvariant();
        Skill = skill?.Trim();
        Subskill = subskill?.Trim();
        ContextTagsJson = string.IsNullOrWhiteSpace(contextTagsJson) ? "[]" : contextTagsJson;
        FocusTagsJson = string.IsNullOrWhiteSpace(focusTagsJson) ? "[]" : focusTagsJson;
        ExamplesJson = string.IsNullOrWhiteSpace(examplesJson) ? "[]" : examplesJson;
        CommonMistakesJson = string.IsNullOrWhiteSpace(commonMistakesJson) ? "[]" : commonMistakesJson;
        RememberJson = string.IsNullOrWhiteSpace(rememberJson) ? "[]" : rememberJson;
        UsageNotes = usageNotes?.Trim();
        DifficultyBand = difficultyBand;
        EstimatedMinutes = estimatedMinutes;
        GenerationProvider = generationProvider?.Trim();
        GenerationModel = generationModel?.Trim();
        CreatedByUserId = createdByUserId;
        ReviewStatus = AdminReviewStatus.PendingReview;
        UpdatedAtUtc = DateTime.UtcNow;
    }

    /// <summary>Edits draft content/metadata. Allowed at any <see cref="ReviewStatus"/>, including
    /// <see cref="AdminReviewStatus.Approved"/> (2026-08-07: admins may correct an approved Lesson's
    /// content directly — e.g. fixing a typo or content mismatch found after approval — without
    /// having to reject and resubmit it first). Approval status is left untouched by a direct edit;
    /// editing a rejected draft still resubmits it (moves <see cref="ReviewStatus"/> back to
    /// <see cref="AdminReviewStatus.PendingReview"/>).</summary>
    public void UpdateDraft(
        string title,
        string body,
        string examplesJson,
        string commonMistakesJson,
        string? usageNotes,
        string? cefrLevel,
        string? skill,
        string? subskill,
        string contextTagsJson,
        string focusTagsJson,
        int? difficultyBand,
        int? estimatedMinutes,
        string? rememberJson = null)
    {
        ValidateAuthorableFields(title, body, cefrLevel, difficultyBand, estimatedMinutes);

        Title = title.Trim();
        Body = body.Trim();
        ExamplesJson = string.IsNullOrWhiteSpace(examplesJson) ? "[]" : examplesJson;
        CommonMistakesJson = string.IsNullOrWhiteSpace(commonMistakesJson) ? "[]" : commonMistakesJson;
        RememberJson = string.IsNullOrWhiteSpace(rememberJson) ? "[]" : rememberJson;
        UsageNotes = usageNotes?.Trim();
        CefrLevel = cefrLevel?.Trim().ToUpperInvariant();
        Skill = skill?.Trim();
        Subskill = subskill?.Trim();
        ContextTagsJson = string.IsNullOrWhiteSpace(contextTagsJson) ? "[]" : contextTagsJson;
        FocusTagsJson = string.IsNullOrWhiteSpace(focusTagsJson) ? "[]" : focusTagsJson;
        DifficultyBand = difficultyBand;
        EstimatedMinutes = estimatedMinutes;

        if (ReviewStatus == AdminReviewStatus.Rejected)
        {
            ReviewStatus = AdminReviewStatus.PendingReview;
            RejectionReason = null;
        }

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
            throw new ArgumentException("Reason is required to reject a Lesson.", nameof(reason));

        ReviewStatus = AdminReviewStatus.Rejected;
        ReviewedByUserId = reviewedByUserId;
        RejectedAtUtc = DateTimeOffset.UtcNow;
        RejectionReason = reason.Trim();
        UpdatedAtUtc = DateTime.UtcNow;
    }

    /// <summary>Appends an illustrative media block (an AI-generated image/audio embed) to the end
    /// of <see cref="Body"/>. Deliberately allowed at any <see cref="ReviewStatus"/> — unlike
    /// <see cref="UpdateDraft"/>, this never changes the pedagogical content an admin already
    /// reviewed and approved, only adds supporting illustration/audio to it, so it doesn't reopen
    /// review. Idempotency (never attaching the same media twice) is the caller's responsibility —
    /// see <c>LessonMediaGapFillService</c>, which checks <paramref name="marker"/> against the
    /// current Body first.</summary>
    public void AttachGeneratedMedia(string mediaHtml, string marker)
    {
        if (string.IsNullOrWhiteSpace(mediaHtml))
            throw new ArgumentException("Media HTML is required.", nameof(mediaHtml));
        if (string.IsNullOrWhiteSpace(marker))
            throw new ArgumentException("Marker is required.", nameof(marker));
        if (Body.Contains(marker, StringComparison.Ordinal))
            return; // already attached — harmless no-op, mirrors MarkAttached()'s idempotency

        Body = $"{Body}\n{mediaHtml}";
        UpdatedAtUtc = DateTime.UtcNow;
    }

    /// <summary>Structural-only rewrite of <see cref="Body"/> — converts existing markup (e.g.
    /// plain text to semantic HTML, or an audio embed's transcript into a collapsible disclosure)
    /// without changing the underlying wording, so it's allowed at any <see cref="ReviewStatus"/>
    /// including Approved. Distinct from <see cref="UpdateDraft"/> (a real content edit, blocked
    /// once Approved and reopens review) and <see cref="AttachGeneratedMedia"/> (appends new
    /// content) — this only reshapes markup an admin already reviewed, so, like
    /// AttachGeneratedMedia, it never reopens review. Caller (e.g. a one-off backfill tool) is
    /// responsible for actually producing structure-only output.</summary>
    public void ReformatBody(string newBody)
    {
        if (string.IsNullOrWhiteSpace(newBody))
            throw new ArgumentException("Body is required.", nameof(newBody));
        Body = newBody.Trim();
        UpdatedAtUtc = DateTime.UtcNow;
    }

    /// <summary>Records the outcome of an AI Review (2026-08-10) — an on-demand audit of this
    /// Lesson's content, media, structure, and style, run by <c>ILessonAiReviewService</c>.
    /// Overwrites any previous review (only the latest is kept, mirroring <see cref="ReviewNotes"/>'s
    /// shape). Allowed at any <see cref="ReviewStatus"/>, including Approved — like
    /// <see cref="AttachGeneratedMedia"/>/<see cref="ReformatBody"/>, this records metadata *about*
    /// the Lesson rather than changing its taught content, so it never reopens review.</summary>
    public void RecordAiReview(string verdict, string findingsJson, string provider, string? model)
    {
        if (string.IsNullOrWhiteSpace(verdict))
            throw new ArgumentException("Verdict is required.", nameof(verdict));
        if (string.IsNullOrWhiteSpace(findingsJson))
            throw new ArgumentException("Findings JSON is required.", nameof(findingsJson));
        if (string.IsNullOrWhiteSpace(provider))
            throw new ArgumentException("Provider is required.", nameof(provider));

        AiReviewVerdict = verdict.Trim();
        AiReviewFindingsJson = findingsJson;
        AiReviewProvider = provider.Trim();
        AiReviewModel = model?.Trim();
        AiReviewedAtUtc = DateTimeOffset.UtcNow;
        // Deliberately does not touch UpdatedAtUtc — that field tracks edits to the taught
        // content itself (Title/Body/etc.), and an AI Review changes none of that.
    }

    /// <summary>Sets the distinct pronunciation sounds this Lesson teaches (see
    /// <see cref="TargetSoundsJson"/>'s doc comment) — from the one-off AI enrichment pass, or an
    /// admin's manual correction. Allowed at any <see cref="ReviewStatus"/>, including Approved:
    /// like <see cref="RecordAiReview"/>/<see cref="AttachGeneratedMedia"/>, this records metadata
    /// *about* the Lesson (what it's already teaching) rather than changing the taught content
    /// itself, so it never reopens review. Pass an empty array (not null) to explicitly clear it —
    /// null is reserved for "never assessed yet".</summary>
    public void SetTargetSounds(string targetSoundsJson)
    {
        if (string.IsNullOrWhiteSpace(targetSoundsJson))
            throw new ArgumentException("Target sounds JSON is required (pass \"[]\" to clear).", nameof(targetSoundsJson));
        TargetSoundsJson = targetSoundsJson;
        UpdatedAtUtc = DateTime.UtcNow;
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

    private static void ValidateAuthorableFields(
        string title, string body, string? cefrLevel, int? difficultyBand, int? estimatedMinutes)
    {
        if (string.IsNullOrWhiteSpace(title))
            throw new ArgumentException("Title is required.", nameof(title));
        if (string.IsNullOrWhiteSpace(body))
            throw new ArgumentException("Body is required.", nameof(body));
        if (cefrLevel is not null && !CefrLevelConstants.IsValid(cefrLevel))
            throw new ArgumentException($"Invalid CEFR level '{cefrLevel}'. Must be one of: {string.Join(", ", CefrLevelConstants.All)}.", nameof(cefrLevel));
        if (difficultyBand is < 1 or > 5)
            throw new ArgumentOutOfRangeException(nameof(difficultyBand), "DifficultyBand must be between 1 and 5.");
        if (estimatedMinutes is < 0)
            throw new ArgumentOutOfRangeException(nameof(estimatedMinutes), "EstimatedMinutes must be >= 0.");
    }
}
