using FluentAssertions;
using LinguaCoach.Application.ExerciseLaunch;
using LinguaCoach.Domain.Entities;
using LinguaCoach.Domain.Enums;

namespace LinguaCoach.UnitTests.ExerciseLaunch;

/// <summary>
/// Unit tests for ExerciseLaunchEligibility.EvaluateContentSupport — pure, no I/O. Covers the
/// 2026-09-04 SupportedActivityTypes widening (13 already-deterministic types + 7 text-based
/// AI-graded types) and the RequiresManualOrAiEvaluation gate now allowing "ai_graded" through.
/// </summary>
public sealed class ExerciseLaunchEligibilityTests
{
    private static Exercise MakeExercise(string activityType, string scoringRulesJson) =>
        new(
            title: "Test Exercise", instructions: "Do the thing.", activityType: activityType,
            rendererType: ExerciseRendererType.Formio, sourceMode: ExerciseSourceMode.Manual,
            formSchemaJson: """{"components":[{"key":"answer","type":"textfield"}]}""",
            scoringRulesJson: scoringRulesJson,
            lessonId: Guid.NewGuid());

    private const string DeterministicRules =
        """{"Components":{"answer":{"Kind":"text_normalized","CorrectAnswer":"x","RequiresManualOrAiEvaluation":false}}}""";

    private const string AiGradedRules =
        """{"Components":{"answer":{"Kind":"ai_graded","RequiresManualOrAiEvaluation":true}}}""";

    private const string UnscoredOpenEndedRules =
        """{"Components":{"answer":{"Kind":"text_normalized","RequiresManualOrAiEvaluation":true}}}""";

    // ── previously-launchable 5 stay launchable ────────────────────────────────

    [Theory]
    [InlineData("gap_fill")]
    [InlineData("multiple_choice_single")]
    [InlineData("short_answer")]
    [InlineData("reorder_words")]
    [InlineData("spelling_drill")]
    public void EvaluateContentSupport_OriginalFiveTypes_StillSupported(string activityType)
    {
        var exercise = MakeExercise(activityType, DeterministicRules);

        var result = ExerciseLaunchEligibility.EvaluateContentSupport(exercise);

        result.CanLaunch.Should().BeTrue();
    }

    // ── newly-widened deterministic types ──────────────────────────────────────

    [Theory]
    [InlineData("phrase_match")]
    [InlineData("reading_multiple_choice_single")]
    [InlineData("reading_multiple_choice_multi")]
    [InlineData("reading_fill_in_blanks")]
    [InlineData("reorder_paragraphs")]
    [InlineData("reading_writing_fill_in_blanks")]
    [InlineData("listening_multiple_choice_single")]
    [InlineData("listening_multiple_choice_multi")]
    [InlineData("listening_fill_in_blanks")]
    [InlineData("select_missing_word")]
    [InlineData("highlight_correct_summary")]
    [InlineData("highlight_incorrect_words")]
    [InlineData("write_from_dictation")]
    public void EvaluateContentSupport_NewlyWidenedDeterministicTypes_AreSupported(string activityType)
    {
        var exercise = MakeExercise(activityType, DeterministicRules);

        var result = ExerciseLaunchEligibility.EvaluateContentSupport(exercise);

        result.CanLaunch.Should().BeTrue();
    }

    // ── newly-widened text-based AI-graded types ───────────────────────────────

    [Theory]
    [InlineData("email_reply")]
    [InlineData("open_writing_task")]
    [InlineData("write_essay")]
    [InlineData("teams_chat_simulation")]
    [InlineData("summarize_written_text")]
    [InlineData("summarize_spoken_text")]
    [InlineData("lesson_reflection")]
    public void EvaluateContentSupport_NewlyWidenedAiGradedTypes_WithAiGradedRule_AreSupported(string activityType)
    {
        var exercise = MakeExercise(activityType, AiGradedRules);

        var result = ExerciseLaunchEligibility.EvaluateContentSupport(exercise);

        result.CanLaunch.Should().BeTrue();
    }

    // ── still not on the allowlist ─────────────────────────────────────────────

    [Fact]
    public void EvaluateContentSupport_ActivityTypeNotInAllowlist_StillBlocked()
    {
        // speaking-based open-ended types are explicitly out of scope (need STT wiring first)
        var exercise = MakeExercise("spoken_response_from_prompt", AiGradedRules);

        var result = ExerciseLaunchEligibility.EvaluateContentSupport(exercise);

        result.CanLaunch.Should().BeFalse();
    }

    // ── ai_graded doesn't rescue a genuinely-unscored component ────────────────

    [Fact]
    public void EvaluateContentSupport_AllowlistedTypeButNoScoringRuleForOpenEndedComponent_StillBlocked()
    {
        // Same activityType/allowlist membership as a real AI-graded exercise, but the component
        // was never actually marked "ai_graded" — must still block, not silently launch unscorable.
        var exercise = MakeExercise("email_reply", UnscoredOpenEndedRules);

        var result = ExerciseLaunchEligibility.EvaluateContentSupport(exercise);

        result.CanLaunch.Should().BeFalse();
    }

    [Fact]
    public void EvaluateContentSupport_NoScoringRulesAtAll_StillBlocked()
    {
        var exercise = MakeExercise("email_reply", "");

        var result = ExerciseLaunchEligibility.EvaluateContentSupport(exercise);

        result.CanLaunch.Should().BeFalse();
    }
}
