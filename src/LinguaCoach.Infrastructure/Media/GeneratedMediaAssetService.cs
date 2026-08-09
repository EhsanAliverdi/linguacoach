using System.Text.Json;
using LinguaCoach.Application.Ai;
using LinguaCoach.Application.Media;
using LinguaCoach.Application.Speaking;
using LinguaCoach.Application.Storage;
using LinguaCoach.Domain.Entities;
using LinguaCoach.Domain.Enums;
using LinguaCoach.Infrastructure.Images;
using LinguaCoach.Infrastructure.Speaking;
using LinguaCoach.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace LinguaCoach.Infrastructure.Media;

/// <summary>
/// Generates AI image/audio content and persists it as a reusable <see cref="GeneratedMediaAsset"/>
/// — see the interface doc comment for why this is deliberately feature-agnostic. Reuses the same
/// building blocks as the rest of the AI pipeline: <see cref="TtsProviderResolver"/> for audio
/// (identical to <c>ListeningAudioService</c>'s save+usage-log pattern) and the new
/// <see cref="ImageProviderResolver"/> for images.
/// </summary>
public sealed class GeneratedMediaAssetService : IGeneratedMediaAssetService
{
    private const string StorageCategory = "generated-media";
    private const string AudioFeatureKey = "media.audio-generation";
    private const string AudioCategoryKey = "tts.media-generation";
    private const string ImageFeatureKey = "media.image-generation";
    private const string ImageCategoryKey = "image.media-generation";

    private readonly TtsProviderResolver _ttsResolver;
    private readonly ImageProviderResolver _imageResolver;
    private readonly IFileStorageService _storage;
    private readonly LinguaCoachDbContext _db;
    private readonly IAiPricingResolver _pricingResolver;
    private readonly ILogger<GeneratedMediaAssetService> _logger;

    public GeneratedMediaAssetService(
        TtsProviderResolver ttsResolver,
        ImageProviderResolver imageResolver,
        IFileStorageService storage,
        LinguaCoachDbContext db,
        IAiPricingResolver pricingResolver,
        ILogger<GeneratedMediaAssetService> logger)
    {
        _ttsResolver = ttsResolver;
        _imageResolver = imageResolver;
        _storage = storage;
        _db = db;
        _pricingResolver = pricingResolver;
        _logger = logger;
    }

    public async Task<GeneratedMediaAssetDto> GenerateAsync(
        GenerateMediaRequest request, Guid? createdByUserId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.SourceText))
            throw new GeneratedMediaGenerationException("Source text is required.");

        if (!Enum.TryParse<GeneratedMediaType>(request.MediaType, ignoreCase: true, out var mediaType)
            || mediaType == GeneratedMediaType.Video)
        {
            throw new GeneratedMediaGenerationException(
                $"Unsupported media type '{request.MediaType}'. Allowed: Image, Audio.");
        }

        var ownerId = createdByUserId?.ToString("N") ?? "system";

        GeneratedMediaAsset asset = mediaType == GeneratedMediaType.Audio
            ? await GenerateAudioAsync(request, ownerId, createdByUserId, ct)
            : await GenerateImageAsync(request, ownerId, createdByUserId, ct);

        _db.GeneratedMediaAssets.Add(asset);
        await _db.SaveChangesAsync(ct);

        return ToDto(asset);
    }

    private async Task<GeneratedMediaAsset> GenerateAudioAsync(
        GenerateMediaRequest request, string ownerId, Guid? createdByUserId, CancellationToken ct)
    {
        var generated = await GenerateAudioBytesAsync(request.SourceText, request.Voice, request.TargetLanguageCode, ct);
        var extension = AudioContentTypeToExtension(generated.ContentType);
        var storageKey = _storage.GenerateKey(ownerId, StorageCategory, extension);
        await using (var ms = new MemoryStream(generated.Bytes))
        {
            await _storage.SaveAsync(storageKey, ms, generated.ContentType, ct);
        }

        return new GeneratedMediaAsset(
            GeneratedMediaType.Audio, request.SourceText, storageKey, generated.ContentType,
            generated.Provider, generated.Model, generated.Voice, generated.DurationMs,
            ToTagsJson(request.Tags), createdByUserId,
            content: request.Content ?? request.SourceText); // audio's SourceText IS the transcript
    }

    private async Task<GeneratedMediaAsset> GenerateImageAsync(
        GenerateMediaRequest request, string ownerId, Guid? createdByUserId, CancellationToken ct)
    {
        var generated = await GenerateImageBytesAsync(request.SourceText, ct);
        var extension = ImageContentTypeToExtension(generated.ContentType);
        var storageKey = _storage.GenerateKey(ownerId, StorageCategory, extension);
        await using (var ms = new MemoryStream(generated.Bytes))
        {
            await _storage.SaveAsync(storageKey, ms, generated.ContentType, ct);
        }

        return new GeneratedMediaAsset(
            GeneratedMediaType.Image, request.SourceText, storageKey, generated.ContentType,
            generated.Provider, generated.Model, voice: null, durationMs: null,
            ToTagsJson(request.Tags), createdByUserId, content: request.Content);
    }

    /// <summary>Shared by <see cref="GenerateAudioAsync"/> (new asset) and
    /// <see cref="RegenerateAsync"/> (overwrite an existing asset's file) — the actual provider
    /// call and cost logging happen exactly once regardless of caller.</summary>
    private async Task<(byte[] Bytes, string ContentType, string Provider, string? Model, string? Voice, long? DurationMs)>
        GenerateAudioBytesAsync(string sourceText, string? voiceOverride, string? targetLanguageCode, CancellationToken ct)
    {
        ITextToSpeechService tts;
        TextToSpeechOptions options;
        try
        {
            (tts, options) = _ttsResolver.Resolve(AudioFeatureKey, AudioCategoryKey, targetLanguageCode ?? "en");
        }
        catch (AiConfigurationUnavailableException ex)
        {
            throw new GeneratedMediaGenerationException(
                $"Audio generation is not configured. Ask an admin to set a provider under AI Config → Media Generation. ({ex.Message})");
        }

        if (!string.IsNullOrWhiteSpace(voiceOverride))
            options = options with { Voice = voiceOverride };

        var started = DateTime.UtcNow;
        var result = await tts.GenerateSpeechAsync(sourceText, options, ct);
        var durationMs = (long)(DateTime.UtcNow - started).TotalMilliseconds;

        await LogUsageAsync(AudioFeatureKey, options.Model ?? result.Voice, result.Provider, result.Success,
            result.FailureReason, characterCount: sourceText.Length, imageCount: 0, durationMs, ct);

        if (!result.Success || result.AudioBytes is null || result.AudioBytes.Length == 0)
        {
            throw new GeneratedMediaGenerationException(
                result.FailureReason ?? "Audio generation failed for an unknown reason.");
        }

        return (result.AudioBytes, result.AudioContentType, result.Provider, options.Model, result.Voice, result.DurationMs);
    }

    /// <summary>Shared by <see cref="GenerateImageAsync"/> (new asset) and
    /// <see cref="RegenerateAsync"/> (overwrite an existing asset's file) — the actual provider
    /// call and cost logging happen exactly once regardless of caller.</summary>
    private async Task<(byte[] Bytes, string ContentType, string Provider, string? Model)>
        GenerateImageBytesAsync(string sourceText, CancellationToken ct)
    {
        IImageGenerationService imageService;
        ImageGenerationOptions options;
        try
        {
            (imageService, options) = _imageResolver.Resolve(ImageFeatureKey, ImageCategoryKey);
        }
        catch (AiConfigurationUnavailableException ex)
        {
            throw new GeneratedMediaGenerationException(
                $"Image generation is not configured. Ask an admin to set a provider under AI Config → Media Generation. ({ex.Message})");
        }

        var started = DateTime.UtcNow;
        var result = await imageService.GenerateImageAsync(sourceText, options, ct);
        var durationMs = (long)(DateTime.UtcNow - started).TotalMilliseconds;

        await LogUsageAsync(ImageFeatureKey, options.Model ?? "unknown", result.Provider, result.Success,
            result.FailureReason, characterCount: 0, imageCount: 1, durationMs, ct);

        if (!result.Success || result.ImageBytes is null || result.ImageBytes.Length == 0)
        {
            throw new GeneratedMediaGenerationException(
                result.FailureReason ?? "Image generation failed for an unknown reason.");
        }

        return (result.ImageBytes, result.ImageContentType, result.Provider, options.Model);
    }

    public async Task<GeneratedMediaAssetDto?> MarkAttachedAsync(Guid id, CancellationToken ct = default)
    {
        var asset = await _db.GeneratedMediaAssets.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (asset is null) return null;

        asset.MarkAttached();
        await _db.SaveChangesAsync(ct);
        return ToDto(asset);
    }

    public async Task<GeneratedMediaAssetDto?> UpdateMetadataAsync(
        Guid id, UpdateMediaAssetRequest request, CancellationToken ct = default)
    {
        var asset = await _db.GeneratedMediaAssets.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (asset is null) return null;

        asset.UpdateMetadata(request.SourceText, ToTagsJson(request.Tags), request.Content);
        await _db.SaveChangesAsync(ct);
        return ToDto(asset);
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var asset = await _db.GeneratedMediaAssets.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (asset is null) return false;

        _db.GeneratedMediaAssets.Remove(asset);
        await _db.SaveChangesAsync(ct);

        try
        {
            await _storage.DeleteAsync(asset.StorageKey, ct);
        }
        catch (Exception ex)
        {
            // The DB row is the source of truth for the library listing — an orphaned storage
            // file is a harmless leak, not a correctness issue, so deletion must not roll back.
            _logger.LogWarning(ex, "Failed to delete storage object {StorageKey} for asset {AssetId}", asset.StorageKey, id);
        }

        return true;
    }

    public async Task<IReadOnlyList<MediaUsageDto>> GetUsagesAsync(Guid id, CancellationToken ct = default)
    {
        var asset = await _db.GeneratedMediaAssets.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct);
        if (asset is null) return [];

        // Matched by storage key substring — the exact value every embed's <img>/<audio> src
        // references (via /api/lesson-media/{storageKey}), so a match here is never a false
        // positive. No join table to keep in sync; this stays correct even for Lessons whose
        // media was attached outside LessonMediaGapFillService (e.g. the rich-text editor).
        var lessons = await _db.Lessons.AsNoTracking()
            .Where(l => l.Body.Contains(asset.StorageKey))
            .Select(l => new MediaUsageDto(l.Id, l.Title))
            .ToListAsync(ct);

        return lessons;
    }

    public async Task<GeneratedMediaAssetDto?> ReplaceFileAsync(
        Guid id, Stream fileStream, string contentType, CancellationToken ct = default)
    {
        var asset = await _db.GeneratedMediaAssets.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (asset is null) return null;

        var expectedPrefix = asset.MediaType == GeneratedMediaType.Audio ? "audio/" : "image/";
        if (!contentType.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new GeneratedMediaGenerationException(
                $"Cannot replace a {asset.MediaType} asset with a '{contentType}' file.");
        }

        // Same key as before — every Lesson <img>/<audio> embedding this asset keeps working with
        // no Lesson-side change (see ReplaceFile's doc comment).
        await _storage.SaveAsync(asset.StorageKey, fileStream, contentType, ct);

        asset.ReplaceFile(contentType);
        await _db.SaveChangesAsync(ct);
        return ToDto(asset);
    }

    public async Task<GeneratedMediaAssetDto?> RegenerateAsync(
        Guid id, string newSourceText, IReadOnlyList<string>? tags, string? content, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(newSourceText))
            throw new GeneratedMediaGenerationException("Source text is required.");

        var asset = await _db.GeneratedMediaAssets.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (asset is null) return null;

        // Generate first, save to storage second — a failed/thrown generation must never touch the
        // existing (still-good) file. If GenerateXBytesAsync throws, execution never reaches
        // asset.ReplaceFile below, so the old image stays exactly as it was.
        string newContentType;
        if (asset.MediaType == GeneratedMediaType.Audio)
        {
            var generated = await GenerateAudioBytesAsync(newSourceText, voiceOverride: null, targetLanguageCode: null, ct);
            await using var ms = new MemoryStream(generated.Bytes);
            await _storage.SaveAsync(asset.StorageKey, ms, generated.ContentType, ct);
            newContentType = generated.ContentType;
        }
        else
        {
            var generated = await GenerateImageBytesAsync(newSourceText, ct);
            await using var ms = new MemoryStream(generated.Bytes);
            await _storage.SaveAsync(asset.StorageKey, ms, generated.ContentType, ct);
            newContentType = generated.ContentType;
        }

        asset.ReplaceFile(newContentType);

        // Unsupplied tags/content keep the asset's existing values rather than being wiped —
        // regenerating with a tweaked prompt shouldn't silently blank out metadata the admin didn't
        // touch.
        var effectiveTagsJson = tags is { Count: > 0 } ? ToTagsJson(tags) : asset.TagsJson;
        var effectiveContent = content ?? asset.Content;
        asset.UpdateMetadata(newSourceText, effectiveTagsJson, effectiveContent);

        await _db.SaveChangesAsync(ct);
        return ToDto(asset);
    }

    public async Task<GeneratedMediaAssetDto?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        var asset = await _db.GeneratedMediaAssets.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct);
        return asset is null ? null : ToDto(asset);
    }

    private const string LessonMediaUrlPrefix = "/api/lesson-media/";

    public async Task<GeneratedMediaAssetDto?> GetByUrlAsync(string url, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;

        // Strip a leading origin (e.g. "http://localhost:8080/api/lesson-media/…") down to the
        // path, then the "/api/lesson-media/" prefix, leaving the bare storage key ToDto built the
        // URL from — the only thing worth matching on, since it's the one stable identity across
        // replace/regenerate.
        var path = Uri.TryCreate(url, UriKind.Absolute, out var absolute) ? absolute.AbsolutePath : url;
        var index = path.IndexOf(LessonMediaUrlPrefix, StringComparison.Ordinal);
        if (index < 0) return null;
        var storageKey = path[(index + LessonMediaUrlPrefix.Length)..];

        var asset = await _db.GeneratedMediaAssets.AsNoTracking()
            .FirstOrDefaultAsync(a => a.StorageKey == storageKey, ct);
        return asset is null ? null : ToDto(asset);
    }

    public async Task<IReadOnlyList<GeneratedMediaAssetDto>> ListAsync(
        string? mediaType = null, CancellationToken ct = default)
    {
        var query = _db.GeneratedMediaAssets.AsNoTracking().OrderByDescending(a => a.CreatedAt).AsQueryable();

        if (!string.IsNullOrWhiteSpace(mediaType)
            && Enum.TryParse<GeneratedMediaType>(mediaType, ignoreCase: true, out var parsed))
        {
            query = query.Where(a => a.MediaType == parsed);
        }

        var assets = await query.ToListAsync(ct);
        return assets.Select(ToDto).ToList();
    }

    private async Task LogUsageAsync(
        string featureKey, string model, string provider, bool wasSuccessful, string? failureReason,
        int characterCount, int imageCount, long durationMs, CancellationToken ct)
    {
        try
        {
            var pricing = await _pricingResolver.ResolveAsync(provider, model, ct);
            var costUsd = characterCount > 0 && pricing?.InputPer1KCharacters is decimal perKChars
                ? (characterCount / 1000m) * perKChars
                : imageCount > 0 && pricing?.PerImage is decimal perImage
                    ? imageCount * perImage
                    : 0m;

            _db.AiUsageLogs.Add(new AiUsageLog(
                studentProfileId: null, featureKey, provider, model,
                isFallback: false, wasSuccessful, failureReason,
                inputTokens: 0, outputTokens: 0, costUsd, durationMs, correlationId: null));

            await _db.SaveChangesAsync(ct);
        }
        catch (Exception ex)
        {
            // Usage logging must never block generation from succeeding.
            _logger.LogWarning(ex, "Failed to write usage log for {FeatureKey}", featureKey);
        }
    }

    private static string ToTagsJson(IReadOnlyList<string>? tags) =>
        tags is { Count: > 0 } ? JsonSerializer.Serialize(tags) : "[]";

    private static IReadOnlyList<string> ParseTagsJson(string json)
    {
        try
        {
            var parsed = JsonSerializer.Deserialize<List<string>>(json);
            return parsed ?? [];
        }
        catch
        {
            return [];
        }
    }

    private static GeneratedMediaAssetDto ToDto(GeneratedMediaAsset asset) => new(
        asset.Id, asset.MediaType.ToString(), asset.SourceText, ParseTagsJson(asset.TagsJson),
        $"/api/lesson-media/{asset.StorageKey}", asset.ContentType, asset.Provider, asset.Model,
        asset.Voice, asset.DurationMs, asset.Status.ToString(), asset.CreatedAt, asset.Content);

    private static string AudioContentTypeToExtension(string contentType) => contentType switch
    {
        "audio/mpeg" or "audio/mp3" => ".mp3",
        _ => ".wav",
    };

    private static string ImageContentTypeToExtension(string contentType) => contentType switch
    {
        "image/jpeg" => ".jpg",
        "image/webp" => ".webp",
        _ => ".png",
    };
}
