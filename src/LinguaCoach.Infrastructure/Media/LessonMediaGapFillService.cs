using System.Net;
using LinguaCoach.Application.Ai;
using LinguaCoach.Application.Media;
using LinguaCoach.Domain.Entities;
using LinguaCoach.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace LinguaCoach.Infrastructure.Media;

/// <summary>
/// Closes a book-driven content/media gap on already-approved Lessons — e.g. AEF Starter File 1's
/// "Countries" vocabulary Lesson has no flags image, its listening dialogues have no audio. Reuses
/// <see cref="IGeneratedMediaAssetService"/> (the same generator the admin Media Library UI calls)
/// rather than a parallel image/TTS call path, so every Lesson-embedded asset also shows up in the
/// Media Library and carries the same cost-logged <c>AiUsageLog</c> row.
///
/// Idempotent by design (safe inside a re-run seeding pipeline): each gap item's marker HTML
/// comment is checked against the target Lesson's current <c>Body</c> before generating anything,
/// so a second run against the same gap list generates nothing and spends nothing.
/// </summary>
public sealed class LessonMediaGapFillService : ILessonMediaGapFillService
{
    private const string ImageFeatureKey = "media.image-generation";
    private const string ImageCategoryKey = "image.media-generation";
    private const string AudioFeatureKey = "media.audio-generation";
    private const string AudioCategoryKey = "tts.media-generation";

    private readonly LinguaCoachDbContext _db;
    private readonly IGeneratedMediaAssetService _mediaService;
    private readonly IAiProviderResolver _providerResolver;
    private readonly IAiPricingResolver _pricingResolver;
    private readonly ILogger<LessonMediaGapFillService> _logger;

    public LessonMediaGapFillService(
        LinguaCoachDbContext db,
        IGeneratedMediaAssetService mediaService,
        IAiProviderResolver providerResolver,
        IAiPricingResolver pricingResolver,
        ILogger<LessonMediaGapFillService> logger)
    {
        _db = db;
        _mediaService = mediaService;
        _providerResolver = providerResolver;
        _pricingResolver = pricingResolver;
        _logger = logger;
    }

    public async Task<LessonMediaGapFillRunResult> FillAsync(
        IReadOnlyList<LessonMediaGapItem> items,
        LessonMediaGapFillOptions options,
        CancellationToken ct = default)
    {
        var results = new List<LessonMediaGapFillItemResult>();
        var totalCost = 0m;
        var stoppedForCeiling = false;

        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();

            var node = await _db.SkillGraphNodes
                .FirstOrDefaultAsync(n => n.Key == item.SkillGraphNodeKey, ct);
            var lesson = node is null
                ? null
                : await _db.Lessons.FirstOrDefaultAsync(l => l.SkillGraphNodeId == node.Id, ct);

            if (lesson is null)
            {
                results.Add(new LessonMediaGapFillItemResult(
                    item.SkillGraphNodeKey, item.MediaType, Attached: false,
                    SkipReason: "No Lesson linked to this SkillGraphNode key.", CostUsd: null));
                continue;
            }

            var marker = BuildMarker(item);
            if (lesson.Body.Contains(marker, StringComparison.Ordinal))
            {
                results.Add(new LessonMediaGapFillItemResult(
                    item.SkillGraphNodeKey, item.MediaType, Attached: false,
                    SkipReason: "Already attached.", CostUsd: null));
                continue;
            }

            if (!Enum.TryParse<Domain.Enums.GeneratedMediaType>(item.MediaType, ignoreCase: true, out var mediaType))
            {
                results.Add(new LessonMediaGapFillItemResult(
                    item.SkillGraphNodeKey, item.MediaType, Attached: false,
                    SkipReason: $"Unsupported media type '{item.MediaType}'.", CostUsd: null));
                continue;
            }

            var estimatedCost = await EstimateCostAsync(mediaType, item.SourceText, ct);
            if (totalCost + estimatedCost > options.CostCeilingUsd)
            {
                stoppedForCeiling = true;
                results.Add(new LessonMediaGapFillItemResult(
                    item.SkillGraphNodeKey, item.MediaType, Attached: false,
                    SkipReason: "Stopped before generating: would exceed the run's cost ceiling.",
                    CostUsd: null));
                break;
            }

            try
            {
                var asset = await _mediaService.GenerateAsync(
                    new GenerateMediaRequest(item.MediaType, item.SourceText, item.Tags,
                        Content: BuildContentDescription(item)),
                    options.CreatedByUserId, ct);

                var mediaHtml = BuildEmbedHtml(mediaType, asset.Url, marker, item);
                lesson.AttachGeneratedMedia(mediaHtml, marker);
                await _mediaService.MarkAttachedAsync(asset.Id, ct);
                await _db.SaveChangesAsync(ct);

                var actualCost = await LatestUsageCostAsync(
                    mediaType == Domain.Enums.GeneratedMediaType.Audio ? AudioFeatureKey : ImageFeatureKey, ct);
                totalCost += actualCost ?? estimatedCost;

                results.Add(new LessonMediaGapFillItemResult(
                    item.SkillGraphNodeKey, item.MediaType, Attached: true,
                    SkipReason: null, CostUsd: actualCost ?? estimatedCost));
            }
            catch (GeneratedMediaGenerationException ex)
            {
                _logger.LogWarning(ex,
                    "Media generation failed for {NodeKey} ({MediaType}): {Message}",
                    item.SkillGraphNodeKey, item.MediaType, ex.Message);
                results.Add(new LessonMediaGapFillItemResult(
                    item.SkillGraphNodeKey, item.MediaType, Attached: false,
                    SkipReason: $"Generation failed: {ex.Message}", CostUsd: null));
            }
        }

        return new LessonMediaGapFillRunResult(results, totalCost, stoppedForCeiling);
    }

    private async Task<decimal> EstimateCostAsync(
        Domain.Enums.GeneratedMediaType mediaType, string sourceText, CancellationToken ct)
    {
        try
        {
            if (mediaType == Domain.Enums.GeneratedMediaType.Audio)
            {
                var selection = _providerResolver.ResolveTts(AudioFeatureKey, AudioCategoryKey);
                var pricing = await _pricingResolver.ResolveAsync(selection.ProviderName, selection.ModelName ?? "unknown", ct);
                return pricing?.InputPer1KCharacters is decimal perKChars
                    ? (sourceText.Length / 1000m) * perKChars
                    : 0m;
            }
            else
            {
                var selection = _providerResolver.ResolveImage(ImageFeatureKey, ImageCategoryKey);
                var pricing = await _pricingResolver.ResolveAsync(selection.ProviderName, selection.ModelName ?? "unknown", ct);
                return pricing?.PerImage ?? 0m;
            }
        }
        catch (AiConfigurationUnavailableException)
        {
            // No provider configured — GenerateAsync will throw its own clear error; treat as
            // zero estimated cost so the ceiling check doesn't block on an unrelated config gap.
            return 0m;
        }
    }

    private async Task<decimal?> LatestUsageCostAsync(string featureKey, CancellationToken ct)
    {
        var latest = await _db.AiUsageLogs
            .Where(u => u.FeatureKey == featureKey)
            .OrderByDescending(u => u.CreatedAt)
            .FirstOrDefaultAsync(ct);
        return latest?.CostUsd;
    }

    // v2 (2026-08-05): image prompts no longer ask the model to render embedded numbering/order —
    // AI image generation cannot reliably count or sequence labels (the miscounted/misordered
    // "1-10" clothing grid finding). Every image now carries a deterministically-authored caption
    // instead, and every audio embed shows its full transcript. The "v2" marker suffix is
    // deliberate: it's a different, incompatible embed shape from the original v1 run, so a v1
    // Lesson is treated as not-yet-attached and gets the corrected embed rather than being
    // skipped as "already attached".
    private static string BuildMarker(LessonMediaGapItem item)
    {
        var partSuffix = string.IsNullOrWhiteSpace(item.Part) ? "" : $":part{item.Part}";
        return $"<!-- lesson-media-gap:{item.SkillGraphNodeKey}:{item.MediaType.ToLowerInvariant()}:v2{partSuffix} -->";
    }

    private static string BuildEmbedHtml(
        Domain.Enums.GeneratedMediaType mediaType, string url, string marker, LessonMediaGapItem item)
    {
        if (mediaType == Domain.Enums.GeneratedMediaType.Audio)
        {
            // 2026-08-06: framing line + collapsible transcript (see AudioTranscriptFolder) built
            // directly here rather than relying on a post-hoc pass, so a fresh gap-fill run never
            // produces the un-framed shape in the first place.
            var transcript = Escape(item.SourceText);
            return $"{marker}\n<p><strong>🎧 Listen:</strong> play the audio, then check the transcript below if you need it.</p>\n<figure class=\"lesson-media\">\n<audio controls src=\"{url}\"></audio>\n<figcaption><details><summary>Show transcript</summary>{transcript}</details></figcaption>\n</figure>";
        }

        var captionHtml = item.CaptionItems is { Count: > 0 }
            ? "<ol>" + string.Concat(item.CaptionItems.Select(c => $"<li>{Escape(c)}</li>")) + "</ol>"
            : null;
        var figcaption = captionHtml is not null ? $"\n<figcaption>{captionHtml}</figcaption>" : "";
        return $"{marker}\n<figure class=\"lesson-media\">\n<img src=\"{url}\" alt=\"\" />{figcaption}\n</figure>";
    }

    private static string Escape(string text) => WebUtility.HtmlEncode(text);

    /// <summary>The <see cref="GeneratedMediaAsset.Content"/> value to persist — the
    /// admin-reviewable "what does this actually show/say" field, independent of the generation
    /// prompt (2026-08-05 finding: an AI image can't be trusted to render this correctly itself).
    /// Audio: the full transcript (identical to SourceText for these items, but kept as its own
    /// call so a future item whose SourceText is a *TTS instruction* rather than the literal
    /// transcript still gets a correct Content value). Image: the ordered caption list, or null if
    /// the gap item didn't supply one (nothing to show beyond the raw prompt in that case).</summary>
    private static string? BuildContentDescription(LessonMediaGapItem item) =>
        item.MediaType.Equals("Audio", StringComparison.OrdinalIgnoreCase)
            ? item.SourceText
            : item.CaptionItems is { Count: > 0 } ? string.Join("; ", item.CaptionItems) : null;
}
