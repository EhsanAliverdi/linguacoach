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

            // 2026-09-04 — widened to add 20 more catalog types now that both gaps are closed:
            // (a) these 13 were already deterministically scored (real Form.io components, real
            // single_choice/multiple_choice/text_normalized/ordered_sequence rules) but were never
            // added to this allowlist — pure administrative gap.
            "phrase_match", "reading_multiple_choice_single", "reading_multiple_choice_multi",
            "reading_fill_in_blanks", "reorder_paragraphs", "reading_writing_fill_in_blanks",
            "listening_multiple_choice_single", "listening_multiple_choice_multi",
            "listening_fill_in_blanks", "select_missing_word", "highlight_correct_summary",
            "highlight_incorrect_words", "write_from_dictation",

            // (b) these 7 text-based open-ended types now have a real automated scoring path via
            // FormIoAiGradedEvaluator (their "answer" component is ScoringRuleKinds.AiGraded — see
            // ExerciseGenerationService's ComposeWritingPrompt/ComposeSummarizeWrittenText/
            // ComposeAndSaveLessonReflectionAsync). The 9 speaking-based open-ended types
            // (spoken_response_from_prompt, respond_to_situation, answer_short_question,
            // speaking_roleplay_turn, read_aloud, retell_lecture, summarize_group_discussion,
            // describe_image, repeat_sentence) still need audio-to-transcript (STT) wiring before
            // AI can grade them — not added here.
            "email_reply", "open_writing_task", "write_essay", "teams_chat_simulation",
            "summarize_written_text", "summarize_spoken_text", "lesson_reflection",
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

            // 2026-09-04 — a component flagged RequiresManualOrAiEvaluation but explicitly kinded
            // "ai_graded" now has a real automated scoring path (FormIoAiGradedEvaluator, via
            // FormIoCompositeEvaluator) — it must not block launch. Only a component with no
            // automated path at all (any other kind, or missing/malformed) still blocks.
            return components.Values.Any(c =>
                c.RequiresManualOrAiEvaluation
                && !string.Equals(c.Kind, Placement.ScoringRuleKinds.AiGraded, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            return true;
        }
    }
}

public sealed record ExerciseLaunchEligibilityResult(bool CanLaunch, string? UnsupportedReason);
