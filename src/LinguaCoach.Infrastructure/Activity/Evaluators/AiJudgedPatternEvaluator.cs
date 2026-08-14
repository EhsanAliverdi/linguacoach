using System.Text.Json;
using System.Text.Json.Serialization;
using LinguaCoach.Application.Activity;
using LinguaCoach.Application.Ai;
using LinguaCoach.Domain.Enums;
using LinguaCoach.Infrastructure.Ai;
using Microsoft.Extensions.Logging;

namespace LinguaCoach.Infrastructure.Activity.Evaluators;

/// <summary>
/// 2026-08-14 — wraps a deterministic <see cref="IPatternEvaluator"/> (ExactMatchEvaluator,
/// KeyedSelectionEvaluator, FormIoPatternEvaluator) and asks AI to judge each scored item instead
/// of trusting the deterministic exact-match verdict. See
/// docs/reviews/2026-08-14-ai-judged-pattern-feedback-review.md for why: exact-match text
/// comparison can't tell "orange" is correct when the exercise's own template hardcodes the wrong
/// article, can't accept a valid alternate phrasing, and several authored exercises had a single
/// blank's "correct answer" accidentally smuggling two different words joined by "; " — which can
/// never exact-match any single student input.
///
/// The deterministic evaluator still runs first, every time — its ItemResults give the fixed set
/// of items to judge (ItemKey/StudentAnswer/CorrectAnswer/AcceptedAnswers/MaxScore) and its whole
/// result is the fallback if the AI call fails, times out, or returns something unparseable. This
/// is a decorator, not a replacement: the inner evaluator's parsing of content/submitted-answer
/// JSON, and its MaxScore-per-item convention, are reused unchanged — only IsCorrect/Score/Feedback
/// per item (and the aggregate Score/MaxScore/Percentage/Passed/CoachSummary they roll up into) are
/// replaced by the AI's judgment.
/// </summary>
public sealed class AiJudgedPatternEvaluator : IPatternEvaluator
{
    public const string JudgePromptKey = "activity_judge_pattern_answers";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly IPatternEvaluator _inner;
    private readonly IAiContextBuilder _contextBuilder;
    private readonly AiExecutionService _aiExecution;
    private readonly ILogger<AiJudgedPatternEvaluator> _logger;

    public AiJudgedPatternEvaluator(
        IPatternEvaluator inner,
        IAiContextBuilder contextBuilder,
        AiExecutionService aiExecution,
        ILogger<AiJudgedPatternEvaluator> logger)
    {
        _inner = inner;
        _contextBuilder = contextBuilder;
        _aiExecution = aiExecution;
        _logger = logger;
    }

    /// <summary>Same MarkingMode as the wrapped evaluator — PatternEvaluationRouter dictionary-keys
    /// evaluators by MarkingMode, so this decorator transparently takes the inner evaluator's slot.</summary>
    public MarkingMode MarkingMode => _inner.MarkingMode;

    public async Task<PatternEvaluationResult> EvaluateAsync(
        PatternEvaluationRequest request,
        CancellationToken cancellationToken)
    {
        var deterministic = await _inner.EvaluateAsync(request, cancellationToken);

        // Nothing scored (e.g. an item-less completion result) — nothing for AI to judge.
        if (deterministic.ItemResults.Count == 0)
            return deterministic;

        try
        {
            return await JudgeAsync(request, deterministic, cancellationToken);
        }
        catch (Exception ex)
        {
            // Deliberately broad: AiUnavailableException (all providers down), token-budget
            // exceptions, malformed-JSON parse failures — every failure mode falls back to the
            // deterministic result so a submission is never blocked or scored 0 by an AI outage.
            _logger.LogWarning(ex,
                "AiJudgedPatternEvaluator: AI judging failed ActivityId={ActivityId} PatternKey={PatternKey} — falling back to deterministic result",
                request.ActivityId, request.ExercisePatternKey);
            return deterministic;
        }
    }

    private async Task<PatternEvaluationResult> JudgeAsync(
        PatternEvaluationRequest request,
        PatternEvaluationResult deterministic,
        CancellationToken ct)
    {
        var itemsPayload = deterministic.ItemResults.Select(i => new
        {
            itemKey = i.ItemKey,
            studentAnswer = i.StudentAnswer,
            correctAnswer = i.CorrectAnswer,
            acceptedAnswers = i.AcceptedAnswers,
            deterministicVerdict = i.IsCorrect ? "correct" : "incorrect",
        });

        var variables = new Dictionary<string, string>
        {
            ["exercisePatternKey"] = request.ExercisePatternKey ?? string.Empty,
            ["cefrLevel"] = request.CefrLevel ?? "B1",
            ["targetLanguageName"] = request.TargetLanguageName ?? "English",
            ["activityContent"] = AiStructuredEvaluator.CompactContent(request.ContentJson),
            ["items"] = JsonSerializer.Serialize(itemsPayload, JsonOptions),
        };

        _logger.LogInformation(
            "AiJudgedPatternEvaluator calling AI ActivityId={ActivityId} PatternKey={PatternKey} ItemCount={ItemCount}",
            request.ActivityId, request.ExercisePatternKey, deterministic.ItemResults.Count);

        var aiRequest = await _contextBuilder.BuildAsync(JudgePromptKey, variables, ct);
        var responseJson = await _aiExecution.ExecuteAsync(
            JudgePromptKey, aiRequest, request.StudentProfileId, correlationId: null, ct);

        var merged = MergeJudgment(deterministic, responseJson);
        if (merged is null)
        {
            _logger.LogWarning(
                "AiJudgedPatternEvaluator: AI response had no usable items ActivityId={ActivityId} — falling back to deterministic result",
                request.ActivityId);
            return deterministic;
        }

        return merged;
    }

    /// <summary>Merges an AI judgment response into the deterministic baseline result — the pure,
    /// AI-call-free part of <see cref="JudgeAsync"/>, extracted so it can be unit tested without a
    /// real AI provider. Returns null (meaning: fall back to the deterministic result unchanged)
    /// when the response can't be parsed or carries no usable items. Any item the AI didn't return
    /// a verdict for keeps its deterministic verdict rather than being guessed at.</summary>
    internal static PatternEvaluationResult? MergeJudgment(PatternEvaluationResult deterministic, string aiResponseJson)
    {
        var judged = ParseJudgment(aiResponseJson);
        if (judged?.Items is not { Count: > 0 })
            return null;

        var judgedByKey = judged.Items
            .Where(i => !string.IsNullOrWhiteSpace(i.ItemKey))
            .GroupBy(i => i.ItemKey!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var mergedItems = new List<PatternEvaluationItemResult>(deterministic.ItemResults.Count);
        double totalScore = 0;
        double totalMax = 0;

        foreach (var det in deterministic.ItemResults)
        {
            totalMax += det.MaxScore;

            if (!judgedByKey.TryGetValue(det.ItemKey, out var verdict))
            {
                // AI omitted this item — keep the deterministic verdict for it rather than
                // guessing, so one missing entry doesn't silently zero out a real answer.
                mergedItems.Add(det);
                totalScore += det.Score;
                continue;
            }

            var score = verdict.IsCorrect ? det.MaxScore : 0.0;
            totalScore += score;

            mergedItems.Add(det with
            {
                IsCorrect = verdict.IsCorrect,
                Score = score,
                Feedback = string.IsNullOrWhiteSpace(verdict.Feedback) ? det.Feedback : verdict.Feedback,
            });
        }

        var percentage = PatternEvaluationResult.CalculatePercentage(totalScore, totalMax);
        var passed = totalMax == 0 || percentage >= 60;

        return new PatternEvaluationResult
        {
            Score = totalScore,
            MaxScore = totalMax,
            Percentage = percentage,
            Passed = passed,
            Completed = deterministic.Completed,
            ItemResults = mergedItems,
            CoachSummary = string.IsNullOrWhiteSpace(judged.CoachSummary) ? deterministic.CoachSummary : judged.CoachSummary.Trim(),
            Corrections = deterministic.Corrections,
            SuggestedImprovedAnswer = deterministic.SuggestedImprovedAnswer,
            SkillImpacts = deterministic.SkillImpacts,
            MemorySignals = deterministic.MemorySignals,
        };
    }

    private static AiJudgmentPayload? ParseJudgment(string raw)
    {
        try
        {
            return JsonSerializer.Deserialize<AiJudgmentPayload>(CleanJson(raw), JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string CleanJson(string raw)
    {
        var s = raw.Trim();
        if (s.StartsWith("```"))
        {
            var nl = s.IndexOf('\n');
            var end = s.LastIndexOf("```");
            if (nl > 0 && end > nl) s = s[(nl + 1)..end].Trim();
        }
        if (!s.StartsWith("{"))
        {
            var start = s.IndexOf('{');
            if (start >= 0) s = s[start..];
        }
        return s;
    }
}

internal sealed class AiJudgmentPayload
{
    [JsonPropertyName("coachSummary")] public string? CoachSummary { get; set; }
    [JsonPropertyName("items")] public List<AiJudgedItemPayload>? Items { get; set; }
}

internal sealed class AiJudgedItemPayload
{
    [JsonPropertyName("itemKey")] public string? ItemKey { get; set; }
    [JsonPropertyName("isCorrect")] public bool IsCorrect { get; set; }
    [JsonPropertyName("feedback")] public string? Feedback { get; set; }
}
