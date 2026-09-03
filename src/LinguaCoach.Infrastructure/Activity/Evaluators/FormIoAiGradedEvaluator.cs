using System.Text.Json;
using LinguaCoach.Application.Activity;
using LinguaCoach.Application.FormIo;
using LinguaCoach.Application.Placement;
using Microsoft.Extensions.Logging;

namespace LinguaCoach.Infrastructure.Activity.Evaluators;

/// <summary>
/// 2026-09-04 — grades the open-ended components of a Form.io-scored <see cref="Domain.Entities.Exercise"/>
/// (components whose <see cref="ComponentScoringRule.Kind"/> is <see cref="ScoringRuleKinds.AiGraded"/>
/// — see <see cref="ExerciseGenerationService"/> composers: ComposeWritingPrompt, ComposeSummarizeWrittenText,
/// ComposeAndSaveLessonReflectionAsync). Not an <see cref="IPatternEvaluator"/> itself — a helper consumed
/// by <see cref="FormIoCompositeEvaluator"/>, which merges this evaluator's result with the existing
/// deterministic Form.io scoring path.
///
/// Deliberately does not introduce a new AI prompt or response schema — it extracts the exercise's own
/// instructions/prompt text and the student's submitted text, then delegates straight into the existing
/// <see cref="AiStructuredEvaluator"/> (same call+parse pipeline the legacy ExercisePattern runtime already
/// uses for email_reply/teams_chat_simulation/write_essay/etc., falling back to its generic
/// "activity_evaluate_writing" prompt for a null ExercisePatternKey — exactly the shape a Form.io Exercise's
/// open-ended answer needs).
/// </summary>
public sealed class FormIoAiGradedEvaluator
{
    private readonly AiStructuredEvaluator _aiStructuredEvaluator;
    private readonly ILogger<FormIoAiGradedEvaluator> _logger;

    public FormIoAiGradedEvaluator(AiStructuredEvaluator aiStructuredEvaluator, ILogger<FormIoAiGradedEvaluator> logger)
    {
        _aiStructuredEvaluator = aiStructuredEvaluator;
        _logger = logger;
    }

    /// <summary>Returns null when the schema has no ai_graded component — the caller
    /// (<see cref="FormIoCompositeEvaluator"/>) treats null as "nothing to merge, use the
    /// deterministic result unchanged".</summary>
    public async Task<PatternEvaluationResult?> EvaluateAsync(
        string studentSchemaJson,
        string? scoringRulesJson,
        string submittedAnswerJson,
        PatternEvaluationRequest originalRequest,
        CancellationToken cancellationToken)
    {
        var rules = FormIoQuizAnnotationCodec.ParseScoringRules(scoringRulesJson);
        var aiGradedRules = rules
            .Where(kvp => string.Equals(kvp.Value.Kind, ScoringRuleKinds.AiGraded, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (aiGradedRules.Count == 0)
            return null;

        var activityContent = BuildActivityContent(studentSchemaJson, aiGradedRules);
        var studentSubmission = BuildStudentSubmission(submittedAnswerJson, aiGradedRules);

        var aiRequest = originalRequest with
        {
            ExercisePatternKey = null, // falls back to AiStructuredEvaluator's generic "activity_evaluate_writing" prompt
            ContentJson = activityContent,
            SubmittedAnswerJson = studentSubmission,
        };

        PatternEvaluationResult result;
        try
        {
            result = await _aiStructuredEvaluator.EvaluateAsync(aiRequest, cancellationToken);
        }
        catch (Exception ex)
        {
            // AiStructuredEvaluator only catches AiUnavailableException itself — anything else
            // (e.g. AiConfigurationUnavailableException when no provider key is configured,
            // token-budget exceptions) must not block the whole submission. Same "never block a
            // submission" fallback AiJudgedPatternEvaluator already applies to the deterministic
            // side; FormIoCompositeEvaluator.Merge treats this exactly like an AiUnavailableException
            // response — a real, honest "not graded" result rather than silently dropping it.
            _logger.LogWarning(ex,
                "FormIoAiGradedEvaluator: AI grading failed ActivityId={ActivityId} — returning graceful fallback",
                originalRequest.ActivityId);
            return PatternEvaluationResult.Create(
                score: 0, maxScore: 0, passed: false, completed: false,
                coachSummary: "AI evaluation is temporarily unavailable. Please try again later.");
        }

        // AiStructuredEvaluator.ParseAndNormalise only fills ItemResults for the ListenAndAnswer
        // pattern branch — for our null-pattern-key call it's always []. Synthesize one item per
        // ai_graded component so FormIoCompositeEvaluator has something to merge into the
        // deterministic ItemResults list, splitting the aggregate score evenly across components
        // (the common case is exactly one ai_graded component per Exercise today).
        if (result.ItemResults.Count == 0 && result.MaxScore > 0)
        {
            var perItemMax = result.MaxScore / aiGradedRules.Count;
            var perItemScore = result.Score / aiGradedRules.Count;
            var synthesizedItems = aiGradedRules
                .Select(kvp => new PatternEvaluationItemResult(
                    ItemKey: kvp.Key,
                    StudentAnswer: null,
                    CorrectAnswer: null,
                    AcceptedAnswers: [],
                    IsCorrect: result.Passed,
                    Score: perItemScore,
                    MaxScore: perItemMax,
                    Feedback: result.CoachSummary))
                .ToList();

            return new PatternEvaluationResult
            {
                Score = result.Score,
                MaxScore = result.MaxScore,
                Percentage = result.Percentage,
                Passed = result.Passed,
                Completed = result.Completed,
                ItemResults = synthesizedItems,
                CoachSummary = result.CoachSummary,
                Corrections = result.Corrections,
                SuggestedImprovedAnswer = result.SuggestedImprovedAnswer,
                SkillImpacts = result.SkillImpacts,
                MemorySignals = result.MemorySignals,
            };
        }

        return result;
    }

    /// <summary>Every top-level <c>type: "content"</c> component's HTML, stripped of tags, joined
    /// as the AI's "activityContent" context — every composer that produces an ai_graded component
    /// today emits a flat (non-nested) schema, so a shallow top-level walk is sufficient. Appends
    /// each ai_graded component's optional <see cref="ComponentScoringRule.EvaluationCriteria"/>
    /// as extra rubric lines.</summary>
    internal static string BuildActivityContent(
        string studentSchemaJson, IReadOnlyList<KeyValuePair<string, ComponentScoringRule>> aiGradedRules)
    {
        var parts = new List<string>();

        try
        {
            using var doc = JsonDocument.Parse(studentSchemaJson);
            if (doc.RootElement.TryGetProperty("components", out var components)
                && components.ValueKind == JsonValueKind.Array)
            {
                foreach (var component in components.EnumerateArray())
                {
                    if (component.TryGetProperty("type", out var typeEl)
                        && typeEl.ValueKind == JsonValueKind.String
                        && typeEl.GetString() == "content"
                        && component.TryGetProperty("html", out var htmlEl)
                        && htmlEl.ValueKind == JsonValueKind.String)
                    {
                        var stripped = StripHtml(htmlEl.GetString() ?? string.Empty);
                        if (!string.IsNullOrWhiteSpace(stripped))
                            parts.Add(stripped);
                    }
                }
            }
        }
        catch (JsonException)
        {
            // Malformed schema — fall through with whatever (possibly empty) content we have.
        }

        foreach (var (_, rule) in aiGradedRules)
        {
            if (!string.IsNullOrWhiteSpace(rule.EvaluationCriteria))
                parts.Add($"Evaluation criteria: {rule.EvaluationCriteria.Trim()}");
        }

        return parts.Count > 0 ? string.Join("\n\n", parts) : "{}";
    }

    /// <summary>Each ai_graded component's submitted value, extracted from the flat top-level
    /// submission JSON object (`submission.data[componentKey]`, the same convention
    /// <see cref="ComponentAnswerScorer"/> already reads), labelled by key when there's more than
    /// one so the AI can tell them apart.</summary>
    internal static string BuildStudentSubmission(
        string submittedAnswerJson, IReadOnlyList<KeyValuePair<string, ComponentScoringRule>> aiGradedRules)
    {
        JsonDocument? doc = null;
        try
        {
            doc = JsonDocument.Parse(submittedAnswerJson);
        }
        catch (JsonException)
        {
            // Malformed/non-JSON submission — fall through, every lookup below just misses.
        }

        using var _ = doc;
        var root = doc?.RootElement;

        var values = new List<(string Key, string Text)>();
        foreach (var (key, _) in aiGradedRules)
        {
            string? text = null;
            if (root is { ValueKind: JsonValueKind.Object } obj && obj.TryGetProperty(key, out var valueEl))
                text = ComponentAnswerScorer.ExtractRawText(valueEl);
            values.Add((key, text ?? string.Empty));
        }

        return values.Count == 1
            ? values[0].Text
            : string.Join("\n\n", values.Select(v => $"{v.Key}: {v.Text}"));
    }

    private static string StripHtml(string html) =>
        System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(html, "<[^>]+>", " "))
            .Trim();
}
