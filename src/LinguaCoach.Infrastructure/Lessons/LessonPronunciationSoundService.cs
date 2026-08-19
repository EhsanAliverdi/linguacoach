using System.Text.Json;
using LinguaCoach.Application.Ai;
using LinguaCoach.Application.Lessons;
using LinguaCoach.Application.Media;
using LinguaCoach.Domain.Entities;
using LinguaCoach.Domain.Enums;
using LinguaCoach.Infrastructure.Ai;
using LinguaCoach.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace LinguaCoach.Infrastructure.Lessons;

/// <summary>
/// See <see cref="ILessonPronunciationSoundService"/>'s doc comment for scope. Extraction reuses
/// <see cref="LessonBodyParser"/>'s plain-text rendering (title/body only — no image inspection
/// needed, this is a text-classification task, not a visual one) and the same
/// <see cref="AiExecutionService"/>/<see cref="IAiContextBuilder"/> pipeline every other AI feature
/// in this app uses.
/// </summary>
public sealed class LessonPronunciationSoundService : ILessonPronunciationSoundService
{
    public const string FeatureKey = "lesson_pronunciation_target_sounds";
    private static readonly JsonSerializerOptions CamelCaseJsonOptions =
        new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly LinguaCoachDbContext _db;
    private readonly IAiContextBuilder _contextBuilder;
    private readonly AiExecutionService _aiExecution;
    private readonly IGeneratedMediaAssetService _generatedMediaAssetService;
    private readonly ILessonMediaService _lessonMediaService;
    private readonly ILogger<LessonPronunciationSoundService> _logger;

    public LessonPronunciationSoundService(
        LinguaCoachDbContext db,
        IAiContextBuilder contextBuilder,
        AiExecutionService aiExecution,
        IGeneratedMediaAssetService generatedMediaAssetService,
        ILessonMediaService lessonMediaService,
        ILogger<LessonPronunciationSoundService> logger)
    {
        _db = db;
        _contextBuilder = contextBuilder;
        _aiExecution = aiExecution;
        _generatedMediaAssetService = generatedMediaAssetService;
        _lessonMediaService = lessonMediaService;
        _logger = logger;
    }

    public async Task<IReadOnlyList<TargetSoundDto>> ProposeTargetSoundsAsync(Guid lessonId, CancellationToken ct = default)
    {
        var lesson = await _db.Lessons.AsNoTracking().FirstOrDefaultAsync(l => l.Id == lessonId, ct)
            ?? throw new LessonPronunciationSoundException("This Lesson no longer exists.");

        var blocks = await LessonBodyParser.ParseBodyAsync(lesson.Body, ct);
        var variables = new Dictionary<string, string>
        {
            ["title"] = lesson.Title,
            ["bodyText"] = LessonBodyParser.BuildBodyText(blocks),
            ["examples"] = JoinOrNone(ParseJsonArray(lesson.ExamplesJson)),
        };

        var correlationId = Guid.NewGuid().ToString("N")[..16];
        AiRequest request;
        try
        {
            request = await _contextBuilder.BuildAsync(FeatureKey, variables, ct);
        }
        catch (Exception ex) when (ex is AiConfigurationUnavailableException or TokenBudgetExceededException)
        {
            throw new LessonPronunciationSoundException($"Sound extraction is not available right now: {ex.Message}");
        }

        AiExecutionResult executed;
        try
        {
            executed = await _aiExecution.ExecuteWithMetaAsync(FeatureKey, request, studentProfileId: null, correlationId, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Pronunciation sound extraction call failed for Lesson {LessonId} CorrelationId={CorrelationId}", lessonId, correlationId);
            throw new LessonPronunciationSoundException($"The AI call failed: {ex.Message}");
        }

        return ParseResponse(executed.ResponseJson);
    }

    public async Task<IReadOnlyList<LessonPronunciationVideoDto>> SaveTargetSoundsAsync(
        Guid lessonId, IReadOnlyList<TargetSoundDto> sounds, CancellationToken ct = default)
    {
        var lesson = await _db.Lessons.FirstOrDefaultAsync(l => l.Id == lessonId, ct)
            ?? throw new LessonPronunciationSoundException("This Lesson no longer exists.");

        var duplicateIpa = sounds.GroupBy(s => s.Ipa, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (duplicateIpa is not null)
            throw new LessonPronunciationSoundException($"Duplicate sound '{duplicateIpa.Key}' — each sound must appear once.");

        lesson.SetTargetSounds(JsonSerializer.Serialize(sounds, CamelCaseJsonOptions));

        var existingRows = await _db.LessonPronunciationVideos
            .Where(v => v.LessonId == lessonId)
            .ToListAsync(ct);
        var existingByIpa = existingRows.ToDictionary(v => v.Ipa, StringComparer.OrdinalIgnoreCase);
        var soundIpas = sounds.Select(s => s.Ipa).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var sound in sounds)
        {
            if (!existingByIpa.ContainsKey(sound.Ipa))
            {
                _db.LessonPronunciationVideos.Add(new LessonPronunciationVideo(lessonId, sound.Ipa, sound.ExampleWord));
            }
        }

        // A sound removed from the list only has its row deleted while still Pending — see the
        // interface doc comment for why a Generating/Generated/Failed row is never silently
        // discarded by an edit here.
        foreach (var existing in existingRows)
        {
            if (!soundIpas.Contains(existing.Ipa) && existing.Status == PronunciationVideoStatus.Pending)
            {
                _db.LessonPronunciationVideos.Remove(existing);
            }
        }

        await _db.SaveChangesAsync(ct);
        return await ListForLessonAsync(lessonId, ct);
    }

    public async Task<IReadOnlyList<LessonPronunciationVideoDto>> ListForLessonAsync(Guid lessonId, CancellationToken ct = default)
    {
        var rows = await _db.LessonPronunciationVideos
            .AsNoTracking()
            .Where(v => v.LessonId == lessonId)
            .ToListAsync(ct);

        if (rows.Count == 0) return [];

        var assetIds = rows.Where(r => r.GeneratedMediaAssetId.HasValue).Select(r => r.GeneratedMediaAssetId!.Value).ToList();
        var assetUrlsById = assetIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await _db.GeneratedMediaAssets.AsNoTracking()
                .Where(a => assetIds.Contains(a.Id))
                .ToDictionaryAsync(a => a.Id, a => a.StorageKey, ct);

        return rows.Select(r => ToDto(r, assetUrlsById)).ToList();
    }

    public async Task<LessonPronunciationVideoDto> RetryAsync(Guid videoId, CancellationToken ct = default)
    {
        var row = await _db.LessonPronunciationVideos.FirstOrDefaultAsync(v => v.Id == videoId, ct)
            ?? throw new LessonPronunciationSoundException("This pronunciation video no longer exists.");

        row.Requeue();
        await _db.SaveChangesAsync(ct);
        return ToDto(row, new Dictionary<Guid, string>());
    }

    public async Task<LessonPronunciationVideoDto> DeleteVideoAsync(Guid videoId, CancellationToken ct = default)
    {
        var row = await _db.LessonPronunciationVideos.FirstOrDefaultAsync(v => v.Id == videoId, ct)
            ?? throw new LessonPronunciationSoundException("This pronunciation video no longer exists.");

        var oldAssetId = row.GeneratedMediaAssetId;
        row.ClearVideo();
        await _db.SaveChangesAsync(ct);

        // Best-effort — the row's own state (Pending, no linked asset) is already correct and
        // saved above regardless of whether the orphaned asset row/file cleans up. DeleteAsync
        // returning false (asset already gone) is not an error here.
        if (oldAssetId.HasValue)
        {
            try
            {
                await _generatedMediaAssetService.DeleteAsync(oldAssetId.Value, ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Failed to delete orphaned GeneratedMediaAsset {AssetId} after clearing pronunciation video {VideoId} — row itself was cleared successfully.",
                    oldAssetId.Value, videoId);
            }
        }

        return ToDto(row, new Dictionary<Guid, string>());
    }

    public async Task<LessonPronunciationVideoDto> UploadVideoAsync(
        Guid videoId, Stream fileStream, string contentType, CancellationToken ct = default)
    {
        var row = await _db.LessonPronunciationVideos.FirstOrDefaultAsync(v => v.Id == videoId, ct)
            ?? throw new LessonPronunciationSoundException("This pronunciation video no longer exists.");

        if (row.GeneratedMediaAssetId.HasValue)
        {
            // Already has a video — swap the file in place, same storage key/URL either way.
            _ = await _generatedMediaAssetService.ReplaceFileAsync(row.GeneratedMediaAssetId.Value, fileStream, contentType, ct)
                ?? throw new LessonPronunciationSoundException("The existing video asset no longer exists — refresh and try again.");
            if (row.Status != PronunciationVideoStatus.Generated) row.MarkGenerated(row.GeneratedMediaAssetId.Value);
        }
        else
        {
            // First video for this row — no AI generation involved, so no batch job to wait on.
            var uploadResult = await _lessonMediaService.UploadAsync(fileStream, contentType, uploadedByUserId: null, ct);
            var asset = await _generatedMediaAssetService.RegisterUploadedAssetAsync(
                new RegisterUploadedAssetRequest(
                    "Video", $"Pronunciation teaching video for {row.Ipa} (\"{row.ExampleWord}\").", uploadResult.StorageKey, contentType),
                createdByUserId: null, ct);
            row.MarkGenerated(asset.Id);
        }

        await _db.SaveChangesAsync(ct);

        // Re-resolve the storage key fresh from the DB (ToDto needs the key, not the DTO's own
        // "/api/lesson-media/{key}" URL) rather than threading either branch's result through the
        // asset-map indirection ListForLessonAsync uses for a whole page's worth of rows at once.
        var assetKey = await _db.GeneratedMediaAssets.AsNoTracking()
            .Where(a => a.Id == row.GeneratedMediaAssetId!.Value)
            .Select(a => a.StorageKey)
            .FirstAsync(ct);
        return ToDto(row, new Dictionary<Guid, string> { [row.GeneratedMediaAssetId!.Value] = assetKey });
    }

    public async Task<IReadOnlyList<LessonPronunciationVideoDto>> ListNeedingAttentionAsync(CancellationToken ct = default)
    {
        var rows = await _db.LessonPronunciationVideos
            .AsNoTracking()
            .Where(v => v.Status == PronunciationVideoStatus.Pending || v.Status == PronunciationVideoStatus.Failed)
            .OrderBy(v => v.CreatedAt)
            .ToListAsync(ct);

        if (rows.Count == 0) return [];

        var lessonIds = rows.Select(r => r.LessonId).Distinct().ToList();
        var titlesById = await _db.Lessons.AsNoTracking()
            .Where(l => lessonIds.Contains(l.Id))
            .ToDictionaryAsync(l => l.Id, l => l.Title, ct);

        return rows.Select(r => ToDto(r, new Dictionary<Guid, string>(), titlesById.GetValueOrDefault(r.LessonId))).ToList();
    }

    private static LessonPronunciationVideoDto ToDto(
        LessonPronunciationVideo row, IReadOnlyDictionary<Guid, string> assetStorageKeysById, string? lessonTitle = null) =>
        new(row.Id, row.LessonId, row.Ipa, row.ExampleWord, row.Status.ToString(),
            row.GeneratedMediaAssetId.HasValue && assetStorageKeysById.TryGetValue(row.GeneratedMediaAssetId.Value, out var key)
                ? $"/api/lesson-media/{key}" : null,
            row.FailureReason, row.UpdatedAtUtc, lessonTitle, row.GeneratedMediaAssetId);

    private static IReadOnlyList<TargetSoundDto> ParseResponse(string rawResponse)
    {
        var cleaned = CleanJson(rawResponse);
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(cleaned);
        }
        catch (JsonException ex)
        {
            throw new LessonPronunciationSoundException($"The AI response was not valid JSON: {ex.Message}");
        }

        using (doc)
        {
            if (!doc.RootElement.TryGetProperty("sounds", out var soundsEl) || soundsEl.ValueKind != JsonValueKind.Array)
                throw new LessonPronunciationSoundException("The AI response did not include a 'sounds' array.");

            var results = new List<TargetSoundDto>();
            foreach (var item in soundsEl.EnumerateArray())
            {
                var ipa = ReadString(item, "ipa");
                var exampleWord = ReadString(item, "exampleWord");
                if (string.IsNullOrWhiteSpace(ipa) || string.IsNullOrWhiteSpace(exampleWord)) continue; // skip a malformed entry rather than failing the whole extraction
                results.Add(new TargetSoundDto(ipa.Trim(), exampleWord.Trim()));
            }
            return results;
        }
    }

    private static string? ReadString(JsonElement obj, string property) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(property, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString()
            : null;

    private static string JoinOrNone(IReadOnlyList<string> items) =>
        items.Count > 0 ? string.Join("; ", items) : "(none)";

    private static List<string> ParseJsonArray(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<string>>(json) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private static string CleanJson(string raw)
    {
        var cleaned = raw.Trim();
        if (cleaned.StartsWith("```"))
        {
            var firstNewline = cleaned.IndexOf('\n');
            var lastFence = cleaned.LastIndexOf("```");
            if (firstNewline > 0 && lastFence > firstNewline)
                cleaned = cleaned[(firstNewline + 1)..lastFence].Trim();
        }
        // See LessonAiReviewService.CleanJson's identical fix — Gemini occasionally writes a
        // JS-style \' inside a string value, not a legal JSON escape.
        cleaned = cleaned.Replace("\\'", "'");
        return cleaned;
    }
}
