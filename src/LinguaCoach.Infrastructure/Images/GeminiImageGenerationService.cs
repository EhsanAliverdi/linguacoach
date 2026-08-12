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

        // A 200 response with no candidates (e.g. the prompt was blocked by Gemini's safety
        // filter) has no "candidates" key at all — GetProperty would throw KeyNotFoundException
        // and surface as an opaque "the given key was not present" failure reason. Check first so
        // a blocked prompt fails with a reason an admin can actually act on.
        if (!doc.RootElement.TryGetProperty("candidates", out var candidatesEl) || candidatesEl.GetArrayLength() == 0)
        {
            var blockReason = doc.RootElement.TryGetProperty("promptFeedback", out var feedback)
                && feedback.TryGetProperty("blockReason", out var reasonEl) ? reasonEl.GetString() : null;
            return Fail(sw, blockReason is not null
                ? $"Gemini blocked this prompt ({blockReason}) — try rephrasing it."
                : "Gemini image generation: no candidates in response.");
        }

        // Gemini returns: candidates[0].content.parts[*].inlineData.data (base64 PNG) — scan
        // parts since a text part can precede the image part in the response. A candidate can
        // exist with no "content" at all (e.g. finishReason "SAFETY"/"PROHIBITED_CONTENT" cut the
        // response short) — check before indexing so that surfaces as a clear failure reason too.
        var firstCandidate = candidatesEl[0];
        if (!firstCandidate.TryGetProperty("content", out var contentEl) || !contentEl.TryGetProperty("parts", out var partsEl))
        {
            var finishReason = firstCandidate.TryGetProperty("finishReason", out var finishEl) ? finishEl.GetString() : null;
            return Fail(sw, finishReason is not null
                ? $"Gemini did not return an image ({finishReason}) — try rephrasing the prompt."
                : "Gemini image generation: no content in response candidate.");
        }

        string? base64Image = null;
        foreach (var part in partsEl.EnumerateArray())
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

    /// <summary>gemini-*-image models ("Nano Banana") natively accept an input image alongside
    /// text in the same generateContent request and return an edited image — this is the whole
    /// mechanism behind the Media Editor's chat-based image edit. History turns are replayed as
    /// alternating user/model text-only parts (conversational context only); the actual image
    /// being edited is attached as inlineData on the final user turn.</summary>
    public async Task<ImageEditResult> EditImageAsync(
        IReadOnlyList<ImageEditTurn> history, string message, byte[] referenceImageBytes,
        string referenceImageContentType, ImageGenerationOptions options, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var apiKey = options.ApiKeyOverride
            ?? _configuration["Gemini:ApiKey"]
            ?? Environment.GetEnvironmentVariable("GEMINI_API_KEY");

        if (string.IsNullOrWhiteSpace(apiKey))
            return FailEdit(sw, "Gemini API key not configured.");

        var model = string.IsNullOrWhiteSpace(options.Model) ? DefaultModel : options.Model.Trim();
        if (IsImagenModel(model))
            return FailEdit(sw, "Image chat-editing needs a gemini-*-image model (e.g. gemini-2.5-flash-image) — Imagen models don't accept an input image. Change the model under AI Config → Media Generation.");

        try
        {
            using var http = new HttpClient();
            http.DefaultRequestHeaders.Add("x-goog-api-key", apiKey);

            var url = $"{BaseUrl}/v1beta/models/{model}:generateContent";
            var contents = new List<object>(history.Count + 1);
            foreach (var turn in history)
            {
                contents.Add(new { role = turn.Role, parts = new object[] { new { text = turn.Text } } });
            }
            contents.Add(new
            {
                role = "user",
                parts = new object[]
                {
                    new { text = message },
                    new { inlineData = new { mimeType = referenceImageContentType, data = Convert.ToBase64String(referenceImageBytes) } },
                },
            });

            var requestBody = new
            {
                contents,
                generationConfig = new { responseModalities = new[] { "IMAGE", "TEXT" } },
            };

            var json = JsonSerializer.Serialize(requestBody);
            using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
            using var response = await http.PostAsync(url, content, ct);

            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await response.Content.ReadAsStringAsync(ct);
                _logger.LogWarning("Gemini image edit failed Status={Status} Body={Body}",
                    (int)response.StatusCode, errorBody);
                return FailEdit(sw, $"Gemini image API returned {(int)response.StatusCode}: {Truncate(errorBody)}");
            }

            var responseJson = await response.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(responseJson);

            if (!doc.RootElement.TryGetProperty("candidates", out var candidatesEl) || candidatesEl.GetArrayLength() == 0)
            {
                var blockReason = doc.RootElement.TryGetProperty("promptFeedback", out var feedback)
                    && feedback.TryGetProperty("blockReason", out var reasonEl) ? reasonEl.GetString() : null;
                return FailEdit(sw, blockReason is not null
                    ? $"Gemini blocked this edit ({blockReason}) — try rephrasing it."
                    : "Gemini image edit: no candidates in response.");
            }

            var firstCandidate = candidatesEl[0];
            if (!firstCandidate.TryGetProperty("content", out var contentEl) || !contentEl.TryGetProperty("parts", out var partsEl))
            {
                var finishReason = firstCandidate.TryGetProperty("finishReason", out var finishEl) ? finishEl.GetString() : null;
                return FailEdit(sw, finishReason is not null
                    ? $"Gemini did not return an edited image ({finishReason}) — try rephrasing the instruction."
                    : "Gemini image edit: no content in response candidate.");
            }

            string? base64Image = null;
            string? responseText = null;
            foreach (var part in partsEl.EnumerateArray())
            {
                if (base64Image is null && part.TryGetProperty("inlineData", out var inlineData) && inlineData.TryGetProperty("data", out var dataEl))
                    base64Image = dataEl.GetString();
                else if (responseText is null && part.TryGetProperty("text", out var textEl))
                    responseText = textEl.GetString();
            }

            if (string.IsNullOrWhiteSpace(base64Image))
                return FailEdit(sw, "Gemini image edit: empty image data in response.");

            var imageBytes = Convert.FromBase64String(base64Image);
            sw.Stop();

            _logger.LogInformation(
                "Gemini image edited Model={Model} DurationMs={DurationMs} Bytes={Bytes}",
                model, sw.ElapsedMilliseconds, imageBytes.Length);

            return new ImageEditResult(
                Success: true, ImageBytes: imageBytes, ImageContentType: "image/png",
                ResponseText: responseText, Provider: "gemini", DurationMs: sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Gemini image edit threw an exception");
            return FailEdit(sw, ex.Message);
        }
    }

    private static ImageEditResult FailEdit(Stopwatch sw, string reason) =>
        new(Success: false, ImageBytes: null, ImageContentType: "image/png",
            ResponseText: null, Provider: "gemini", DurationMs: sw.ElapsedMilliseconds, FailureReason: reason);

    private static bool IsImagenModel(string modelName) =>
        modelName.StartsWith("imagen-", StringComparison.OrdinalIgnoreCase);

    private static string Truncate(string text) => text.Length > 300 ? text[..300] : text;

    private static ImageGenerationResult Fail(Stopwatch sw, string reason) =>
        new(Success: false, ImageBytes: null, ImageContentType: "image/png",
            Provider: "gemini", DurationMs: sw.ElapsedMilliseconds, FailureReason: reason);
}
