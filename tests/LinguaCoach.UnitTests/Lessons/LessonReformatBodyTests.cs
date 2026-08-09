using FluentAssertions;
using LinguaCoach.Domain.Entities;
using LinguaCoach.Domain.Enums;

namespace LinguaCoach.UnitTests.Lessons;

/// <summary>2026-08-06 — <see cref="Lesson.ReformatBody"/> backs the one-off
/// reformat-lesson-bodies backfill (see LessonBodyFormatterTests): a structural-only Body rewrite
/// that must work even on an Approved Lesson (same as <c>UpdateDraft</c>, which since 2026-08-07
/// also allows editing an Approved Lesson directly) and must never reopen review.</summary>
public sealed class LessonReformatBodyTests
{
    private static Lesson ApprovedLesson() =>
        new Lesson(title: "Giving directions", body: "Plain text body.", sourceMode: LessonSourceMode.Manual);

    [Fact]
    public void ReformatBody_updates_Body_even_when_Approved()
    {
        var lesson = ApprovedLesson();
        lesson.Approve(null);

        lesson.ReformatBody("<p>Plain text body.</p>");

        lesson.Body.Should().Be("<p>Plain text body.</p>");
    }

    [Fact]
    public void ReformatBody_does_not_reopen_review()
    {
        var lesson = ApprovedLesson();
        lesson.Approve(null);

        lesson.ReformatBody("<p>Plain text body.</p>");

        lesson.ReviewStatus.Should().Be(AdminReviewStatus.Approved);
    }

    [Fact]
    public void ReformatBody_rejects_blank_input()
    {
        var lesson = ApprovedLesson();

        var act = () => lesson.ReformatBody("   ");

        act.Should().Throw<ArgumentException>();
    }
}
