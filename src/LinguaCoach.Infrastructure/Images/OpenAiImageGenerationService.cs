using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json;
using LinguaCoach.Application.Ai;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace LinguaCoach.Infrastructure.Images;

/// <summary>
/// Calls the OpenAI image generation API (POST /v1/images/generations).
/// Returns image/png. On any failure returns ImageGenerationResult with Success=false — never
/// throws. Activated only when ImageProviderResolver selects the "openai" provider. Mirrors
/// <c>OpenAiTextToSpeechService</c>'s shape exactly.
/// </summary>
internal sealed class OpenAiImageGenerationService : IImageGenerationService
{
    private const string DefaultModel = "gpt-image-1";
    private const string ApiUrl = "https://api.openai.com/v1/images/generations";

    private readonly IConfiguration _configuration;
    private readonly ILogger<OpenAiImageGenerationService> _logger;

    public OpenAiImageGenerationService(
        IConfiguration configuration,
        ILogger<OpenAiImageGenerationService> logger)
    {
        _configuration = configuration;
        _logger = logger;
    }

    public async Task<ImageGenerationResult> GenerateImageAsync(
        string prompt, ImageGenerationOptions options, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var apiKey = options.ApiKeyOverride
            ?? _configuration["OpenAi:ApiKey"]
            ?? Environment.GetEnvironmentVariable("OPENAI_API_KEY");

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            _logger.LogWarning("OpenAI image generation: no API key configured — returning failure result");
            return Fail(sw, "OpenAI API key not configured.");
        }

        var model = options.Model ?? DefaultModel;

        try
        {
            using var http = new HttpClient();
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

            // gpt-image-1 always returns b64_json and rejects an explicit response_format param
            // (that's a dall-e-2/3-only option) — only send it for non-gpt-image-1 models.
            object requestBody = IsGptImageModel(model)
                ? new { model, prompt, n = 1, size = "1024x1024" }
                : new { model, prompt, n = 1, size = "1024x1024", response_format = "b64_json" };

            var body = JsonSerializer.Serialize(requestBody);

            using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
            using var response = await http.PostAsync(ApiUrl, content, ct);

            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await response.Content.ReadAsStringAsync(ct);
                _logger.LogWarning(
                    "OpenAI image generation failed Status={Status} Body={Body}",
                    (int)response.StatusCode, errorBody);
                return Fail(sw, $"OpenAI image API returned {(int)response.StatusCode}: {(errorBody.Length > 300 ? errorBody[..300] : errorBody)}");
            }

            var responseJson = await response.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(responseJson);
            var base64Image = doc.RootElement.GetProperty("data")[0].GetProperty("b64_json").GetString();

            if (string.IsNullOrWhiteSpace(base64Image))
                return Fail(sw, "OpenAI image generation: empty image data in response.");

            var imageBytes = Convert.FromBase64String(base64Image);
            sw.Stop();

            _logger.LogInformation(
                "OpenAI image generated DurationMs={DurationMs} Bytes={Bytes}",
                sw.ElapsedMilliseconds, imageBytes.Length);

            return new ImageGenerationResult(
                Success: true,
                ImageBytes: imageBytes,
                ImageContentType: "image/png",
                Provider: "openai",
                DurationMs: sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "OpenAI image generation threw an exception");
            return Fail(sw, ex.Message);
        }
    }

    // Chat-based image editing needs an input-image-capable endpoint (OpenAI's is
    // /v1/images/edits, a different multipart request shape from generations, not wired up here) —
    // fail clearly rather than silently ignoring the reference image. Gemini (gemini-2.5-flash-image,
    // "Nano Banana") is the supported provider for this feature; see GeminiImageGenerationService.
    public Task<ImageEditResult> EditImageAsync(
        IReadOnlyList<ImageEditTurn> history, string message, byte[] referenceImageBytes,
        string referenceImageContentType, ImageGenerationOptions options, CancellationToken ct = default)
    {
        return Task.FromResult(new ImageEditResult(
            Success: false, ImageBytes: null, ImageContentType: "image/png", ResponseText: null,
            Provider: "openai", DurationMs: 0,
            FailureReason: "Chat-based image editing isn't supported with the OpenAI provider yet — switch AI Config → Media Generation to Gemini (gemini-2.5-flash-image)."));
    }

    private static ImageGenerationResult Fail(Stopwatch sw, string reason) =>
        new(Success: false, ImageBytes: null, ImageContentType: "image/png",
            Provider: "openai", DurationMs: sw.ElapsedMilliseconds, FailureReason: reason);

    private static bool IsGptImageModel(string modelName) =>
        modelName.StartsWith("gpt-image", StringComparison.OrdinalIgnoreCase);
}
