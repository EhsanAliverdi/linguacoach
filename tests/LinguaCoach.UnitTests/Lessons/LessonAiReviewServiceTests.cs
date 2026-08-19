using FluentAssertions;
using LinguaCoach.Application.Ai;
using LinguaCoach.Application.Lessons;
using LinguaCoach.Domain.Entities;
using LinguaCoach.Domain.Enums;
using LinguaCoach.Infrastructure.Ai;
using LinguaCoach.Infrastructure.Lessons;
using LinguaCoach.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace LinguaCoach.UnitTests.Lessons;

/// <summary>Exercises the full LessonAiReviewService pipeline (body parsing → prompt variables →
/// AiExecutionService → response parsing → Lesson.RecordAiReview persistence) against a stub
/// IAiProvider/IAiProviderResolver, matching CLAUDE.md's "tests use fake/mock providers, never
/// real AI" rule. A real AiExecutionService + SQLite in-memory DbContext are used (not further
/// mocked) so the resolver/fallback/usage-logging plumbing is exercised for real.</summary>
public sealed class LessonAiReviewServiceTests : IDisposable
{
    private readonly LinguaCoachDbContext _db;

    public LessonAiReviewServiceTests()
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

    private LessonAiReviewService CreateSut(IAiProvider provider) =>
        new(_db,
            new StubContextBuilder(),
            new AiExecutionService(_db, new StubResolver(provider), quota: null!, NullLogger<AiExecutionService>.Instance),
            new ThrowingFileStorageService(), // no images in these tests' Lesson bodies — never called
            NullLogger<LessonAiReviewService>.Instance);

    [Fact]
    public async Task ReviewAsync_persists_the_verdict_and_findings_on_the_lesson()
    {
        var lesson = new Lesson("Present Perfect", "<p>Used for past actions with present relevance.</p>", LessonSourceMode.Manual);
        _db.Lessons.Add(lesson);
        await _db.SaveChangesAsync();

        var sut = CreateSut(new StubAiProvider("""
            { "verdict": "NeedsWork", "findings": [
              { "category": "Style", "severity": "Suggestion", "summary": "Could use a real example.", "detail": null }
            ] }
            """));

        var result = await sut.ReviewAsync(lesson.Id);

        result.Verdict.Should().Be("NeedsWork");
        result.Findings.Should().ContainSingle(f => f.Category == "Style" && f.Severity == "Suggestion");

        var reloaded = await _db.Lessons.AsNoTracking().FirstAsync(l => l.Id == lesson.Id);
        reloaded.AiReviewVerdict.Should().Be("NeedsWork");
        reloaded.AiReviewFindingsJson.Should().Contain("Could use a real example.");
        // Regression (2026-08-10): must be camelCase, matching what a fresh review's HTTP response
        // already returns and what the frontend's openLastAiReview() re-parses this JSON as —
        // PascalCase here silently broke every re-opened "Last review" (verdict/timestamp still
        // showed via their own columns, but every finding bound to nothing and rendered blank).
        reloaded.AiReviewFindingsJson.Should().Contain("\"category\"").And.NotContain("\"Category\"");
        reloaded.AiReviewFindingsJson.Should().Contain("\"severity\"").And.NotContain("\"Severity\"");
        reloaded.AiReviewFindingsJson.Should().Contain("\"summary\"").And.NotContain("\"Summary\"");
        reloaded.AiReviewProvider.Should().Be("stub-provider");
        reloaded.AiReviewedAtUtc.Should().NotBeNull();
    }

    [Fact]
    public async Task ReviewAsync_accepts_a_clean_pass_with_no_findings()
    {
        var lesson = new Lesson("Simple Present", "<p>Used for habits and routines.</p>", LessonSourceMode.Manual);
        _db.Lessons.Add(lesson);
        await _db.SaveChangesAsync();

        var sut = CreateSut(new StubAiProvider("""{ "verdict": "Pass", "findings": [] }"""));

        var result = await sut.ReviewAsync(lesson.Id);

        result.Verdict.Should().Be("Pass");
        result.Findings.Should().BeEmpty();
    }

    [Fact]
    public async Task ReviewAsync_recovers_from_a_javascript_style_escaped_apostrophe_in_the_response()
    {
        // Gemini occasionally writes \' (invalid JSON — only \" \\ \/ \b \f \n \r \t \uXXXX are
        // legal escapes) instead of a bare '. Regression test for a real production failure.
        var lesson = new Lesson("Contractions", "<p>Don't vs. do not.</p>", LessonSourceMode.Manual);
        _db.Lessons.Add(lesson);
        await _db.SaveChangesAsync();

        var sut = CreateSut(new StubAiProvider(
            "{ \"verdict\": \"NeedsWork\", \"findings\": [{ \"category\": \"Content\", \"severity\": \"Warning\", \"summary\": \"Doesn\\'t explain contractions clearly.\" }] }"));

        var result = await sut.ReviewAsync(lesson.Id);

        result.Verdict.Should().Be("NeedsWork");
        result.Findings.Should().ContainSingle(f => f.Summary == "Doesn't explain contractions clearly.");
    }

    [Fact]
    public async Task ReviewAsync_throws_a_clear_error_for_an_unknown_lesson()
    {
        var sut = CreateSut(new StubAiProvider("""{ "verdict": "Pass", "findings": [] }"""));

        var act = () => sut.ReviewAsync(Guid.NewGuid());

        await act.Should().ThrowAsync<LessonAiReviewException>();
    }

    [Fact]
    public async Task ReviewAsync_throws_when_the_ai_response_has_no_verdict()
    {
        var lesson = new Lesson("Broken Response Lesson", "<p>Body.</p>", LessonSourceMode.Manual);
        _db.Lessons.Add(lesson);
        await _db.SaveChangesAsync();

        var sut = CreateSut(new StubAiProvider("""{ "findings": [] }"""));

        var act = () => sut.ReviewAsync(lesson.Id);

        await act.Should().ThrowAsync<LessonAiReviewException>();
    }

    [Fact]
    public async Task ReviewAsync_includes_linked_exercises_in_the_prompt_for_practice_alignment_review()
    {
        var lesson = new Lesson("Simple Past", "<p>Used for finished past actions.</p>", LessonSourceMode.Manual);
        _db.Lessons.Add(lesson);
        await _db.SaveChangesAsync();

        var exercise = new Exercise(
            "Simple Past Gap Fill", "Fill in the correct past tense form.", "gap_fill",
            ExerciseRendererType.Custom, ExerciseSourceMode.Manual,
            description: "Practice conjugating regular and irregular verbs in the simple past.",
            lessonId: lesson.Id);
        _db.Exercises.Add(exercise);
        await _db.SaveChangesAsync();

        var capturingProvider = new StubAiProvider("""{ "verdict": "Pass", "findings": [] }""");
        var sut = CreateSut(capturingProvider);

        await sut.ReviewAsync(lesson.Id);

        capturingProvider.LastPrompt.Should().Contain("Simple Past Gap Fill");
        capturingProvider.LastPrompt.Should().Contain("gap_fill");
        capturingProvider.LastPrompt.Should().Contain("conjugating regular and irregular verbs");
    }

    [Fact]
    public async Task ReviewAsync_reflects_the_lesson_body_examples_and_common_mistakes_in_the_prompt()
    {
        var lesson = new Lesson(
            "Countable and Uncountable Nouns",
            "<p>Some nouns can be counted, some cannot.</p><ul><li>an apple</li><li>water</li></ul>",
            LessonSourceMode.Manual,
            examplesJson: "[\"I have three apples.\"]",
            commonMistakesJson: "[\"Saying 'a water' instead of 'some water'.\"]");
        _db.Lessons.Add(lesson);
        await _db.SaveChangesAsync();

        var capturingProvider = new StubAiProvider("""{ "verdict": "Pass", "findings": [] }""");
        var sut = CreateSut(capturingProvider);

        await sut.ReviewAsync(lesson.Id);

        capturingProvider.LastPrompt.Should().Contain("Countable and Uncountable Nouns");
        capturingProvider.LastPrompt.Should().Contain("an apple");
        capturingProvider.LastPrompt.Should().Contain("I have three apples.");
        capturingProvider.LastPrompt.Should().Contain("Saying 'a water' instead of 'some water'.");
    }

    [Fact]
    public async Task ReviewAsync_describes_an_embedded_video_by_its_caption_without_crashing()
    {
        // 2026-08-17 — regression: before LessonBodyParser recognized a "video" figure kind, a
        // <video> block matched neither the audio nor img branch and was silently invisible to
        // the reviewer (parsed as nothing) — the review still "succeeded" but had zero awareness
        // the video existed at all. Now it's described by its caption, same as audio's transcript.
        var lesson = new Lesson(
            "Pronouncing /dʒ/",
            "<p>Watch the video below.</p><figure class=\"lesson-media\"><video controls src=\"/api/lesson-media/generated-media/x/1.mp4\"></video><figcaption>A mouth clearly pronouncing /dʒ/, as in 'job'.</figcaption></figure>",
            LessonSourceMode.Manual);
        _db.Lessons.Add(lesson);
        await _db.SaveChangesAsync();

        var capturingProvider = new StubAiProvider("""{ "verdict": "Pass", "findings": [] }""");
        var sut = CreateSut(capturingProvider);

        await sut.ReviewAsync(lesson.Id);

        capturingProvider.LastPrompt.Should().Contain("[Video caption: A mouth clearly pronouncing /dʒ/, as in 'job'.]");
        capturingProvider.LastPrompt.Should().NotContain("<video");
    }

    private sealed class StubContextBuilder : IAiContextBuilder
    {
        public Task<AiRequest> BuildAsync(string promptKey, IReadOnlyDictionary<string, string> variables, CancellationToken ct = default)
        {
            // Mirrors DbPromptAiContextBuilder's own {{var}} substitution against a minimal
            // in-memory template, avoiding a dependency on the real seeded DB prompt row.
            var rendered = string.Join("\n", variables.Select(kv => $"{kv.Key}: {kv.Value}"));
            return Task.FromResult(new AiRequest(promptKey, rendered, MaxOutputTokens: 800));
        }
    }

    private sealed class StubResolver(IAiProvider provider) : IAiProviderResolver
    {
        public AiProviderPair ResolveLlm(string featureKey, string categoryKey) =>
            new(new AiProviderSelection(provider, provider.ProviderName, "stub-model"), Fallback: null);

        public AiTtsProviderSelection ResolveTts(string featureKey, string categoryKey) =>
            throw new NotSupportedException();

        public AiImageProviderSelection ResolveImage(string featureKey, string categoryKey) =>
            throw new NotSupportedException();

        public AiVideoProviderSelection ResolveVideo(string featureKey, string categoryKey) =>
            throw new NotSupportedException();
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
}
