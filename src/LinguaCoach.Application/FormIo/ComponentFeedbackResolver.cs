using LinguaCoach.Application.Placement;

namespace LinguaCoach.Application.FormIo;

/// <summary>
/// 2026-08-13 — resolves the feedback text to show for one scored component, from the same
/// <see cref="ComponentScoringRule"/> the Quiz tab authors (CorrectFeedback/IncorrectFeedback/
/// OptionFeedback). Shared by <c>AdminExercisePreviewService</c> and <c>AdminModulePreviewService</c>
/// — both admin-only preview paths, never the real student runtime (see each caller's own scope
/// note). Replaces each service's own <c>ExtractFeedbackMessage(Exercise.FeedbackPlanJson, ...)</c>,
/// which read a whole-exercise correct/incorrect message from a denormalized field that stopped
/// matching what admins actually author once feedback moved into the Quiz tab per component.
/// </summary>
public static class ComponentFeedbackResolver
{
    public const string DefaultIncorrectFeedback = "Not quite — check your answer and try again.";

    /// <summary>Feedback for one component, given its rule and score result. Always returns
    /// non-null for an incorrect answer (falls back to <see cref="DefaultIncorrectFeedback"/> when
    /// nothing was authored); returns null for a correct answer with no CorrectFeedback set —
    /// silence is a fine default for "you got it right."</summary>
    public static string? Resolve(ComponentScoringRule rule, ComponentScoreResult result)
    {
        if (result.IsCorrect)
            return string.IsNullOrWhiteSpace(rule.CorrectFeedback) ? null : rule.CorrectFeedback;

        if (rule.OptionFeedback is { Count: > 0 } optionFeedback && !string.IsNullOrEmpty(result.NormalizedValue))
        {
            // NormalizedValue is a single option value for single_choice, or a comma-joined set
            // for multiple_choice — check every selected option for a specific match before
            // falling back to the question-level message.
            foreach (var given in result.NormalizedValue.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                if (optionFeedback.TryGetValue(given.Trim(), out var specific) && !string.IsNullOrWhiteSpace(specific))
                    return specific;
            }
        }

        return string.IsNullOrWhiteSpace(rule.IncorrectFeedback) ? DefaultIncorrectFeedback : rule.IncorrectFeedback;
    }
}
