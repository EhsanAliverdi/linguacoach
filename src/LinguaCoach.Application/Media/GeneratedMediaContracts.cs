namespace LinguaCoach.Application.Media;

/// <summary>
/// Generates AI image/audio content from a text prompt and persists it as a reusable
/// <c>GeneratedMediaAsset</c> — deliberately not scoped to Lessons or any other feature, so any
/// admin content-authoring surface can call it. Every generation is persisted regardless of
/// whether the caller ever attaches it anywhere (see <see cref="MarkAttachedAsync"/>).
/// </summary>
public interface IGeneratedMediaAssetService
{
    /// <summary>Generates the requested media and persists it. Throws
    /// <see cref="GeneratedMediaGenerationException"/> if the underlying provider call fails —
    /// never returns a partial/invalid asset.</summary>
    Task<GeneratedMediaAssetDto> GenerateAsync(
        GenerateMediaRequest request, Guid? createdByUserId, CancellationToken ct = default);

    /// <summary>Marks a previously generated asset as attached (e.g. embedded into a Lesson).
    /// Idempotent. Returns null if the asset does not exist.</summary>
    Task<GeneratedMediaAssetDto?> MarkAttachedAsync(Guid id, CancellationToken ct = default);

    /// <summary>Lists generated assets, most recent first — backs the Media Library admin page.</summary>
    Task<IReadOnlyList<GeneratedMediaAssetDto>> ListAsync(
        string? mediaType = null, CancellationToken ct = default);

    /// <summary>Fetches a single asset — backs the full-page media editor (direct navigation/
    /// refresh can't rely on router state carried over from the list page). Returns null if the
    /// asset does not exist.</summary>
    Task<GeneratedMediaAssetDto?> GetByIdAsync(Guid id, CancellationToken ct = default);

    /// <summary>Resolves the asset backing a Lesson-embedded &lt;img&gt;/&lt;audio&gt; src URL
    /// (e.g. <c>/api/lesson-media/generated-media/system/abc123.png</c>) — backs the "Edit" button
    /// on an embedded Lesson image, which only has the rendered src, never the asset's id. Matches
    /// by storage key (the URL's path after <c>/api/lesson-media/</c>), the same identity every
    /// embed's src is built from. Returns null if the URL doesn't resolve to a known asset (e.g. a
    /// manually-uploaded image with no <see cref="GeneratedMediaAsset"/> row).</summary>
    Task<GeneratedMediaAssetDto?> GetByUrlAsync(string url, CancellationToken ct = default);

    /// <summary>Updates an asset's prompt/script text and tags. Never touches the generated file
    /// itself. Returns null if the asset does not exist.</summary>
    Task<GeneratedMediaAssetDto?> UpdateMetadataAsync(
        Guid id, UpdateMediaAssetRequest request, CancellationToken ct = default);

    /// <summary>Deletes an asset's DB row and its underlying storage file. Returns false if the
    /// asset does not exist.</summary>
    Task<bool> DeleteAsync(Guid id, CancellationToken ct = default);

    /// <summary>Finds every Lesson whose Body currently embeds this asset (matched by storage
    /// key substring — the same key the embed's &lt;img&gt;/&lt;audio&gt; src references).
    /// Read-only, computed on demand; there is no separate join table to keep in sync. Returns an
    /// empty list for an asset that was generated but never attached anywhere, or that doesn't
    /// exist.</summary>
    Task<IReadOnlyList<MediaUsageDto>> GetUsagesAsync(Guid id, CancellationToken ct = default);

    /// <summary>Overwrites an existing asset's file (manual upload or an editor export) at its
    /// existing storage key — the key/URL/Lesson embeds never change, only the bytes behind them.
    /// Returns null if the asset does not exist. Throws <see cref="GeneratedMediaGenerationException"/>
    /// if <paramref name="contentType"/> doesn't match the asset's <c>MediaType</c> (e.g. uploading
    /// an audio file to replace an image).</summary>
    Task<GeneratedMediaAssetDto?> ReplaceFileAsync(
        Guid id, Stream fileStream, string contentType, CancellationToken ct = default);

    /// <summary>AI-regenerates an existing asset in place — same provider/pipeline as
    /// <see cref="GenerateAsync"/> (cost-logged identically), but overwrites the existing asset's
    /// file at its existing storage key instead of creating a new row, so every Lesson embedding it
    /// picks up the new image with no Lesson-side change. Also updates <c>SourceText</c> (the new
    /// prompt) and, if supplied, <c>Content</c>/tags. Returns null if the asset does not exist.
    /// Throws <see cref="GeneratedMediaGenerationException"/> on generation failure — the existing
    /// file is left untouched in that case (never replaced with a failed/partial result).</summary>
    Task<GeneratedMediaAssetDto?> RegenerateAsync(
        Guid id, string newSourceText, IReadOnlyList<string>? tags, string? content,
        CancellationToken ct = default);
}

public sealed record MediaUsageDto(Guid LessonId, string LessonTitle);

public sealed record UpdateMediaAssetRequest(
    string SourceText,
    IReadOnlyList<string>? Tags = null,
    /// <summary>What the file actually contains — the audio's transcript, or the ordered list of
    /// items an image depicts. Distinct from <see cref="SourceText"/> (the generation prompt):
    /// see <c>GeneratedMediaAsset.Content</c>'s doc comment for why this must be independently
    /// authored/verified, never inferred from the generated file itself.</summary>
    string? Content = null);

public sealed record GenerateMediaRequest(
    string MediaType,
    string SourceText,
    IReadOnlyList<string>? Tags = null,
    string? Voice = null,
    string? TargetLanguageCode = null,
    string? Content = null);

public sealed record GeneratedMediaAssetDto(
    Guid Id,
    string MediaType,
    string SourceText,
    IReadOnlyList<string> Tags,
    string Url,
    string ContentType,
    string Provider,
    string? Model,
    string? Voice,
    long? DurationMs,
    string Status,
    DateTime CreatedAt,
    string? Content = null);

/// <summary>Thrown when the underlying AI provider fails to generate media (bad prompt, no API
/// key configured, provider error, etc.) — mirrors <c>LessonMediaValidationException</c>'s role
/// for the media-upload path.</summary>
public sealed class GeneratedMediaGenerationException(string message) : Exception(message);
