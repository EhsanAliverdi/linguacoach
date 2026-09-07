using LinguaCoach.Domain.Common;
using LinguaCoach.Domain.Enums;

namespace LinguaCoach.Domain.Entities;

/// <summary>
/// One AI-generated image or audio clip (video reserved for a future capability — see
/// <see cref="GeneratedMediaType.Video"/>). Deliberately not scoped to Lesson or any other
/// feature: an admin generates media from a text prompt/script, previews it, and may or may not
/// attach it anywhere — either way this row (and its storage file) persists, so nothing
/// generated is ever silently lost and a future library UI can browse/reuse/regenerate from it.
/// </summary>
public sealed class GeneratedMediaAsset : BaseEntity
{
    public GeneratedMediaType MediaType { get; private set; }

    /// <summary>The AI generation prompt/script this asset was produced from. Null for manual
    /// uploads (see <see cref="Description"/> instead) — there's no prompt to record when nothing
    /// was generated. Labeled "Prompt" in the admin UI.</summary>
    public string? SourceText { get; private set; }

    /// <summary>What the generated file actually contains, authored/verified independently of
    /// <see cref="SourceText"/> (the generation prompt/script) — e.g. the audio's full transcript,
    /// or the ordered list of items an image is meant to depict. 2026-08-05 finding: an AI image
    /// cannot be trusted to accurately render embedded text/counts/order (confirmed:
    /// misspelled/garbled labels, wrong item counts), so this is the one field a reviewer or
    /// student can rely on for "what is this actually showing/saying" — never derived from the
    /// generated file itself. Nullable: older rows predate this field. Labeled "Content /
    /// transcript" in the admin UI.</summary>
    public string? Content { get; private set; }

    /// <summary>Human-authored description of what this asset is/depicts, independent of both
    /// <see cref="SourceText"/> (the generation prompt, if any) and <see cref="Content"/> (the
    /// verbatim transcript/exact contents). The one field every asset can have regardless of
    /// provenance — an AI-generated asset already has a prompt, but a manual upload has neither a
    /// prompt nor necessarily a transcript, so this is what makes it findable/reviewable either
    /// way. 2026-09-04: split out from <see cref="SourceText"/>, which manual uploads used to
    /// overload as "description" since they have no real prompt.</summary>
    public string? Description { get; private set; }

    /// <summary>JSON array of tag strings.</summary>
    public string TagsJson { get; private set; } = "[]";

    public string StorageKey { get; private set; } = string.Empty;
    public string ContentType { get; private set; } = string.Empty;
    public string Provider { get; private set; } = string.Empty;
    public string? Model { get; private set; }

    /// <summary>Audio only.</summary>
    public string? Voice { get; private set; }

    /// <summary>Audio only.</summary>
    public long? DurationMs { get; private set; }

    public GeneratedMediaStatus Status { get; private set; }
    public Guid? CreatedByUserId { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    /// <summary>Admin-facing "manually reviewed" flag. Defaults false; only an explicit admin
    /// action via <see cref="SetManuallyReviewed"/> sets it.</summary>
    public bool ManuallyReviewed { get; private set; }

    /// <summary>Audio only. When true, <see cref="SourceText"/> is a free-form generation brief
    /// (purpose/script/delivery instructions) rather than a literal transcript to read aloud
    /// verbatim — see <c>TextToSpeechOptions.PromptMode</c> for how each TTS provider interprets
    /// it. Sticky across regenerate: <c>RegeneratePreviewAsync</c>/<c>RegenerateConfirmAsync</c>
    /// reuse this flag rather than re-asking, so a prompt-mode asset stays prompt-mode.</summary>
    public bool PromptMode { get; private set; }

    private GeneratedMediaAsset() { }

    public GeneratedMediaAsset(
        GeneratedMediaType mediaType,
        string? sourceText,
        string storageKey,
        string contentType,
        string provider,
        string? model,
        string? voice,
        long? durationMs,
        string tagsJson = "[]",
        Guid? createdByUserId = null,
        string? content = null,
        bool promptMode = false,
        string? description = null)
    {
        if (string.IsNullOrWhiteSpace(storageKey))
            throw new ArgumentException("Storage key is required.", nameof(storageKey));
        if (string.IsNullOrWhiteSpace(contentType))
            throw new ArgumentException("Content type is required.", nameof(contentType));
        if (string.IsNullOrWhiteSpace(provider))
            throw new ArgumentException("Provider is required.", nameof(provider));

        MediaType = mediaType;
        SourceText = string.IsNullOrWhiteSpace(sourceText) ? null : sourceText.Trim();
        StorageKey = storageKey.Trim();
        ContentType = contentType.Trim();
        Provider = provider.Trim();
        Model = string.IsNullOrWhiteSpace(model) ? null : model.Trim();
        Voice = string.IsNullOrWhiteSpace(voice) ? null : voice.Trim();
        DurationMs = durationMs;
        TagsJson = string.IsNullOrWhiteSpace(tagsJson) ? "[]" : tagsJson;
        CreatedByUserId = createdByUserId;
        Content = string.IsNullOrWhiteSpace(content) ? null : content.Trim();
        Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        PromptMode = promptMode;
        Status = GeneratedMediaStatus.Generated;
        UpdatedAtUtc = DateTime.UtcNow;
    }

    /// <summary>Marks this asset as having been attached somewhere (e.g. embedded into a
    /// Lesson's rich-text content). Idempotent — attaching an already-attached asset again is a
    /// harmless no-op.</summary>
    public void MarkAttached()
    {
        if (Status == GeneratedMediaStatus.Attached) return;
        Status = GeneratedMediaStatus.Attached;
        UpdatedAtUtc = DateTime.UtcNow;
    }

    /// <summary>Updates editable metadata (prompt/script text, content/transcript, description,
    /// and tags) — never the generated file itself. Regenerating content is a separate
    /// <c>GenerateAsync</c> call.</summary>
    public void UpdateMetadata(string? sourceText, string tagsJson, string? content = null, string? description = null)
    {
        SourceText = string.IsNullOrWhiteSpace(sourceText) ? null : sourceText.Trim();
        TagsJson = string.IsNullOrWhiteSpace(tagsJson) ? "[]" : tagsJson;
        Content = string.IsNullOrWhiteSpace(content) ? null : content.Trim();
        Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        UpdatedAtUtc = DateTime.UtcNow;
    }

    /// <summary>Records that the underlying file at <see cref="StorageKey"/> was overwritten
    /// (manual replace-upload, editor save, or AI regenerate-in-place) — deliberately never
    /// changes <see cref="StorageKey"/> itself. That's the whole point: every Lesson embed's
    /// &lt;img&gt;/&lt;audio&gt; src references this asset by storage key, so keeping it stable is
    /// what lets an admin fix a bad image without re-editing every Lesson that uses it. Only
    /// <see cref="ContentType"/> may legitimately change (e.g. a PNG replaced with a JPEG upload).
    /// Caller is responsible for actually overwriting the storage object first — this only updates
    /// the DB row.</summary>
    public void ReplaceFile(string contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
            throw new ArgumentException("Content type is required.", nameof(contentType));

        ContentType = contentType.Trim();
        // Status is deliberately untouched: StorageKey didn't change, so if this asset was already
        // Attached (embedded in a Lesson), it still is — replacing the file content doesn't detach it.
        UpdatedAtUtc = DateTime.UtcNow;
    }

    /// <summary>Sets/clears the admin "manually reviewed" flag.</summary>
    public void SetManuallyReviewed(bool value)
    {
        ManuallyReviewed = value;
        UpdatedAtUtc = DateTime.UtcNow;
    }
}
