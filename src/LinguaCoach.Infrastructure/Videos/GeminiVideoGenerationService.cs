using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using LinguaCoach.Application.Ai;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace LinguaCoach.Infrastructure.Videos;

/// <summary>
/// Calls the Gemini Veo video generation API. Unlike image/TTS (a single synchronous call), Veo is
/// a long-running-operation API: POST .../{model}:predictLongRunning returns an operation name
/// immediately (video not ready yet), which must be polled via GET .../{operationName} until
/// `done: true`, then the finished clip is downloaded from the URI in the operation's response.
/// Documented latency is 11s-6min (peak hours) per Google's own docs — this method blocks for that
/// whole span internally (bounded by <see cref="MaxPollDuration"/>) so callers see the same
/// "await and get bytes back" shape every other generation service already has.
///
/// 2026-08-18 — corrected against a live call: `durationSeconds` must be a JSON number, not a
/// string (the API rejects a quoted value with "The value type for `durationSeconds` needs to be
/// a number") — only 4/6/8 are accepted, there is no "10", so a caller asking for 10s gets the
/// nearest supported value (8s) with the actual clip length reported back via
/// <see cref="VideoGenerationResult.ClipDurationMs"/> rather than silently pretending 10s was
/// honored. Re-verify this against the live docs before relying on it if this code goes stale —
/// Veo's supported parameter set has already changed once (the legacy veo-3.0-generate-001 endpoint
/// was retired 2026-06-30 in favor of veo-3.1).
/// </summary>
internal sealed class GeminiVideoGenerationService : IVideoGenerationService
{
    private const string DefaultModel = "veo-3.1-fast-generate-preview";
    private const string BaseUrl = "https://generativelanguage.googleapis.com";
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan MaxPollDuration = TimeSpan.FromMinutes(8);

    private readonly IConfiguration _configuration;
    private readonly ILogger<GeminiVideoGenerationService> _logger;

    public GeminiVideoGenerationService(
        IConfiguration configuration,
        ILogger<GeminiVideoGenerationService> logger)
    {
        _configuration = configuration;
        _logger = logger;
    }

    public async Task<VideoGenerationResult> GenerateVideoAsync(
        string prompt, VideoGenerationOptions options, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var apiKey = options.ApiKeyOverride
            ?? _configuration["Gemini:ApiKey"]
            ?? Environment.GetEnvironmentVariable("GEMINI_API_KEY");

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            _logger.LogWarning("Gemini video generation: no API key configured — returning failure result");
            return Fail(sw, "Gemini API key not configured.");
        }

        var model = string.IsNullOrWhiteSpace(options.Model) ? DefaultModel : options.Model.Trim();
        var durationSeconds = NearestSupportedDuration(options.DurationSeconds);

        try
        {
            using var http = new HttpClient();
            http.DefaultRequestHeaders.Add("x-goog-api-key", apiKey);

            var (operationName, startFailure) = await StartGenerationAsync(http, model, prompt, durationSeconds, ct);
            if (operationName is null) return Fail(sw, startFailure ?? "Could not start video generation.");

            var (videoUri, pollFailure) = await PollUntilDoneAsync(http, operationName, ct);
            if (videoUri is null) return Fail(sw, pollFailure ?? "Video generation did not complete in time.");

            using var response = await http.GetAsync(videoUri, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await response.Content.ReadAsStringAsync(ct);
                _logger.LogWarning("Gemini video download failed Status={Status} Body={Body}",
                    (int)response.StatusCode, Truncate(errorBody));
                return Fail(sw, $"Video download returned {(int)response.StatusCode}: {Truncate(errorBody)}");
            }

            var videoBytes = await response.Content.ReadAsByteArrayAsync(ct);
            sw.Stop();

            _logger.LogInformation(
                "Gemini video generated Model={Model} DurationMs={DurationMs} Bytes={Bytes} ClipSeconds={ClipSeconds}",
                model, sw.ElapsedMilliseconds, videoBytes.Length, durationSeconds);

            return new VideoGenerationResult(
                Success: true, VideoBytes: videoBytes, VideoContentType: "video/mp4",
                Provider: "gemini", DurationMs: sw.ElapsedMilliseconds,
                ClipDurationMs: durationSeconds * 1000L);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Gemini video generation threw an exception");
            return Fail(sw, ex.Message);
        }
    }

    /// <summary>Kicks off generation and returns the operation's resource name (e.g.
    /// "models/veo-3.1-fast-generate-preview/operations/abc123") to poll — null (with a failure
    /// reason) if the start call itself fails.</summary>
    private async Task<(string? OperationName, string? FailureReason)> StartGenerationAsync(
        HttpClient http, string model, string prompt, int durationSeconds, CancellationToken ct)
    {
        var url = $"{BaseUrl}/v1beta/models/{model}:predictLongRunning";
        var requestBody = new
        {
            instances = new[] { new { prompt } },
            parameters = new
            {
                aspectRatio = "16:9",
                durationSeconds,
            },
        };

        var json = JsonSerializer.Serialize(requestBody);
        using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        using var response = await http.PostAsync(url, content, ct);

        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(ct);
            _logger.LogWarning("Gemini video generation start failed Status={Status} Body={Body}",
                (int)response.StatusCode, Truncate(errorBody));
            return (null, $"Veo API returned {(int)response.StatusCode}: {Truncate(errorBody)}");
        }

        var responseJson = await response.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(responseJson);
        var name = doc.RootElement.TryGetProperty("name", out var nameEl) ? nameEl.GetString() : null;
        return string.IsNullOrWhiteSpace(name)
            ? (null, "Veo API did not return an operation name.")
            : (name, null);
    }

    /// <summary>Polls the operation until done, bounded by <see cref="MaxPollDuration"/>. Returns
    /// the generated clip's download URI on success, null (with a failure reason) otherwise.</summary>
    private async Task<(string? VideoUri, string? FailureReason)> PollUntilDoneAsync(
        HttpClient http, string operationName, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + MaxPollDuration;
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(PollInterval, ct);

            var url = $"{BaseUrl}/v1beta/{operationName}";
            using var response = await http.GetAsync(url, ct);
            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await response.Content.ReadAsStringAsync(ct);
                _logger.LogWarning("Gemini video operation poll failed Status={Status} Body={Body}",
                    (int)response.StatusCode, Truncate(errorBody));
                return (null, $"Polling Veo returned {(int)response.StatusCode}: {Truncate(errorBody)}");
            }

            var responseJson = await response.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(responseJson);
            var isDone = doc.RootElement.TryGetProperty("done", out var doneEl) && doneEl.ValueKind == JsonValueKind.True;
            if (!isDone) continue;

            if (doc.RootElement.TryGetProperty("error", out var errorEl))
            {
                var message = errorEl.TryGetProperty("message", out var msgEl) ? msgEl.GetString() : "unknown error";
                return (null, $"Veo reported a generation error: {message}");
            }

            var generateVideoResponse = doc.RootElement
                .GetPropertyOrDefault("response")
                ?.GetPropertyOrDefault("generateVideoResponse");
            var samples = generateVideoResponse?.GetPropertyOrDefault("generatedSamples");

            string? uri = null;
            if (samples is { ValueKind: JsonValueKind.Array } samplesEl && samplesEl.GetArrayLength() > 0)
            {
                uri = samplesEl[0].GetPropertyOrDefault("video")?.GetPropertyOrDefault("uri")?.GetString();
            }

            if (!string.IsNullOrWhiteSpace(uri))
                return (uri, null);

            // No sample came back — Veo's safety filter (RAI = "responsible AI") can silently
            // drop a clip instead of erroring. Surface the actual reason when present so a blocked
            // prompt is diagnosable instead of a generic "may have been blocked" guess.
            var filteredCount = generateVideoResponse?.GetPropertyOrDefault("raiMediaFilteredCount");
            var filteredReasons = generateVideoResponse?.GetPropertyOrDefault("raiMediaFilteredReasons");
            if (filteredReasons is { ValueKind: JsonValueKind.Array } reasonsEl && reasonsEl.GetArrayLength() > 0)
            {
                var reasonText = string.Join("; ", reasonsEl.EnumerateArray().Select(r => r.GetString()));
                _logger.LogWarning("Gemini video generation blocked by safety filter: {Reasons}", reasonText);
                return (null, $"Veo blocked this prompt: {reasonText}");
            }

            _logger.LogWarning(
                "Gemini video generation returned no sample and no RAI reason. FilteredCount={FilteredCount} RawResponse={RawResponse}",
                filteredCount?.ToString() ?? "null", Truncate(responseJson));
            return (null, "Veo finished but returned no video URI — the prompt may have been blocked.");
        }

        return (null, $"Video generation did not finish within {MaxPollDuration.TotalMinutes:0} minutes.");
    }

    /// <summary>Veo only accepts "4"/"6"/"8" second clips (verified 2026-08-17, see class doc
    /// comment) — rounds the requested duration to the nearest supported value rather than sending
    /// an unsupported number and getting a hard-to-diagnose 400.</summary>
    private static int NearestSupportedDuration(int requestedSeconds)
    {
        int[] supported = [4, 6, 8];
        return supported.OrderBy(s => Math.Abs(s - requestedSeconds)).First();
    }

    private static string Truncate(string text) => text.Length > 300 ? text[..300] : text;

    private static VideoGenerationResult Fail(Stopwatch sw, string reason) =>
        new(Success: false, VideoBytes: null, VideoContentType: "video/mp4",
            Provider: "gemini", DurationMs: sw.ElapsedMilliseconds, FailureReason: reason);
}

internal static class JsonElementExtensions
{
    public static JsonElement? GetPropertyOrDefault(this JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : null;

    public static JsonElement? GetPropertyOrDefault(this JsonElement? element, string name) =>
        element?.GetPropertyOrDefault(name);
}
