using FluentAssertions;
using LinguaCoach.Application.Activity;
using LinguaCoach.Infrastructure.Activity.Evaluators;

namespace LinguaCoach.UnitTests.Activity;

/// <summary>
/// Unit tests for AiJudgedPatternEvaluator.MergeJudgment — the pure, AI-call-free merge of an AI
/// judgment response into a deterministic baseline result. Provider failure and end-to-end
/// dispatch (via AiExecutionService/IAiContextBuilder) are covered by integration tests; this
/// class only exercises the merge/fallback logic itself.
/// </summary>
public sealed class AiJudgedPatternEvaluatorTests
{
    private static PatternEvaluationResult MakeDeterministic(params PatternEvaluationItemResult[] items)
    {
        var totalScore = items.Sum(i => i.Score);
        var totalMax = items.Sum(i => i.MaxScore);
        return PatternEvaluationResult.Create(
            score: totalScore,
            maxScore: totalMax,
            passed: totalMax == 0 || totalScore / totalMax * 100 >= 60,
            completed: true,
            itemResults: items,
            coachSummary: "Deterministic summary.");
    }

    private static PatternEvaluationItemResult Item(string key, bool isCorrect, string? feedback = null) =>
        new(key, StudentAnswer: "given", CorrectAnswer: "expected", AcceptedAnswers: ["expected"],
            IsCorrect: isCorrect, Score: isCorrect ? 1 : 0, MaxScore: 1, Feedback: feedback ?? (isCorrect ? "Correct." : "Incorrect."));

    // ── AI overrides deterministic verdict ─────────────────────────────────────

    [Fact]
    public void MergeJudgment_AiMarksDeterministicallyWrongItemCorrect_OverridesVerdictAndScore()
    {
        var deterministic = MakeDeterministic(Item("q1", isCorrect: false));

        var aiResponse = """
        {"coachSummary":"Nice work overall.","items":[{"itemKey":"q1","isCorrect":true,"feedback":"'orange' is correct here."}]}
        """;

        var result = AiJudgedPatternEvaluator.MergeJudgment(deterministic, aiResponse);

        result.Should().NotBeNull();
        result!.ItemResults.Single().IsCorrect.Should().BeTrue();
        result.ItemResults.Single().Score.Should().Be(1);
        result.ItemResults.Single().Feedback.Should().Be("'orange' is correct here.");
        result.Score.Should().Be(1);
        result.Percentage.Should().Be(100);
        result.Passed.Should().BeTrue();
    }

    [Fact]
    public void MergeJudgment_AiMarksDeterministicallyCorrectItemWrong_OverridesVerdictAndScore()
    {
        var deterministic = MakeDeterministic(Item("q1", isCorrect: true));

        var aiResponse = """
        {"coachSummary":"Review this one.","items":[{"itemKey":"q1","isCorrect":false,"feedback":"Not quite right in context."}]}
        """;

        var result = AiJudgedPatternEvaluator.MergeJudgment(deterministic, aiResponse);

        result!.ItemResults.Single().IsCorrect.Should().BeFalse();
        result.ItemResults.Single().Score.Should().Be(0);
        result.Score.Should().Be(0);
    }

    [Fact]
    public void MergeJudgment_CoachSummary_ReplacedByAiCoachSummary()
    {
        var deterministic = MakeDeterministic(Item("q1", isCorrect: true));

        var aiResponse = """{"coachSummary":"Great job overall!","items":[{"itemKey":"q1","isCorrect":true,"feedback":"Correct."}]}""";

        var result = AiJudgedPatternEvaluator.MergeJudgment(deterministic, aiResponse);

        result!.CoachSummary.Should().Be("Great job overall!");
    }

    // ── fallback: malformed / empty AI response ────────────────────────────────

    [Fact]
    public void MergeJudgment_MalformedJson_ReturnsNull_SignallingFallback()
    {
        var deterministic = MakeDeterministic(Item("q1", isCorrect: true));

        var result = AiJudgedPatternEvaluator.MergeJudgment(deterministic, "not json at all");

        result.Should().BeNull();
    }

    [Fact]
    public void MergeJudgment_EmptyItemsArray_ReturnsNull_SignallingFallback()
    {
        var deterministic = MakeDeterministic(Item("q1", isCorrect: true));

        var result = AiJudgedPatternEvaluator.MergeJudgment(deterministic, """{"coachSummary":"ok","items":[]}""");

        result.Should().BeNull();
    }

    [Fact]
    public void MergeJudgment_MarkdownFencedJson_StillParses()
    {
        var deterministic = MakeDeterministic(Item("q1", isCorrect: false));

        var aiResponse = """
        ```json
        {"coachSummary":"Good.","items":[{"itemKey":"q1","isCorrect":true,"feedback":"Correct."}]}
        ```
        """;

        var result = AiJudgedPatternEvaluator.MergeJudgment(deterministic, aiResponse);

        result.Should().NotBeNull();
        result!.ItemResults.Single().IsCorrect.Should().BeTrue();
    }

    // ── partial AI response — missing item keeps deterministic verdict ────────

    [Fact]
    public void MergeJudgment_AiOmitsOneItem_KeepsDeterministicVerdictForThatItemOnly()
    {
        var deterministic = MakeDeterministic(
            Item("q1", isCorrect: false),
            Item("q2", isCorrect: true));

        // AI only judged q1 — q2 was dropped from its response.
        var aiResponse = """{"coachSummary":"ok","items":[{"itemKey":"q1","isCorrect":true,"feedback":"Actually correct."}]}""";

        var result = AiJudgedPatternEvaluator.MergeJudgment(deterministic, aiResponse);

        result.Should().NotBeNull();
        result!.ItemResults.First(i => i.ItemKey == "q1").IsCorrect.Should().BeTrue();
        result.ItemResults.First(i => i.ItemKey == "q2").IsCorrect.Should().BeTrue(); // unchanged deterministic verdict
        result.Score.Should().Be(2);
        result.MaxScore.Should().Be(2);
    }

    // ── multi-item aggregate scoring ───────────────────────────────────────────

    [Fact]
    public void MergeJudgment_MultipleItems_RecomputesAggregateScoreFromAiVerdicts()
    {
        var deterministic = MakeDeterministic(
            Item("q1", isCorrect: false),
            Item("q2", isCorrect: false),
            Item("q3", isCorrect: false));

        var aiResponse = """
        {"coachSummary":"Two out of three.","items":[
          {"itemKey":"q1","isCorrect":true,"feedback":"Correct."},
          {"itemKey":"q2","isCorrect":true,"feedback":"Correct."},
          {"itemKey":"q3","isCorrect":false,"feedback":"Still wrong."}
        ]}
        """;

        var result = AiJudgedPatternEvaluator.MergeJudgment(deterministic, aiResponse);

        result!.Score.Should().Be(2);
        result.MaxScore.Should().Be(3);
        result.Percentage.Should().BeApproximately(66.67, 0.01);
        result.Passed.Should().BeTrue(); // >= 60%
    }

    // ── empty deterministic feedback falls back gracefully ────────────────────

    [Fact]
    public void MergeJudgment_AiFeedbackBlank_KeepsDeterministicFeedback()
    {
        var deterministic = MakeDeterministic(Item("q1", isCorrect: false, feedback: "The expected answer is \"cat\"."));

        var aiResponse = """{"coachSummary":"ok","items":[{"itemKey":"q1","isCorrect":true,"feedback":""}]}""";

        var result = AiJudgedPatternEvaluator.MergeJudgment(deterministic, aiResponse);

        result!.ItemResults.Single().IsCorrect.Should().BeTrue();
        result.ItemResults.Single().Feedback.Should().Be("The expected answer is \"cat\".");
    }
}
