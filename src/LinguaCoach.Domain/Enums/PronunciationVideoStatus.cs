namespace LinguaCoach.Domain.Enums;

/// <summary>Lifecycle of one <see cref="Entities.LessonPronunciationVideo"/> work-queue row — see
/// that entity's own doc comment. Pending/Generating/Generated/Failed matches the plan's design:
/// a row starts Pending when a Lesson's <c>TargetSoundsJson</c> is set, and
/// <c>PronunciationVideoGenerationJob</c> (Phase 4) only ever moves it forward — it never decides
/// which sounds need a row in the first place.</summary>
public enum PronunciationVideoStatus
{
    Pending,
    Generating,
    Generated,
    Failed,
}
