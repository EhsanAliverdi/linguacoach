using FluentAssertions;
using LinguaCoach.Application.Lessons;
using LinguaCoach.Domain.Entities;
using LinguaCoach.Domain.Enums;
using LinguaCoach.Infrastructure.Lessons;
using LinguaCoach.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LinguaCoach.UnitTests.Lessons;

/// <summary>
/// 2026-08-07 Starter/A1 audit — regression coverage for the exact class of bug found live: a
/// Lesson body describing "Daniel Cole, a nurse on Baker Street" while its attached audio and
/// linked Exercise answer keys were actually about a phone number and email address (see
/// docs/reviews/2026-08-07-starter-a1-full-audit-and-batch-plan.md).
/// </summary>
public sealed class LessonContentQualityValidationServiceTests : IDisposable
{
    private readonly LinguaCoachDbContext _db;

    public LessonContentQualityValidationServiceTests()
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

    private const string StorageKey = "generated-media/system/test-audio.wav";
    private const string Script = "Clerk: What's your phone number?\nAnna: It's oh-four-one-two, five-five-six, seven-eight-nine.";

    private Lesson SeedLessonWithAudio(string body, string skill = "listening")
    {
        var node = new SkillGraphNode("listening.test.leaf", "Test leaf", "Test.", "A1", skill: skill);
        _db.SkillGraphNodes.Add(node);

        var lesson = new Lesson(
            title: "Test lesson", body: body, sourceMode: LessonSourceMode.Manual,
            cefrLevel: "A1", skill: skill);
        lesson.AssignToLeaf(node.Id);
        lesson.Approve(reviewedByUserId: null);
        _db.Lessons.Add(lesson);

        _db.GeneratedMediaAssets.Add(new GeneratedMediaAsset(
            GeneratedMediaType.Audio, Script, StorageKey, "audio/wav", "gemini", "gemini-2.5-flash-preview-tts",
            voice: "Kore", durationMs: 2000));

        _db.SaveChanges();
        return lesson;
    }

    private static string AudioBody(string transcript) =>
        $"""
         <p>Teaching text.</p>
         <figure class="lesson-media">
         <audio controls src="/api/lesson-media/{StorageKey}"></audio>
         <figcaption><details><summary>Show transcript</summary>{transcript}</details></figcaption>
         </figure>
         """;

    [Fact]
    public async Task Flags_scored_content_markup_inside_a_lesson_body()
    {
        SeedLessonWithAudio("<p>Fill in the blank: My name is ___.</p><input type=\"radio\" />");
        var sut = new LessonContentQualityValidationService(_db);

        var issues = await sut.ValidateAllAsync();

        issues.Should().Contain(i => i.Code == LessonContentQualityCodes.ScoredContentInLessonBody);
    }

    [Fact]
    public async Task Does_not_flag_a_clean_teaching_body_with_no_scored_markup()
    {
        SeedLessonWithAudio(AudioBody(Script));
        var sut = new LessonContentQualityValidationService(_db);

        var issues = await sut.ValidateAllAsync();

        issues.Should().NotContain(i => i.Code == LessonContentQualityCodes.ScoredContentInLessonBody);
    }

    [Fact]
    public async Task Flags_a_transcript_that_does_not_match_the_audio_script()
    {
        // The exact "Daniel Cole" shape: transcript in the body describes something the audio never said.
        SeedLessonWithAudio(AudioBody("Officer: What's his name? Witness: Daniel Cole."));
        var sut = new LessonContentQualityValidationService(_db);

        var issues = await sut.ValidateAllAsync();

        issues.Should().Contain(i => i.Code == LessonContentQualityCodes.TranscriptScriptMismatch);
    }

    [Fact]
    public async Task Does_not_flag_a_transcript_that_matches_the_audio_script()
    {
        SeedLessonWithAudio(AudioBody(Script));
        var sut = new LessonContentQualityValidationService(_db);

        var issues = await sut.ValidateAllAsync();

        issues.Should().NotContain(i => i.Code == LessonContentQualityCodes.TranscriptScriptMismatch);
    }

    [Fact]
    public async Task Flags_a_listening_exercise_answer_not_supported_by_the_transcript()
    {
        var lesson = SeedLessonWithAudio(AudioBody(Script));
        _db.Exercises.Add(new Exercise(
            title: "Complete the information", instructions: "Complete it.", activityType: "gap_fill",
            rendererType: ExerciseRendererType.Formio, sourceMode: ExerciseSourceMode.Manual,
            answerKeyJson: """{"q1":"Daniel Cole"}""", lessonId: lesson.Id));
        _db.SaveChanges();
        var sut = new LessonContentQualityValidationService(_db);

        var issues = await sut.ValidateAllAsync();

        issues.Should().Contain(i => i.Code == LessonContentQualityCodes.ExerciseAnswerUnsupportedByTranscript);
    }

    /// <summary>2026-08-13 regression — found live: a linked Exercise with no answer key at all
    /// (AnswerKeyJson null, a normal state for plenty of legitimate Exercise types) crashed the
    /// whole endpoint with ArgumentNullException instead of just skipping that one row —
    /// JsonSerializer.Deserialize throws ArgumentNullException (not JsonException) for a null
    /// json string, so the existing `catch (JsonException)` guard never caught it.</summary>
    [Fact]
    public async Task Does_not_throw_when_a_linked_exercise_has_no_answer_key()
    {
        var lesson = SeedLessonWithAudio(AudioBody(Script));
        _db.Exercises.Add(new Exercise(
            title: "Open response", instructions: "Answer it.", activityType: "short_answer",
            rendererType: ExerciseRendererType.Formio, sourceMode: ExerciseSourceMode.Manual,
            answerKeyJson: null, lessonId: lesson.Id));
        _db.SaveChanges();
        var sut = new LessonContentQualityValidationService(_db);

        var act = async () => await sut.ValidateAllAsync();

        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task Does_not_flag_an_answer_that_is_present_in_the_transcript()
    {
        var lesson = SeedLessonWithAudio(AudioBody(Script));
        _db.Exercises.Add(new Exercise(
            title: "Complete the information", instructions: "Complete it.", activityType: "gap_fill",
            rendererType: ExerciseRendererType.Formio, sourceMode: ExerciseSourceMode.Manual,
            answerKeyJson: """{"q1":"0412 556 789"}""", lessonId: lesson.Id));
        _db.SaveChanges();
        var sut = new LessonContentQualityValidationService(_db);

        var issues = await sut.ValidateAllAsync();

        issues.Should().NotContain(i => i.Code == LessonContentQualityCodes.ExerciseAnswerUnsupportedByTranscript);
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
        _db.Exercises.Add(new Exercise(
            title: "Complete the information", instructions: "Complete it.", activityType: "gap_fill",
            rendererType: ExerciseRendererType.Formio, sourceMode: ExerciseSourceMode.Manual,
            answerKeyJson: $$"""{"q1":"{{answer}}"}""", lessonId: lesson.Id));
        _db.SaveChanges();
        var sut = new LessonContentQualityValidationService(_db);

        var issues = await sut.ValidateAllAsync();

        issues.Should().NotContain(i => i.Code == LessonContentQualityCodes.ExerciseAnswerUnsupportedByTranscript);
    }

    [Fact]
    public async Task Still_flags_an_answer_absent_from_a_compound_number_transcript()
    {
        var lesson = SeedLessonWithAudioScript("Cashier: That's eight fifty, please.");
        _db.Exercises.Add(new Exercise(
            title: "Complete the information", instructions: "Complete it.", activityType: "gap_fill",
            rendererType: ExerciseRendererType.Formio, sourceMode: ExerciseSourceMode.Manual,
            answerKeyJson: """{"q1":"$90.00"}""", lessonId: lesson.Id));
        _db.SaveChanges();
        var sut = new LessonContentQualityValidationService(_db);

        var issues = await sut.ValidateAllAsync();

        issues.Should().Contain(i => i.Code == LessonContentQualityCodes.ExerciseAnswerUnsupportedByTranscript);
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
}
