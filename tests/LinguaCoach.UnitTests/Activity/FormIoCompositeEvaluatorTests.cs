using FluentAssertions;
using LinguaCoach.Application.Activity;
using LinguaCoach.Domain.Enums;
using LinguaCoach.Infrastructure.Activity.Evaluators;

namespace LinguaCoach.UnitTests.Activity;

/// <summary>
/// Unit tests for FormIoCompositeEvaluator.Merge — the pure, AI-call-free merge of the
/// deterministic Form.io result with FormIoAiGradedEvaluator's result. End-to-end dispatch (via
/// AiStructuredEvaluator/AiExecutionService) is covered by integration tests; this class only
/// exercises the merge logic itself.
/// </summary>
public sealed class FormIoCompositeEvaluatorTests
{
    [Fact]
    public void MarkingMode_IsFormIoScored()
    {
        ((int)MarkingMode.FormIoScored).Should().Be(5);
    }

    [Fact]
    public void Merge_NoAiGradedResult_ReturnsDeterministicResultUnchanged()
    {
        var deterministic = PatternEvaluationResult.Create(
            score: 1, maxScore: 1, passed: true, completed: true, coachSummary: "Deterministic only.");

        var merged = FormIoCompositeEvaluator.Merge(deterministic, aiGradedResult: null);

        merged.Should().BeSameAs(deterministic);
    }

    [Fact]
    public void Merge_AiGradedResultPresent_SumsScoreAndMaxScore()
    {
        var deterministic = PatternEvaluationResult.Create(score: 2, maxScore: 2, passed: true, completed: true);
        var aiGraded = PatternEvaluationResult.Create(score: 60, maxScore: 100, passed: false, completed: true);

        var merged = FormIoCompositeEvaluator.Merge(deterministic, aiGraded);

        merged.Score.Should().Be(62);
        merged.MaxScore.Should().Be(102);
    }

    [Fact]
    public void Merge_ConcatenatesItemResults()
    {
        var detItem = new PatternEvaluationItemResult("gap_0", "given", "expected", ["expected"], true, 1, 1, "Correct.");
        var aiItem = new PatternEvaluationItemResult("answer", null, null, [], true, 80, 100, "Nice reply.");

        var deterministic = PatternEvaluationResult.Create(score: 1, maxScore: 1, passed: true, completed: true, itemResults: [detItem]);
        var aiGraded = PatternEvaluationResult.Create(score: 80, maxScore: 100, passed: true, completed: true, itemResults: [aiItem]);

        var merged = FormIoCompositeEvaluator.Merge(deterministic, aiGraded);

        merged.ItemResults.Should().HaveCount(2);
        merged.ItemResults.Should().Contain(detItem);
        merged.ItemResults.Should().Contain(aiItem);
    }

    [Fact]
    public void Merge_PassedRecomputedFromCombinedPercentage()
    {
        // Deterministic alone would pass (1/1 = 100%), but the AI-graded component drags the
        // combined percentage below 60 — the merged Passed must reflect the combined total, not
        // just carry over the deterministic side's own verdict.
        var deterministic = PatternEvaluationResult.Create(score: 1, maxScore: 1, passed: true, completed: true);
        var aiGraded = PatternEvaluationResult.Create(score: 0, maxScore: 100, passed: false, completed: true);

        var merged = FormIoCompositeEvaluator.Merge(deterministic, aiGraded);

        merged.Score.Should().Be(1);
        merged.MaxScore.Should().Be(101);
        merged.Passed.Should().BeFalse();
    }

    [Fact]
    public void Merge_CoachSummary_PrefersAiGradedOverDeterministic()
    {
        var deterministic = PatternEvaluationResult.Create(
            score: 1, maxScore: 1, passed: true, completed: true, coachSummary: "Deterministic summary.");
        var aiGraded = PatternEvaluationResult.Create(
            score: 80, maxScore: 100, passed: true, completed: true, coachSummary: "AI coach summary.");

        var merged = FormIoCompositeEvaluator.Merge(deterministic, aiGraded);

        merged.CoachSummary.Should().Be("AI coach summary.");
    }

    [Fact]
    public void Merge_AiGradedHasNoCoachSummary_FallsBackToDeterministic()
    {
        var deterministic = PatternEvaluationResult.Create(
            score: 1, maxScore: 1, passed: true, completed: true, coachSummary: "Deterministic summary.");
        var aiGraded = PatternEvaluationResult.Create(score: 80, maxScore: 100, passed: true, completed: true);

        var merged = FormIoCompositeEvaluator.Merge(deterministic, aiGraded);

        merged.CoachSummary.Should().Be("Deterministic summary.");
    }

    [Fact]
    public void Merge_CompletedIsAndOfBothSides()
    {
        var deterministic = PatternEvaluationResult.Create(score: 1, maxScore: 1, passed: true, completed: true);
        var aiGraded = PatternEvaluationResult.Create(score: 0, maxScore: 0, passed: false, completed: false);

        var merged = FormIoCompositeEvaluator.Merge(deterministic, aiGraded);

        merged.Completed.Should().BeFalse();
    }

    [Fact]
    public void Merge_SuggestedImprovedAnswer_TakenFromAiGraded()
    {
        var deterministic = PatternEvaluationResult.Create(score: 1, maxScore: 1, passed: true, completed: true);
        var aiGraded = PatternEvaluationResult.Create(
            score: 80, maxScore: 100, passed: true, completed: true, suggestedImprovedAnswer: "Dear team, ...");

        var merged = FormIoCompositeEvaluator.Merge(deterministic, aiGraded);

        merged.SuggestedImprovedAnswer.Should().Be("Dear team, ...");
    }
}
