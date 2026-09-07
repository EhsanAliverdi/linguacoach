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

    /// <summary>Sets/clears the admin "manually reviewed" flag. Returns null if the asset does not
    /// exist.</summary>
    Task<GeneratedMediaAssetDto?> SetManuallyReviewedAsync(Guid id, bool value, CancellationToken ct = default);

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
    /// embed's src is built from. Returns null if the URL doesn't resolve to a known asset — e.g.
    /// a Lesson upload from before 2026-08-19 (when <see cref="RegisterUploadedAssetAsync"/> was
    /// added, every manual upload has had a row here too).</summary>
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

    /// <summary>AI-generates a replacement for an existing asset from a new/edited prompt, but
    /// does NOT persist anything — same provider/pipeline as <see cref="GenerateAsync"/>
    /// (cost-logged identically), returned as a data URL for the admin to preview. Nothing is
    /// written to storage or the DB until <see cref="RegenerateConfirmAsync"/> is called. Returns
    /// null if the asset does not exist. Throws <see cref="GeneratedMediaGenerationException"/> if
    /// generation itself fails.</summary>
    Task<RegeneratePreviewResultDto?> RegeneratePreviewAsync(
        Guid id, string newSourceText, CancellationToken ct = default);

    /// <summary>Persists a result previously returned by <see cref="RegeneratePreviewAsync"/> —
    /// writes it to the asset's existing storage key (every Lesson embedding it picks up the new
    /// file with no Lesson-side change) and updates <c>SourceText</c>/tags/content. Never calls
    /// the AI provider itself, so confirming a preview never double-generates or double-bills.
    /// Returns null if the asset does not exist.</summary>
    Task<GeneratedMediaAssetDto?> RegenerateConfirmAsync(
        Guid id, RegenerateConfirmRequest request, CancellationToken ct = default);

    /// <summary>One turn of the Media Editor's "Chat with AI" image-edit session — sends an
    /// instruction against a reference image (by default the asset's current file; pass
    /// <paramref name="request"/>'s <c>ReferenceImageDataUrl</c> to continue editing a previous
    /// turn's AI-produced image instead) and returns a preview result. Never writes to the asset
    /// or its storage file — this is preview-only, exactly like <see cref="RegenerateAsync"/>
    /// stages nothing until the admin explicitly accepts (via <see cref="ReplaceFileAsync"/> on
    /// the accepted turn's image). Returns null if the asset does not exist. Throws
    /// <see cref="GeneratedMediaGenerationException"/> if editing fails or isn't supported by the
    /// currently configured provider.</summary>
    Task<ImageEditChatResultDto> EditChatAsync(
        Guid id, ImageEditChatRequest request, CancellationToken ct = default);

    /// <summary>Registers a file that was uploaded (not AI-generated) as a browsable Media
    /// Library asset — the caller has already saved the bytes to storage at
    /// <see cref="RegisterUploadedAssetRequest.StorageKey"/>; this only creates the DB row so the
    /// upload shows up in the Media Library like any AI-generated asset, and so
    /// <see cref="GetByUrlAsync"/> can resolve it later (e.g. the Lesson editor's embedded-image
    /// "Edit" button, or an AI review/fix pass). The asset is marked attached immediately — unlike
    /// <see cref="GenerateAsync"/>'s generate-then-maybe-attach flow, an upload is inserted into
    /// its destination (a Lesson body, a resource candidate) at the moment it's saved, so there's
    /// no separate "preview, not yet attached" state for it to sit in.</summary>
    Task<GeneratedMediaAssetDto> RegisterUploadedAssetAsync(
        RegisterUploadedAssetRequest request, Guid? createdByUserId, CancellationToken ct = default);

    /// <summary>Backfills a Media Library entry for a Lesson-embedded image/audio/video whose
    /// src predates 2026-08-19 (when uploads first started auto-registering via
    /// <see cref="RegisterUploadedAssetAsync"/>) — the file already exists in storage and is
    /// already embedded in a Lesson body, it just has no <c>GeneratedMediaAsset</c> row, so
    /// <see cref="GetByUrlAsync"/> 404s and the Lesson editor's "Edit image" button is a dead
    /// end. Resolves the storage key and content type from <paramref name="url"/> itself (unlike
    /// <see cref="RegisterUploadedAssetAsync"/>, whose caller just saved fresh bytes and already
    /// knows both) and verifies the file is still actually present in storage. Idempotent: if the
    /// URL already resolves to an asset, returns that asset unchanged instead of creating a
    /// duplicate. Throws <see cref="GeneratedMediaGenerationException"/> if
    /// <paramref name="sourceText"/> is blank, if the URL isn't a lesson-media URL, or if the
    /// file no longer exists in storage.</summary>
    Task<GeneratedMediaAssetDto> RegisterExistingByUrlAsync(
        string url, string description, IReadOnlyList<string>? tags, string? content,
        Guid? createdByUserId, CancellationToken ct = default);
}

/// <summary>One prior turn of an image-edit chat, as the client displays it. The image itself is
/// never replayed in <see cref="History"/> — see <see cref="ImageEditChatRequest.ReferenceImageDataUrl"/>
/// for how the current turn's reference image is supplied.</summary>
public sealed record ImageEditChatTurn(string Role, string Text);

public sealed record ImageEditChatRequest(
    IReadOnlyList<ImageEditChatTurn> History,
    string Message,
    /// <summary>Data URL (<c>data:image/png;base64,...</c>) of the image to edit this turn — pass
    /// the previous turn's AI-produced image to keep iterating on it. Null on the first turn of a
    /// session, meaning "edit the asset's current stored file".</summary>
    string? ReferenceImageDataUrl = null);

public sealed record ImageEditChatResultDto(string ImageDataUrl, string? ResponseText);

public sealed record RegeneratePreviewResultDto(string DataUrl, string ContentType);

public sealed record RegenerateConfirmRequest(
    string DataUrl,
    string SourceText,
    IReadOnlyList<string>? Tags = null,
    string? Content = null,
    string? Description = null);

public sealed record MediaUsageDto(Guid LessonId, string LessonTitle);

public sealed record UpdateMediaAssetRequest(
    /// <summary>What was sent to the AI provider. Null for manual uploads — see
    /// <see cref="Description"/> instead.</summary>
    string? SourceText,
    IReadOnlyList<string>? Tags = null,
    /// <summary>What the file actually contains — the audio's transcript, or the ordered list of
    /// items an image depicts. Distinct from <see cref="SourceText"/> (the generation prompt):
    /// see <c>GeneratedMediaAsset.Content</c>'s doc comment for why this must be independently
    /// authored/verified, never inferred from the generated file itself.</summary>
    string? Content = null,
    /// <summary>Human-authored description of what this asset is/depicts — distinct from both
    /// <see cref="SourceText"/> (the prompt) and <see cref="Content"/> (the verbatim transcript).
    /// See <c>GeneratedMediaAsset.Description</c>'s doc comment.</summary>
    string? Description = null);

/// <summary>Describes an already-uploaded file to register as a Media Library asset — see
/// <see cref="IGeneratedMediaAssetService.RegisterUploadedAssetAsync"/>.</summary>
public sealed record RegisterUploadedAssetRequest(
    string MediaType,
    /// <summary>Required. What this file is/depicts — there's no AI generation prompt for an
    /// upload (see <see cref="GeneratedMediaAsset.SourceText"/>, which stays null here).</summary>
    string Description,
    string StorageKey,
    string ContentType,
    IReadOnlyList<string>? Tags = null,
    /// <summary>What the file actually contains verbatim — the audio's transcript, or the ordered
    /// list of items an image depicts — if different/more precise than <see cref="Description"/>.
    /// Optional.</summary>
    string? Content = null);

public sealed record GenerateMediaRequest(
    string MediaType,
    string SourceText,
    IReadOnlyList<string>? Tags = null,
    string? Voice = null,
    string? TargetLanguageCode = null,
    string? Content = null,
    /// <summary>Audio only. When true, <see cref="SourceText"/> is treated as a free-form
    /// generation brief (purpose/script/delivery instructions — see the example in
    /// <c>GeneratedMediaAssetService</c>'s prompt-mode doc comment) rather than a literal
    /// transcript to read aloud verbatim. Routed through the separate
    /// <c>tts.media-generation-prompt</c> AI Config category so an admin can pick a different
    /// provider/model for it than plain read-aloud generation.</summary>
    bool PromptMode = false,
    /// <summary>Optional human-authored description of what this asset is/depicts — distinct
    /// from <see cref="SourceText"/> (the prompt actually sent to the provider) and
    /// <see cref="Content"/> (the verbatim transcript/exact contents).</summary>
    string? Description = null);

public sealed record GeneratedMediaAssetDto(
    Guid Id,
    string MediaType,
    string? SourceText,
    IReadOnlyList<string> Tags,
    string Url,
    string ContentType,
    string Provider,
    string? Model,
    string? Voice,
    long? DurationMs,
    string Status,
    DateTime CreatedAt,
    string? Content = null,
    bool ManuallyReviewed = false,
    bool PromptMode = false,
    string? Description = null);

/// <summary>Thrown when the underlying AI provider fails to generate media (bad prompt, no API
/// key configured, provider error, etc.) — mirrors <c>LessonMediaValidationException</c>'s role
/// for the media-upload path.</summary>
public sealed class GeneratedMediaGenerationException(string message) : Exception(message);
