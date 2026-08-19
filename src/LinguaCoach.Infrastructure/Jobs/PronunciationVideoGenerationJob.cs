using LinguaCoach.Application.Lessons;
using Microsoft.Extensions.Logging;
using Quartz;

namespace LinguaCoach.Infrastructure.Jobs;

/// <summary>
/// Phase 4 of video support (2026-08-17, see
/// docs/architecture/2026-08-17-video-media-support.md) — drains the
/// <see cref="Domain.Entities.LessonPronunciationVideo"/> work queue on a schedule. Mirrors
/// <see cref="ImportPackageProcessingJob"/> exactly: a small bounded batch per tick, not the whole
/// queue at once — each Veo call can itself take up to several minutes (see
/// <c>GeminiVideoGenerationService.MaxPollDuration</c>), so a small batch keeps one job execution
/// from running long enough to collide with the next scheduled tick.
///
/// 2026-08-18 — live incident: once the trigger interval (30s) was shortened below typical Veo
/// generation time, "started" fired every ~30s with zero "completed" lines in between. Root
/// caused to two compounding bugs, not one: (1) a failed usage-log insert
/// (<c>GeneratedMediaAssetService.LogUsageAsync</c> — a Veo failure reason >200 chars overflowing
/// <c>ai_usage_logs.failure_reason varchar(200)</c>) left a poisoned entity tracked in the
/// DbContext, so the *next* unrelated SaveChangesAsync in the same request re-threw the same
/// DbUpdateException uncaught, crashing the whole job execution — see
/// <c>GeneratedMediaAssetService.TruncateFailureReason</c>'s fix; (2) this job's own
/// <see cref="Execute"/> had no catch around that, so the crash was silent (no "completed", no
/// logged exception) and — because the crash happened quickly, well under the 30s interval —
/// looked identical to "multiple executions overlapping" in the logs, even though
/// <c>[DisallowConcurrentExecution]</c> may well have been working correctly the whole time. Live
/// spend was NOT double-billed (each crashed tick's Veo call was real and paid for, but no row was
/// ever billed twice for the same generation). Both bugs are fixed; the explicit lock below is
/// kept anyway as defense-in-depth so a genuine overlap (from either cause) fails safe (skips)
/// rather than running two concurrent paid batches — see the architecture doc's "batch job
/// concurrency incident" section for the full incident writeup.
/// </summary>
[DisallowConcurrentExecution]
public sealed class PronunciationVideoGenerationJob : IJob
{
    public const string JobName = "pronunciation-video-generation";

    // Belt-and-suspenders alongside [DisallowConcurrentExecution]: this SemaphoreSlim is scoped
    // to the process (this job class is a singleton-per-type from Quartz's perspective — a new
    // C# object per firing, but the static field is shared across all of them), so even if two
    // Execute() calls somehow overlap, only one proceeds; the other skips this tick outright
    // rather than running a second concurrent batch of paid Veo calls.
    private static readonly SemaphoreSlim RunLock = new(1, 1);

    private readonly ILessonPronunciationVideoGenerationService _service;
    private readonly ILogger<PronunciationVideoGenerationJob> _logger;

    public PronunciationVideoGenerationJob(ILessonPronunciationVideoGenerationService service, ILogger<PronunciationVideoGenerationJob> logger)
    {
        _service = service;
        _logger = logger;
    }

    public async Task Execute(IJobExecutionContext context)
    {
        var ct = context.CancellationToken;
        if (!await RunLock.WaitAsync(0, ct))
        {
            _logger.LogInformation("PronunciationVideoGenerationJob skipped — a previous run is still in progress.");
            return;
        }

        try
        {
            _logger.LogInformation("PronunciationVideoGenerationJob started.");
            var outcomes = await _service.ProcessPendingAsync(maxVideos: 3, ct);
            var succeeded = outcomes.Count(o => o.Succeeded);
            var failed = outcomes.Count - succeeded;
            _logger.LogInformation(
                "PronunciationVideoGenerationJob completed. Processed={Total} Succeeded={Succeeded} Failed={Failed}.",
                outcomes.Count, succeeded, failed);
        }
        catch (Exception ex)
        {
            // Defense-in-depth: ProcessPendingAsync already catches per-row failures internally,
            // so reaching here means something outside that (a DB/infra fault, not a bad
            // generation) — log it loudly rather than let it vanish silently the way the
            // 2026-08-18 incident above did.
            _logger.LogError(ex, "PronunciationVideoGenerationJob crashed unexpectedly.");
        }
        finally
        {
            RunLock.Release();
        }
    }
}
