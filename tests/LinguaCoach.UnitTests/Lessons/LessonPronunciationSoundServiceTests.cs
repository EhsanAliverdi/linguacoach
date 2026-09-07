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

/// <summary>Exercises LessonPronunciationSoundService's full pipeline (body parsing → prompt →
/// AI call → response parsing, and the save/reconcile logic) against a stub IAiProvider, per
/// CLAUDE.md's "tests use fake/mock providers, never real AI" rule.</summary>
public sealed class LessonPronunciationSoundServiceTests : IDisposable
{
    private readonly LinguaCoachDbContext _db;

    public LessonPronunciationSoundServiceTests()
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

    private LessonPronunciationSoundService CreateSut(
        IAiProvider provider, IGeneratedMediaAssetService? mediaAssetService = null, ILessonMediaService? lessonMediaService = null) =>
        new(_db,
            new StubContextBuilder(),
            new AiExecutionService(_db, new StubResolver(provider), quota: null!, NullLogger<AiExecutionService>.Instance),
            mediaAssetService ?? new FakeGeneratedMediaAssetService(_db),
            lessonMediaService ?? new FakeLessonMediaService(),
            NullLogger<LessonPronunciationSoundService>.Instance);

    private Lesson SeedLesson(string title = "Pronouncing /dʒ/ and /tʃ/", string body = "<p>Two sounds: job and chair.</p>") =>
        SeedLesson(out _, title, body);

    private Lesson SeedLesson(out Guid id, string title = "Pronouncing /dʒ/ and /tʃ/", string body = "<p>Two sounds: job and chair.</p>")
    {
        var lesson = new Lesson(title, body, LessonSourceMode.Manual, skill: "pronunciation");
        _db.Lessons.Add(lesson);
        _db.SaveChanges();
        id = lesson.Id;
        return lesson;
    }

    [Fact]
    public async Task ProposeTargetSoundsAsync_parses_the_ai_response_into_sound_dtos()
    {
        var lesson = SeedLesson();
        var sut = CreateSut(new StubAiProvider("""
            { "sounds": [
              { "ipa": "/dʒ/", "exampleWord": "job" },
              { "ipa": "/tʃ/", "exampleWord": "chair" }
            ] }
            """));

        var result = await sut.ProposeTargetSoundsAsync(lesson.Id);

        result.Should().HaveCount(2);
        result.Should().ContainSingle(s => s.Ipa == "/dʒ/" && s.ExampleWord == "job");
        result.Should().ContainSingle(s => s.Ipa == "/tʃ/" && s.ExampleWord == "chair");
    }

    [Fact]
    public async Task ProposeTargetSoundsAsync_never_persists_anything()
    {
        var lesson = SeedLesson();
        var sut = CreateSut(new StubAiProvider("""{ "sounds": [{ "ipa": "/dʒ/", "exampleWord": "job" }] }"""));

        await sut.ProposeTargetSoundsAsync(lesson.Id);

        var reloaded = await _db.Lessons.AsNoTracking().FirstAsync(l => l.Id == lesson.Id);
        reloaded.TargetSoundsJson.Should().BeNull();
        (await _db.LessonPronunciationVideos.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task ProposeTargetSoundsAsync_skips_malformed_entries_rather_than_failing()
    {
        var lesson = SeedLesson();
        var sut = CreateSut(new StubAiProvider("""
            { "sounds": [
              { "ipa": "/dʒ/", "exampleWord": "job" },
              { "ipa": "", "exampleWord": "missing ipa" }
            ] }
            """));

        var result = await sut.ProposeTargetSoundsAsync(lesson.Id);

        result.Should().ContainSingle(s => s.Ipa == "/dʒ/");
    }

    [Fact]
    public async Task ProposeTargetSoundsAsync_throws_a_clear_error_for_an_unknown_lesson()
    {
        var sut = CreateSut(new StubAiProvider("""{ "sounds": [] }"""));

        var act = () => sut.ProposeTargetSoundsAsync(Guid.NewGuid());

        await act.Should().ThrowAsync<LessonPronunciationSoundException>();
    }

    [Fact]
    public async Task SaveTargetSoundsAsync_sets_lesson_target_sounds_json_and_creates_pending_rows()
    {
        var lesson = SeedLesson();
        var sut = CreateSut(new StubAiProvider("""{ "sounds": [] }"""));

        var result = await sut.SaveTargetSoundsAsync(lesson.Id, [
            new TargetSoundDto("/dʒ/", "job"),
            new TargetSoundDto("/tʃ/", "chair"),
        ]);

        result.Should().HaveCount(2);
        result.Should().OnlyContain(r => r.Status == "Pending");

        var reloaded = await _db.Lessons.AsNoTracking().FirstAsync(l => l.Id == lesson.Id);
        // Deserialize rather than substring-match — System.Text.Json escapes non-ASCII (ʒ/ʃ) as
        // \uXXXX by default, which is still correct, valid JSON, just not literally "/dʒ/" as text.
        var saved = System.Text.Json.JsonSerializer.Deserialize<List<TargetSoundDto>>(
            reloaded.TargetSoundsJson!, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        saved.Should().ContainSingle(s => s.Ipa == "/dʒ/" && s.ExampleWord == "job");
    }

    [Fact]
    public async Task SaveTargetSoundsAsync_rejects_a_duplicate_ipa_symbol()
    {
        var lesson = SeedLesson();
        var sut = CreateSut(new StubAiProvider("""{ "sounds": [] }"""));

        var act = () => sut.SaveTargetSoundsAsync(lesson.Id, [
            new TargetSoundDto("/dʒ/", "job"),
            new TargetSoundDto("/dʒ/", "giant"),
        ]);

        await act.Should().ThrowAsync<LessonPronunciationSoundException>().WithMessage("*Duplicate*");
    }

    [Fact]
    public async Task SaveTargetSoundsAsync_re_saving_the_same_sounds_does_not_duplicate_rows()
    {
        var lesson = SeedLesson();
        var sut = CreateSut(new StubAiProvider("""{ "sounds": [] }"""));

        await sut.SaveTargetSoundsAsync(lesson.Id, [new TargetSoundDto("/dʒ/", "job")]);
        var result = await sut.SaveTargetSoundsAsync(lesson.Id, [new TargetSoundDto("/dʒ/", "job")]);

        result.Should().HaveCount(1);
        (await _db.LessonPronunciationVideos.CountAsync(v => v.LessonId == lesson.Id)).Should().Be(1);
    }

    [Fact]
    public async Task SaveTargetSoundsAsync_removes_a_dropped_sounds_pending_row_but_keeps_a_generated_ones()
    {
        var lesson = SeedLesson();
        var sut = CreateSut(new StubAiProvider("""{ "sounds": [] }"""));
        await sut.SaveTargetSoundsAsync(lesson.Id, [
            new TargetSoundDto("/dʒ/", "job"),
            new TargetSoundDto("/tʃ/", "chair"),
        ]);

        // Simulate Phase 4's batch job having already generated the /tʃ/ video.
        var asset = new GeneratedMediaAsset(
            GeneratedMediaType.Video, "A mouth pronouncing /tʃ/.", "x/tsh.mp4", "video/mp4",
            "gemini", "veo-3.1-fast-generate-preview", voice: null, durationMs: 8000);
        _db.GeneratedMediaAssets.Add(asset);
        var tshRow = await _db.LessonPronunciationVideos.FirstAsync(v => v.LessonId == lesson.Id && v.Ipa == "/tʃ/");
        tshRow.MarkGenerated(asset.Id);
        await _db.SaveChangesAsync();

        // Admin drops both sounds from the list.
        var result = await sut.SaveTargetSoundsAsync(lesson.Id, []);

        // The still-Pending /dʒ/ row is gone; the already-Generated /tʃ/ row survives untouched.
        result.Should().ContainSingle(r => r.Ipa == "/tʃ/" && r.Status == "Generated");
    }

    [Fact]
    public async Task RetryAsync_resets_a_failed_row_back_to_pending()
    {
        var lesson = SeedLesson();
        var row = new LessonPronunciationVideo(lesson.Id, "/dʒ/", "job");
        row.MarkFailed("Veo timed out.");
        _db.LessonPronunciationVideos.Add(row);
        await _db.SaveChangesAsync();
        var sut = CreateSut(new StubAiProvider("""{ "sounds": [] }"""));

        var result = await sut.RetryAsync(row.Id);

        result.Status.Should().Be("Pending");
        result.FailureReason.Should().BeNull();
    }

    [Fact]
    public async Task RetryAsync_throws_for_an_unknown_row()
    {
        var sut = CreateSut(new StubAiProvider("""{ "sounds": [] }"""));

        var act = () => sut.RetryAsync(Guid.NewGuid());

        await act.Should().ThrowAsync<LessonPronunciationSoundException>();
    }

    [Fact]
    public async Task DeleteVideoAsync_clears_the_link_resets_to_pending_and_deletes_the_asset()
    {
        var lesson = SeedLesson();
        var asset = new GeneratedMediaAsset(
            GeneratedMediaType.Video, "A mouth pronouncing /dʒ/.", "x/dj.mp4", "video/mp4", "fake", "fake", null, 8000);
        _db.GeneratedMediaAssets.Add(asset);
        var row = new LessonPronunciationVideo(lesson.Id, "/dʒ/", "job");
        row.MarkGenerated(asset.Id);
        _db.LessonPronunciationVideos.Add(row);
        await _db.SaveChangesAsync();
        var mediaAssetService = new FakeGeneratedMediaAssetService(_db);
        var sut = CreateSut(new StubAiProvider("""{ "sounds": [] }"""), mediaAssetService);

        var result = await sut.DeleteVideoAsync(row.Id);

        result.Status.Should().Be("Pending");
        result.VideoUrl.Should().BeNull();
        result.GeneratedMediaAssetId.Should().BeNull();
        mediaAssetService.DeletedIds.Should().ContainSingle().Which.Should().Be(asset.Id);

        // The sound itself survives (not deleted) — only its video is cleared.
        var reloaded = await _db.LessonPronunciationVideos.AsNoTracking().FirstAsync(v => v.Id == row.Id);
        reloaded.Ipa.Should().Be("/dʒ/");
    }

    [Fact]
    public async Task DeleteVideoAsync_on_a_row_with_no_video_yet_just_resets_it_and_calls_nothing()
    {
        var lesson = SeedLesson();
        var row = new LessonPronunciationVideo(lesson.Id, "/dʒ/", "job");
        _db.LessonPronunciationVideos.Add(row);
        await _db.SaveChangesAsync();
        var mediaAssetService = new FakeGeneratedMediaAssetService(_db);
        var sut = CreateSut(new StubAiProvider("""{ "sounds": [] }"""), mediaAssetService);

        var result = await sut.DeleteVideoAsync(row.Id);

        result.Status.Should().Be("Pending");
        mediaAssetService.DeletedIds.Should().BeEmpty();
    }

    [Fact]
    public async Task DeleteVideoAsync_throws_for_an_unknown_row()
    {
        var sut = CreateSut(new StubAiProvider("""{ "sounds": [] }"""));

        var act = () => sut.DeleteVideoAsync(Guid.NewGuid());

        await act.Should().ThrowAsync<LessonPronunciationSoundException>();
    }

    // UploadVideoAsync — the admin's manual "attach a video without waiting for AI generation"
    // action, usable on any row status (including a freshly-Saved, still-Pending one with no
    // video at all — the 2026-08-19 "+ Add sound has no way to attach a video" report).

    [Fact]
    public async Task UploadVideoAsync_on_a_pending_row_with_no_video_yet_registers_a_new_asset_and_marks_generated()
    {
        var lesson = SeedLesson();
        var row = new LessonPronunciationVideo(lesson.Id, "/dʒ/", "job");
        _db.LessonPronunciationVideos.Add(row);
        await _db.SaveChangesAsync();
        var sut = CreateSut(new StubAiProvider("""{ "sounds": [] }"""));

        var result = await sut.UploadVideoAsync(row.Id, new MemoryStream([1, 2, 3]), "video/mp4");

        result.Status.Should().Be("Generated");
        result.VideoUrl.Should().NotBeNullOrEmpty();
        result.GeneratedMediaAssetId.Should().NotBeNull();
        (await _db.GeneratedMediaAssets.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task UploadVideoAsync_on_an_already_generated_row_replaces_the_existing_asset_in_place()
    {
        var lesson = SeedLesson();
        var asset = new GeneratedMediaAsset(
            GeneratedMediaType.Video, "A mouth pronouncing /dʒ/.", "x/dj.mp4", "video/mp4", "fake", "fake", null, 8000);
        _db.GeneratedMediaAssets.Add(asset);
        var row = new LessonPronunciationVideo(lesson.Id, "/dʒ/", "job");
        row.MarkGenerated(asset.Id);
        _db.LessonPronunciationVideos.Add(row);
        await _db.SaveChangesAsync();
        var sut = CreateSut(new StubAiProvider("""{ "sounds": [] }"""));

        var result = await sut.UploadVideoAsync(row.Id, new MemoryStream([4, 5, 6]), "video/mp4");

        result.Status.Should().Be("Generated");
        result.GeneratedMediaAssetId.Should().Be(asset.Id);
        // Same storage key as before — no new asset row created, the original one is reused.
        (await _db.GeneratedMediaAssets.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task UploadVideoAsync_on_a_failed_row_clears_the_failure_and_marks_generated()
    {
        var lesson = SeedLesson();
        var row = new LessonPronunciationVideo(lesson.Id, "/dʒ/", "job");
        row.MarkFailed("Veo timed out.");
        _db.LessonPronunciationVideos.Add(row);
        await _db.SaveChangesAsync();
        var sut = CreateSut(new StubAiProvider("""{ "sounds": [] }"""));

        var result = await sut.UploadVideoAsync(row.Id, new MemoryStream([1]), "video/mp4");

        result.Status.Should().Be("Generated");
        result.FailureReason.Should().BeNull();
    }

    [Fact]
    public async Task UploadVideoAsync_throws_for_an_unknown_row()
    {
        var sut = CreateSut(new StubAiProvider("""{ "sounds": [] }"""));

        var act = () => sut.UploadVideoAsync(Guid.NewGuid(), new MemoryStream([1]), "video/mp4");

        await act.Should().ThrowAsync<LessonPronunciationSoundException>();
    }

    [Fact]
    public async Task ListNeedingAttentionAsync_returns_pending_and_failed_rows_with_lesson_titles_but_not_generated_ones()
    {
        var lessonA = SeedLesson(title: "Sounds A");
        var lessonB = SeedLesson(title: "Sounds B");
        var pendingRow = new LessonPronunciationVideo(lessonA.Id, "/dʒ/", "job");
        var failedRow = new LessonPronunciationVideo(lessonB.Id, "/tʃ/", "chair");
        failedRow.MarkFailed("Veo timed out.");
        var asset = new GeneratedMediaAsset(
            GeneratedMediaType.Video, "prompt", "x/1.mp4", "video/mp4", "fake", "fake", null, 8000);
        _db.GeneratedMediaAssets.Add(asset);
        var generatedRow = new LessonPronunciationVideo(lessonA.Id, "/ʃ/", "shoe");
        generatedRow.MarkGenerated(asset.Id);
        _db.LessonPronunciationVideos.AddRange(pendingRow, failedRow, generatedRow);
        await _db.SaveChangesAsync();
        var sut = CreateSut(new StubAiProvider("""{ "sounds": [] }"""));

        var result = await sut.ListNeedingAttentionAsync();

        result.Should().HaveCount(2);
        result.Should().ContainSingle(r => r.Ipa == "/dʒ/" && r.LessonTitle == "Sounds A");
        result.Should().ContainSingle(r => r.Ipa == "/tʃ/" && r.LessonTitle == "Sounds B");
    }

    private sealed class StubContextBuilder : IAiContextBuilder
    {
        public Task<AiRequest> BuildAsync(string promptKey, IReadOnlyDictionary<string, string> variables, CancellationToken ct = default)
        {
            var rendered = string.Join("\n", variables.Select(kv => $"{kv.Key}: {kv.Value}"));
            return Task.FromResult(new AiRequest(promptKey, rendered, MaxOutputTokens: 600));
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

    /// <summary>DeleteAsync/RegisterUploadedAssetAsync/ReplaceFileAsync are exercised by
    /// LessonPronunciationSoundService's DeleteVideoAsync/UploadVideoAsync — real enough to
    /// persist/read actual GeneratedMediaAsset rows in the shared test DbContext, since
    /// UploadVideoAsync re-queries that context directly for the storage key afterward. Every
    /// other member throws if a future test accidentally reaches it.</summary>
    private sealed class FakeGeneratedMediaAssetService(LinguaCoachDbContext db) : IGeneratedMediaAssetService
    {
        public List<Guid> DeletedIds { get; } = [];

        public Task<bool> DeleteAsync(Guid id, CancellationToken ct = default)
        {
            DeletedIds.Add(id);
            return Task.FromResult(true);
        }

        public async Task<GeneratedMediaAssetDto> RegisterUploadedAssetAsync(
            RegisterUploadedAssetRequest request, Guid? createdByUserId, CancellationToken ct = default)
        {
            var mediaType = Enum.Parse<GeneratedMediaType>(request.MediaType, ignoreCase: true);
            var asset = new GeneratedMediaAsset(
                mediaType, sourceText: null, request.StorageKey, request.ContentType,
                "Manual Upload", model: null, voice: null, durationMs: null, description: request.Description);
            asset.MarkAttached();
            db.GeneratedMediaAssets.Add(asset);
            await db.SaveChangesAsync(ct);
            return new GeneratedMediaAssetDto(
                asset.Id, request.MediaType, asset.SourceText, request.Tags ?? [],
                $"/api/lesson-media/{request.StorageKey}", request.ContentType, "Manual Upload", null, null, null,
                "Attached", DateTime.UtcNow, Description: asset.Description);
        }

        public async Task<GeneratedMediaAssetDto?> ReplaceFileAsync(Guid id, Stream fileStream, string contentType, CancellationToken ct = default)
        {
            var asset = await db.GeneratedMediaAssets.FirstOrDefaultAsync(a => a.Id == id, ct);
            return asset is null ? null : new GeneratedMediaAssetDto(
                asset.Id, asset.MediaType.ToString(), asset.SourceText, [], $"/api/lesson-media/{asset.StorageKey}",
                asset.ContentType, asset.Provider, asset.Model, asset.Voice, asset.DurationMs, asset.Status.ToString(), asset.CreatedAt);
        }

        public Task<GeneratedMediaAssetDto> GenerateAsync(GenerateMediaRequest request, Guid? createdByUserId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<GeneratedMediaAssetDto?> MarkAttachedAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<GeneratedMediaAssetDto?> SetManuallyReviewedAsync(Guid id, bool value, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<GeneratedMediaAssetDto>> ListAsync(string? mediaType = null, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<GeneratedMediaAssetDto?> GetByIdAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<GeneratedMediaAssetDto?> GetByUrlAsync(string url, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<GeneratedMediaAssetDto?> UpdateMetadataAsync(Guid id, UpdateMediaAssetRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<MediaUsageDto>> GetUsagesAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<RegeneratePreviewResultDto?> RegeneratePreviewAsync(Guid id, string newSourceText, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<GeneratedMediaAssetDto?> RegenerateConfirmAsync(Guid id, RegenerateConfirmRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ImageEditChatResultDto> EditChatAsync(Guid id, ImageEditChatRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<GeneratedMediaAssetDto> RegisterExistingByUrlAsync(string url, string sourceText, IReadOnlyList<string>? tags, string? content, Guid? createdByUserId, CancellationToken ct = default) => throw new NotSupportedException();
    }

    /// <summary>Only UploadAsync is exercised by LessonPronunciationSoundService.UploadVideoAsync
    /// — every other member throws if a future test accidentally reaches it.</summary>
    private sealed class FakeLessonMediaService : ILessonMediaService
    {
        private int _counter;

        public Task<LessonMediaUploadResult> UploadAsync(Stream content, string mimeType, Guid? uploadedByUserId, CancellationToken ct = default)
        {
            var key = $"lesson-media/fake/{++_counter}.mp4";
            return Task.FromResult(new LessonMediaUploadResult(key, $"/api/lesson-media/{key}", mimeType));
        }

        public bool IsAllowedMimeType(string mimeType) => throw new NotSupportedException();
        public long GetMaxBytes(string mimeType) => throw new NotSupportedException();
        public Task<string?> ResolveUrlAsync(string storageKey, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<LessonMediaStreamResult?> GetStreamAsync(string storageKey, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
