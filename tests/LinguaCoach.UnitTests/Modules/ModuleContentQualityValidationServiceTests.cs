using FluentAssertions;
using LinguaCoach.Application.Modules;
using LinguaCoach.Domain.Entities;
using LinguaCoach.Domain.Enums;
using LinguaCoach.Infrastructure.Modules;
using LinguaCoach.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LinguaCoach.UnitTests.Modules;

/// <summary>
/// 2026-08-13 — the cross-entity half of the "Daniel Cole" Lesson/Exercise mismatch bug (see
/// docs/reviews/2026-08-07-starter-a1-full-audit-and-batch-plan.md), moved here from
/// LessonContentQualityValidationServiceTests so Lesson Audit stays Lesson-only. This check now
/// only fires for a Lesson+Exercise pair actually linked into the same Module.
/// </summary>
public sealed class ModuleContentQualityValidationServiceTests : IDisposable
{
    private readonly LinguaCoachDbContext _db;

    public ModuleContentQualityValidationServiceTests()
    {
        var options = new DbContextOptionsBuilder<LinguaCoachDbContext>()
            .UseSqlite("DataSource=:memory:")
            .Options;
        _db = new LinguaCoachDbContext(options);
        _db.Database.OpenConnection();
        _db.Database.EnsureCreated();
    }

    public void Dispose()
    {
        _db.Database.CloseConnection();
        _db.Dispose();
    }

    private Lesson SeedLessonWithAudioScript(string script)
    {
        var node = new SkillGraphNode($"listening.test.{Guid.NewGuid():N}", "Test leaf", "Test.", "A1", skill: "listening");
        _db.SkillGraphNodes.Add(node);

        var key = $"generated-media/system/{Guid.NewGuid():N}.wav";
        var body = $"""
            <p>Teaching text.</p>
            <figure class="lesson-media">
            <audio controls src="/api/lesson-media/{key}"></audio>
            <figcaption><details><summary>Show transcript</summary>{script}</details></figcaption>
            </figure>
            """;

        var lesson = new Lesson(
            title: "Test lesson", body: body, sourceMode: LessonSourceMode.Manual,
            cefrLevel: "A1", skill: "listening");
        lesson.AssignToLeaf(node.Id);
        lesson.Approve(reviewedByUserId: null);
        _db.Lessons.Add(lesson);

        _db.GeneratedMediaAssets.Add(new GeneratedMediaAsset(
            GeneratedMediaType.Audio, script, key, "audio/wav", "gemini", "gemini-2.5-flash-preview-tts",
            voice: "Kore", durationMs: 2000));

        _db.SaveChanges();
        return lesson;
    }

    /// <summary>Seeds a Lesson + Exercise (via Exercise.LessonId FK, same as before) AND links
    /// both into a fresh Module — the shape the check now requires to fire at all.</summary>
    private Exercise LinkIntoModule(Lesson lesson, Exercise exercise)
    {
        var module = new Module("Test module", ModuleSourceMode.Manual);
        _db.Modules.Add(module);
        _db.SaveChanges();

        _db.ModuleLessonLinks.Add(new ModuleLessonLink(module.Id, lesson.Id, LessonResourceRole.Primary, 0));
        _db.ModuleExerciseLinks.Add(new ModuleExerciseLink(module.Id, exercise.Id, ModuleExerciseRole.PrimaryPractice, 0));
        _db.SaveChanges();
        return exercise;
    }

    [Fact]
    public async Task Flags_a_listening_exercise_answer_not_supported_by_the_transcript()
    {
        var lesson = SeedLessonWithAudioScript(
            "Clerk: What's your phone number?\nAnna: It's oh-four-one-two, five-five-six, seven-eight-nine.");
        var exercise = new Exercise(
            title: "Complete the information", instructions: "Complete it.", activityType: "gap_fill",
            rendererType: ExerciseRendererType.Formio, sourceMode: ExerciseSourceMode.Manual,
            answerKeyJson: """{"q1":"Daniel Cole"}""", lessonId: lesson.Id);
        _db.Exercises.Add(exercise);
        _db.SaveChanges();
        LinkIntoModule(lesson, exercise);
        var sut = new ModuleContentQualityValidationService(_db);

        var issues = await sut.ValidateAllAsync();

        issues.Should().Contain(i => i.Code == ModuleContentQualityCodes.ExerciseAnswerUnsupportedByTranscript);
    }

    /// <summary>2026-08-13 regression — found live: a linked Exercise with no answer key at all
    /// (AnswerKeyJson null, a normal state for plenty of legitimate Exercise types) crashed the
    /// whole endpoint with ArgumentNullException instead of just skipping that one row.</summary>
    [Fact]
    public async Task Does_not_throw_when_a_linked_exercise_has_no_answer_key()
    {
        var lesson = SeedLessonWithAudioScript("Clerk: What's your phone number?");
        var exercise = new Exercise(
            title: "Open response", instructions: "Answer it.", activityType: "short_answer",
            rendererType: ExerciseRendererType.Formio, sourceMode: ExerciseSourceMode.Manual,
            answerKeyJson: null, lessonId: lesson.Id);
        _db.Exercises.Add(exercise);
        _db.SaveChanges();
        LinkIntoModule(lesson, exercise);
        var sut = new ModuleContentQualityValidationService(_db);

        var act = async () => await sut.ValidateAllAsync();

        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task Does_not_flag_an_answer_that_is_present_in_the_transcript()
    {
        var lesson = SeedLessonWithAudioScript(
            "Clerk: What's your phone number?\nAnna: It's oh-four-one-two, five-five-six, seven-eight-nine.");
        var exercise = new Exercise(
            title: "Complete the information", instructions: "Complete it.", activityType: "gap_fill",
            rendererType: ExerciseRendererType.Formio, sourceMode: ExerciseSourceMode.Manual,
            answerKeyJson: """{"q1":"0412 556 789"}""", lessonId: lesson.Id);
        _db.Exercises.Add(exercise);
        _db.SaveChanges();
        LinkIntoModule(lesson, exercise);
        var sut = new ModuleContentQualityValidationService(_db);

        var issues = await sut.ValidateAllAsync();

        issues.Should().NotContain(i => i.Code == ModuleContentQualityCodes.ExerciseAnswerUnsupportedByTranscript);
    }

    // ── 2026-08-07 Phase B batch 3 — compound number words ("fifty," "ninth") and connector words
    // ("July <b>the</b> ninth") broke the original digit-run-only check; these lock in the fix. ──

    [Theory]
    [InlineData("Cashier: That's eight fifty, please.", "$8.50")]
    [InlineData("Announcer: The next bus leaves at five fifteen.", "5:15")]
    [InlineData("Receptionist: Your appointment is on July the ninth.", "July 9")]
    public async Task Does_not_flag_a_compound_number_or_connector_word_answer_that_matches(string transcript, string answer)
    {
        var lesson = SeedLessonWithAudioScript(transcript);
        var exercise = new Exercise(
            title: "Complete the information", instructions: "Complete it.", activityType: "gap_fill",
            rendererType: ExerciseRendererType.Formio, sourceMode: ExerciseSourceMode.Manual,
            answerKeyJson: $$"""{"q1":"{{answer}}"}""", lessonId: lesson.Id);
        _db.Exercises.Add(exercise);
        _db.SaveChanges();
        LinkIntoModule(lesson, exercise);
        var sut = new ModuleContentQualityValidationService(_db);

        var issues = await sut.ValidateAllAsync();

        issues.Should().NotContain(i => i.Code == ModuleContentQualityCodes.ExerciseAnswerUnsupportedByTranscript);
    }

    [Fact]
    public async Task Still_flags_an_answer_absent_from_a_compound_number_transcript()
    {
        var lesson = SeedLessonWithAudioScript("Cashier: That's eight fifty, please.");
        var exercise = new Exercise(
            title: "Complete the information", instructions: "Complete it.", activityType: "gap_fill",
            rendererType: ExerciseRendererType.Formio, sourceMode: ExerciseSourceMode.Manual,
            answerKeyJson: """{"q1":"$90.00"}""", lessonId: lesson.Id);
        _db.Exercises.Add(exercise);
        _db.SaveChanges();
        LinkIntoModule(lesson, exercise);
        var sut = new ModuleContentQualityValidationService(_db);

        var issues = await sut.ValidateAllAsync();

        issues.Should().Contain(i => i.Code == ModuleContentQualityCodes.ExerciseAnswerUnsupportedByTranscript);
    }

    /// <summary>2026-08-13 regression — locks in the rescoping decision: an Exercise linked to a
    /// Lesson only via the old Exercise.LessonId FK, never assembled into any Module, must NOT be
    /// flagged here (it isn't checked anywhere anymore — Lesson Audit dropped this check entirely).</summary>
    [Fact]
    public async Task Does_not_flag_a_mismatched_pair_that_is_not_linked_into_any_module()
    {
        var lesson = SeedLessonWithAudioScript(
            "Clerk: What's your phone number?\nAnna: It's oh-four-one-two, five-five-six, seven-eight-nine.");
        var exercise = new Exercise(
            title: "Complete the information", instructions: "Complete it.", activityType: "gap_fill",
            rendererType: ExerciseRendererType.Formio, sourceMode: ExerciseSourceMode.Manual,
            answerKeyJson: """{"q1":"Daniel Cole"}""", lessonId: lesson.Id);
        _db.Exercises.Add(exercise);
        _db.SaveChanges();
        // Deliberately not linked into any Module.
        var sut = new ModuleContentQualityValidationService(_db);

        var issues = await sut.ValidateAllAsync();

        issues.Should().BeEmpty();
    }
}
