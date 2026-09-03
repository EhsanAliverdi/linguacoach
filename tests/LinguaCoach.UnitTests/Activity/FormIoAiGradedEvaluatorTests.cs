using FluentAssertions;
using LinguaCoach.Application.Activity;
using LinguaCoach.Application.Placement;
using LinguaCoach.Domain.Enums;
using LinguaCoach.Infrastructure.Activity.Evaluators;

namespace LinguaCoach.UnitTests.Activity;

/// <summary>
/// Unit tests for FormIoAiGradedEvaluator's pure extraction helpers (BuildActivityContent/
/// BuildStudentSubmission) and the null-short-circuit when a schema has no ai_graded component.
/// The AI-call/delegation path (via AiStructuredEvaluator/AiExecutionService) is covered by
/// integration tests.
/// </summary>
public sealed class FormIoAiGradedEvaluatorTests
{
    private static List<KeyValuePair<string, ComponentScoringRule>> AiGradedRule(
        string key = "answer", string? evaluationCriteria = null) =>
        [new(key, new ComponentScoringRule(ScoringRuleKinds.AiGraded, RequiresManualOrAiEvaluation: true, EvaluationCriteria: evaluationCriteria))];

    // ── EvaluateAsync — no ai_graded component ─────────────────────────────────

    [Fact]
    public async Task EvaluateAsync_NoAiGradedComponent_ReturnsNull()
    {
        var evaluator = new FormIoAiGradedEvaluator(aiStructuredEvaluator: null!, logger: Microsoft.Extensions.Logging.Abstractions.NullLogger<FormIoAiGradedEvaluator>.Instance);

        var deterministicOnlyRules = """{"components":{"answer":{"kind":"text_normalized","correctAnswer":"x"}}}""";
        var request = new PatternEvaluationRequest(
            Guid.NewGuid(), Guid.NewGuid(), null, MarkingMode.FormIoScored, null,
            ActivityType.VocabularyPractice, "{}", "{}");

        var result = await evaluator.EvaluateAsync("{}", deterministicOnlyRules, "{}", request, CancellationToken.None);

        result.Should().BeNull();
    }

    [Fact]
    public async Task EvaluateAsync_NoScoringRulesAtAll_ReturnsNull()
    {
        var evaluator = new FormIoAiGradedEvaluator(aiStructuredEvaluator: null!, logger: Microsoft.Extensions.Logging.Abstractions.NullLogger<FormIoAiGradedEvaluator>.Instance);
        var request = new PatternEvaluationRequest(
            Guid.NewGuid(), Guid.NewGuid(), null, MarkingMode.FormIoScored, null,
            ActivityType.VocabularyPractice, "{}", "{}");

        var result = await evaluator.EvaluateAsync("{}", scoringRulesJson: null, "{}", request, CancellationToken.None);

        result.Should().BeNull();
    }

    // ── BuildActivityContent ────────────────────────────────────────────────────

    [Fact]
    public void BuildActivityContent_ExtractsContentComponentHtml_StripsTags()
    {
        var schema = """{"components":[{"type":"content","key":"prompt","html":"<p>Reply to this <b>email</b>.</p>"}]}""";

        var content = FormIoAiGradedEvaluator.BuildActivityContent(schema, AiGradedRule());

        content.Should().Contain("Reply to this").And.Contain("email").And.Contain(".");
        content.Should().NotContain("<p>");
        content.Should().NotContain("<b>");
    }

    [Fact]
    public void BuildActivityContent_MultipleContentComponents_JoinsAll()
    {
        var schema = """
            {"components":[
              {"type":"content","key":"instructions","html":"<p>Write a reply.</p>"},
              {"type":"content","key":"prompt","html":"<p>Hi, please send the report.</p>"},
              {"type":"textarea","key":"answer","label":"Your reply"}
            ]}
            """;

        var content = FormIoAiGradedEvaluator.BuildActivityContent(schema, AiGradedRule());

        content.Should().Contain("Write a reply.");
        content.Should().Contain("Hi, please send the report.");
    }

    [Fact]
    public void BuildActivityContent_EvaluationCriteria_AppendedAsRubricLine()
    {
        var schema = """{"components":[{"type":"content","key":"prompt","html":"<p>Reply to the manager.</p>"}]}""";

        var content = FormIoAiGradedEvaluator.BuildActivityContent(
            schema, AiGradedRule(evaluationCriteria: "Must ask a clarifying question."));

        content.Should().Contain("Must ask a clarifying question.");
    }

    [Fact]
    public void BuildActivityContent_MalformedSchema_ReturnsPlaceholderNotThrow()
    {
        var content = FormIoAiGradedEvaluator.BuildActivityContent("not json", AiGradedRule());

        content.Should().Be("{}");
    }

    // ── BuildStudentSubmission ──────────────────────────────────────────────────

    [Fact]
    public void BuildStudentSubmission_SingleComponent_ReturnsRawText()
    {
        var submission = """{"answer":"Dear team, I will send the report by Friday."}""";

        var text = FormIoAiGradedEvaluator.BuildStudentSubmission(submission, AiGradedRule());

        text.Should().Be("Dear team, I will send the report by Friday.");
    }

    [Fact]
    public void BuildStudentSubmission_MultipleComponents_LabelsEachByKey()
    {
        var rules = new List<KeyValuePair<string, ComponentScoringRule>>
        {
            new("answer_0", new ComponentScoringRule(ScoringRuleKinds.AiGraded, RequiresManualOrAiEvaluation: true)),
            new("answer_1", new ComponentScoringRule(ScoringRuleKinds.AiGraded, RequiresManualOrAiEvaluation: true)),
        };
        var submission = """{"answer_0":"First part.","answer_1":"Second part."}""";

        var text = FormIoAiGradedEvaluator.BuildStudentSubmission(submission, rules);

        text.Should().Contain("answer_0: First part.");
        text.Should().Contain("answer_1: Second part.");
    }

    [Fact]
    public void BuildStudentSubmission_MissingKey_ReturnsEmptyStringNotThrow()
    {
        var submission = """{"other":"irrelevant"}""";

        var text = FormIoAiGradedEvaluator.BuildStudentSubmission(submission, AiGradedRule());

        text.Should().BeEmpty();
    }

    [Fact]
    public void BuildStudentSubmission_MalformedSubmission_ReturnsEmptyStringNotThrow()
    {
        var text = FormIoAiGradedEvaluator.BuildStudentSubmission("not json", AiGradedRule());

        text.Should().BeEmpty();
    }
}
