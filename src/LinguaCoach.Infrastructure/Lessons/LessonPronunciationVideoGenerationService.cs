using System.Net;
using System.Text.Json;
using LinguaCoach.Application.Ai;
using LinguaCoach.Application.Lessons;
using LinguaCoach.Application.Media;
using LinguaCoach.Domain.Entities;
using LinguaCoach.Infrastructure.Ai;
using LinguaCoach.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace LinguaCoach.Infrastructure.Lessons;

/// <summary>
/// See <see cref="ILessonPronunciationVideoGenerationService"/>'s doc comment for scope. Reuses
/// <see cref="IGeneratedMediaAssetService"/> (the same feature-agnostic generate-and-persist path
/// every other media type goes through, cost logging included) rather than calling
/// <c>IVideoGenerationService</c> directly — this way a pronunciation video is a first-class Media
/// Library asset like any other, not a second, parallel storage mechanism.
/// </summary>
public sealed class LessonPronunciationVideoGenerationService : ILessonPronunciationVideoGenerationService
{
    private const string NarrationFeatureKey = "lesson_pronunciation_narration_script";

    private readonly LinguaCoachDbContext _db;
    private readonly IGeneratedMediaAssetService _mediaService;
    private readonly IAiContextBuilder _contextBuilder;
    private readonly AiExecutionService _aiExecution;
    private readonly ILogger<LessonPronunciationVideoGenerationService> _logger;

    public LessonPronunciationVideoGenerationService(
        LinguaCoachDbContext db,
        IGeneratedMediaAssetService mediaService,
        IAiContextBuilder contextBuilder,
        AiExecutionService aiExecution,
        ILogger<LessonPronunciationVideoGenerationService> logger)
    {
        _db = db;
        _mediaService = mediaService;
        _contextBuilder = contextBuilder;
        _aiExecution = aiExecution;
        _logger = logger;
    }

    public async Task<IReadOnlyList<PronunciationVideoGenerationOutcome>> ProcessPendingAsync(
        int maxVideos, CancellationToken ct = default)
    {
        var pending = await _db.LessonPronunciationVideos
            .Where(v => v.Status == Domain.Enums.PronunciationVideoStatus.Pending)
            .OrderBy(v => v.CreatedAt)
            .Take(maxVideos)
            .ToListAsync(ct);

        var outcomes = new List<PronunciationVideoGenerationOutcome>();
        foreach (var row in pending)
        {
            var outcome = await ProcessOneAsync(row, ct);
            outcomes.Add(outcome);
        }
        return outcomes;
    }

    private async Task<PronunciationVideoGenerationOutcome> ProcessOneAsync(LessonPronunciationVideo row, CancellationToken ct)
    {
        row.MarkGenerating();
        await _db.SaveChangesAsync(ct);

        var lesson = await _db.Lessons.FirstOrDefaultAsync(l => l.Id == row.LessonId, ct);
        if (lesson is null)
        {
            // The Lesson was deleted/archived out from under a still-Pending row — nothing to
            // generate for or embed into. Fail cleanly rather than throwing and stalling the batch.
            row.MarkFailed("The Lesson this sound belonged to no longer exists.");
            await _db.SaveChangesAsync(ct);
            return new PronunciationVideoGenerationOutcome(row.Id, row.LessonId, row.Ipa, false, row.FailureReason);
        }

        try
        {
            var narration = await BuildNarrationScriptAsync(row.Ipa, row.ExampleWord, ct);
            var prompt = BuildPrompt(row.Ipa, row.ExampleWord, narration);
            var asset = await _mediaService.GenerateAsync(
                new GenerateMediaRequest(
                    "Video", prompt,
                    Tags: [row.Ipa],
                    Content: $"Pronouncing {row.Ipa}, as in \"{row.ExampleWord}\"."),
                createdByUserId: null, ct);

            row.MarkGenerated(asset.Id);

            var marker = BuildMarker(row.Ipa);
            if (!lesson.Body.Contains(marker, StringComparison.Ordinal))
            {
                var embedHtml = BuildEmbedHtml(marker, asset.Url, row.Ipa, row.ExampleWord);
                lesson.AttachGeneratedMedia(embedHtml, marker);
            }

            await _db.SaveChangesAsync(ct);
            _logger.LogInformation(
                "Generated pronunciation video LessonPronunciationVideoId={Id} LessonId={LessonId} Ipa={Ipa}",
                row.Id, row.LessonId, row.Ipa);
            return new PronunciationVideoGenerationOutcome(row.Id, row.LessonId, row.Ipa, true, null);
        }
        catch (Exception ex)
        {
            // One bad generation (a timed-out Veo call, an unconfigured provider, a blocked
            // prompt) must never abort the rest of the batch — mark this row Failed and move on.
            _logger.LogWarning(ex, "Pronunciation video generation failed LessonPronunciationVideoId={Id} Ipa={Ipa}", row.Id, row.Ipa);
            row.MarkFailed(ex.Message);
            await _db.SaveChangesAsync(ct);
            return new PronunciationVideoGenerationOutcome(row.Id, row.LessonId, row.Ipa, false, row.FailureReason);
        }
    }

    /// <summary>Writes the short spoken script an animated teacher narrates in the video, via the
    /// same <see cref="AiExecutionService"/>/<see cref="IAiContextBuilder"/> pipeline every other
    /// AI feature in this app uses (mirrors <c>LessonPronunciationSoundService</c>'s call shape).
    /// Falls back to a deterministic template on any AI failure — a narration-script hiccup must
    /// never block the video itself, since Veo already proved it can handle this framing reliably
    /// without needing a perfectly-worded script.</summary>
    private async Task<string> BuildNarrationScriptAsync(string ipa, string exampleWord, CancellationToken ct)
    {
        try
        {
            var variables = new Dictionary<string, string> { ["ipa"] = ipa, ["exampleWord"] = exampleWord };
            var correlationId = Guid.NewGuid().ToString("N")[..16];
            var request = await _contextBuilder.BuildAsync(NarrationFeatureKey, variables, ct);
            var executed = await _aiExecution.ExecuteWithMetaAsync(NarrationFeatureKey, request, studentProfileId: null, correlationId, ct);
            var narration = ParseNarration(executed.ResponseJson);
            if (!string.IsNullOrWhiteSpace(narration)) return narration;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Narration script generation failed for Ipa={Ipa} — using fallback template.", ipa);
        }
        return $"Let's practice the {ipa} sound, like in the word \"{exampleWord}\".";
    }

    private static string? ParseNarration(string rawResponse)
    {
        var cleaned = rawResponse.Trim();
        if (cleaned.StartsWith("```"))
        {
            var firstNewline = cleaned.IndexOf('\n');
            var lastFence = cleaned.LastIndexOf("```");
            if (firstNewline > 0 && lastFence > firstNewline)
                cleaned = cleaned[(firstNewline + 1)..lastFence].Trim();
        }
        using var doc = JsonDocument.Parse(cleaned);
        return doc.RootElement.TryGetProperty("narration", out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString()?.Trim()
            : null;
    }

    /// <summary>Direct text-to-video prompt (per the approved plan's decision — not a
    /// keyframe-image-then-animate approach). Describes exactly what a 4-8s teaching clip should
    /// show; Veo only supports discrete durations (see <c>GeminiVideoGenerationService</c>'s own
    /// doc comment) so the exact length is the provider's call, not this prompt's.
    ///
    /// 2026-08-18 — animated teacher, narrated (per the approved decision — "Google generates
    /// everything: video and narration together"). An earlier version asked a photorealistic
    /// human to audibly "say the word" and tripped Veo's audio safety filter probabilistically;
    /// framing it as an animated teacher character naturally narrating a short lesson (not a
    /// realistic human's face producing isolated speech) generated reliably in live testing —
    /// see docs/architecture/2026-08-17-video-media-support.md's live-verification notes.</summary>
    private static string BuildPrompt(string ipa, string exampleWord, string narration)
    {
        var narrationForPrompt = narration.Replace("\"", "'");
        return $"A friendly animated cartoon English teacher character, standing in a bright " +
            $"classroom in front of a whiteboard, teaching the English pronunciation sound {ipa} " +
            $"(as in the word \"{exampleWord}\") to camera. The teacher speaks warmly and clearly " +
            $"with natural narration: \"{narrationForPrompt}\". The teacher smiles, gestures " +
            $"naturally while speaking, and the mouth moves in sync with the narration. Colorful " +
            $"2D animated style, warm lighting, classroom background with an alphabet poster. No " +
            $"on-screen text or captions.";
    }

    private static string BuildMarker(string ipa) =>
        $"<!-- lesson-pronunciation-video:{ipa} -->";

    private static string BuildEmbedHtml(string marker, string url, string ipa, string exampleWord)
    {
        var caption = WebUtility.HtmlEncode($"Pronouncing {ipa}, as in \"{exampleWord}\".");
        return $"{marker}\n<figure class=\"lesson-media\">\n<video controls src=\"{url}\"></video>\n<figcaption>{caption}</figcaption>\n</figure>";
    }
}
