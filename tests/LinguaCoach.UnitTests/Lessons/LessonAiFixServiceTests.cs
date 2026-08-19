using FluentAssertions;
using LinguaCoach.Application.Ai;
using LinguaCoach.Application.Lessons;
using LinguaCoach.Application.Media;
using LinguaCoach.Domain.Entities;
using LinguaCoach.Domain.Enums;
using LinguaCoach.Infrastructure.Ai;
using LinguaCoach.Infrastructure.Lessons;
using LinguaCoach.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace LinguaCoach.UnitTests.Lessons;

/// <summary>Exercises LessonAiFixService's full pipeline (media-stripping → prompt variables → AI
/// call → response parsing/sanitizing → media splice-back) against a stub IAiProvider, per
/// CLAUDE.md's "tests use fake/mock providers, never real AI" rule. Never persists anything —
/// ProposeFixAsync is preview-only by design (see ILessonAiFixService's doc comment).</summary>
public sealed class LessonAiFixServiceTests : IDisposable
{
    private readonly LinguaCoachDbContext _db;

    public LessonAiFixServiceTests()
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

    private LessonAiFixService CreateSut(
        IAiProvider provider, IGeneratedMediaAssetService? mediaService = null, ILessonAiReviewService? aiReviewService = null) =>
        new(_db,
            new StubContextBuilder(),
            new AiExecutionService(_db, new StubResolver(provider), quota: null!, NullLogger<AiExecutionService>.Instance),
            mediaService ?? new NotImplementedMediaService(),
            aiReviewService ?? new NotImplementedAiReviewService(),
            new ThrowingFileStorageService(),
            NullLogger<LessonAiFixService>.Instance);

    /// <summary>None of the pre-existing tests here exercise ProposeFullFixAsync's media generation
    /// or self-verification steps (only ProposeFixAsync) — this just throws if a future test
    /// accidentally reaches it without swapping in a real stub.</summary>
    private sealed class NotImplementedAiReviewService : ILessonAiReviewService
    {
        public Task<LessonAiReviewResult> ReviewAsync(Guid lessonId, Guid? exercisesLessonId = null, CancellationToken ct = default) => throw new NotImplementedException();
    }

    private sealed class NotImplementedMediaService : IGeneratedMediaAssetService
    {
        public Task<GeneratedMediaAssetDto> GenerateAsync(GenerateMediaRequest request, Guid? createdByUserId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<GeneratedMediaAssetDto?> MarkAttachedAsync(Guid id, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<GeneratedMediaAssetDto?> SetManuallyReviewedAsync(Guid id, bool value, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<GeneratedMediaAssetDto>> ListAsync(string? mediaType = null, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<GeneratedMediaAssetDto?> GetByIdAsync(Guid id, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<GeneratedMediaAssetDto?> GetByUrlAsync(string url, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<GeneratedMediaAssetDto?> UpdateMetadataAsync(Guid id, UpdateMediaAssetRequest request, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<bool> DeleteAsync(Guid id, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<MediaUsageDto>> GetUsagesAsync(Guid id, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<GeneratedMediaAssetDto?> ReplaceFileAsync(Guid id, Stream fileStream, string contentType, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<RegeneratePreviewResultDto?> RegeneratePreviewAsync(Guid id, string newSourceText, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<GeneratedMediaAssetDto?> RegenerateConfirmAsync(Guid id, RegenerateConfirmRequest request, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ImageEditChatResultDto> EditChatAsync(Guid id, ImageEditChatRequest request, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<GeneratedMediaAssetDto> RegisterUploadedAssetAsync(RegisterUploadedAssetRequest request, Guid? createdByUserId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<GeneratedMediaAssetDto> RegisterExistingByUrlAsync(string url, string sourceText, IReadOnlyList<string>? tags, string? content, Guid? createdByUserId, CancellationToken ct = default) => throw new NotImplementedException();
    }

    private static readonly LessonAiReviewFinding SampleFinding = new(
        "Content", "Warning", "The example sentence uses the wrong tense.", "Should be present perfect, not simple past.");

    [Fact]
    public async Task ProposeFixAsync_returns_a_proposal_without_persisting_anything()
    {
        var lesson = new Lesson("Present Perfect", "<p>Used for past actions with present relevance.</p>", LessonSourceMode.Manual);
        _db.Lessons.Add(lesson);
        await _db.SaveChangesAsync();

        var sut = CreateSut(new StubAiProvider("""
            { "explanation": "Fixed the tense in the example.",
              "title": "Present Perfect",
              "body": "<p>Used for past actions with present relevance (corrected).</p>",
              "examples": ["I have visited Paris."],
              "commonMistakes": [],
              "usageNotes": null }
            """));

        var proposal = await sut.ProposeFixAsync(lesson.Id, SampleFinding);

        proposal.Title.Should().Be("Present Perfect");
        proposal.Body.Should().Contain("corrected");
        proposal.Examples.Should().ContainSingle("I have visited Paris.");
        proposal.Explanation.Should().Contain("tense");

        // Preview only — the Lesson itself must be untouched.
        var reloaded = await _db.Lessons.AsNoTracking().FirstAsync(l => l.Id == lesson.Id);
        reloaded.Body.Should().Be("<p>Used for past actions with present relevance.</p>");
    }

    [Fact]
    public async Task ProposeFixAsync_strips_embedded_media_before_the_ai_call_and_splices_it_back_unchanged()
    {
        const string mediaBlock = "<!-- lesson-media-gap:vocabulary.test:image:v2 -->\n<figure class=\"lesson-media\"><img src=\"/api/lesson-media/x.png\" alt=\"\" /></figure>";
        var lesson = new Lesson("Colors", $"<p>Some colors text.</p>\n{mediaBlock}", LessonSourceMode.Manual);
        _db.Lessons.Add(lesson);
        await _db.SaveChangesAsync();

        var capturingProvider = new StubAiProvider("""
            { "explanation": "Clarified the wording.", "title": "Colors",
              "body": "<p>Some clearer colors text.</p>", "examples": [], "commonMistakes": [], "usageNotes": null }
            """);
        var sut = CreateSut(capturingProvider);

        var proposal = await sut.ProposeFixAsync(lesson.Id, SampleFinding);

        // The AI never saw the media block in its prompt...
        capturingProvider.LastPrompt.Should().NotContain("lesson-media-gap");
        capturingProvider.LastPrompt.Should().NotContain("<figure");
        // ...but the proposal's body still has it, spliced back on unchanged.
        proposal.Body.Should().Contain(mediaBlock);
        proposal.Body.Should().StartWith("<p>Some clearer colors text.</p>");
    }

    [Fact]
    public async Task ProposeFullFixAsync_splices_the_original_media_back_onto_the_draft_when_the_fix_does_not_regenerate_it()
    {
        const string mediaBlock = "<!-- lesson-media-gap:listening.test:audio:v2 -->\n<figure class=\"lesson-media\"><audio controls src=\"/api/lesson-media/x.wav\"></audio><figcaption>t</figcaption></figure>";
        var lesson = new Lesson("Dates", $"<p>Some prose text.</p>\n{mediaBlock}", LessonSourceMode.Manual);
        _db.Lessons.Add(lesson);
        await _db.SaveChangesAsync();

        var provider = new StubAiProvider("""
            { "explanation": "Clarified the wording.", "title": "Dates",
              "body": "<p>Some clearer prose text.</p>", "examples": [], "commonMistakes": [], "remember": [],
              "usageNotes": null, "needsAudio": false, "needsImage": false, "needsVideo": false }
            """);
        var sut = CreateSut(provider, aiReviewService: new PassAiReviewService());

        var proposal = await sut.ProposeFullFixAsync(lesson.Id, [SampleFinding]);

        proposal.DraftLesson.Body.Should().Contain(mediaBlock);
        proposal.DraftLesson.Body.Should().StartWith("<p>Some clearer prose text.</p>");
    }

    private sealed class PassAiReviewService : ILessonAiReviewService
    {
        public Task<LessonAiReviewResult> ReviewAsync(Guid lessonId, Guid? exercisesLessonId = null, CancellationToken ct = default) =>
            Task.FromResult(new LessonAiReviewResult(lessonId, "Pass", [], "stub-provider", "stub-model", DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task ProposeFixAsync_throws_a_clear_error_for_an_unknown_lesson()
    {
        var sut = CreateSut(new StubAiProvider("""{ "explanation": "x", "title": "x", "body": "<p>x</p>" }"""));

        var act = () => sut.ProposeFixAsync(Guid.NewGuid(), SampleFinding);

        await act.Should().ThrowAsync<LessonAiFixException>();
    }

    [Fact]
    public async Task ProposeFixAsync_retries_once_on_bad_json_then_throws_if_still_bad()
    {
        var lesson = new Lesson("Broken", "<p>Body.</p>", LessonSourceMode.Manual);
        _db.Lessons.Add(lesson);
        await _db.SaveChangesAsync();

        var provider = new StubAiProvider("not json at all");
        var sut = CreateSut(provider);

        var act = () => sut.ProposeFixAsync(lesson.Id, SampleFinding);

        await act.Should().ThrowAsync<LessonAiFixException>();
        provider.CallCount.Should().Be(2); // one retry, per AiLessonGenerationService's precedent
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
        public int CallCount { get; private set; }
        public string ProviderName => "stub-provider";

        public Task<AiResponse> CompleteAsync(AiRequest request, CancellationToken ct = default)
        {
            CallCount++;
            LastPrompt = request.RenderedPrompt;
            return Task.FromResult(new AiResponse(responseJson, 10, 10, 0m, "stub-model", ProviderName));
        }
    }

    /// <summary>Every test Lesson here is image-free, so ReadAsync is never actually reached
    /// (LoadImageAttachmentsFromLessonMediaAsync only calls it per embedded &lt;img&gt; src) — this
    /// just satisfies the constructor.</summary>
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
