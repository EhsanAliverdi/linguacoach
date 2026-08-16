using LinguaCoach.Domain.Common;
using LinguaCoach.Domain.Enums;

namespace LinguaCoach.Domain.Entities;

/// <summary>Phase H5 — links a <see cref="Module"/> to one of the <see cref="Lesson"/>s
/// it's built from. Reuses <see cref="LessonResourceRole"/> (Primary/Supporting) — the same
/// "what part does this play" concept H3/H4's resource links already use.</summary>
public sealed class ModuleLessonLink : BaseEntity
{
    public Guid ModuleId { get; private set; }
    public Guid LessonId { get; private set; }
    public LessonResourceRole Role { get; private set; }
    public int SortOrder { get; private set; }
    public string? SnapshotTitle { get; private set; }

    private ModuleLessonLink() { }

    public ModuleLessonLink(
        Guid moduleId, Guid lessonId, LessonResourceRole role, int sortOrder, string? snapshotTitle = null)
    {
        if (moduleId == Guid.Empty)
            throw new ArgumentException("ModuleId must not be empty.", nameof(moduleId));
        if (lessonId == Guid.Empty)
            throw new ArgumentException("LessonId must not be empty.", nameof(lessonId));

        ModuleId = moduleId;
        LessonId = lessonId;
        Role = role;
        SortOrder = sortOrder;
        SnapshotTitle = snapshotTitle?.Trim();
    }

    /// <summary>2026-08-17 — Lesson Audit's "Fix All with AI" replace flow: repoints this link to
    /// the AI-fixed replacement Lesson once the admin confirms it, so every Module that already
    /// used the faulty Lesson picks up the fix automatically instead of needing manual relinking.
    /// Role/SortOrder/SnapshotTitle are left untouched — only which Lesson this link resolves to
    /// changes.</summary>
    public void RepointLesson(Guid newLessonId)
    {
        if (newLessonId == Guid.Empty)
            throw new ArgumentException("LessonId must not be empty.", nameof(newLessonId));
        LessonId = newLessonId;
    }
}
