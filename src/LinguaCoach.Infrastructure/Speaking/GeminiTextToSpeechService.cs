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
        // Prompt mode is a free-form generation brief (purpose/script/delivery instructions), not
        // a literal dialogue transcript — dialogue-speaker detection would misfire on a brief that
        // happens to contain "Label:" lines (e.g. "Purpose:", "Script:"), so it's only attempted
        // outside prompt mode.
        var speakers = options.PromptMode ? null : DetectDialogueSpeakers(text);

        try
        {
            using var http = new HttpClient
            {
                // HttpClient's 100s default was fine for a short listening-exercise line, but a
                // prompt-mode script long enough to carry multiple vocabulary passes and several
                // named pauses (2026-08-20 finding: a real 6-item, two-pass A1 vocabulary drill)
                // legitimately takes Gemini's TTS model longer than that to synthesize server-side
                // in one blocking call — it was hitting "HttpClient.Timeout of 100 seconds
                // elapsing" well before Gemini itself ever returned a 4xx/5xx.
                Timeout = TimeSpan.FromMinutes(4),
            };
            http.DefaultRequestHeaders.Add("x-goog-api-key", apiKey);
            var url = $"{BaseUrl}/v1beta/models/{model}:generateContent";

            if (options.PromptMode)
            {
                return await GeneratePromptModeAsync(http, url, model, voice, text, sw, ct);
            }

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

    private static TtsResult FailWith(string voice, Stopwatch sw, string reason) =>
        new(Success: false, AudioBytes: null, AudioContentType: "audio/wav",
            Provider: "gemini", Voice: voice, DurationMs: sw.ElapsedMilliseconds, FailureReason: reason);

    /// <summary>Handles a prompt-mode ("free-form generation brief") request with an automatic
    /// fallback retry. 2026-08-20 finding: Gemini's TTS preview model is narrow and, worse,
    /// non-deterministic about it — the exact same brief can 400 with "Model tried to generate
    /// text, but it should only be used for TTS" on one call and synthesize cleanly on the next; it
    /// can also return a 200 with an empty candidate and no `content`/`parts` at all
    /// (<c>finishReason</c> like <c>OTHER</c>/<c>SAFETY</c>/<c>RECITATION</c>) — a softer refusal
    /// with no error status to key off. Confirmed by direct testing (not just theory): a 3rd retry
    /// (re-trying the same framed text again) bought nothing for prompts asking the model to
    /// compose original content or describing pause timing in prose rather than literal
    /// <c>[pause N seconds]</c> markers in a transcript — those failed 3/3 attempts. So this tries
    /// the framed version (extracted Script+Instructions when the brief has a "Script:" section, or
    /// a light wrapper otherwise), and ONLY on one of the two known soft-refusal signatures, retries
    /// once with the admin's prompt completely raw — several real free-text prompts that failed
    /// framed synthesized fine unwrapped. Any other failure (auth, quota, a real network error) is
    /// returned immediately without retrying — those won't be fixed by trying again. See
    /// <c>GeneratedMediaAssetService</c>'s prompt-mode doc comment / the 2026-08-20 conversation
    /// for the honest ceiling on this: some free-text shapes (composition requests, prose-described
    /// pause timing) are not reliably synthesizable by this model no matter how the prompt is
    /// framed — this is a real limitation of the underlying provider, not something further prompt
    /// engineering fully solves.</summary>
    private async Task<TtsResult> GeneratePromptModeAsync(
        HttpClient http, string url, string model, string voice, string text, Stopwatch sw, CancellationToken ct)
    {
        var (script, instructions) = PromptModeBriefParser.Parse(text);
        var framedText = script is not null
            ? $"{(instructions is not null ? instructions + "\n\n" : "")}"
                + "Speak only the following transcript aloud, exactly as written, in the given order. "
                + "Do not add, omit, explain, translate, or repeat anything beyond it, and stop "
                + "immediately after the final line — do not continue, restart, or loop.\n\n"
                + $"Transcript:\n{script}"
            : "Generate a single audio narration by following these instructions exactly. Do not "
                + "add any spoken content beyond what they specify, do not repeat any part beyond "
                + "what they call for, and stop the moment they say to stop.\n\n" + text;

        // 2026-08-20 finding: a 3rd attempt (re-trying the framed text a second time) didn't move
        // the needle for prompts Gemini's TTS model structurally dislikes (asking it to compose
        // original content, or describing pause timing in prose rather than literal [pause]
        // markers in a transcript) — those failed all 3 attempts in testing, so the extra ~30-90s
        // of latency and a 3rd billed call bought nothing. Capped at 2: the framed attempt, then
        // the raw prompt unwrapped — that pairing is what actually recovered real failures.
        var attempts = string.Equals(framedText, text, StringComparison.Ordinal)
            ? new[] { framedText }
            : new[] { framedText, text };

        for (var i = 0; i < attempts.Length; i++)
        {
            var requestBody = new
            {
                contents = new[] { new { parts = new[] { new { text = attempts[i] } } } },
                model,
                generationConfig = new
                {
                    responseModalities = new[] { "AUDIO" },
                    speechConfig = new
                    {
                        voiceConfig = new { prebuiltVoiceConfig = new { voiceName = voice } }
                    }
                }
            };

            var (result, errorBody) = await CallGenerateContentAsync(http, url, requestBody, voice, sw, ct);
            if (result is not null)
            {
                _logger.LogInformation(
                    "Gemini TTS generated audio (prompt mode, attempt {Attempt}/{Total}) Voice={Voice} DurationMs={DurationMs} Bytes={Bytes}",
                    i + 1, attempts.Length, voice, result.DurationMs, result.AudioBytes?.Length ?? 0);
                return result;
            }

            _logger.LogWarning("Gemini TTS prompt-mode attempt {Attempt}/{Total} failed Body={Body}",
                i + 1, attempts.Length, errorBody);

            var isSoftRefusal =
                errorBody?.Contains("tried to generate text", StringComparison.OrdinalIgnoreCase) == true
                || errorBody?.Contains("had no content/parts", StringComparison.OrdinalIgnoreCase) == true
                || errorBody?.Contains("empty audio data", StringComparison.OrdinalIgnoreCase) == true;
            if (!isSoftRefusal || i == attempts.Length - 1) break;
        }

        return FailWith(voice, sw, $"Gemini TTS API rejected the prompt after {attempts.Length} attempt(s).");
    }

    /// <summary>Posts one <c>generateContent</c> call and decodes the audio response — shared by
    /// <see cref="GeneratePromptModeAsync"/>'s retry loop. Returns <c>(Result, null)</c> on success
    /// or <c>(null, errorBody)</c> on any failure (never throws for a non-2xx response — those are
    /// reported back to the caller, which decides whether to retry).</summary>
    private static async Task<(TtsResult? Result, string? ErrorBody)> CallGenerateContentAsync(
        HttpClient http, string url, object requestBody, string voice, Stopwatch sw, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(requestBody);
        using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        using var response = await http.PostAsync(url, content, ct);

        if (!response.IsSuccessStatusCode)
            return (null, await response.Content.ReadAsStringAsync(ct));

        var responseJson = await response.Content.ReadAsStringAsync(ct);
        using var doc = JsonDocument.Parse(responseJson);

        // A 2xx response doesn't guarantee the expected shape — Gemini can return HTTP 200 with a
        // candidate that has a `finishReason` (SAFETY, RECITATION, MAX_TOKENS, ...) and no
        // `content`/`parts` at all when it declines to produce audio for the given prompt (2026-08-20
        // finding: this happened for real free-text prompts on the unwrapped retry attempt). Walk
        // the shape defensively via TryGetProperty rather than GetProperty — an absent field is a
        // normal "this attempt didn't produce audio" outcome the retry loop should see as an
        // ErrorBody, not an unhandled KeyNotFoundException that skips the caller's retry/log logic
        // entirely.
        if (!doc.RootElement.TryGetProperty("candidates", out var candidates)
            || candidates.GetArrayLength() == 0)
        {
            return (null, $"no candidates in response: {responseJson}");
        }

        var candidate = candidates[0];
        var finishReason = candidate.TryGetProperty("finishReason", out var fr) ? fr.GetString() : null;

        if (!candidate.TryGetProperty("content", out var candidateContent)
            || !candidateContent.TryGetProperty("parts", out var parts)
            || parts.GetArrayLength() == 0)
        {
            return (null, $"candidate had no content/parts (finishReason={finishReason ?? "none"}): {responseJson}");
        }

        var part = parts[0];
        var base64Audio = part.TryGetProperty("inlineData", out var inlineData)
            && inlineData.TryGetProperty("data", out var dataEl)
                ? dataEl.GetString()
                : null;

        if (string.IsNullOrWhiteSpace(base64Audio))
            return (null, $"empty audio data in response (finishReason={finishReason ?? "none"}): {responseJson}");

        var pcmBytes = Convert.FromBase64String(base64Audio);
        var wavBytes = PcmToWav(pcmBytes, sampleRate: 24000, channels: 1, bitsPerSample: 16);
        sw.Stop();

        return (new TtsResult(
            Success: true, AudioBytes: wavBytes, AudioContentType: "audio/wav",
            Provider: "gemini", Voice: voice, DurationMs: sw.ElapsedMilliseconds), null);
    }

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
