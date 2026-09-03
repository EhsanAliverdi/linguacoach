using LinguaCoach.Application.Activity;
using LinguaCoach.Domain.Enums;

namespace LinguaCoach.Infrastructure.Activity.Evaluators;

/// <summary>
/// 2026-09-04 — <see cref="MarkingMode.FormIoScored"/> evaluator that merges the existing
/// deterministic Form.io scoring path (<paramref name="deterministicEvaluator"/> — today,
/// <see cref="AiJudgedPatternEvaluator"/> wrapping <see cref="FormIoPatternEvaluator"/>, unchanged)
/// with <see cref="FormIoAiGradedEvaluator"/>'s AI grading of any open-ended (ai_graded) component.
///
/// When a schema has no ai_graded component, <see cref="FormIoAiGradedEvaluator"/> returns null and
/// this evaluator returns the deterministic result completely unchanged — zero behavior change for
/// every Exercise that doesn't use ai_graded scoring.
/// </summary>
public sealed class FormIoCompositeEvaluator : IPatternEvaluator
{
    private readonly IPatternEvaluator _deterministicEvaluator;
    private readonly FormIoAiGradedEvaluator _aiGradedEvaluator;

    public FormIoCompositeEvaluator(IPatternEvaluator deterministicEvaluator, FormIoAiGradedEvaluator aiGradedEvaluator)
    {
        _deterministicEvaluator = deterministicEvaluator;
        _aiGradedEvaluator = aiGradedEvaluator;
    }

    public MarkingMode MarkingMode => MarkingMode.FormIoScored;

    public async Task<PatternEvaluationResult> EvaluateAsync(
        PatternEvaluationRequest request, CancellationToken cancellationToken)
    {
        var deterministicResult = await _deterministicEvaluator.EvaluateAsync(request, cancellationToken);

        var aiGradedResult = await _aiGradedEvaluator.EvaluateAsync(
            request.ContentJson, request.ScoringRulesJson, request.SubmittedAnswerJson, request, cancellationToken);

        return Merge(deterministicResult, aiGradedResult);
    }

    /// <summary>Pure merge — no AI call, no I/O. Returns <paramref name="deterministicResult"/>
    /// completely unchanged when <paramref name="aiGradedResult"/> is null (the common case: a
    /// schema with no ai_graded component). Otherwise sums Score/MaxScore, concatenates
    /// ItemResults/SkillImpacts/MemorySignals, recomputes Passed from the combined percentage
    /// (>= 60, matching the existing convention), and prefers the AI result's coaching fields
    /// (CoachSummary/Corrections/SuggestedImprovedAnswer) since the deterministic path has none
    /// today. Marked internal for unit testing.</summary>
    internal static PatternEvaluationResult Merge(
        PatternEvaluationResult deterministicResult, PatternEvaluationResult? aiGradedResult)
    {
        if (aiGradedResult is null)
            return deterministicResult;

        var score = deterministicResult.Score + aiGradedResult.Score;
        var maxScore = deterministicResult.MaxScore + aiGradedResult.MaxScore;
        var percentage = PatternEvaluationResult.CalculatePercentage(score, maxScore);

        return new PatternEvaluationResult
        {
            Score = score,
            MaxScore = maxScore,
            Percentage = percentage,
            Passed = percentage >= 60,
            Completed = deterministicResult.Completed && aiGradedResult.Completed,
            ItemResults = [.. deterministicResult.ItemResults, .. aiGradedResult.ItemResults],
            CoachSummary = aiGradedResult.CoachSummary ?? deterministicResult.CoachSummary,
            Corrections = aiGradedResult.Corrections.Count > 0 ? aiGradedResult.Corrections : deterministicResult.Corrections,
            SuggestedImprovedAnswer = aiGradedResult.SuggestedImprovedAnswer ?? deterministicResult.SuggestedImprovedAnswer,
            SkillImpacts = [.. deterministicResult.SkillImpacts, .. aiGradedResult.SkillImpacts],
            MemorySignals = [.. deterministicResult.MemorySignals, .. aiGradedResult.MemorySignals],
        };
    }
}
