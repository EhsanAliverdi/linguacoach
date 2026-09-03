namespace LinguaCoach.Application.Placement;

/// <summary>
/// Backend-only scoring artifact for a Form.io-authored placement item, keyed by Form.io
/// component key. Deserialized from PlacementItemDefinition.ScoringRulesJson /
/// PlacementAssessmentItem.ScoringRulesJsonSnapshot — never returned to students.
/// </summary>
public sealed record ScoringRulesDocument(
    Dictionary<string, ComponentScoringRule> Components,
    /// <summary>Backend-only TTS script for listening-skill items — converted to speech
    /// server-side (AdaptivePlacementAudioService) and never rendered as text to the student.</summary>
    string? ListeningAudioScript = null);

/// <summary>Supported scoring kinds. single_choice/multiple_choice compare against Form.io
/// radio/selectboxes values; text_exact is a case-sensitive trim compare; text_normalized
/// case-folds and collapses whitespace before comparing (used for gap-fill answers).</summary>
public static class ScoringRuleKinds
{
    public const string SingleChoice = "single_choice";
    public const string MultipleChoice = "multiple_choice";
    public const string TextExact = "text_exact";
    public const string TextNormalized = "text_normalized";
    /// <summary>Not deterministically scored — the submitted value is an audio storage-key
    /// reference (from a Form.io "speakingResponse" component), routed to
    /// IPlacementSpeakingScorer/ISpeakingEvaluationProvider instead of PlacementScoringService.</summary>
    public const string Speaking = "speaking";
    /// <summary>Positional-order comparison for a stock Form.io "datagrid" component with its
    /// "reorder" setting enabled (Phase C3, 2026-07-08 — reorder_paragraphs template migration).
    /// The submitted value is an array of the datagrid's row objects in the student's chosen
    /// order; each row is expected to carry an "itemId" string identifying which original item it
    /// is. Scored generically — usable by any future reorder-style template, not just
    /// reorder_paragraphs. See <see cref="ComponentScoringRule.CorrectOrder"/>.</summary>
    public const string OrderedSequence = "ordered_sequence";
    /// <summary>2026-09-04 — marks a component with no fixed correct answer, graded holistically by
    /// AI instead (see <see cref="LinguaCoach.Application.ExerciseLaunch.ExerciseLaunchEligibility"/>
    /// and the Infrastructure-layer FormIoAiGradedEvaluator/FormIoCompositeEvaluator). Distinct from
    /// <see cref="ComponentScoringRule.RequiresManualOrAiEvaluation"/> — components still set that
    /// flag true (it is literally true, and it's what already excludes them from deterministic
    /// scoring via <see cref="LinguaCoach.Application.FormIo.ComponentAnswerScorer"/>), but "ai_graded"
    /// additionally tells the runtime a real automated (AI) scoring path exists, so launch
    /// eligibility should not treat it as unscorable.</summary>
    public const string AiGraded = "ai_graded";
}

public sealed record ComponentScoringRule(
    string Kind,
    string? CorrectAnswer = null,
    IReadOnlyList<string>? CorrectAnswers = null,
    double Points = 1.0,
    string? Skill = null,
    string? CefrLevel = null,
    /// <summary>When true, this component is excluded from deterministic scoring (e.g. a
    /// free-text writing/speaking response awaiting manual or AI evaluation). Items whose every
    /// component requires manual/AI evaluation should be seeded with IsEnabled=false until the
    /// adaptive engine can evaluate them.</summary>
    bool RequiresManualOrAiEvaluation = false,
    /// <summary>Only used by <see cref="ScoringRuleKinds.OrderedSequence"/> — the item ids, in
    /// their correct order. Backend-only; never serialized into the student-facing Form.io schema.
    /// "Points" is applied per correctly-placed position (so the component's max score is
    /// CorrectOrder.Count * Points).</summary>
    IReadOnlyList<string>? CorrectOrder = null,
    /// <summary>2026-08-12 — optional per-component feedback text, authored via the same Quiz tab
    /// as the answer itself (see quiz-edit-tab.ts). Backend-only. Not wired into any runtime
    /// display path yet for any consumer (Exercise/Placement/Onboarding) — this only replaces
    /// hand-typed raw-JSON feedback authoring with a friendly per-question field for when that
    /// wiring lands.</summary>
    string? CorrectFeedback = null,
    string? IncorrectFeedback = null,
    /// <summary>2026-08-13 — optional feedback per wrong single_choice/multiple_choice option
    /// (keyed by the Form.io option value), authored via the Quiz tab's "Feedback per wrong
    /// answer" grid. When the student's answer matches a key here, this wins over the generic
    /// <see cref="IncorrectFeedback"/>. Not used for text_exact/text_normalized/ordered_sequence
    /// (no fixed option set to key off).</summary>
    IReadOnlyDictionary<string, string>? OptionFeedback = null,
    /// <summary>2026-09-04 — only used by <see cref="ScoringRuleKinds.AiGraded"/>. Optional
    /// admin-authored rubric/goal text (e.g. teams_chat_simulation's "ask for clarification") fed
    /// to the AI grader alongside the exercise's own instructions text. Null = AI infers purely
    /// from the instructions/prompt content already shown to the student.</summary>
    string? EvaluationCriteria = null);
