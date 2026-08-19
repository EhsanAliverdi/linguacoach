using FluentAssertions;
using LinguaCoach.Application.Ai;
using LinguaCoach.Application.Media;
using LinguaCoach.Domain.Entities;
using LinguaCoach.Domain.Enums;
using LinguaCoach.Infrastructure.Ai;
using LinguaCoach.Infrastructure.Lessons;
using LinguaCoach.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace LinguaCoach.UnitTests.Lessons;

/// <summary>Exercises LessonPronunciationVideoGenerationService's batch-draining loop against a
/// stub IGeneratedMediaAssetService and a stub AI narration provider, per CLAUDE.md's "tests use
/// fake/mock providers, never real AI" rule.</summary>
public sealed class LessonPronunciationVideoGenerationServiceTests : IDisposable
{
    private readonly LinguaCoachDbContext _db;

    public LessonPronunciationVideoGenerationServiceTests()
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

    private LessonPronunciationVideoGenerationService CreateSut(StubMediaService media, IAiProvider? narrationProvider = null) =>
        new(_db, media,
            new StubContextBuilder(),
            new AiExecutionService(_db, new StubResolver(narrationProvider ?? new StubAiProvider("""{ "narration": "Let's practice this sound together." }""")), quota: null!, NullLogger<AiExecutionService>.Instance),
            NullLogger<LessonPronunciationVideoGenerationService>.Instance);

    private (Lesson Lesson, LessonPronunciationVideo Row) SeedPendingSound(
        string ipa = "/dʒ/", string exampleWord = "job", string body = "<p>Two sounds.</p>")
    {
        var lesson = new Lesson("Pronouncing /dʒ/", body, LessonSourceMode.Manual, skill: "pronunciation");
        _db.Lessons.Add(lesson);
        _db.SaveChanges();
        var row = new LessonPronunciationVideo(lesson.Id, ipa, exampleWord);
        _db.LessonPronunciationVideos.Add(row);
        _db.SaveChanges();
        return (lesson, row);
    }

    [Fact]
    public async Task ProcessPendingAsync_generates_a_video_marks_the_row_generated_and_embeds_it_in_the_lesson_body()
    {
        var (lesson, row) = SeedPendingSound();
        var media = new StubMediaService(_db);
        var sut = CreateSut(media);

        var outcomes = await sut.ProcessPendingAsync(maxVideos: 5);

        outcomes.Should().ContainSingle(o => o.Succeeded && o.Ipa == "/dʒ/");
        media.GenerateCalls.Should().Be(1);
        media.LastRequest!.MediaType.Should().Be("Video");
        media.LastRequest.SourceText.Should().Contain("/dʒ/").And.Contain("job");

        var reloadedRow = await _db.LessonPronunciationVideos.AsNoTracking().FirstAsync(v => v.Id == row.Id);
        reloadedRow.Status.Should().Be(PronunciationVideoStatus.Generated);
        reloadedRow.GeneratedMediaAssetId.Should().NotBeNull();

        var reloadedLesson = await _db.Lessons.AsNoTracking().FirstAsync(l => l.Id == lesson.Id);
        reloadedLesson.Body.Should().Contain("<video controls");
        reloadedLesson.Body.Should().Contain("lesson-pronunciation-video:/dʒ/");
    }

    [Fact]
    public async Task ProcessPendingAsync_embeds_the_AI_written_narration_into_the_Veo_prompt()
    {
        SeedPendingSound("/dʒ/", "job");
        var media = new StubMediaService(_db);
        var sut = CreateSut(media, new StubAiProvider("""{ "narration": "Say job, job, job with me." }"""));

        await sut.ProcessPendingAsync(maxVideos: 5);

        media.LastRequest!.SourceText.Should().Contain("Say job, job, job with me.");
        media.LastRequest.SourceText.Should().Contain("animated cartoon English teacher");
    }

    [Fact]
    public async Task ProcessPendingAsync_falls_back_to_a_template_narration_if_the_AI_call_fails()
    {
        SeedPendingSound("/dʒ/", "job");
        var media = new StubMediaService(_db);
        var sut = CreateSut(media, new ThrowingAiProvider());

        var outcomes = await sut.ProcessPendingAsync(maxVideos: 5);

        // A narration-script failure must not block the video itself — the batch still succeeds
        // using the deterministic fallback template.
        outcomes.Should().ContainSingle(o => o.Succeeded && o.Ipa == "/dʒ/");
        media.LastRequest!.SourceText.Should().Contain("/dʒ/").And.Contain("job");
    }

    [Fact]
    public async Task ProcessPendingAsync_only_processes_up_to_maxVideos_rows()
    {
        SeedPendingSound("/dʒ/", "job");
        SeedPendingSound("/tʃ/", "chair");
        SeedPendingSound("/ʃ/", "shoe");
        var media = new StubMediaService(_db);
        var sut = CreateSut(media);

        var outcomes = await sut.ProcessPendingAsync(maxVideos: 2);

        outcomes.Should().HaveCount(2);
        (await _db.LessonPronunciationVideos.CountAsync(v => v.Status == PronunciationVideoStatus.Pending)).Should().Be(1);
    }

    [Fact]
    public async Task ProcessPendingAsync_marks_a_row_failed_without_aborting_the_rest_of_the_batch()
    {
        SeedPendingSound("/dʒ/", "job");
        SeedPendingSound("/tʃ/", "chair");
        var media = new StubMediaService(_db) { FailOnSourceTextContaining = "/dʒ/" };
        var sut = CreateSut(media);

        var outcomes = await sut.ProcessPendingAsync(maxVideos: 5);

        outcomes.Should().HaveCount(2);
        outcomes.Should().ContainSingle(o => !o.Succeeded && o.Ipa == "/dʒ/");
        outcomes.Should().ContainSingle(o => o.Succeeded && o.Ipa == "/tʃ/");

        var failedRow = await _db.LessonPronunciationVideos.AsNoTracking().FirstAsync(v => v.Ipa == "/dʒ/");
        failedRow.Status.Should().Be(PronunciationVideoStatus.Failed);
        failedRow.FailureReason.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task ProcessPendingAsync_does_not_duplicate_the_embed_if_the_marker_already_exists()
    {
        var (lesson, row) = SeedPendingSound(body: "<p>Text.</p>\n<!-- lesson-pronunciation-video:/dʒ/ -->\n<figure class=\"lesson-media\"><video src=\"/existing.mp4\"></video></figure>");
        var media = new StubMediaService(_db);
        var sut = CreateSut(media);

        await sut.ProcessPendingAsync(maxVideos: 5);

        var reloadedLesson = await _db.Lessons.AsNoTracking().FirstAsync(l => l.Id == lesson.Id);
        // Body should still only have the one, pre-existing marker occurrence.
        var occurrences = System.Text.RegularExpressions.Regex.Matches(reloadedLesson.Body, "lesson-pronunciation-video:/dʒ/").Count;
        occurrences.Should().Be(1);
    }

    /// <summary>Takes the same DbContext the test/SUT share and actually inserts a
    /// GeneratedMediaAsset row on generate — mirroring what the real GeneratedMediaAssetService
    /// does — since LessonPronunciationVideo.GeneratedMediaAssetId has a real FK constraint that a
    /// stub returning a bare, never-persisted Guid would violate.</summary>
    private sealed class StubMediaService(LinguaCoachDbContext db) : IGeneratedMediaAssetService
    {
        public int GenerateCalls { get; private set; }
        public GenerateMediaRequest? LastRequest { get; private set; }
        public string? FailOnSourceTextContaining { get; set; }

        public async Task<GeneratedMediaAssetDto> GenerateAsync(
            GenerateMediaRequest request, Guid? createdByUserId, CancellationToken ct = default)
        {
            GenerateCalls++;
            LastRequest = request;
            if (FailOnSourceTextContaining is not null && request.SourceText.Contains(FailOnSourceTextContaining))
                throw new GeneratedMediaGenerationException("Veo API returned 500.");

            var asset = new GeneratedMediaAsset(
                GeneratedMediaType.Video, request.SourceText, $"x/{Guid.NewGuid():N}.mp4", "video/mp4",
                "fake", "fake", voice: null, durationMs: 8000);
            db.GeneratedMediaAssets.Add(asset);
            await db.SaveChangesAsync(ct);

            return new GeneratedMediaAssetDto(
                asset.Id, request.MediaType, request.SourceText, request.Tags ?? [],
                "/api/lesson-media/fake-key.mp4", "video/mp4", "fake", "fake", null, 8000,
                "Generated", DateTime.UtcNow);
        }

        public Task<GeneratedMediaAssetDto?> MarkAttachedAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult<GeneratedMediaAssetDto?>(null);

        public Task<GeneratedMediaAssetDto?> SetManuallyReviewedAsync(Guid id, bool value, CancellationToken ct = default) =>
            Task.FromResult<GeneratedMediaAssetDto?>(null);

        public Task<IReadOnlyList<GeneratedMediaAssetDto>> ListAsync(
            string? mediaType = null, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GeneratedMediaAssetDto>>([]);

        public Task<GeneratedMediaAssetDto?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult<GeneratedMediaAssetDto?>(null);

        public Task<GeneratedMediaAssetDto?> GetByUrlAsync(string url, CancellationToken ct = default) =>
            Task.FromResult<GeneratedMediaAssetDto?>(null);

        public Task<GeneratedMediaAssetDto?> UpdateMetadataAsync(Guid id, UpdateMediaAssetRequest request, CancellationToken ct = default) =>
            Task.FromResult<GeneratedMediaAssetDto?>(null);

        public Task<bool> DeleteAsync(Guid id, CancellationToken ct = default) => Task.FromResult(false);

        public Task<IReadOnlyList<MediaUsageDto>> GetUsagesAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<MediaUsageDto>>([]);

        public Task<GeneratedMediaAssetDto?> ReplaceFileAsync(Guid id, Stream fileStream, string contentType, CancellationToken ct = default) =>
            Task.FromResult<GeneratedMediaAssetDto?>(null);

        public Task<RegeneratePreviewResultDto?> RegeneratePreviewAsync(Guid id, string newSourceText, CancellationToken ct = default) =>
            Task.FromResult<RegeneratePreviewResultDto?>(null);

        public Task<GeneratedMediaAssetDto?> RegenerateConfirmAsync(Guid id, RegenerateConfirmRequest request, CancellationToken ct = default) =>
            Task.FromResult<GeneratedMediaAssetDto?>(null);

        public Task<ImageEditChatResultDto> EditChatAsync(Guid id, ImageEditChatRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<GeneratedMediaAssetDto> RegisterUploadedAssetAsync(RegisterUploadedAssetRequest request, Guid? createdByUserId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<GeneratedMediaAssetDto> RegisterExistingByUrlAsync(
            string url, string sourceText, IReadOnlyList<string>? tags, string? content,
            Guid? createdByUserId, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class StubContextBuilder : IAiContextBuilder
    {
        public Task<AiRequest> BuildAsync(string promptKey, IReadOnlyDictionary<string, string> variables, CancellationToken ct = default)
        {
            var rendered = string.Join("\n", variables.Select(kv => $"{kv.Key}: {kv.Value}"));
            return Task.FromResult(new AiRequest(promptKey, rendered, MaxOutputTokens: 200));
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

    private sealed class ThrowingAiProvider : IAiProvider
    {
        public string ProviderName => "throwing-provider";
        public Task<AiResponse> CompleteAsync(AiRequest request, CancellationToken ct = default) =>
            throw new InvalidOperationException("Narration script AI call failed.");
    }
}
