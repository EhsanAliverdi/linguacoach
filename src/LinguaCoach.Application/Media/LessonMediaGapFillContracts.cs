namespace LinguaCoach.Application.Media;

/// <summary>
/// One book-topic media gap to close on an existing, already-approved Lesson — e.g. AEF Starter
/// File 1's "Countries" vocabulary needs an illustrative flags image, "Numbers 0–10" needs a
/// number-card image. <see cref="SourceText"/> is always an original prompt/script written for
/// this app — never the book's own text or images — see
/// docs/reviews/2026-08-05-aef-starter-media-gap-audit-plan.md for why.
/// </summary>
public sealed record LessonMediaGapItem(
    string SkillGraphNodeKey,
    string MediaType, // "Image" or "Audio"
    string SourceText,
    IReadOnlyList<string>? Tags = null,
    /// <summary>Image items only. The ordered, deterministically-authored list of what the image
    /// depicts (e.g. the exact vocabulary items, in the order asked for) — shown as a caption
    /// under the embedded image in the Lesson. Image generation models cannot reliably render
    /// accurate embedded numbering/counts/order (2026-08-05 finding — see the AEF Starter media
    /// review), so correctness of "what's shown, in what order" must come from this authored list,
    /// never from text baked into the generated image itself.</summary>
    IReadOnlyList<string>? CaptionItems = null,
    /// <summary>Optional part label (e.g. "1", "2") distinguishing multiple images attached to
    /// the same Lesson/media type — e.g. "Numbers 0-10" split into two 5-6-item flashcard images
    /// instead of one unreliable 11-item grid (2026-08-05 finding: image-gen accuracy degrades
    /// past ~5-6 items per image, even on capable models — see the AEF Starter media review).
    /// Null means "the only image of this type for this Lesson", matching the original
    /// single-image-per-node behavior exactly (no marker change for existing single-part items).</summary>
    string? Part = null);

public sealed record LessonMediaGapFillOptions(
    decimal CostCeilingUsd,
    Guid? CreatedByUserId = null);

public sealed record LessonMediaGapFillItemResult(
    string SkillGraphNodeKey,
    string MediaType,
    bool Attached,
    string? SkipReason,
    decimal? CostUsd);

public sealed record LessonMediaGapFillRunResult(
    IReadOnlyList<LessonMediaGapFillItemResult> Items,
    decimal TotalCostUsd,
    bool StoppedForCostCeiling);

public interface ILessonMediaGapFillService
{
    /// <summary>Processes gap items in order, skipping any Lesson that already carries this
    /// item's marker (idempotent — safe to re-run as part of seeding) and any
    /// SkillGraphNode/Lesson pair that can't be resolved. Stops (without throwing) the moment the
    /// next item's generation would push total spend for this run past
    /// <see cref="LessonMediaGapFillOptions.CostCeilingUsd"/> — never partially charges past the
    /// ceiling.</summary>
    Task<LessonMediaGapFillRunResult> FillAsync(
        IReadOnlyList<LessonMediaGapItem> items,
        LessonMediaGapFillOptions options,
        CancellationToken ct = default);
}
