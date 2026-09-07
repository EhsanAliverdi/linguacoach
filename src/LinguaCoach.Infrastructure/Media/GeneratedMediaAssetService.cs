using System.Text.Json;
using LinguaCoach.Application.Ai;
using LinguaCoach.Application.Media;
using LinguaCoach.Application.Speaking;
using LinguaCoach.Application.Storage;
using LinguaCoach.Domain.Entities;
using LinguaCoach.Domain.Enums;
using LinguaCoach.Infrastructure.Images;
using LinguaCoach.Infrastructure.Lessons;
using LinguaCoach.Infrastructure.Speaking;
using LinguaCoach.Infrastructure.Videos;
using LinguaCoach.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace LinguaCoach.Infrastructure.Media;

/// <summary>
/// Generates AI image/audio/video content and persists it as a reusable
/// <see cref="GeneratedMediaAsset"/> — see the interface doc comment for why this is deliberately
/// feature-agnostic. Reuses the same building blocks as the rest of the AI pipeline:
/// <see cref="TtsProviderResolver"/> for audio (identical to <c>ListeningAudioService</c>'s
/// save+usage-log pattern), <see cref="ImageProviderResolver"/> for images, and
/// <see cref="VideoProviderResolver"/> for video (2026-08-17 — see that resolver's doc comment for
/// why video only ever resolves to Gemini/Veo, never a second real provider).
/// </summary>
public sealed class GeneratedMediaAssetService : IGeneratedMediaAssetService
{
    private const string StorageCategory = "generated-media";
    private const string ManualUploadProvider = "Manual Upload";
    private const string AudioFeatureKey = "media.audio-generation";
    private const string AudioCategoryKey = "tts.media-generation";
    // 2026-08-20 — prompt-based audio generation: SourceText is a free-form generation brief
    // (purpose/script/delivery instructions — e.g. pacing, pauses, tone) that the provider follows
    // as direction, rather than a literal transcript read aloud verbatim. Routed through its own
    // AI Config category so an admin can pick a different provider/model than plain read-aloud
    // generation without the two stepping on each other. See TextToSpeechOptions.PromptMode for
    // how each provider interprets the brief.
    private const string AudioPromptFeatureKey = "media.audio-generation-prompt";
    private const string AudioPromptCategoryKey = "tts.media-generation-prompt";
    private const string ImageFeatureKey = "media.image-generation";
    private const string ImageCategoryKey = "image.media-generation";
    private const string ImageEditFeatureKey = "media.image-editing";
    private const string VideoFeatureKey = "media.video-generation";
    private const string VideoCategoryKey = "video.media-generation";

    private readonly TtsProviderResolver _ttsResolver;
    private readonly ImageProviderResolver _imageResolver;
    private readonly VideoProviderResolver _videoResolver;
    private readonly IFileStorageService _storage;
    private readonly LinguaCoachDbContext _db;
    private readonly IAiPricingResolver _pricingResolver;
    private readonly ILogger<GeneratedMediaAssetService> _logger;

    public GeneratedMediaAssetService(
        TtsProviderResolver ttsResolver,
        ImageProviderResolver imageResolver,
        VideoProviderResolver videoResolver,
        IFileStorageService storage,
        LinguaCoachDbContext db,
        IAiPricingResolver pricingResolver,
        ILogger<GeneratedMediaAssetService> logger)
    {
        _ttsResolver = ttsResolver;
        _imageResolver = imageResolver;
        _videoResolver = videoResolver;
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

        if (!Enum.TryParse<GeneratedMediaType>(request.MediaType, ignoreCase: true, out var mediaType))
        {
            throw new GeneratedMediaGenerationException(
                $"Unsupported media type '{request.MediaType}'. Allowed: Image, Audio, Video.");
        }

        var ownerId = createdByUserId?.ToString("N") ?? "system";

        GeneratedMediaAsset asset = mediaType switch
        {
            GeneratedMediaType.Audio => await GenerateAudioAsync(request, ownerId, createdByUserId, ct),
            GeneratedMediaType.Video => await GenerateVideoAsync(request, ownerId, createdByUserId, ct),
            _ => await GenerateImageAsync(request, ownerId, createdByUserId, ct),
        };

        _db.GeneratedMediaAssets.Add(asset);
        await _db.SaveChangesAsync(ct);

        return ToDto(asset);
    }

    private async Task<GeneratedMediaAsset> GenerateAudioAsync(
        GenerateMediaRequest request, string ownerId, Guid? createdByUserId, CancellationToken ct)
    {
        var generated = await GenerateAudioBytesAsync(
            request.SourceText, request.Voice, request.TargetLanguageCode, request.PromptMode, ct);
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
            // Prompt mode's SourceText is a generation brief, not a transcript — Content still
            // needs to be authored separately (or left null) rather than defaulted to the brief.
            content: request.Content ?? (request.PromptMode ? null : request.SourceText),
            promptMode: request.PromptMode, description: request.Description);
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
            ToTagsJson(request.Tags), createdByUserId, content: request.Content,
            description: request.Description);
    }

    private async Task<GeneratedMediaAsset> GenerateVideoAsync(
        GenerateMediaRequest request, string ownerId, Guid? createdByUserId, CancellationToken ct)
    {
        var generated = await GenerateVideoBytesAsync(request.SourceText, ct);
        var extension = VideoContentTypeToExtension(generated.ContentType);
        var storageKey = _storage.GenerateKey(ownerId, StorageCategory, extension);
        await using (var ms = new MemoryStream(generated.Bytes))
        {
            await _storage.SaveAsync(storageKey, ms, generated.ContentType, ct);
        }

        return new GeneratedMediaAsset(
            GeneratedMediaType.Video, request.SourceText, storageKey, generated.ContentType,
            generated.Provider, generated.Model, voice: null, durationMs: generated.ClipDurationMs,
            ToTagsJson(request.Tags), createdByUserId, content: request.Content,
            description: request.Description);
    }

    /// <summary>Shared by <see cref="GenerateAudioAsync"/> (new asset) and
    /// <see cref="RegenerateAsync"/> (overwrite an existing asset's file) — the actual provider
    /// call and cost logging happen exactly once regardless of caller.</summary>
    private async Task<(byte[] Bytes, string ContentType, string Provider, string? Model, string? Voice, long? DurationMs)>
        GenerateAudioBytesAsync(
            string sourceText, string? voiceOverride, string? targetLanguageCode, bool promptMode, CancellationToken ct)
    {
        var featureKey = promptMode ? AudioPromptFeatureKey : AudioFeatureKey;
        var categoryKey = promptMode ? AudioPromptCategoryKey : AudioCategoryKey;

        ITextToSpeechService tts;
        TextToSpeechOptions options;
        try
        {
            (tts, options) = _ttsResolver.Resolve(featureKey, categoryKey, targetLanguageCode ?? "en");
        }
        catch (AiConfigurationUnavailableException ex)
        {
            throw new GeneratedMediaGenerationException(
                $"Audio generation is not configured. Ask an admin to set a provider under AI Config → Media Generation{(promptMode ? " (Prompt-based)" : "")}. ({ex.Message})");
        }

        if (!string.IsNullOrWhiteSpace(voiceOverride))
            options = options with { Voice = voiceOverride };
        if (promptMode)
            options = options with { PromptMode = true };

        var started = DateTime.UtcNow;
        var result = await tts.GenerateSpeechAsync(sourceText, options, ct);
        var durationMs = (long)(DateTime.UtcNow - started).TotalMilliseconds;

        await LogUsageAsync(featureKey, options.Model ?? result.Voice, result.Provider, result.Success,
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

    /// <summary>Shared by <see cref="GenerateVideoAsync"/> (new asset) and
    /// <see cref="RegenerateAsync"/> (overwrite an existing asset's file) — the actual provider
    /// call and cost logging happen exactly once regardless of caller. Blocks for however long
    /// <see cref="VideoProviderResolver"/>'s resolved service takes internally (Veo: up to several
    /// minutes) — see <c>GeminiVideoGenerationService</c>'s own doc comment.</summary>
    private async Task<(byte[] Bytes, string ContentType, string Provider, string? Model, long? ClipDurationMs)>
        GenerateVideoBytesAsync(string sourceText, CancellationToken ct)
    {
        IVideoGenerationService videoService;
        VideoGenerationOptions options;
        try
        {
            (videoService, options) = _videoResolver.Resolve(VideoFeatureKey, VideoCategoryKey);
        }
        catch (AiConfigurationUnavailableException ex)
        {
            throw new GeneratedMediaGenerationException(
                $"Video generation is not configured. Ask an admin to set a provider under AI Config → Media Generation. ({ex.Message})");
        }

        var started = DateTime.UtcNow;
        var result = await videoService.GenerateVideoAsync(sourceText, options, ct);
        var durationMs = (long)(DateTime.UtcNow - started).TotalMilliseconds;
        var clipSeconds = (int)((result.ClipDurationMs ?? 0) / 1000);

        await LogUsageAsync(VideoFeatureKey, options.Model ?? "unknown", result.Provider, result.Success,
            result.FailureReason, characterCount: 0, imageCount: 0, durationMs, ct, videoSeconds: clipSeconds);

        if (!result.Success || result.VideoBytes is null || result.VideoBytes.Length == 0)
        {
            throw new GeneratedMediaGenerationException(
                result.FailureReason ?? "Video generation failed for an unknown reason.");
        }

        return (result.VideoBytes, result.VideoContentType, result.Provider, options.Model, result.ClipDurationMs);
    }

    public async Task<GeneratedMediaAssetDto?> MarkAttachedAsync(Guid id, CancellationToken ct = default)
    {
        var asset = await _db.GeneratedMediaAssets.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (asset is null) return null;

        asset.MarkAttached();
        await _db.SaveChangesAsync(ct);
        return ToDto(asset);
    }

    public async Task<GeneratedMediaAssetDto?> SetManuallyReviewedAsync(Guid id, bool value, CancellationToken ct = default)
    {
        var asset = await _db.GeneratedMediaAssets.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (asset is null) return null;

        asset.SetManuallyReviewed(value);
        await _db.SaveChangesAsync(ct);
        return ToDto(asset);
    }

    public async Task<GeneratedMediaAssetDto?> UpdateMetadataAsync(
        Guid id, UpdateMediaAssetRequest request, CancellationToken ct = default)
    {
        var asset = await _db.GeneratedMediaAssets.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (asset is null) return null;

        asset.UpdateMetadata(request.SourceText, ToTagsJson(request.Tags), request.Content, request.Description);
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

        var expectedPrefix = ExpectedContentTypePrefix(asset.MediaType);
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

    // 2026-08-12: split from a single auto-committing RegenerateAsync into preview + confirm —
    // an admin used to have the file overwritten the instant generation finished, with no chance
    // to reject a bad result before it replaced the working asset. Now generation only ever
    // produces a preview (nothing written to storage/DB); the admin explicitly confirms before
    // anything is persisted, same accept-before-write shape as the chat-edit panel.
    public async Task<RegeneratePreviewResultDto?> RegeneratePreviewAsync(
        Guid id, string newSourceText, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(newSourceText))
            throw new GeneratedMediaGenerationException("Source text is required.");

        var asset = await _db.GeneratedMediaAssets.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct);
        if (asset is null) return null;

        byte[] bytes;
        string contentType;
        if (asset.MediaType == GeneratedMediaType.Audio)
        {
            var generated = await GenerateAudioBytesAsync(
                newSourceText, voiceOverride: null, targetLanguageCode: null, asset.PromptMode, ct);
            bytes = generated.Bytes;
            contentType = generated.ContentType;
        }
        else if (asset.MediaType == GeneratedMediaType.Video)
        {
            var generated = await GenerateVideoBytesAsync(newSourceText, ct);
            bytes = generated.Bytes;
            contentType = generated.ContentType;
        }
        else
        {
            var generated = await GenerateImageBytesAsync(newSourceText, ct);
            bytes = generated.Bytes;
            contentType = generated.ContentType;
        }

        return new RegeneratePreviewResultDto($"data:{contentType};base64,{Convert.ToBase64String(bytes)}", contentType);
    }

    // Persists a previously-previewed result (see RegeneratePreviewAsync) — never calls the AI
    // provider itself, so accepting a preview never double-generates or double-bills. Same
    // storage-key-preserving write ReplaceFileAsync/ReplaceFile use.
    public async Task<GeneratedMediaAssetDto?> RegenerateConfirmAsync(
        Guid id, RegenerateConfirmRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.SourceText))
            throw new GeneratedMediaGenerationException("Source text is required.");

        var asset = await _db.GeneratedMediaAssets.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (asset is null) return null;

        var (bytes, contentType) = ParseDataUrl(request.DataUrl);
        var expectedPrefix = ExpectedContentTypePrefix(asset.MediaType);
        if (!contentType.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new GeneratedMediaGenerationException(
                $"Cannot replace a {asset.MediaType} asset with a '{contentType}' file.");
        }

        await using (var ms = new MemoryStream(bytes))
        {
            await _storage.SaveAsync(asset.StorageKey, ms, contentType, ct);
        }
        asset.ReplaceFile(contentType);

        // Unsupplied tags/content keep the asset's existing values rather than being wiped —
        // regenerating with a tweaked prompt shouldn't silently blank out metadata the admin didn't
        // touch.
        var effectiveTagsJson = request.Tags is { Count: > 0 } ? ToTagsJson(request.Tags) : asset.TagsJson;
        var effectiveContent = request.Content ?? asset.Content;
        var effectiveDescription = request.Description ?? asset.Description;
        asset.UpdateMetadata(request.SourceText, effectiveTagsJson, effectiveContent, effectiveDescription);

        await _db.SaveChangesAsync(ct);
        return ToDto(asset);
    }

    public async Task<ImageEditChatResultDto> EditChatAsync(
        Guid id, ImageEditChatRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.Message))
            throw new GeneratedMediaGenerationException("A message is required.");

        var asset = await _db.GeneratedMediaAssets.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct)
            ?? throw new GeneratedMediaGenerationException("Media asset not found.");
        if (asset.MediaType != GeneratedMediaType.Image)
            throw new GeneratedMediaGenerationException("Chat-based editing is only available for images.");

        byte[] referenceBytes;
        string referenceContentType;
        if (request.ReferenceImageDataUrl is not null)
        {
            (referenceBytes, referenceContentType) = ParseDataUrl(request.ReferenceImageDataUrl);
        }
        else
        {
            await using var stream = await _storage.ReadAsync(asset.StorageKey, ct);
            await using var ms = new MemoryStream();
            await stream.CopyToAsync(ms, ct);
            referenceBytes = ms.ToArray();
            referenceContentType = asset.ContentType;
        }

        IImageGenerationService imageService;
        ImageGenerationOptions options;
        try
        {
            (imageService, options) = _imageResolver.Resolve(ImageFeatureKey, ImageCategoryKey);
        }
        catch (AiConfigurationUnavailableException ex)
        {
            throw new GeneratedMediaGenerationException(
                $"Image editing is not configured. Ask an admin to set a provider under AI Config → Media Generation. ({ex.Message})");
        }

        var history = request.History.Select(t => new ImageEditTurn(t.Role, t.Text)).ToList();

        var started = DateTime.UtcNow;
        var result = await imageService.EditImageAsync(
            history, request.Message, referenceBytes, referenceContentType, options, ct);
        var durationMs = (long)(DateTime.UtcNow - started).TotalMilliseconds;

        await LogUsageAsync(ImageEditFeatureKey, options.Model ?? "unknown", result.Provider, result.Success,
            result.FailureReason, characterCount: 0, imageCount: 1, durationMs, ct);

        if (!result.Success || result.ImageBytes is null || result.ImageBytes.Length == 0)
        {
            throw new GeneratedMediaGenerationException(
                result.FailureReason ?? "Image editing failed for an unknown reason.");
        }

        var dataUrl = $"data:{result.ImageContentType};base64,{Convert.ToBase64String(result.ImageBytes)}";
        return new ImageEditChatResultDto(dataUrl, result.ResponseText);
    }

    public async Task<GeneratedMediaAssetDto> RegisterUploadedAssetAsync(
        RegisterUploadedAssetRequest request, Guid? createdByUserId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.Description))
            throw new GeneratedMediaGenerationException("A description is required.");

        if (!Enum.TryParse<GeneratedMediaType>(request.MediaType, ignoreCase: true, out var mediaType))
        {
            throw new GeneratedMediaGenerationException(
                $"Unsupported media type '{request.MediaType}'. Allowed: Image, Audio, Video.");
        }

        // Manual uploads have no AI generation prompt, so SourceText stays null — Description is
        // the field that makes an upload findable/reviewable instead.
        var asset = new GeneratedMediaAsset(
            mediaType, sourceText: null, request.StorageKey, request.ContentType,
            ManualUploadProvider, model: null, voice: null, durationMs: null,
            ToTagsJson(request.Tags), createdByUserId, content: request.Content,
            description: request.Description);
        // Manual uploads are inserted into their destination the moment they're saved (a Lesson
        // body, a resource candidate) — there's no separate preview step for the caller to later
        // call MarkAttachedAsync from, unlike GenerateAsync's generate-then-maybe-attach flow.
        asset.MarkAttached();

        _db.GeneratedMediaAssets.Add(asset);
        await _db.SaveChangesAsync(ct);
        return ToDto(asset);
    }

    public async Task<GeneratedMediaAssetDto?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        var asset = await _db.GeneratedMediaAssets.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct);
        return asset is null ? null : ToDto(asset);
    }

    private const string LessonMediaUrlPrefix = "/api/lesson-media/";

    // Strips a leading origin (e.g. "http://localhost:8080/api/lesson-media/…") down to the path,
    // then the "/api/lesson-media/" prefix, leaving the bare storage key ToDto built the URL from
    // — the only thing worth matching on, since it's the one stable identity across
    // replace/regenerate. Shared by GetByUrlAsync and RegisterExistingByUrlAsync below.
    private static string? TryExtractStorageKey(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var path = Uri.TryCreate(url, UriKind.Absolute, out var absolute) ? absolute.AbsolutePath : url;
        var index = path.IndexOf(LessonMediaUrlPrefix, StringComparison.Ordinal);
        return index < 0 ? null : path[(index + LessonMediaUrlPrefix.Length)..];
    }

    public async Task<GeneratedMediaAssetDto?> GetByUrlAsync(string url, CancellationToken ct = default)
    {
        var storageKey = TryExtractStorageKey(url);
        if (storageKey is null) return null;

        var asset = await _db.GeneratedMediaAssets.AsNoTracking()
            .FirstOrDefaultAsync(a => a.StorageKey == storageKey, ct);
        return asset is null ? null : ToDto(asset);
    }

    // 2026-08-19 — backfill path for the "This image was not generated through the Media Library"
    // dead end: a Lesson image/audio/video embedded before manual uploads started auto-registering
    // (see UploadMedia's 2026-08-19 doc comment in AdminLessonController) has real bytes in storage
    // and a real src in the Lesson body, just no GeneratedMediaAsset row. Unlike
    // RegisterUploadedAssetAsync (caller has just saved fresh bytes and knows the content type),
    // this resolves the storage key and content type from the URL itself and verifies the file is
    // still actually there — the file predates this feature, so nothing guarantees it wasn't since
    // deleted out from under the Lesson.
    public async Task<GeneratedMediaAssetDto> RegisterExistingByUrlAsync(
        string url, string description, IReadOnlyList<string>? tags, string? content,
        Guid? createdByUserId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(description))
            throw new GeneratedMediaGenerationException("A description is required.");

        // Idempotent: two admins (or two tabs) racing to register the same embed should end up
        // pointing at one asset, not a duplicate Media Library row every time someone clicks the
        // "Edit" button on an unregistered embed.
        var existing = await GetByUrlAsync(url, ct);
        if (existing is not null) return existing;

        var storageKey = TryExtractStorageKey(url)
            ?? throw new GeneratedMediaGenerationException("Not a lesson media URL.");

        if (!await _storage.ExistsAsync(storageKey, ct))
            throw new GeneratedMediaGenerationException("This file no longer exists in storage.");

        var contentType = LessonMediaService.ExtensionToMimeType(Path.GetExtension(storageKey));
        var mediaType = contentType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) ? "Audio"
            : contentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase) ? "Video"
            : "Image";

        return await RegisterUploadedAssetAsync(
            new RegisterUploadedAssetRequest(mediaType, description, storageKey, contentType, tags, content),
            createdByUserId, ct);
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
        int characterCount, int imageCount, long durationMs, CancellationToken ct, int videoSeconds = 0)
    {
        try
        {
            var pricing = await _pricingResolver.ResolveAsync(provider, model, ct);
            var costUsd = characterCount > 0 && pricing?.InputPer1KCharacters is decimal perKChars
                ? (characterCount / 1000m) * perKChars
                : imageCount > 0 && pricing?.PerImage is decimal perImage
                    ? imageCount * perImage
                    : videoSeconds > 0 && pricing?.PerVideoSecond is decimal perSecond
                        ? videoSeconds * perSecond
                        : 0m;

            _db.AiUsageLogs.Add(new AiUsageLog(
                studentProfileId: null, featureKey, provider, model,
                isFallback: false, wasSuccessful, TruncateFailureReason(failureReason),
                inputTokens: 0, outputTokens: 0, costUsd, durationMs, correlationId: null));

            await _db.SaveChangesAsync(ct);
        }
        catch (Exception ex)
        {
            // Usage logging must never block generation from succeeding. Detach whatever this
            // call added so a failed insert here can't poison the DbContext's change tracker and
            // make an unrelated *later* SaveChangesAsync on the same context re-attempt (and
            // re-fail on) this same broken entity — see docs/architecture/2026-08-17-video-media-
            // support.md's "batch job concurrency incident" for the exact crash this caused.
            foreach (var entry in _db.ChangeTracker.Entries<AiUsageLog>().Where(e => e.State == EntityState.Added).ToList())
                entry.State = EntityState.Detached;
            _logger.LogWarning(ex, "Failed to write usage log for {FeatureKey}", featureKey);
        }
    }

    /// <summary><c>AiUsageLog.FailureReason</c> is <c>varchar(200)</c> — a detailed provider error
    /// (e.g. Veo's full safety-filter message) can easily exceed that and would otherwise throw a
    /// DbUpdateException on save. Truncate here rather than only in the catch above, so the insert
    /// succeeds on the first attempt instead of relying on failure-recovery.</summary>
    private static string? TruncateFailureReason(string? reason) =>
        reason is { Length: > 200 } ? reason[..200] : reason;

    /// <summary>Parses a <c>data:&lt;contentType&gt;;base64,&lt;bytes&gt;</c> URL — the shape the
    /// Media Editor's chat panel sends back a previous turn's AI-produced image as, so it can be
    /// used as the reference image for the next edit without a round trip through storage.</summary>
    private static (byte[] Bytes, string ContentType) ParseDataUrl(string dataUrl)
    {
        const string prefix = "data:";
        if (!dataUrl.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new GeneratedMediaGenerationException("Reference image must be a data URL.");

        var commaIndex = dataUrl.IndexOf(',');
        if (commaIndex < 0)
            throw new GeneratedMediaGenerationException("Malformed reference image data URL.");

        var header = dataUrl[prefix.Length..commaIndex]; // "<contentType>;base64"
        var contentType = header.Split(';')[0];
        var base64 = dataUrl[(commaIndex + 1)..];
        return (Convert.FromBase64String(base64), contentType);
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
        asset.Voice, asset.DurationMs, asset.Status.ToString(), asset.CreatedAt, asset.Content,
        asset.ManuallyReviewed, asset.PromptMode, asset.Description);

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

    private static string VideoContentTypeToExtension(string contentType) => contentType switch
    {
        "video/webm" => ".webm",
        _ => ".mp4",
    };

    /// <summary>The expected content-type prefix for a file replacing/regenerating a given media
    /// type's asset — used by <see cref="ReplaceFileAsync"/>/<see cref="RegenerateConfirmAsync"/>
    /// so e.g. an image can't accidentally overwrite a video asset's storage slot.</summary>
    private static string ExpectedContentTypePrefix(GeneratedMediaType mediaType) => mediaType switch
    {
        GeneratedMediaType.Audio => "audio/",
        GeneratedMediaType.Video => "video/",
        _ => "image/",
    };
}
