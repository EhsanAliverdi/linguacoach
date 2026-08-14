using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using LinguaCoach.Application.Speaking;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace LinguaCoach.Infrastructure.Speaking;

/// <summary>
/// Calls the Gemini TTS API (POST /v1beta/models/{model}:generateContent with audio response).
/// Returns audio/wav. On any failure returns TtsResult with Success=false — never throws.
/// Activated only when TtsProviderResolver selects the "gemini" provider.
/// </summary>
internal sealed class GeminiTextToSpeechService : ITextToSpeechService
{
    private const string DefaultModel = "gemini-2.5-flash-preview-tts";
    private const string DefaultVoice = "Kore";
    private const string BaseUrl = "https://generativelanguage.googleapis.com";

    // Two prebuilt Gemini voices with an audibly distinct timbre (one lower/male-leaning, one
    // higher/female-leaning) — used for the 1st and 2nd speaker detected in a dialogue transcript.
    // Gemini's multiSpeakerVoiceConfig supports at most 2 speakers per call.
    private static readonly string[] DialogueVoices = ["Kore", "Puck"];

    // Matches a dialogue transcript line like "Sara: Hi, I'm Sara." — the speaker label becomes
    // both the multiSpeakerVoiceConfig "speaker" key and stays verbatim in the text Gemini reads,
    // per Google's documented multi-speaker TTS convention.
    private static readonly Regex DialogueLine = new(
        @"^\s*([A-Za-z][A-Za-z0-9 '\-]{0,29}):\s*(.+)$", RegexOptions.Compiled);

    private readonly IConfiguration _configuration;
    private readonly ILogger<GeminiTextToSpeechService> _logger;

    public GeminiTextToSpeechService(
        IConfiguration configuration,
        ILogger<GeminiTextToSpeechService> logger)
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
            ?? _configuration["Gemini:ApiKey"]
            ?? Environment.GetEnvironmentVariable("GEMINI_API_KEY");

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            _logger.LogWarning("Gemini TTS: no API key configured — returning failure result");
            return Fail(options, sw, "Gemini API key not configured.");
        }

        var configuredModel = string.IsNullOrWhiteSpace(options.Model) ? DefaultModel : options.Model.Trim();
        var model = IsGeminiTtsModel(configuredModel) ? configuredModel : DefaultModel;
        if (!string.Equals(configuredModel, model, StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogWarning(
                "Gemini TTS configured with non-TTS model {ConfiguredModel}; using {DefaultModel} instead.",
                configuredModel,
                DefaultModel);
        }

        var voice = options.Voice ?? DefaultVoice;
        var speakers = DetectDialogueSpeakers(text);

        try
        {
            using var http = new HttpClient();
            http.DefaultRequestHeaders.Add("x-goog-api-key", apiKey);
            var url = $"{BaseUrl}/v1beta/models/{model}:generateContent";

            object requestBody;
            if (speakers is { Count: >= 2 })
            {
                // A real back-and-forth exchange read by one flat voice sounds robotic and
                // unnatural (2026-08-05 finding — see the AEF Starter media review). When the
                // transcript is speaker-labeled ("Name: line", 2+ distinct names), use Gemini's
                // multi-speaker synthesis instead — one distinct voice per speaker, both reading
                // from the same transcript in one call so turn-taking timing stays natural.
                var ttsPrompt = $"TTS the following conversation naturally, as a real back-and-forth exchange between the speakers, exactly as written — do not add, remove, summarize, or translate anything:\n\n{text}";
                requestBody = new
                {
                    contents = new[] { new { parts = new[] { new { text = ttsPrompt } } } },
                    model,
                    generationConfig = new
                    {
                        responseModalities = new[] { "AUDIO" },
                        speechConfig = new
                        {
                            multiSpeakerVoiceConfig = new
                            {
                                speakerVoiceConfigs = speakers.Select((speaker, i) => new
                                {
                                    speaker,
                                    voiceConfig = new
                                    {
                                        prebuiltVoiceConfig = new { voiceName = DialogueVoices[i % DialogueVoices.Length] }
                                    }
                                }).ToArray()
                            }
                        }
                    }
                };
            }
            else
            {
                var ttsPrompt = $"Read the following transcript aloud exactly as natural workplace English audio. Do not add, remove, summarize, translate, or answer anything.\n\nTranscript:\n{text}";
                requestBody = new
                {
                    contents = new[] { new { parts = new[] { new { text = ttsPrompt } } } },
                    model,
                    generationConfig = new
                    {
                        responseModalities = new[] { "AUDIO" },
                        speechConfig = new
                        {
                            voiceConfig = new
                            {
                                prebuiltVoiceConfig = new { voiceName = voice }
                            }
                        }
                    }
                };
            }

            var json = JsonSerializer.Serialize(requestBody);
            using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
            using var response = await http.PostAsync(url, content, ct);

            if (!response.IsSuccessStatusCode)
            {
                var errorBody = await response.Content.ReadAsStringAsync(ct);
                _logger.LogWarning("Gemini TTS failed Status={Status} Body={Body}",
                    (int)response.StatusCode, errorBody);
                return Fail(options, sw, $"Gemini TTS API returned {(int)response.StatusCode}.");
            }

            var responseJson = await response.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(responseJson);

            // Gemini returns: candidates[0].content.parts[0].inlineData.data (base64 PCM)
            var base64Audio = doc.RootElement
                .GetProperty("candidates")[0]
                .GetProperty("content")
                .GetProperty("parts")[0]
                .GetProperty("inlineData")
                .GetProperty("data")
                .GetString();

            if (string.IsNullOrWhiteSpace(base64Audio))
                return Fail(options, sw, "Gemini TTS: empty audio data in response.");

            var pcmBytes = Convert.FromBase64String(base64Audio);
            var wavBytes = PcmToWav(pcmBytes, sampleRate: 24000, channels: 1, bitsPerSample: 16);

            sw.Stop();
            _logger.LogInformation(
                "Gemini TTS generated audio Voice={Voice} DurationMs={DurationMs} Bytes={Bytes}",
                voice, sw.ElapsedMilliseconds, wavBytes.Length);

            return new TtsResult(
                Success: true,
                AudioBytes: wavBytes,
                AudioContentType: "audio/wav",
                Provider: "gemini",
                Voice: voice,
                DurationMs: sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Gemini TTS threw an exception Voice={Voice}", voice);
            return Fail(options, sw, ex.Message);
        }
    }

    private static TtsResult Fail(TextToSpeechOptions options, Stopwatch sw, string reason) =>
        new(Success: false, AudioBytes: null, AudioContentType: "audio/wav",
            Provider: "gemini", Voice: options.Voice ?? DefaultVoice,
            DurationMs: sw.ElapsedMilliseconds, FailureReason: reason);

    /// <summary>Returns the distinct speaker labels found in transcript order (first appearance
    /// first), capped at Gemini's 2-speaker multi-speaker limit — or null if the transcript
    /// doesn't look like a labeled dialogue (fewer than 2 lines matched, or only 1 distinct
    /// speaker, e.g. a single-person monologue that should stay single-voice).</summary>
    internal static IReadOnlyList<string>? DetectDialogueSpeakers(string text)
    {
        var speakers = new List<string>();
        var matchedLines = 0;

        foreach (var rawLine in text.Split('\n'))
        {
            var match = DialogueLine.Match(rawLine.Trim());
            if (!match.Success) continue;

            matchedLines++;
            var speaker = match.Groups[1].Value.Trim();
            if (!speakers.Contains(speaker, StringComparer.Ordinal))
                speakers.Add(speaker);
        }

        if (matchedLines < 2 || speakers.Count < 2) return null;
        return speakers.Count > 2 ? speakers[..2] : speakers;
    }

    private static bool IsGeminiTtsModel(string modelName) =>
        modelName.Contains("-tts", StringComparison.OrdinalIgnoreCase);

    private static byte[] PcmToWav(byte[] pcm, int sampleRate, int channels, int bitsPerSample)
    {
        var byteRate = sampleRate * channels * bitsPerSample / 8;
        var blockAlign = channels * bitsPerSample / 8;
        using var ms = new System.IO.MemoryStream();
        using var bw = new System.IO.BinaryWriter(ms);
        bw.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
        bw.Write(36 + pcm.Length);
        bw.Write(System.Text.Encoding.ASCII.GetBytes("WAVE"));
        bw.Write(System.Text.Encoding.ASCII.GetBytes("fmt "));
        bw.Write(16);          // chunk size
        bw.Write((short)1);    // PCM
        bw.Write((short)channels);
        bw.Write(sampleRate);
        bw.Write(byteRate);
        bw.Write((short)blockAlign);
        bw.Write((short)bitsPerSample);
        bw.Write(System.Text.Encoding.ASCII.GetBytes("data"));
        bw.Write(pcm.Length);
        bw.Write(pcm);
        return ms.ToArray();
    }
}
