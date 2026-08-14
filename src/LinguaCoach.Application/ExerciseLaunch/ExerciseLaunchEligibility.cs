using System.Text.Json;
using LinguaCoach.Domain.Entities;
using LinguaCoach.Domain.Enums;

namespace LinguaCoach.Application.ExerciseLaunch;

/// <summary>
/// Phase H10 — pure, read-only eligibility check for whether an <see cref="Exercise"/>
/// can be launched into a real, runnable practice attempt right now. Shared by
/// <c>IPracticeGymModuleSelectionService</c> (to precompute <c>CanLaunch</c> on suggestions
/// without a network round trip) and <c>IExerciseLaunchService</c> (to re-validate
/// fresh at the moment of launch, since approval/content can change between suggestion and
/// click). Never throws — an unparsable/malformed value degrades to "not eligible" with a
/// student-safe reason, exactly like H6/H7's selection services.
/// </summary>
public static class ExerciseLaunchEligibility
{
    /// <summary>Only these H4-generated activity types are supported for H10 launch. Any future
    /// speaking/long-writing/manual-graded type stays unsupported until a later phase — see
    /// <see cref="ExerciseLaunchDecision"/>'s doc comment for why.
    ///
    /// 2026-08-13 — added "short_answer", "reorder_words", "spelling_drill". All three are
    /// deterministically scored the same way every other supported type is (text_normalized/
    /// ordered_sequence via ComponentAnswerScorer, no AI/manual grading involved) — this widening
    /// fixed 14 Exercises found mislabeled as "gap_fill" (no gapFillCloze component at all, just
    /// free-text/reorder/spelling answers) whose actual scoring never needed the "gap_fill" label
    /// to work; relabeling them correctly would otherwise have silently taken them offline. General
    /// "short_answer" as a *type* can still describe an open-ended, AI/manual-graded response in
    /// principle — this doesn't add that scoring path, it only stops gating out the
    /// deterministically-scored ones that already exist.</summary>
    public static readonly IReadOnlyCollection<string> SupportedActivityTypes =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "gap_fill", "multiple_choice_single", "short_answer", "reorder_words", "spelling_drill",
        };

    public static ExerciseLaunchEligibilityResult Evaluate(Exercise exercise)
    {
        if (exercise.ReviewStatus != AdminReviewStatus.Approved)
            return NotEligible("This activity has not been approved yet.");

        return EvaluateContentSupport(exercise);
    }

    /// <summary>
    /// Phase J4 — same checks as <see cref="Evaluate"/> except the approval-status gate. Lets
    /// admin authoring surfaces (generation results, the Exercises list/detail, approval results)
    /// honestly show "would this be launchable once approved" for a not-yet-approved draft,
    /// without <see cref="Evaluate"/>'s trivial "not approved yet" reason masking a real content-
    /// support gap (e.g. a "short_answer" draft will never be launchable no matter how it's
    /// reviewed, until a later phase adds manual/AI-assisted grading).
    /// </summary>
    public static ExerciseLaunchEligibilityResult EvaluateContentSupport(Exercise exercise)
    {
        if (exercise.RendererType != ExerciseRendererType.Formio)
            return NotEligible("This module contains an activity type that is not launchable yet.");

        if (string.IsNullOrWhiteSpace(exercise.FormSchemaJson))
            return NotEligible("This module contains an activity type that is not launchable yet.");

        if (!IsValidJson(exercise.FormSchemaJson))
            return NotEligible("This module contains an activity type that is not launchable yet.");

        if (!SupportedActivityTypes.Contains(exercise.ActivityType))
            return NotEligible("This module contains an activity type that is not launchable yet. Support for more activity types is planned for a later phase.");

        if (RequiresManualOrAiEvaluation(exercise.ScoringRulesJson))
            return NotEligible("This activity requires manual or AI-assisted review and cannot be auto-scored yet.");

        return new ExerciseLaunchEligibilityResult(true, null);
    }

    private static ExerciseLaunchEligibilityResult NotEligible(string reason) => new(false, reason);

    private static bool IsValidJson(string json)
    {
        try
        {
            using var _ = JsonDocument.Parse(json);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Parses <see cref="Exercise.ScoringRulesJson"/> (same
    /// <c>Placement.ScoringRulesDocument</c> shape H4's own generation already produces) and
    /// checks whether any component is flagged as not deterministically scorable. Malformed or
    /// missing scoring rules are treated as "requires review" (fail closed — never silently
    /// launch something that can't actually be scored).</summary>
    private static bool RequiresManualOrAiEvaluation(string? scoringRulesJson)
    {
        if (string.IsNullOrWhiteSpace(scoringRulesJson))
            return true;

        try
        {
            var document = JsonSerializer.Deserialize<Placement.ScoringRulesDocument>(scoringRulesJson);
            if (document?.Components is not { Count: > 0 } components)
                return true;

            return components.Values.Any(c => c.RequiresManualOrAiEvaluation);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            return true;
        }
    }
}

public sealed record ExerciseLaunchEligibilityResult(bool CanLaunch, string? UnsupportedReason);
