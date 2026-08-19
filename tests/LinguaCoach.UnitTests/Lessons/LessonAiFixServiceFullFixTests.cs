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

/// <summary>Exercises LessonAiFixService's "Fix All with AI" pipeline (2026-08-17) — mirrors
/// ExerciseAiFixServiceTests' fixture/mocking approach. Covers the fork-verify-replace pattern:
/// resolve every finding in one call, materialize a new archived draft Lesson, self-verify via the
/// same AI Review every Lesson gets, generate/replace audio+image media when needed, skip (never
/// attempt) video, and — on confirm — repoint every referencing link while leaving
/// LessonResourceLink untouched, per ILessonAiFixService's own doc comment.</summary>
public sealed class LessonAiFixServiceFullFixTests : IDisposable
{
    private readonly LinguaCoachDbContext _db;

    public LessonAiFixServiceFullFixTests()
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
            mediaService ?? new FakeMediaService(),
            aiReviewService ?? new FakeAiReviewService(),
            new ThrowingFileStorageService(),
            NullLogger<LessonAiFixService>.Instance);

    private static readonly LessonAiReviewFinding SampleFinding = new(
        "Content", "Warning", "The example sentence uses the wrong tense.", "Should be present perfect, not simple past.");

    private Lesson SeedLesson(string body = "<p>Used for past actions with present relevance.</p>") =>
        SeedLesson(out _, body);

    private Lesson SeedLesson(out Guid id, string body = "<p>Used for past actions with present relevance.</p>")
    {
        var lesson = new Lesson("Present Perfect", body, LessonSourceMode.Manual);
        _db.Lessons.Add(lesson);
        _db.SaveChanges();
        id = lesson.Id;
        return lesson;
    }

    private const string FixAllResponse = """
        { "explanation": "Fixed the tense in the example.",
          "title": "Present Perfect",
          "body": "<p>Used for past actions with present relevance (corrected).</p>",
          "examples": ["I have visited Paris."],
          "commonMistakes": [],
          "remember": [],
          "usageNotes": null,
          "needsAudio": false,
          "needsImage": false,
          "needsVideo": false }
        """;

    [Fact]
    public async Task ProposeFullFixAsync_throws_when_there_are_no_findings()
    {
        var lesson = SeedLesson();
        var sut = CreateSut(new StubAiProvider(FixAllResponse));

        var act = () => sut.ProposeFullFixAsync(lesson.Id, []);

        await act.Should().ThrowAsync<LessonAiFixException>();
    }

    [Fact]
    public async Task ProposeFullFixAsync_creates_an_archived_draft_distinct_from_the_original()
    {
        var lesson = SeedLesson();
        var review = new FakeAiReviewService { NextVerdict = "Pass", NextFindings = [] };
        var sut = CreateSut(new StubAiProvider(FixAllResponse), aiReviewService: review);

        var proposal = await sut.ProposeFullFixAsync(lesson.Id, [SampleFinding]);

        proposal.DraftLesson.Id.Should().NotBe(lesson.Id);
        proposal.OriginalLessonId.Should().Be(lesson.Id);
        proposal.DraftLesson.Body.Should().Contain("corrected");
        proposal.AllIssuesResolved.Should().BeTrue();
        proposal.RemainingFindings.Should().BeEmpty();

        var draftRow = await _db.Lessons.AsNoTracking().FirstAsync(l => l.Id == proposal.DraftLesson.Id);
        draftRow.IsArchived.Should().BeTrue("hidden from the normal list until the admin confirms/discards it");

        // The original must be untouched by a mere proposal.
        var original = await _db.Lessons.AsNoTracking().FirstAsync(l => l.Id == lesson.Id);
        original.Body.Should().Contain("present relevance.</p>");
        original.IsArchived.Should().BeFalse();
    }

    [Fact]
    public async Task ProposeFullFixAsync_retries_once_when_self_verification_still_finds_something_then_reports_remaining()
    {
        var lesson = SeedLesson();
        var stillOpen = new LessonAiReviewFinding("Content", "Warning", "Still slightly off.", null);
        var review = new FakeAiReviewService();
        review.EnqueueResult("NeedsWork", [stillOpen]);
        review.EnqueueResult("NeedsWork", [stillOpen]); // second (final) attempt still not clean
        var provider = new StubAiProvider(FixAllResponse);
        var sut = CreateSut(provider, aiReviewService: review);

        var proposal = await sut.ProposeFullFixAsync(lesson.Id, [SampleFinding]);

        provider.CallCount.Should().Be(2, "one retry against the draft's own re-review findings, per MaxFixAllAttempts");
        proposal.AllIssuesResolved.Should().BeFalse();
        proposal.RemainingFindings.Should().ContainSingle(f => f.Summary == "Still slightly off.");
    }

    [Fact]
    public async Task ProposeFullFixAsync_self_verification_checks_the_original_lessons_exercises_not_the_unlinked_drafts()
    {
        // Regression test: the draft Lesson created mid-fix has no Exercise pointing to it yet
        // (ConfirmFullFixAsync is what repoints them) — the self-verification review must still be
        // told to look at the ORIGINAL Lesson's Exercises, or every already-exercised Lesson gets a
        // false "no Exercises linked" finding on every Fix All, forever blocking AllIssuesResolved.
        var lesson = SeedLesson();
        var review = new FakeAiReviewService { NextVerdict = "Pass", NextFindings = [] };
        var sut = CreateSut(new StubAiProvider(FixAllResponse), aiReviewService: review);

        await sut.ProposeFullFixAsync(lesson.Id, [SampleFinding]);

        review.ExercisesLessonIdCalls.Should().ContainSingle().Which.Should().Be(lesson.Id);
    }

    [Fact]
    public async Task ProposeFullFixAsync_never_attempts_video_and_reports_it_as_a_remaining_finding_without_blocking()
    {
        var lesson = SeedLesson();
        const string responseNeedingVideo = """
            { "explanation": "Fixed the text; a video would help too.",
              "title": "Present Perfect",
              "body": "<p>Fixed body.</p>",
              "examples": [], "commonMistakes": [], "remember": [], "usageNotes": null,
              "needsAudio": false, "needsImage": false,
              "needsVideo": true, "videoNote": "Record a short native-speaker demo clip." }
            """;
        var review = new FakeAiReviewService { NextVerdict = "Pass", NextFindings = [] };
        var mediaService = new FakeMediaService();
        var sut = CreateSut(new StubAiProvider(responseNeedingVideo), mediaService, review);

        var proposal = await sut.ProposeFullFixAsync(lesson.Id, [SampleFinding]);

        mediaService.GenerateCalls.Should().BeEmpty("no video generation provider exists — it must never be attempted");
        proposal.RemainingFindings.Should().ContainSingle(f => f.Category == "Media" && f.Detail!.Contains("Record a short"));
        proposal.AllIssuesResolved.Should().BeTrue("a video-only remaining finding must never block AllIssuesResolved");
    }

    [Fact]
    public async Task ProposeFullFixAsync_generates_audio_and_splices_the_asset_url_into_the_draft_body()
    {
        var lesson = SeedLesson();
        const string responseNeedingAudio = """
            { "explanation": "Added a listening example.",
              "title": "Present Perfect",
              "body": "<p>Fixed body.</p>",
              "examples": [], "commonMistakes": [], "remember": [], "usageNotes": null,
              "needsAudio": true, "audioScript": "I have visited Paris twice.",
              "needsImage": false, "needsVideo": false }
            """;
        var review = new FakeAiReviewService { NextVerdict = "Pass", NextFindings = [] };
        var mediaService = new FakeMediaService { GeneratedUrl = "/api/lesson-media/generated-media/system/new-audio.wav" };
        var sut = CreateSut(new StubAiProvider(responseNeedingAudio), mediaService, review);

        var proposal = await sut.ProposeFullFixAsync(lesson.Id, [SampleFinding]);

        mediaService.GenerateCalls.Should().ContainSingle(r => r.MediaType == "audio" && r.SourceText == "I have visited Paris twice.");
        proposal.MediaRegenerated.Should().BeTrue();
        proposal.DraftLesson.Body.Should().Contain(mediaService.GeneratedUrl);
    }

    [Fact]
    public async Task ProposeFullFixAsync_generates_image_and_replaces_an_existing_embedded_image()
    {
        const string existingImageFigure = "<figure class=\"lesson-media\">\n<img src=\"/api/lesson-media/generated-media/system/old.png\" alt=\"\" />\n</figure>";
        var lesson = SeedLesson($"<p>Body text.</p>\n{existingImageFigure}");
        const string responseNeedingImage = """
            { "explanation": "Replaced the mismatched image.",
              "title": "Present Perfect",
              "body": "<p>Fixed body.</p>",
              "examples": [], "commonMistakes": [], "remember": [], "usageNotes": null,
              "needsAudio": false,
              "needsImage": true, "imagePrompt": "A clock showing five fifteen.",
              "needsVideo": false }
            """;
        var review = new FakeAiReviewService { NextVerdict = "Pass", NextFindings = [] };
        var mediaService = new FakeMediaService { GeneratedUrl = "/api/lesson-media/generated-media/system/new.png" };
        var sut = CreateSut(new StubAiProvider(responseNeedingImage), mediaService, review);

        var proposal = await sut.ProposeFullFixAsync(lesson.Id, [SampleFinding]);

        mediaService.GenerateCalls.Should().ContainSingle(r => r.MediaType == "image");
        proposal.DraftLesson.Body.Should().Contain(mediaService.GeneratedUrl);
        proposal.DraftLesson.Body.Should().NotContain("old.png", "one-image-per-Lesson policy — the old embed must be replaced, not duplicated");
    }

    [Fact]
    public async Task ConfirmFullFixAsync_repoints_module_and_exercise_links_but_leaves_resource_links_untouched()
    {
        var original = SeedLesson();
        var module = new Module("Present Perfect Module", ModuleSourceMode.Manual);
        _db.Modules.Add(module);
        var moduleLink = new ModuleLessonLink(module.Id, original.Id, LessonResourceRole.Primary, sortOrder: 0);
        _db.ModuleLessonLinks.Add(moduleLink);
        var exercise = new Exercise(
            "Practice", "Do the thing.", "gap_fill", ExerciseRendererType.Formio, ExerciseSourceMode.Manual,
            lessonId: original.Id);
        _db.Exercises.Add(exercise);
        var resourceLink = new LessonResourceLink(original.Id, PublishedResourceType.Grammar, Guid.NewGuid(), LessonResourceRole.Primary);
        _db.LessonResourceLinks.Add(resourceLink);
        await _db.SaveChangesAsync();

        var draft = new Lesson("Present Perfect (fixed)", "<p>Fixed.</p>", LessonSourceMode.Manual);
        draft.Archive();
        _db.Lessons.Add(draft);
        await _db.SaveChangesAsync();

        var sut = CreateSut(new StubAiProvider(FixAllResponse));
        var dto = await sut.ConfirmFullFixAsync(original.Id, draft.Id);

        dto.Id.Should().Be(draft.Id);

        var reloadedLink = await _db.ModuleLessonLinks.AsNoTracking().FirstAsync(l => l.Id == moduleLink.Id);
        reloadedLink.LessonId.Should().Be(draft.Id);

        var reloadedExercise = await _db.Exercises.AsNoTracking().FirstAsync(e => e.Id == exercise.Id);
        reloadedExercise.LessonId.Should().Be(draft.Id);

        var reloadedResourceLink = await _db.LessonResourceLinks.AsNoTracking().FirstAsync(l => l.Id == resourceLink.Id);
        reloadedResourceLink.LessonId.Should().Be(original.Id, "resource links trace the ORIGINAL content's provenance and are never repointed");

        var reloadedOriginal = await _db.Lessons.AsNoTracking().FirstAsync(l => l.Id == original.Id);
        reloadedOriginal.IsArchived.Should().BeTrue();
        var reloadedDraft = await _db.Lessons.AsNoTracking().FirstAsync(l => l.Id == draft.Id);
        reloadedDraft.IsArchived.Should().BeFalse();
    }

    [Fact]
    public async Task ConfirmFullFixAsync_hands_off_the_skill_graph_leaf_without_violating_the_unique_index()
    {
        var node = new SkillGraphNode("present-perfect", "Present Perfect", "Teaches present perfect.", "B1", null);
        _db.SkillGraphNodes.Add(node);
        var original = SeedLesson();
        original.AssignToLeaf(node.Id);
        await _db.SaveChangesAsync();

        var draft = new Lesson("Present Perfect (fixed)", "<p>Fixed.</p>", LessonSourceMode.Manual);
        draft.Archive();
        _db.Lessons.Add(draft);
        await _db.SaveChangesAsync();

        var sut = CreateSut(new StubAiProvider(FixAllResponse));
        await sut.ConfirmFullFixAsync(original.Id, draft.Id);

        var reloadedOriginal = await _db.Lessons.AsNoTracking().FirstAsync(l => l.Id == original.Id);
        reloadedOriginal.SkillGraphNodeId.Should().BeNull();
        var reloadedDraft = await _db.Lessons.AsNoTracking().FirstAsync(l => l.Id == draft.Id);
        reloadedDraft.SkillGraphNodeId.Should().Be(node.Id);
    }

    [Fact]
    public async Task ConfirmFullFixAsync_carries_over_approved_status_from_the_original()
    {
        var original = SeedLesson();
        original.Approve(reviewedByUserId: null);
        await _db.SaveChangesAsync();

        var draft = new Lesson("Present Perfect (fixed)", "<p>Fixed.</p>", LessonSourceMode.Manual);
        draft.Archive();
        _db.Lessons.Add(draft);
        await _db.SaveChangesAsync();

        var sut = CreateSut(new StubAiProvider(FixAllResponse));
        var dto = await sut.ConfirmFullFixAsync(original.Id, draft.Id);

        dto.ReviewStatus.Should().Be(AdminReviewStatus.Approved.ToString());
    }

    [Fact]
    public async Task DiscardFullFixAsync_hard_deletes_the_archived_draft()
    {
        var draft = new Lesson("Draft to discard", "<p>x</p>", LessonSourceMode.Manual);
        draft.Archive();
        _db.Lessons.Add(draft);
        await _db.SaveChangesAsync();

        var sut = CreateSut(new StubAiProvider(FixAllResponse));
        await sut.DiscardFullFixAsync(draft.Id);

        (await _db.Lessons.AsNoTracking().AnyAsync(l => l.Id == draft.Id)).Should().BeFalse();
    }

    [Fact]
    public async Task DiscardFullFixAsync_throws_when_the_draft_is_not_archived()
    {
        var live = SeedLesson();
        var sut = CreateSut(new StubAiProvider(FixAllResponse));

        var act = () => sut.DiscardFullFixAsync(live.Id);

        await act.Should().ThrowAsync<LessonAiFixException>();
    }

    // ── Fakes ────────────────────────────────────────────────────────────────────────────────────

    private sealed class FakeAiReviewService : ILessonAiReviewService
    {
        public string NextVerdict { get; set; } = "Pass";
        public IReadOnlyList<LessonAiReviewFinding> NextFindings { get; set; } = [];
        public List<Guid?> ExercisesLessonIdCalls { get; } = [];
        private readonly Queue<(string Verdict, IReadOnlyList<LessonAiReviewFinding> Findings)> _queue = new();

        public void EnqueueResult(string verdict, IReadOnlyList<LessonAiReviewFinding> findings) =>
            _queue.Enqueue((verdict, findings));

        public Task<LessonAiReviewResult> ReviewAsync(Guid lessonId, Guid? exercisesLessonId = null, CancellationToken ct = default)
        {
            ExercisesLessonIdCalls.Add(exercisesLessonId);
            var (verdict, findings) = _queue.Count > 0 ? _queue.Dequeue() : (NextVerdict, NextFindings);
            return Task.FromResult(new LessonAiReviewResult(lessonId, verdict, findings, "stub-provider", "stub-model", DateTimeOffset.UtcNow));
        }
    }

    private sealed class FakeMediaService : IGeneratedMediaAssetService
    {
        public string GeneratedUrl { get; set; } = "/api/lesson-media/generated-media/system/new.bin";
        public List<GenerateMediaRequest> GenerateCalls { get; } = [];
        public List<Guid> DeletedAssetIds { get; } = [];

        public Task<GeneratedMediaAssetDto> GenerateAsync(GenerateMediaRequest request, Guid? createdByUserId, CancellationToken ct = default)
        {
            GenerateCalls.Add(request);
            return Task.FromResult(new GeneratedMediaAssetDto(
                Guid.NewGuid(), request.MediaType, request.SourceText, [], GeneratedUrl,
                request.MediaType == "audio" ? "audio/wav" : "image/png",
                "stub-provider", "stub-model", request.MediaType == "audio" ? "alloy" : null,
                request.MediaType == "audio" ? 1000 : null, "Generated", DateTime.UtcNow));
        }

        public Task<GeneratedMediaAssetDto?> GetByUrlAsync(string url, CancellationToken ct = default) =>
            Task.FromResult<GeneratedMediaAssetDto?>(null);

        public Task<bool> DeleteAsync(Guid id, CancellationToken ct = default)
        {
            DeletedAssetIds.Add(id);
            return Task.FromResult(true);
        }

        public Task<GeneratedMediaAssetDto?> MarkAttachedAsync(Guid id, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<GeneratedMediaAssetDto?> SetManuallyReviewedAsync(Guid id, bool value, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<GeneratedMediaAssetDto>> ListAsync(string? mediaType = null, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<GeneratedMediaAssetDto?> GetByIdAsync(Guid id, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<GeneratedMediaAssetDto?> UpdateMetadataAsync(Guid id, UpdateMediaAssetRequest request, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<MediaUsageDto>> GetUsagesAsync(Guid id, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<GeneratedMediaAssetDto?> ReplaceFileAsync(Guid id, Stream fileStream, string contentType, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<RegeneratePreviewResultDto?> RegeneratePreviewAsync(Guid id, string newSourceText, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<GeneratedMediaAssetDto?> RegenerateConfirmAsync(Guid id, RegenerateConfirmRequest request, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ImageEditChatResultDto> EditChatAsync(Guid id, ImageEditChatRequest request, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<GeneratedMediaAssetDto> RegisterUploadedAssetAsync(RegisterUploadedAssetRequest request, Guid? createdByUserId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<GeneratedMediaAssetDto> RegisterExistingByUrlAsync(string url, string sourceText, IReadOnlyList<string>? tags, string? content, Guid? createdByUserId, CancellationToken ct = default) => throw new NotImplementedException();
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

    /// <summary>The embedded-image test in this file exercises the OUTPUT (image generation
    /// replacing a figure), not reading an existing one for vision — ReadAsync throwing is caught
    /// internally by LoadImageAttachmentsFromLessonMediaAsync and just skips that image.</summary>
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
