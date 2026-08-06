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
}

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
