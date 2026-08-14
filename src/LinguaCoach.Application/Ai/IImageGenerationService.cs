namespace LinguaCoach.Application.Ai;

/// <summary>Abstraction over an AI image-generation provider. Mirrors
/// <see cref="LinguaCoach.Application.Speaking.ITextToSpeechService"/>'s shape exactly — same
/// never-throws, always-return-a-result-record convention.</summary>
public interface IImageGenerationService
{
    Task<ImageGenerationResult> GenerateImageAsync(
        string prompt,
        ImageGenerationOptions options,
        CancellationToken ct = default);

    /// <summary>Conversational image-to-image editing — the Media Editor's "Chat with AI" panel:
    /// admin sends an instruction against a reference image (the asset's current file, or the
    /// previous turn's AI-produced image) and gets back a modified image, optionally with a short
    /// text reply. <paramref name="history"/> is prior turns for conversational context (text
    /// only — see <see cref="ImageEditTurn"/>); the image being edited this turn is always
    /// <paramref name="referenceImageBytes"/>. Never persists anything — the caller decides
    /// whether to accept a result (via <c>ReplaceFileAsync</c>) or keep iterating. Providers that
    /// don't support image input (e.g. OpenAI's generations-only endpoint) return a failure result
    /// with a clear reason rather than throwing — same never-throws convention as
    /// <see cref="GenerateImageAsync"/>.</summary>
    Task<ImageEditResult> EditImageAsync(
        IReadOnlyList<ImageEditTurn> history,
        string message,
        byte[] referenceImageBytes,
        string referenceImageContentType,
        ImageGenerationOptions options,
        CancellationToken ct = default);
}

/// <summary>One prior turn of an image-edit chat, text-only (the image itself is never replayed —
/// each call carries only the single current reference image, see
/// <see cref="IImageGenerationService.EditImageAsync"/>). <paramref name="Role"/> is "user" or
/// "model".</summary>
public sealed record ImageEditTurn(string Role, string Text);

public sealed record ImageEditResult(
    bool Success,
    byte[]? ImageBytes,
    string ImageContentType,
    string? ResponseText,
    string Provider,
    long DurationMs,
    string? FailureReason = null);

public sealed record ImageGenerationOptions(
    string? Model = null,
    string? ApiKeyOverride = null,
    string? EndpointOverride = null);

public sealed record ImageGenerationResult(
    bool Success,
    byte[]? ImageBytes,
    string ImageContentType,
    string Provider,
    long DurationMs,
    string? FailureReason = null);
