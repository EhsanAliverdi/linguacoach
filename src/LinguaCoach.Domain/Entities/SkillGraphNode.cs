using LinguaCoach.Domain.Common;
using LinguaCoach.Domain.Constants;
using LinguaCoach.Domain.Enums;

namespace LinguaCoach.Domain.Entities;

/// <summary>
/// Sprint 1 of the Adaptive Curriculum initiative — a discrete teachable competency (a grammar
/// structure, a functional-language chunk, a vocabulary set, a subskill) in the skill/prerequisite
/// graph that replaces the flat <see cref="CurriculumObjective"/> taxonomy. Nodes are AI-drafted
/// (see docs/architecture/adaptive-curriculum-skill-graph.md) and admin-approved in a batch, never
/// per-node — reuses <see cref="Enums.AdminReviewStatus"/>, the same PendingReview→Approved/Rejected
/// convention <see cref="Module"/>/<see cref="Lesson"/>/<see cref="Exercise"/> already use, rather
/// than inventing a new status enum.
/// </summary>
public sealed class SkillGraphNode : BaseEntity
{
    /// <summary>Stable unique identifier, e.g. "grammar.present_simple.a1". Used as a human-legible
    /// handle in AI prompts/logs; prerequisite edges reference nodes by Id (Guid), not by key.</summary>
    public string Key { get; private set; }

    public string Title { get; private set; }

    /// <summary>Short description of what this node teaches — shown to admins and given to the AI
    /// composer as reasoning context. Not shown to students.</summary>
    public string Description { get; private set; }

    /// <summary>CEFR level this node targets. Must be a value from CefrLevelConstants.</summary>
    public string CefrLevel { get; private set; }

    /// <summary>Must be a value from CurriculumSkillConstants when set. Required on leaves (an
    /// independently-measurable skill item); null on containers (2026-07-31 container/leaf
    /// redesign — a container is purely structural/thematic and may group leaves of different
    /// skills, e.g. a lesson container bundling a grammar leaf + a vocabulary leaf + a
    /// pronunciation leaf, matching a real textbook unit rather than one skill-siloed tree).</summary>
    public string? Skill { get; private set; }

    /// <summary>Optional finer-grained classification beneath Skill. Must be a value from
    /// CurriculumSubskillConstants belonging to Skill when set.</summary>
    public string? Subskill { get; private set; }

    /// <summary>Difficulty band 1 (easiest) to 5 (hardest) within the CEFR level.</summary>
    public int DifficultyBand { get; private set; }

    /// <summary>AI-drafted rationale for the node/its prerequisites — teaching context for the AI
    /// composer, not shown to students. Distinct from Description (student-legible-if-ever-shown
    /// summary) vs. this (internal reasoning aid).</summary>
    public string? DescriptionForAi { get; private set; }

    public AdminReviewStatus ReviewStatus { get; private set; }
    public Guid? ReviewedByUserId { get; private set; }
    public DateTimeOffset? ApprovedAtUtc { get; private set; }
    public DateTimeOffset? RejectedAtUtc { get; private set; }
    public string? RejectionReason { get; private set; }

    /// <summary>When false, excluded from active graph queries (mastery/composer). Allows
    /// soft-disabling without deletion — same convention as CurriculumObjective.IsActive.</summary>
    public bool IsActive { get; private set; }

    public DateTime UpdatedAtUtc { get; private set; }

    /// <summary>Real-world context/motivation tags (e.g. "workplace", "travel") — must be values
    /// from <see cref="CurriculumContextTagConstants.All"/>, the same validated vocabulary
    /// <see cref="Module"/>'s ContextTagsJson/FocusTagsJson and the Sprint 3 goal-vector routing
    /// already use, so a node's tags are guaranteed to actually match real content-selection
    /// logic (see SkillGraphRoutingService.ContextOverlapScore) rather than an invented vocabulary
    /// that can never match anything, the exact defect Sprint 14 found and removed on the Profile
    /// page's old "Focus areas" chips.</summary>
    public string ContextTagsJson { get; private set; } = "[]";

    /// <summary>Finer-grained descriptors (e.g. "pronunciation", "exam_inspired") — same validated
    /// vocabulary as <see cref="ContextTagsJson"/>.</summary>
    public string FocusTagsJson { get; private set; } = "[]";

    /// <summary>Container/leaf hierarchy (2026-07-24 senior audit) — when set, this node is a leaf
    /// under the container node <see cref="ParentNodeId"/> references (e.g. a CEFR-J-granularity
    /// "I am not" leaf under an "I am" container). Null means this node IS a container (or a
    /// standalone node with no children) — the existing 600 canonical nodes all start this way.
    /// A container conceptually is a node, not a separate entity type, matching CEFR-J's own ID
    /// scheme (bare "8" vs. hyphenated "8-1"/"8-2"). Prerequisite edges and
    /// <c>ModuleSkillGraphNodeLink</c> content tags are meant to live on leaves only — a
    /// service-layer concern, not enforced here, matching this codebase's existing split (cycle
    /// detection is a service-layer DFS, not a domain-layer check either).</summary>
    public Guid? ParentNodeId { get; private set; }

    /// <summary>Grammar Skill Graph Phase GSG-1 (2026-07-31) — how much evidence backs
    /// <see cref="CefrLevel"/>. Defaults <see cref="Enums.CefrConfidence.Unknown"/> until a
    /// provenance classification/backfill pass sets it; see
    /// docs/reviews/2026-07-30-grammar-skill-graph-seed-audit.md.</summary>
    public CefrConfidence CefrConfidence { get; private set; } = CefrConfidence.Unknown;

    /// <summary>Which column/process actually produced <see cref="CefrLevel"/> — e.g.
    /// "cefrj"/"coreInventory"/"egp"/"gselo"/"defaulted"/"inherited_from_category"/
    /// "hand_authored". Free-text (not an enum) since new source frameworks/processes will keep
    /// appearing; <see cref="CefrConfidence"/> is the field routing/mastery logic should actually
    /// branch on.</summary>
    public string? CefrSource { get; private set; }

    /// <summary>What kind of thing this node is (Topic/Concept container vs. Skill/Variant leaf vs.
    /// an over-broad reference leaf), distinct from the container/leaf shape <see cref="ParentNodeId"/>
    /// already encodes. Null means not yet classified. See
    /// docs/reviews/2026-07-30-grammar-skill-graph-seed-audit.md §9.</summary>
    public SkillGraphNodeType? NodeType { get; private set; }

    /// <summary>Whether learner mastery/CEFR-aware routing may use this node. Deliberately
    /// conservative — defaults false, and the GSG-1 backfill only sets it true for
    /// Skill/Variant nodes with Attested/Curated confidence, so an unknown or unreviewed node can
    /// never silently participate in routing.</summary>
    public bool RoutingEligible { get; private set; }

    /// <summary>Admin-facing "manually reviewed" flag — independent of <see cref="ReviewStatus"/>
    /// (the approve/reject workflow). Defaults false; only an explicit admin action via
    /// <see cref="SetManuallyReviewed"/> sets it.</summary>
    public bool ManuallyReviewed { get; private set; }

    private SkillGraphNode() { }

    public SkillGraphNode(
        string key,
        string title,
        string description,
        string cefrLevel,
        string? skill,
        string? subskill = null,
        int difficultyBand = 1,
        string? descriptionForAi = null,
        string? contextTagsJson = null,
        string? focusTagsJson = null)
    {
        if (string.IsNullOrWhiteSpace(key))
            throw new ArgumentException("Key is required.", nameof(key));
        if (string.IsNullOrWhiteSpace(title))
            throw new ArgumentException("Title is required.", nameof(title));
        if (string.IsNullOrWhiteSpace(description))
            throw new ArgumentException("Description is required.", nameof(description));
        if (!CefrLevelConstants.IsValid(cefrLevel))
            throw new ArgumentException($"Invalid CEFR level '{cefrLevel}'. Must be one of: {string.Join(", ", CefrLevelConstants.All)}.", nameof(cefrLevel));
        if (skill is not null && !CurriculumSkillConstants.IsValid(skill))
            throw new ArgumentException($"Invalid skill '{skill}'. Must be one of: {string.Join(", ", CurriculumSkillConstants.All)}.", nameof(skill));
        if (skill is null && subskill is not null)
            throw new ArgumentException("Subskill requires a Skill — a skill-less container cannot have a subskill.", nameof(subskill));
        if (skill is not null && !CurriculumSubskillConstants.IsValidForSkill(skill, subskill))
            throw new ArgumentException($"Subskill '{subskill}' does not belong to skill '{skill}'.", nameof(subskill));
        if (difficultyBand is < 1 or > 5)
            throw new ArgumentOutOfRangeException(nameof(difficultyBand), "DifficultyBand must be between 1 and 5.");

        Key = key.Trim();
        Title = title.Trim();
        Description = description.Trim();
        CefrLevel = cefrLevel.ToUpperInvariant();
        Skill = skill?.Trim().ToLowerInvariant();
        Subskill = subskill?.Trim().ToLowerInvariant();
        DifficultyBand = difficultyBand;
        DescriptionForAi = descriptionForAi?.Trim();
        ContextTagsJson = string.IsNullOrWhiteSpace(contextTagsJson) ? "[]" : contextTagsJson;
        FocusTagsJson = string.IsNullOrWhiteSpace(focusTagsJson) ? "[]" : focusTagsJson;
        ReviewStatus = AdminReviewStatus.PendingReview;
        IsActive = true;
        UpdatedAtUtc = DateTime.UtcNow;
    }

    /// <summary>Sprint 14.1 — sets context/focus tags, e.g. AI-repair backfill on a node drafted
    /// before tags existed. Deliberately NOT blocked by ReviewStatus (unlike core content fields —
    /// see <see cref="Module.UpdateDraft"/>'s approved-block): almost every existing node is
    /// already Approved from the Sprint 1 bulk-approval sweep, and tags are supplementary routing
    /// metadata, not re-reviewable core content, so gating this on approval would make backfilling
    /// tags onto the real existing dataset impossible.</summary>
    public void UpdateTags(string? contextTagsJson, string? focusTagsJson)
    {
        ContextTagsJson = string.IsNullOrWhiteSpace(contextTagsJson) ? ContextTagsJson : contextTagsJson;
        FocusTagsJson = string.IsNullOrWhiteSpace(focusTagsJson) ? FocusTagsJson : focusTagsJson;
        UpdatedAtUtc = DateTime.UtcNow;
    }

    /// <summary>Grammar Skill Graph Phase GSG-1 (2026-07-31) — sets CEFR provenance/confidence,
    /// node type, and routing eligibility, e.g. the seed backfill that classified all 617 existing
    /// grammar nodes against the 2026-07-30 audit's findings. Deliberately NOT blocked by
    /// ReviewStatus, same reasoning as <see cref="UpdateTags"/>: this is classification metadata
    /// layered on top of already-approved content, not re-reviewable core content.</summary>
    public void SetProvenanceAndType(
        CefrConfidence cefrConfidence, string? cefrSource, SkillGraphNodeType nodeType, bool routingEligible)
    {
        CefrConfidence = cefrConfidence;
        CefrSource = string.IsNullOrWhiteSpace(cefrSource) ? null : cefrSource.Trim();
        NodeType = nodeType;
        RoutingEligible = routingEligible;
        UpdatedAtUtc = DateTime.UtcNow;
    }


    /// <summary>Editability audit (2026-07-23) — edits core content/taxonomy fields. Blocked once
    /// approved, same policy as <see cref="Module.UpdateDraft"/>/<c>Lesson.UpdateDraft</c>/
    /// <c>Exercise.UpdateDraft</c>: reject first to reopen editing; editing a rejected node
    /// resubmits it to PendingReview. Unlike <see cref="UpdateTags"/> (deliberately ungated
    /// supplementary metadata), these are the node's actual teaching content/graph-placement
    /// fields, so they follow the codebase's dominant approved-blocks-editing convention.</summary>
    public void UpdateCore(
        string title,
        string description,
        string cefrLevel,
        string? skill,
        string? subskill,
        int difficultyBand,
        string? descriptionForAi)
    {
        if (ReviewStatus == AdminReviewStatus.Approved)
            throw new InvalidOperationException(
                $"Cannot edit skill-graph node '{Title}': it is already approved. Reject it first to reopen editing.");

        if (string.IsNullOrWhiteSpace(title))
            throw new ArgumentException("Title is required.", nameof(title));
        if (string.IsNullOrWhiteSpace(description))
            throw new ArgumentException("Description is required.", nameof(description));
        if (!CefrLevelConstants.IsValid(cefrLevel))
            throw new ArgumentException($"Invalid CEFR level '{cefrLevel}'. Must be one of: {string.Join(", ", CefrLevelConstants.All)}.", nameof(cefrLevel));
        if (skill is not null && !CurriculumSkillConstants.IsValid(skill))
            throw new ArgumentException($"Invalid skill '{skill}'. Must be one of: {string.Join(", ", CurriculumSkillConstants.All)}.", nameof(skill));
        if (skill is null && subskill is not null)
            throw new ArgumentException("Subskill requires a Skill — a skill-less container cannot have a subskill.", nameof(subskill));
        if (skill is not null && !CurriculumSubskillConstants.IsValidForSkill(skill, subskill))
            throw new ArgumentException($"Subskill '{subskill}' does not belong to skill '{skill}'.", nameof(subskill));
        if (difficultyBand is < 1 or > 5)
            throw new ArgumentOutOfRangeException(nameof(difficultyBand), "DifficultyBand must be between 1 and 5.");

        Title = title.Trim();
        Description = description.Trim();
        CefrLevel = cefrLevel.ToUpperInvariant();
        Skill = skill?.Trim().ToLowerInvariant();
        Subskill = subskill?.Trim().ToLowerInvariant();
        DifficultyBand = difficultyBand;
        DescriptionForAi = descriptionForAi?.Trim();

        if (ReviewStatus == AdminReviewStatus.Rejected)
        {
            ReviewStatus = AdminReviewStatus.PendingReview;
            RejectionReason = null;
        }

        UpdatedAtUtc = DateTime.UtcNow;
    }

    /// <summary>Sets or clears this node's container. Own mutator, deliberately not folded into
    /// <see cref="UpdateCore"/> — reparenting is a graph-placement action reviewable independently
    /// of core content edits (mirrors the existing prerequisite add/remove endpoints, which are also
    /// their own thing, not part of <see cref="UpdateCore"/>). Not gated on <see cref="ReviewStatus"/>
    /// for the same reason <see cref="UpdateTags"/> isn't: placement is supplementary structure, not
    /// re-reviewable core content. Not self-referencing; deeper-cycle prevention (a node cannot
    /// become its own ancestor) is a service-layer concern, since it requires walking the rest of
    /// the graph, which this entity has no access to — mirrors prerequisite-edge cycle detection.</summary>
    public void AssignParent(Guid? parentNodeId)
    {
        if (parentNodeId == Id)
            throw new ArgumentException("A skill-graph node cannot be its own parent.", nameof(parentNodeId));

        ParentNodeId = parentNodeId;
        UpdatedAtUtc = DateTime.UtcNow;
    }

    public void Approve(Guid? reviewedByUserId)
    {
        ReviewStatus = AdminReviewStatus.Approved;
        ReviewedByUserId = reviewedByUserId;
        ApprovedAtUtc = DateTimeOffset.UtcNow;
        RejectedAtUtc = null;
        RejectionReason = null;
        UpdatedAtUtc = DateTime.UtcNow;
    }

    public void Reject(string reason, Guid? reviewedByUserId)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException("Reason is required to reject a skill-graph node.", nameof(reason));

        ReviewStatus = AdminReviewStatus.Rejected;
        ReviewedByUserId = reviewedByUserId;
        RejectedAtUtc = DateTimeOffset.UtcNow;
        RejectionReason = reason.Trim();
        UpdatedAtUtc = DateTime.UtcNow;
    }

    public void Deactivate() => IsActive = false;
    public void Activate() => IsActive = true;

    /// <summary>Sets/clears the admin "manually reviewed" flag. Deliberately not gated on
    /// <see cref="ReviewStatus"/> — it's independent tracking, not part of the approve/reject
    /// workflow.</summary>
    public void SetManuallyReviewed(bool value)
    {
        ManuallyReviewed = value;
        UpdatedAtUtc = DateTime.UtcNow;
    }
}
