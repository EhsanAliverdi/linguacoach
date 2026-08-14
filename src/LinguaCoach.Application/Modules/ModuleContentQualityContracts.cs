namespace LinguaCoach.Application.Modules;

// ── Content-quality validation (2026-08-13) — the cross-entity half of the original
// "Daniel Cole" Lesson/Exercise mismatch bug (see docs/reviews/2026-08-07-starter-a1-full-
// audit-and-batch-plan.md), relocated here from LessonContentQualityValidationService so
// Lesson Audit and Exercise Audit each only ever audit their own entity — Module is the entity
// that actually bundles a Lesson with an Exercise, so it's the natural home for a check that
// spans both. Scoped strictly to pairs linked into the same Module (ModuleLessonLink +
// ModuleExerciseLink), not the older, looser Exercise.LessonId FK relationship. ──

public static class ModuleContentQualityCodes
{
    public const string ExerciseAnswerUnsupportedByTranscript = "exercise_answer_unsupported_by_transcript";
}

public sealed record ModuleContentQualityIssue(
    Guid ModuleId,
    string ModuleTitle,
    Guid LessonId,
    string LessonTitle,
    Guid ExerciseId,
    string ExerciseTitle,
    string Code,
    string Message);

public interface IModuleContentQualityValidator
{
    /// <summary>Scans every non-archived Module's linked Lesson(s)+Exercise(s) — for each listening-
    /// skill Lesson linked into a Module, checks that every answer value on every Exercise linked
    /// into that same Module is traceable to the Lesson's audio transcript. Deterministic and
    /// read-only, no AI. A pair is only ever flagged when both sides are linked into the same
    /// Module — an Exercise merely FK'd to a Lesson (Exercise.LessonId) but never assembled into a
    /// Module is not this validator's concern.</summary>
    Task<IReadOnlyList<ModuleContentQualityIssue>> ValidateAllAsync(CancellationToken ct = default);
}
