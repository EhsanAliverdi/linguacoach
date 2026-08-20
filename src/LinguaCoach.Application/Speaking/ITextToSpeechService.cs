namespace LinguaCoach.Application.Speaking;

public interface ITextToSpeechService
{
    Task<TtsResult> GenerateSpeechAsync(
        string text,
        TextToSpeechOptions options,
        CancellationToken ct = default);
}

public sealed record TextToSpeechOptions(
    string TargetLanguageCode,
    string? Voice = null,
    string? Model = null,
    string? ApiKeyOverride = null,
    string? EndpointOverride = null,
    /// <summary>When true, the text passed to <see cref="ITextToSpeechService.GenerateSpeechAsync"/>
    /// is a free-form generation brief (purpose/script/delivery instructions), not a literal
    /// transcript — the provider should follow it as direction rather than reading it aloud
    /// verbatim. Each provider interprets this as best it can: Gemini passes the brief straight
    /// through as its own generation prompt (no read-aloud wrapper); OpenAI splits out a "Script:"
    /// section as the spoken text and the rest as steering `instructions` (requires an
    /// instructions-capable model — see <c>OpenAiTextToSpeechService</c>); providers with no
    /// concept of a style prompt (Qwen, Fake) fall back to reading the whole brief aloud.</summary>
    bool PromptMode = false);

public sealed record TtsResult(
    bool Success,
    byte[]? AudioBytes,
    string AudioContentType,
    string Provider,
    string Voice,
    long DurationMs,
    string? FailureReason = null);
