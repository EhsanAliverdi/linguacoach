using FluentAssertions;
using LinguaCoach.Application.Ai;
using LinguaCoach.Application.Exercises;
using LinguaCoach.Domain.Entities;
using LinguaCoach.Domain.Enums;
using LinguaCoach.Infrastructure.Ai;
using LinguaCoach.Infrastructure.Exercises;
using LinguaCoach.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace LinguaCoach.UnitTests.Exercises;

/// <summary>Exercises the full ExerciseAiReviewService pipeline (schema parsing → prompt variables
/// → AiExecutionService → response parsing → Exercise.RecordAiReview persistence) against a stub
/// IAiProvider/IAiProviderResolver, matching CLAUDE.md's "tests use fake/mock providers, never real
/// AI" rule. Mirrors LessonAiReviewServiceTests's harness.</summary>
public sealed class ExerciseAiReviewServiceTests : IDisposable
{
    private readonly LinguaCoachDbContext _db;

    public ExerciseAiReviewServiceTests()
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

    private ExerciseAiReviewService CreateSut(IAiProvider provider, LinguaCoach.Application.Storage.IFileStorageService? storage = null) =>
        new(_db,
            new StubContextBuilder(),
            new AiExecutionService(_db, new StubResolver(provider), quota: null!, NullLogger<AiExecutionService>.Instance),
            storage ?? new ThrowingFileStorageService(),
            NullLogger<ExerciseAiReviewService>.Instance);

    private Lesson SeedLesson(string title = "Present Perfect")
    {
        var lesson = new Lesson(title, "<p>Body.</p>", LessonSourceMode.Manual);
        _db.Lessons.Add(lesson);
        _db.SaveChanges();
        return lesson;
    }

    private const string SimpleSchema = """
        {"components":[
          {"type":"content","key":"instructions","html":"<p>Fill in the blank.</p>"},
          {"type":"textfield","key":"q1","label":"What is the past tense of 'go'?"}
        ]}
        """;

    [Fact]
    public async Task ReviewAsync_persists_the_verdict_and_findings_on_the_exercise()
    {
        var lesson = SeedLesson();
        var exercise = new Exercise(
            "Past Tense Gap Fill", "Fill in the blank.", "gap_fill",
            ExerciseRendererType.Formio, ExerciseSourceMode.Manual,
            formSchemaJson: SimpleSchema, lessonId: lesson.Id);
        _db.Exercises.Add(exercise);
        await _db.SaveChangesAsync();

        var sut = CreateSut(new StubAiProvider("""
            { "verdict": "NeedsWork", "findings": [
              { "category": "Style", "severity": "Suggestion", "summary": "Could be clearer.", "detail": null }
            ] }
            """));

        var result = await sut.ReviewAsync(exercise.Id);

        result.Verdict.Should().Be("NeedsWork");
        result.Findings.Should().ContainSingle(f => f.Category == "Style");

        var reloaded = await _db.Exercises.AsNoTracking().FirstAsync(e => e.Id == exercise.Id);
        reloaded.AiReviewVerdict.Should().Be("NeedsWork");
        reloaded.AiReviewFindingsJson.Should().Contain("Could be clearer.");
        // Regression guard, same class of bug LessonAiReviewService's own test guards against:
        // must be camelCase, matching what a fresh review's HTTP response already returns.
        reloaded.AiReviewFindingsJson.Should().Contain("\"category\"").And.NotContain("\"Category\"");
        reloaded.AiReviewFindingsJson.Should().Contain("\"severity\"").And.NotContain("\"Severity\"");
        reloaded.AiReviewProvider.Should().Be("stub-provider");
        reloaded.AiReviewedAtUtc.Should().NotBeNull();
    }

    [Fact]
    public async Task ReviewAsync_accepts_a_clean_pass_with_no_findings()
    {
        var lesson = SeedLesson();
        var exercise = new Exercise(
            "Clean Exercise", "Fill in the blank.", "gap_fill",
            ExerciseRendererType.Formio, ExerciseSourceMode.Manual,
            formSchemaJson: SimpleSchema, lessonId: lesson.Id);
        _db.Exercises.Add(exercise);
        await _db.SaveChangesAsync();

        var sut = CreateSut(new StubAiProvider("""{ "verdict": "Pass", "findings": [] }"""));

        var result = await sut.ReviewAsync(exercise.Id);

        result.Verdict.Should().Be("Pass");
        result.Findings.Should().BeEmpty();
    }

    [Fact]
    public async Task ReviewAsync_throws_a_clear_error_for_an_unknown_exercise()
    {
        var sut = CreateSut(new StubAiProvider("""{ "verdict": "Pass", "findings": [] }"""));

        var act = () => sut.ReviewAsync(Guid.NewGuid());

        await act.Should().ThrowAsync<ExerciseAiReviewException>();
    }

    [Fact]
    public async Task ReviewAsync_throws_when_the_ai_response_has_no_verdict()
    {
        var lesson = SeedLesson();
        var exercise = new Exercise(
            "Broken Response Exercise", "Fill in the blank.", "gap_fill",
            ExerciseRendererType.Formio, ExerciseSourceMode.Manual,
            formSchemaJson: SimpleSchema, lessonId: lesson.Id);
        _db.Exercises.Add(exercise);
        await _db.SaveChangesAsync();

        var sut = CreateSut(new StubAiProvider("""{ "findings": [] }"""));

        var act = () => sut.ReviewAsync(exercise.Id);

        await act.Should().ThrowAsync<ExerciseAiReviewException>();
    }

    [Fact]
    public async Task ReviewAsync_includes_schema_question_text_and_parent_lesson_title_in_the_prompt()
    {
        var lesson = SeedLesson("Simple Past");
        var exercise = new Exercise(
            "Simple Past Gap Fill", "Fill in the blank.", "gap_fill",
            ExerciseRendererType.Formio, ExerciseSourceMode.Manual,
            formSchemaJson: SimpleSchema, lessonId: lesson.Id);
        _db.Exercises.Add(exercise);
        await _db.SaveChangesAsync();

        var capturingProvider = new StubAiProvider("""{ "verdict": "Pass", "findings": [] }""");
        var sut = CreateSut(capturingProvider);

        await sut.ReviewAsync(exercise.Id);

        capturingProvider.LastPrompt.Should().Contain("Simple Past"); // parent Lesson title
        capturingProvider.LastPrompt.Should().Contain("past tense of 'go'"); // schema question text
    }

    /// <summary>2026-08-13 regression — found live: a real multiple_choice_single Exercise with
    /// genuine answer options (radio "values") got AI-review findings claiming "no answer options
    /// provided," making the exercise "unanswerable." The exercise data was correct — the schema
    /// walker was extracting only each component's "label" and silently dropping "values" (the
    /// actual choices), so the AI never saw them and was reviewing an incomplete picture, not a
    /// real defect. This locks in that the choices reach the prompt.</summary>
    [Fact]
    public async Task ReviewAsync_includes_radio_answer_options_in_the_prompt_not_just_the_question_label()
    {
        var lesson = SeedLesson();
        const string schemaWithChoices = """
            {"components":[
              {"type":"content","key":"audio_player","html":"<figure><audio src=\"/api/lesson-media/generated-media/system/x.wav\"></audio></figure>"},
              {"type":"content","key":"instructions","html":"<p>Choose the price that matches the audio.</p>"},
              {"type":"radio","key":"q1","label":"How much is it?","values":[
                {"label":"$8.50","value":"q1_opt_0"},
                {"label":"$80.50","value":"q1_opt_1"},
                {"label":"$8.15","value":"q1_opt_2"}
              ]}
            ]}
            """;
        var exercise = new Exercise(
            "Choose the correct answer", "Choose the price that matches the audio.", "multiple_choice_single",
            ExerciseRendererType.Formio, ExerciseSourceMode.Manual,
            formSchemaJson: schemaWithChoices, lessonId: lesson.Id);
        _db.Exercises.Add(exercise);
        await _db.SaveChangesAsync();

        var capturingProvider = new StubAiProvider("""{ "verdict": "Pass", "findings": [] }""");
        var sut = CreateSut(capturingProvider);

        await sut.ReviewAsync(exercise.Id);

        capturingProvider.LastPrompt.Should().Contain("$8.50");
        capturingProvider.LastPrompt.Should().Contain("$80.50");
        capturingProvider.LastPrompt.Should().Contain("$8.15");
    }

    /// <summary>2026-08-13 — user-requested "length/coverage" check: the reviewer now gets a
    /// ground-truth question count plus a plain-text summary of what the parent Lesson actually
    /// teaches, so it can judge whether a short Exercise is proportionate to the Lesson's scope
    /// instead of guessing from prose alone.</summary>
    [Fact]
    public async Task ReviewAsync_includes_question_count_and_lesson_scope_in_the_prompt()
    {
        var lesson = new Lesson(
            "Ordinal Dates", "<p>Learn to say and write dates using ordinal numbers: 1st, 2nd, 3rd, and so on, plus the months of the year.</p>",
            LessonSourceMode.Manual);
        _db.Lessons.Add(lesson);
        await _db.SaveChangesAsync();

        const string oneQuestionSchema = """{"components":[{"type":"textfield","key":"q1","label":"What is today's date?"}]}""";
        var exercise = new Exercise(
            "Write the date", "Write today's date.", "gap_fill",
            ExerciseRendererType.Formio, ExerciseSourceMode.Manual,
            formSchemaJson: oneQuestionSchema, lessonId: lesson.Id);
        _db.Exercises.Add(exercise);
        await _db.SaveChangesAsync();

        var capturingProvider = new StubAiProvider("""{ "verdict": "Pass", "findings": [] }""");
        var sut = CreateSut(capturingProvider);

        await sut.ReviewAsync(exercise.Id);

        capturingProvider.LastPrompt.Should().Contain("questionCount: 1");
        capturingProvider.LastPrompt.Should().Contain("ordinal numbers"); // lesson scope text
    }

    [Fact]
    public async Task ReviewAsync_extracts_images_from_form_schema_content_components()
    {
        var lesson = SeedLesson();
        const string schemaWithImage = """
            {"components":[
              {"type":"content","key":"passage","html":"<p>Look at this:</p><img src=\"/api/lesson-media/generated-media/x.png\" />"}
            ]}
            """;
        var exercise = new Exercise(
            "Image Question", "Look at the image.", "short_answer",
            ExerciseRendererType.Formio, ExerciseSourceMode.Manual,
            formSchemaJson: schemaWithImage, lessonId: lesson.Id);
        _db.Exercises.Add(exercise);
        await _db.SaveChangesAsync();

        var storage = new FakeFileStorageService();
        var sut = CreateSut(new StubAiProvider("""{ "verdict": "Pass", "findings": [] }"""), storage);

        await sut.ReviewAsync(exercise.Id);

        storage.RequestedKeys.Should().ContainSingle().Which.Should().Be("generated-media/x.png");
    }

    private sealed class StubContextBuilder : IAiContextBuilder
    {
        public Task<AiRequest> BuildAsync(string promptKey, IReadOnlyDictionary<string, string> variables, CancellationToken ct = default)
        {
            var rendered = string.Join("\n", variables.Select(kv => $"{kv.Key}: {kv.Value}"));
            return Task.FromResult(new AiRequest(promptKey, rendered, MaxOutputTokens: 800));
        }
    }

    private sealed class StubResolver(IAiProvider provider) : IAiProviderResolver
    {
        public AiProviderPair ResolveLlm(string featureKey, string categoryKey) =>
            new(new AiProviderSelection(provider, provider.ProviderName, "stub-model"), Fallback: null);
        public AiTtsProviderSelection ResolveTts(string featureKey, string categoryKey) => throw new NotSupportedException();
        public AiImageProviderSelection ResolveImage(string featureKey, string categoryKey) => throw new NotSupportedException();
        public AiVideoProviderSelection ResolveVideo(string featureKey, string categoryKey) => throw new NotSupportedException();
    }

    private sealed class StubAiProvider(string responseJson) : IAiProvider
    {
        public string LastPrompt { get; private set; } = "";
        public string ProviderName => "stub-provider";

        public Task<AiResponse> CompleteAsync(AiRequest request, CancellationToken ct = default)
        {
            LastPrompt = request.RenderedPrompt;
            return Task.FromResult(new AiResponse(responseJson, 10, 10, 0m, "stub-model", ProviderName));
        }
    }

    private sealed class ThrowingFileStorageService : LinguaCoach.Application.Storage.IFileStorageService
    {
        public Task<string> SaveAsync(string key, Stream content, string contentType, CancellationToken ct = default, long? knownSizeBytes = null) =>
            throw new NotSupportedException();
        public Task<Stream> ReadAsync(string key, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task DeleteAsync(string key, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<bool> ExistsAsync(string key, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task MoveAsync(string fromKey, string toKey, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<LinguaCoach.Application.Storage.SignedUrlResult> GenerateSignedUrlAsync(string key, TimeSpan expiry, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public string GenerateKey(string ownerId, string category, string extension) =>
            throw new NotSupportedException();
        public Task<string?> HealthCheckAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<LinguaCoach.Application.Storage.SignedUrlResult> GenerateUploadUrlAsync(string key, TimeSpan expiry, string contentType, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakeFileStorageService : LinguaCoach.Application.Storage.IFileStorageService
    {
        public List<string> RequestedKeys { get; } = [];

        public Task<Stream> ReadAsync(string key, CancellationToken ct = default)
        {
            RequestedKeys.Add(key);
            return Task.FromResult<Stream>(new MemoryStream([1, 2, 3, 4]));
        }
        public Task<string> SaveAsync(string key, Stream content, string contentType, CancellationToken ct = default, long? knownSizeBytes = null) =>
            throw new NotSupportedException();
        public Task DeleteAsync(string key, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<bool> ExistsAsync(string key, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task MoveAsync(string fromKey, string toKey, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<LinguaCoach.Application.Storage.SignedUrlResult> GenerateSignedUrlAsync(string key, TimeSpan expiry, CancellationToken ct = default) =>
            throw new NotSupportedException();
        public string GenerateKey(string ownerId, string category, string extension) =>
            throw new NotSupportedException();
        public Task<string?> HealthCheckAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();
        public Task<LinguaCoach.Application.Storage.SignedUrlResult> GenerateUploadUrlAsync(string key, TimeSpan expiry, string contentType, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
