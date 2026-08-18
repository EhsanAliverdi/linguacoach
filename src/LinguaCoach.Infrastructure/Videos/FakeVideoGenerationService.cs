using System.Diagnostics;
using LinguaCoach.Application.Ai;
using Microsoft.Extensions.Logging;

namespace LinguaCoach.Infrastructure.Videos;

/// <summary>Deterministic placeholder for tests/dev — unlike
/// <c>FakeImageGenerationService</c>'s hand-rolled-but-genuinely-valid PNG, a real playable MP4
/// container is far too complex to hand-roll usefully here, so this returns small deterministic
/// bytes (seeded from the prompt, so different prompts differ) with a plausible
/// <c>video/mp4</c> content type. Good enough to exercise the generate → store → persist pipeline
/// end to end without a real API key; not a playable video.</summary>
internal sealed class FakeVideoGenerationService : IVideoGenerationService
{
    /// <summary>Test hook: a prompt containing this marker simulates a failed generation with a
    /// deliberately long (&gt;200 char) failure reason — used to regression-test
    /// <c>GeneratedMediaAssetService.TruncateFailureReason</c> without needing a real Veo call.</summary>
    public const string SimulateLongFailureMarker = "__SIMULATE_LONG_FAILURE_REASON__";

    private readonly ILogger<FakeVideoGenerationService> _logger;

    public FakeVideoGenerationService(ILogger<FakeVideoGenerationService> logger) => _logger = logger;

    public Task<VideoGenerationResult> GenerateVideoAsync(
        string prompt, VideoGenerationOptions options, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();

        if (prompt.Contains(SimulateLongFailureMarker, StringComparison.Ordinal))
        {
            return Task.FromResult(new VideoGenerationResult(
                Success: false, VideoBytes: null, VideoContentType: "video/mp4",
                Provider: "Fake", DurationMs: sw.ElapsedMilliseconds,
                FailureReason: new string('x', 350)));
        }

        var seed = BitConverter.GetBytes(prompt.GetHashCode());
        var bytes = Enumerable.Range(0, 64).Select(i => seed[i % seed.Length]).ToArray();
        sw.Stop();

        _logger.LogInformation(
            "Fake video generated Provider={Provider} DurationMs={DurationMs} Bytes={Bytes}",
            "Fake", sw.ElapsedMilliseconds, bytes.Length);

        return Task.FromResult(new VideoGenerationResult(
            Success: true,
            VideoBytes: bytes,
            VideoContentType: "video/mp4",
            Provider: "Fake",
            DurationMs: sw.ElapsedMilliseconds,
            ClipDurationMs: options.DurationSeconds * 1000L));
    }
}
