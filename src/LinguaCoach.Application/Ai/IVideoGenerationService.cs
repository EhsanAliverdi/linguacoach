namespace LinguaCoach.Application.Ai;

/// <summary>Abstraction over an AI video-generation provider. Mirrors
/// <see cref="IImageGenerationService"/>'s shape/never-throws convention exactly — the one real
/// difference is latency: a video-generation provider (e.g. Veo) is a long-running-operation API
/// under the hood (submit → poll → download), not a single request/response call, so an
/// implementation is expected to poll internally and only return once the clip is ready (or the
/// poll budget is exhausted) — callers never see the difference in shape, only in how long the
/// call takes to complete.</summary>
public interface IVideoGenerationService
{
    Task<VideoGenerationResult> GenerateVideoAsync(
        string prompt,
        VideoGenerationOptions options,
        CancellationToken ct = default);
}

public sealed record VideoGenerationOptions(
    string? Model = null,
    string? ApiKeyOverride = null,
    string? EndpointOverride = null,
    /// <summary>Requested clip length. Providers may only support a fixed set of durations (e.g.
    /// Veo has historically offered a small number of discrete lengths, not arbitrary seconds) —
    /// an implementation should round to its nearest supported value and report what it actually
    /// produced via <see cref="VideoGenerationResult.DurationMs"/>, not silently ignore this.</summary>
    int DurationSeconds = 10);

public sealed record VideoGenerationResult(
    bool Success,
    byte[]? VideoBytes,
    string VideoContentType,
    string Provider,
    long DurationMs,
    /// <summary>The actual clip length the provider produced, once known — may differ from the
    /// requested <see cref="VideoGenerationOptions.DurationSeconds"/> if the provider only offers
    /// discrete lengths. Null until parsed from the provider response.</summary>
    long? ClipDurationMs = null,
    string? FailureReason = null);
