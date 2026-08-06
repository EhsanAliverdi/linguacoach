using System.Diagnostics;
using System.Text.Json;
using LinguaCoach.Application.Ai;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace LinguaCoach.Infrastructure.Images;

/// <summary>
/// Calls the Gemini image generation API (POST /v1beta/models/{model}:generateContent with an
/// image response). Returns image/png. On any failure returns ImageGenerationResult with
/// Success=false — never throws. Activated only when ImageProviderResolver selects the "gemini"
/// provider. Mirrors <see cref="LinguaCoach.Infrastructure.Speaking.GeminiTextToSpeechService"/>'s
/// generateContent/inlineData shape exactly.
///
/// The old Imagen family (imagen-4.0-*, called via the separate :predict endpoint) is deprecated
/// and, as of 2026-08, already returns 404 "no longer available to new users" for fresh API keys
/// — Google's own docs point new integrations at gemini-2.5-flash-image ("Nano Banana") instead,
/// which shares the same generateContent/inlineData request-response shape already used for TTS.
/// </summary>
internal sealed class GeminiImageGenerationService : IImageGenerationService
{
    private const string DefaultModel = "gemini-2.5-flash-image";
    private const string BaseUrl = "https://generativelanguage.googleapis.com";

    private readonly IConfiguration _configuration;
    private readonly ILogger<GeminiImageGenerationService> _logger;

    public GeminiImageGenerationService(
        IConfiguration configuration,
        ILogger<GeminiImageGenerationService> logger)
    {
        _configuration = configuration;
        _logger = logger;
    }

    public async Task<ImageGenerationResult> GenerateImageAsync(
        string prompt, ImageGenerationOptions options, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var apiKey = options.ApiKeyOverride
            ?? _configuration["Gemini:ApiKey"]
            ?? Environment.GetEnvironmentVariable("GEMINI_API_KEY");

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            _logger.LogWarning("Gemini image generation: no API key configured — returning failure result");
            return Fail(sw, "Gemini API key not configured.");
        }

        var model = string.IsNullOrWhiteSpace(options.Model) ? DefaultModel : options.Model.Trim();

        try
        {
            using var http = new HttpClient();
            http.DefaultRequestHeaders.Add("x-goog-api-key", apiKey);

            return IsImagenModel(model)
                ? await GenerateViaImagenPredictAsync(http, model, prompt, sw, ct)
                : await GenerateViaGenerateContentAsync(http, model, prompt, sw, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Gemini image generation threw an exception");
            return Fail(sw, ex.Message);
        }
    }

    /// <summary>gemini-*-image models (e.g. gemini-2.5-flash-image, "Nano Banana") — multimodal
    /// generateContent endpoint, image returned as an inlineData part.</summary>
    private async Task<ImageGenerationResult> GenerateViaGenerateContentAsync(
        HttpClient http, string model, string prompt, Stopwatch sw, CancellationToken ct)
    {
        var url = $"{BaseUrl}/v1beta/models/{model}:generateContent";

        var requestBody = new
        {
            contents = new[]
            {
                new { parts = new[] { new { text = prompt } } }
            },
            generationConfig = new
            {
                responseModalities = new[] { "IMAGE" },
            },
        };

        var json = JsonSerializer.Serialize(requestBody);
        using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        using var response = await http.PostAsync(url, content, ct);

        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(ct);
            _logger.LogWarning("Gemini image generation failed Status={Status} Body={Body}",
                (int)response.StatusCode, errorBody);
            return Fail(sw, $"Gemini image API returned {(int)response.StatusCode}: {Truncate(errorBody)}");
        }

        var responseJson = await response.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(responseJson);

        // Gemini returns: candidates[0].content.parts[*].inlineData.data (base64 PNG) — scan
        // parts since a text part can precede the image part in the response.
        string? base64Image = null;
        foreach (var part in doc.RootElement.GetProperty("candidates")[0].GetProperty("content").GetProperty("parts").EnumerateArray())
        {
            if (part.TryGetProperty("inlineData", out var inlineData) && inlineData.TryGetProperty("data", out var dataEl))
            {
                base64Image = dataEl.GetString();
                break;
            }
        }

        if (string.IsNullOrWhiteSpace(base64Image))
            return Fail(sw, "Gemini image generation: empty image data in response.");

        var imageBytes = Convert.FromBase64String(base64Image);
        sw.Stop();

        _logger.LogInformation(
            "Gemini image generated (generateContent) Model={Model} DurationMs={DurationMs} Bytes={Bytes}",
            model, sw.ElapsedMilliseconds, imageBytes.Length);

        return new ImageGenerationResult(
            Success: true, ImageBytes: imageBytes, ImageContentType: "image/png",
            Provider: "gemini", DurationMs: sw.ElapsedMilliseconds);
    }

    /// <summary>imagen-4.0-* models — the dedicated Imagen predict endpoint (different request/
    /// response shape from generateContent). A prior session's code comment claimed this family
    /// 404s "no longer available to new users" for fresh API keys — kept as a real, tested code
    /// path rather than assumed dead, since that claim was never re-verified against this app's
    /// actual working key. See <see cref="Fail"/> path for the honest failure if it really is
    /// unavailable to this key.</summary>
    private async Task<ImageGenerationResult> GenerateViaImagenPredictAsync(
        HttpClient http, string model, string prompt, Stopwatch sw, CancellationToken ct)
    {
        var url = $"{BaseUrl}/v1beta/models/{model}:predict";

        var requestBody = new
        {
            instances = new[] { new { prompt } },
            parameters = new { sampleCount = 1 },
        };

        var json = JsonSerializer.Serialize(requestBody);
        using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        using var response = await http.PostAsync(url, content, ct);

        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(ct);
            _logger.LogWarning("Imagen predict failed Status={Status} Model={Model} Body={Body}",
                (int)response.StatusCode, model, errorBody);
            return Fail(sw, $"Imagen predict API returned {(int)response.StatusCode}: {Truncate(errorBody)}");
        }

        var responseJson = await response.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(responseJson);

        // Imagen returns: predictions[0].bytesBase64Encoded (base64 PNG/JPEG).
        if (!doc.RootElement.TryGetProperty("predictions", out var predictions) || predictions.GetArrayLength() == 0)
            return Fail(sw, "Imagen predict: no predictions in response.");

        var base64Image = predictions[0].TryGetProperty("bytesBase64Encoded", out var dataEl) ? dataEl.GetString() : null;
        if (string.IsNullOrWhiteSpace(base64Image))
            return Fail(sw, "Imagen predict: empty image data in response.");

        var imageBytes = Convert.FromBase64String(base64Image);
        sw.Stop();

        _logger.LogInformation(
            "Gemini image generated (Imagen predict) Model={Model} DurationMs={DurationMs} Bytes={Bytes}",
            model, sw.ElapsedMilliseconds, imageBytes.Length);

        return new ImageGenerationResult(
            Success: true, ImageBytes: imageBytes, ImageContentType: "image/png",
            Provider: "gemini", DurationMs: sw.ElapsedMilliseconds);
    }

    private static bool IsImagenModel(string modelName) =>
        modelName.StartsWith("imagen-", StringComparison.OrdinalIgnoreCase);

    private static string Truncate(string text) => text.Length > 300 ? text[..300] : text;

    private static ImageGenerationResult Fail(Stopwatch sw, string reason) =>
        new(Success: false, ImageBytes: null, ImageContentType: "image/png",
            Provider: "gemini", DurationMs: sw.ElapsedMilliseconds, FailureReason: reason);
}
