using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json;
using LinguaCoach.Application.Speaking;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace LinguaCoach.Infrastructure.Speaking;

/// <summary>
/// Calls the OpenAI TTS API (POST /v1/audio/speech).
/// Returns audio/mpeg. On any failure returns TtsResult with Success=false — never throws.
/// Activated only when TtsProviderResolver selects the "openai" provider.
/// </summary>
internal sealed class OpenAiTextToSpeechService : ITextToSpeechService
{
    private const string DefaultVoice = "onyx";
    private const string DefaultModel = "tts-1";

    /// <summary>The only OpenAI speech model that accepts a separate <c>instructions</c> field —
    /// tts-1/tts-1-hd read <c>input</c> literally and have no style-steering parameter at all. Used
    /// whenever <see cref="TextToSpeechOptions.PromptMode"/> is set, regardless of what model an
    /// admin configured for plain read-aloud generation, since an instructions-blind model has no
    /// way to honor a generation brief.</summary>
    private const string PromptModeModel = "gpt-4o-mini-tts";

    private const string ApiUrl = "https://api.openai.com/v1/audio/speech";

    private readonly IConfiguration _configuration;
    private readonly ILogger<OpenAiTextToSpeechService> _logger;

    public OpenAiTextToSpeechService(
        IConfiguration configuration,
        ILogger<OpenAiTextToSpeechService> logger)
    {
        _configuration = configuration;
        _logger = logger;
    }

    public async Task<TtsResult> GenerateSpeechAsync(
        string text,
        TextToSpeechOptions options,
        CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var apiKey = options.ApiKeyOverride
            ?? _configuration["OpenAi:ApiKey"]
            ?? Environment.GetEnvironmentVariable("OPENAI_API_KEY");

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            _logger.LogWarning("OpenAI TTS: no API key configured — returning failure result");
            return new TtsResult(
                Success: false,
                AudioBytes: null,
                AudioContentType: "audio/mpeg",
                Provider: "openai",
                Voice: options.Voice ?? DefaultVoice,
                DurationMs: sw.ElapsedMilliseconds,
                FailureReason: "OpenAI API key not configured.");
        }

        var voice = options.Voice ?? DefaultVoice;
        // Prompt mode needs a model that actually reads the `instructions` field — tts-1/tts-1-hd
        // silently ignore it, so whatever plain-mode model an admin configured is overridden here
        // rather than producing an instructions-blind, literal read of the whole brief.
        var model = options.PromptMode ? PromptModeModel : (options.Model ?? DefaultModel);
        var (input, instructions) = options.PromptMode ? SplitPromptModeInput(text) : (text, null);

        try
        {
            // See GeminiTextToSpeechService's matching Timeout comment (2026-08-20) — a long
            // prompt-mode script (multi-pass vocabulary drill, several named pauses) can
            // legitimately take longer to synthesize than HttpClient's 100s default.
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(4) };
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

            var body = JsonSerializer.Serialize(new
            {
                model,
                input,
                voice = voice,
                instructions,
                response_format = "mp3"
            }, SerializeOmitNulls);

            using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
            using var response = await http.PostAsync(ApiUrl, content, ct);

            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await response.Content.ReadAsStringAsync(ct);
                _logger.LogWarning(
                    "OpenAI TTS failed Status={Status} Body={Body}",
                    (int)response.StatusCode, errorBody);
                return new TtsResult(
                    Success: false,
                    AudioBytes: null,
                    AudioContentType: "audio/mpeg",
                    Provider: "openai",
                    Voice: voice,
                    DurationMs: sw.ElapsedMilliseconds,
                    FailureReason: $"OpenAI TTS API returned {(int)response.StatusCode}.");
            }

            var audioBytes = await response.Content.ReadAsByteArrayAsync(ct);
            sw.Stop();

            _logger.LogInformation(
                "OpenAI TTS generated audio Voice={Voice} DurationMs={DurationMs} Bytes={Bytes}",
                voice, sw.ElapsedMilliseconds, audioBytes.Length);

            return new TtsResult(
                Success: true,
                AudioBytes: audioBytes,
                AudioContentType: "audio/mpeg",
                Provider: "openai",
                Voice: voice,
                DurationMs: sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "OpenAI TTS threw an exception Voice={Voice}", voice);
            return new TtsResult(
                Success: false,
                AudioBytes: null,
                AudioContentType: "audio/mpeg",
                Provider: "openai",
                Voice: voice,
                DurationMs: sw.ElapsedMilliseconds,
                FailureReason: ex.Message);
        }
    }

    private static readonly JsonSerializerOptions SerializeOmitNulls = new()
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>Splits a free-form generation brief into what OpenAI's <c>gpt-4o-mini-tts</c>
    /// should actually speak (<c>Input</c>) vs. how it should say it (<c>Instructions</c>) — thin
    /// wrapper over the shared <see cref="PromptModeBriefParser"/>. If no "Script:" section is
    /// found (a plain unstructured prompt with no headers), the whole brief is used as
    /// <c>Input</c> verbatim with no instructions — a plain sentence is exactly what a listener
    /// should hear.</summary>
    internal static (string Input, string? Instructions) SplitPromptModeInput(string prompt)
    {
        var (script, instructions) = PromptModeBriefParser.Parse(prompt);
        return script is null ? (prompt, null) : (script, instructions);
    }
}
