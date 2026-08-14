using System.Text.Json;
using LinguaCoach.Application.Placement;

namespace LinguaCoach.Application.FormIo;

/// <summary>
/// 2026-08-14 — the denormalized AnswerKeyJson/FeedbackPlanJson an Exercise carries alongside its
/// real ScoringRulesJson (AnswerKeyJson: a flat componentKey→answer map for
/// <c>LessonContentQualityValidationService</c>'s listening-transcript cross-check and the Exercise
/// AI Review's own sanity-check context; FeedbackPlanJson: a componentKey→{correctFeedback,
/// incorrectFeedback} map) — both always derivable from ScoringRulesJson alone, never authored
/// separately. Shared (moved out of <c>AdminUpdateExerciseHandler</c>, Infrastructure-only) so every
/// caller that writes a fresh ScoringRulesJson derives these the same way: the normal admin edit
/// path (<c>AdminUpdateExerciseHandler</c>), the AI "Fix All" draft-creation path
/// (<c>ExerciseAiFixService</c>, which builds the replacement Exercise directly rather than through
/// that handler), and the one-time backfill for exercises created before either path did
/// (<c>ExerciseAnswerKeyBackfillSeeder</c> in Persistence, which can't reference Infrastructure).
/// Found live: a Fix All replacement was created with AnswerKeyJson left null, so
/// <c>ExerciseRepairService</c>'s "missing answer key" diagnostic AND the AI Review's own
/// "answer key" check both (correctly, from their own point of view) flagged it as missing — even
/// though its ScoringRulesJson (and the rendered Answer Key panel, which reads ScoringRulesJson
/// directly) were both correct.
/// </summary>
public static class ExerciseScoringDerivation
{
    private static readonly JsonSerializerOptions CamelCaseJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static string? DeriveAnswerKeyJson(Dictionary<string, ComponentScoringRule> rules)
    {
        if (rules.Count == 0) return null;
        var answers = rules
            .Where(kv => kv.Value.CorrectAnswer is not null || kv.Value.CorrectAnswers is { Count: > 0 })
            .ToDictionary(kv => kv.Key, kv => kv.Value.CorrectAnswer ?? string.Join(", ", kv.Value.CorrectAnswers!));
        return answers.Count > 0 ? JsonSerializer.Serialize(answers, CamelCaseJson) : null;
    }

    public static string? DeriveFeedbackPlanJson(Dictionary<string, ComponentScoringRule> rules)
    {
        var feedback = rules
            .Where(kv => kv.Value.CorrectFeedback is not null || kv.Value.IncorrectFeedback is not null)
            .ToDictionary(kv => kv.Key, kv => new { correctFeedback = kv.Value.CorrectFeedback, incorrectFeedback = kv.Value.IncorrectFeedback });
        return feedback.Count > 0 ? JsonSerializer.Serialize(new { components = feedback }, CamelCaseJson) : null;
    }
}
