using FluentAssertions;
using LinguaCoach.Application.Ai;
using LinguaCoach.Application.Modules;
using LinguaCoach.Domain.Entities;
using LinguaCoach.Domain.Enums;
using LinguaCoach.Infrastructure.Ai;
using LinguaCoach.Infrastructure.Modules;
using LinguaCoach.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace LinguaCoach.UnitTests.Modules;

/// <summary>Exercises the full ModuleAiReviewService pipeline (linked Lesson/Exercise content
/// extraction → prompt variables → AiExecutionService → response parsing →
/// Module.RecordAiReview persistence) against a stub IAiProvider/IAiProviderResolver, matching
/// CLAUDE.md's "tests use fake/mock providers, never real AI" rule. Mirrors
/// LessonAiReviewServiceTests's harness.</summary>
public sealed class ModuleAiReviewServiceTests : IDisposable
{
    private readonly LinguaCoachDbContext _db;

    public ModuleAiReviewServiceTests()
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

    private ModuleAiReviewService CreateSut(IAiProvider provider) =>
        new(_db,
            new StubContextBuilder(),
            new AiExecutionService(_db, new StubResolver(provider), quota: null!, NullLogger<AiExecutionService>.Instance),
            new ThrowingFileStorageService(), // no images in these tests' content — never called
            NullLogger<ModuleAiReviewService>.Instance);

    private (Module Module, Lesson Lesson, Exercise Exercise) SeedLinkedModule(
        string lessonTitle = "Present Perfect", string exerciseTitle = "Present Perfect Gap Fill")
    {
        var lesson = new Lesson(lessonTitle, "<p>Used for past actions with present relevance.</p>", LessonSourceMode.Manual);
        _db.Lessons.Add(lesson);
        _db.SaveChanges();

        var exercise = new Exercise(
            exerciseTitle, "Fill in the blank.", "gap_fill",
            ExerciseRendererType.Formio, ExerciseSourceMode.Manual,
            formSchemaJson: """{"components":[{"type":"textfield","key":"q1","label":"Complete the sentence."}]}""",
            lessonId: lesson.Id);
        _db.Exercises.Add(exercise);
        _db.SaveChanges();

        var module = new Module("Present Perfect Module", ModuleSourceMode.Manual);
        _db.Modules.Add(module);
        _db.SaveChanges();

        _db.ModuleLessonLinks.Add(new ModuleLessonLink(module.Id, lesson.Id, LessonResourceRole.Primary, 0));
        _db.ModuleExerciseLinks.Add(new ModuleExerciseLink(module.Id, exercise.Id, ModuleExerciseRole.PrimaryPractice, 0));
        _db.SaveChanges();

        return (module, lesson, exercise);
    }

    [Fact]
    public async Task ReviewAsync_persists_the_verdict_and_findings_on_the_module()
    {
        var (module, _, _) = SeedLinkedModule();

        var sut = CreateSut(new StubAiProvider("""
            { "verdict": "NeedsWork", "findings": [
              { "category": "Pedagogy", "severity": "Warning", "summary": "Exercise drifts from the Lesson topic.", "detail": null }
            ] }
            """));

        var result = await sut.ReviewAsync(module.Id);

        result.Verdict.Should().Be("NeedsWork");
        result.Findings.Should().ContainSingle(f => f.Category == "Pedagogy");

        var reloaded = await _db.Modules.AsNoTracking().FirstAsync(m => m.Id == module.Id);
        reloaded.AiReviewVerdict.Should().Be("NeedsWork");
        reloaded.AiReviewFindingsJson.Should().Contain("Exercise drifts from the Lesson topic.");
        // Regression guard, same class of bug LessonAiReviewService's own test guards against.
        reloaded.AiReviewFindingsJson.Should().Contain("\"category\"").And.NotContain("\"Category\"");
        reloaded.AiReviewProvider.Should().Be("stub-provider");
        reloaded.AiReviewedAtUtc.Should().NotBeNull();
    }

    [Fact]
    public async Task ReviewAsync_accepts_a_clean_pass_with_no_findings()
    {
        var (module, _, _) = SeedLinkedModule();
        var sut = CreateSut(new StubAiProvider("""{ "verdict": "Pass", "findings": [] }"""));

        var result = await sut.ReviewAsync(module.Id);

        result.Verdict.Should().Be("Pass");
        result.Findings.Should().BeEmpty();
    }

    [Fact]
    public async Task ReviewAsync_throws_a_clear_error_for_an_unknown_module()
    {
        var sut = CreateSut(new StubAiProvider("""{ "verdict": "Pass", "findings": [] }"""));

        var act = () => sut.ReviewAsync(Guid.NewGuid());

        await act.Should().ThrowAsync<ModuleAiReviewException>();
    }

    [Fact]
    public async Task ReviewAsync_includes_linked_lesson_and_exercise_content_in_the_prompt()
    {
        var (module, _, _) = SeedLinkedModule("Simple Past", "Simple Past Gap Fill");
        var capturingProvider = new StubAiProvider("""{ "verdict": "Pass", "findings": [] }""");
        var sut = CreateSut(capturingProvider);

        await sut.ReviewAsync(module.Id);

        capturingProvider.LastPrompt.Should().Contain("Simple Past"); // linked Lesson title
        capturingProvider.LastPrompt.Should().Contain("Simple Past Gap Fill"); // linked Exercise title
        capturingProvider.LastPrompt.Should().Contain("Complete the sentence."); // Exercise schema text
    }

    /// <summary>2026-08-13 — user-requested "coverage" check: the reviewer gets a per-Exercise and
    /// total question count across the whole linked bundle, so it can judge whether the Exercises
    /// collectively cover what the linked Lesson(s) teach instead of guessing from prose alone.</summary>
    [Fact]
    public async Task ReviewAsync_includes_per_exercise_and_total_question_counts_in_the_prompt()
    {
        var (module, _, _) = SeedLinkedModule();
        var capturingProvider = new StubAiProvider("""{ "verdict": "Pass", "findings": [] }""");
        var sut = CreateSut(capturingProvider);

        await sut.ReviewAsync(module.Id);

        capturingProvider.LastPrompt.Should().Contain("(1 question(s))"); // per-Exercise count, inline in the bundle header
        capturingProvider.LastPrompt.Should().Contain("totalQuestionCount: 1");
    }

    [Fact]
    public async Task ReviewAsync_does_not_throw_for_a_module_with_no_links()
    {
        var module = new Module("Empty Module", ModuleSourceMode.Manual);
        _db.Modules.Add(module);
        await _db.SaveChangesAsync();

        var sut = CreateSut(new StubAiProvider("""
            { "verdict": "NeedsWork", "findings": [
              { "category": "Structure", "severity": "Warning", "summary": "No content linked.", "detail": null }
            ] }
            """));

        var result = await sut.ReviewAsync(module.Id);

        result.Verdict.Should().Be("NeedsWork");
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
}
