using FluentAssertions;
using LinguaCoach.Application.Ai;
using LinguaCoach.Application.Lessons;
using LinguaCoach.Application.Media;
using LinguaCoach.Domain.Entities;
using LinguaCoach.Domain.Enums;
using LinguaCoach.Infrastructure.Media;
using LinguaCoach.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace LinguaCoach.UnitTests.Media;

/// <summary>
/// 2026-08-05 AEF Starter audit — <see cref="LessonMediaGapFillService"/> attaches AI-generated
/// media to already-approved Lessons. Uses SQLite in-memory (matches
/// ActivityGenerationServiceTests's convention) plus fake AI collaborators so no real provider
/// call is ever made from a unit test.
/// </summary>
public sealed class LessonMediaGapFillServiceTests : IDisposable
{
    private readonly LinguaCoachDbContext _db;

    public LessonMediaGapFillServiceTests()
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

    private (SkillGraphNode Node, Lesson Lesson) SeedApprovedLesson(string key = "vocabulary.numbers.zero_to_ten")
    {
        var node = new SkillGraphNode(key, "Numbers 0-10", "Numbers 0 to 10.", "A1", skill: "vocabulary");
        _db.SkillGraphNodes.Add(node);

        var lesson = new Lesson("Numbers 0-10", "Learn to count from zero to ten.", LessonSourceMode.Manual);
        lesson.AssignToLeaf(node.Id);
        lesson.Approve(reviewedByUserId: null);
        _db.Lessons.Add(lesson);
        _db.SaveChanges();

        return (node, lesson);
    }

    private LessonMediaGapFillService CreateSut(
        IGeneratedMediaAssetService mediaService, IAiProviderResolver? providerResolver = null,
        IAiPricingResolver? pricingResolver = null) =>
        new(_db, mediaService, providerResolver ?? new StubProviderResolver(),
            pricingResolver ?? new StubPricingResolver(), NullLogger<LessonMediaGapFillService>.Instance);

    [Fact]
    public async Task Attaches_generated_image_to_the_linked_lesson_and_marks_the_asset_attached()
    {
        var (node, _) = SeedApprovedLesson();
        var media = new StubMediaService();
        var sut = CreateSut(media);

        var result = await sut.FillAsync(
            [new LessonMediaGapItem(node.Key, "Image", "A picture of the numbers 0 to 10.",
                CaptionItems: ["zero", "one", "two"])],
            new LessonMediaGapFillOptions(CostCeilingUsd: 20m));

        result.Items.Should().ContainSingle(i => i.Attached);
        media.AttachCalls.Should().Be(1);

        var reloaded = await _db.Lessons.FirstAsync(l => l.SkillGraphNodeId == node.Id);
        reloaded.Body.Should().Contain("<img");
        // The image itself can't be trusted to render accurate labels/order (2026-08-05 finding) —
        // the deterministic caption list is what a student/reviewer should rely on.
        reloaded.Body.Should().Contain("<figcaption>").And.Contain("<li>zero</li>").And.Contain("<li>two</li>");
    }

    [Fact]
    public async Task Audio_embed_shows_the_full_transcript_as_a_caption()
    {
        var (node, _) = SeedApprovedLesson("functional_language.meeting_people.introducing_yourself");
        var media = new StubMediaService();
        var sut = CreateSut(media);

        await sut.FillAsync(
            [new LessonMediaGapItem(node.Key, "Audio", "Sara: Hi there.\nAlex: Hello, Sara.")],
            new LessonMediaGapFillOptions(CostCeilingUsd: 20m));

        var reloaded = await _db.Lessons.FirstAsync(l => l.SkillGraphNodeId == node.Id);
        // 2026-08-06: transcript is folded into a collapsed <details> disclosure (hidden until a
        // student clicks "Show transcript") behind a framing line explaining what the audio is for
        // — see AudioTranscriptFolder / LessonBodyFormatterTests.
        reloaded.Body.Should().Contain("<audio")
            .And.Contain("<strong>🎧 Listen:</strong>")
            .And.Contain("<details><summary>Show transcript</summary>Sara: Hi there.");
    }

    [Fact]
    public async Task Second_run_against_the_same_item_is_a_no_op()
    {
        var (node, _) = SeedApprovedLesson();
        var media = new StubMediaService();
        var sut = CreateSut(media);
        var item = new LessonMediaGapItem(node.Key, "Image", "A picture of the numbers 0 to 10.");

        await sut.FillAsync([item], new LessonMediaGapFillOptions(CostCeilingUsd: 20m));
        var second = await sut.FillAsync([item], new LessonMediaGapFillOptions(CostCeilingUsd: 20m));

        second.Items.Should().ContainSingle(i => !i.Attached && i.SkipReason == "Already attached.");
        media.GenerateCalls.Should().Be(1); // not called again the second run
    }

    [Fact]
    public async Task Skips_a_gap_item_whose_skill_graph_node_key_does_not_resolve_to_a_lesson()
    {
        var media = new StubMediaService();
        var sut = CreateSut(media);

        var result = await sut.FillAsync(
            [new LessonMediaGapItem("nonexistent.key", "Image", "Something.")],
            new LessonMediaGapFillOptions(CostCeilingUsd: 20m));

        result.Items.Should().ContainSingle(i => !i.Attached);
        media.GenerateCalls.Should().Be(0);
    }

    [Fact]
    public async Task Stops_before_generating_once_the_next_item_would_exceed_the_cost_ceiling()
    {
        var (node1, _) = SeedApprovedLesson("vocabulary.numbers.zero_to_ten");
        var (node2, _) = SeedApprovedLesson("vocabulary.countries_and_nationalities.countries");
        var media = new StubMediaService();
        // Any positive per-image price makes the ceiling check meaningful.
        var pricing = new StubPricingResolver(new ResolvedModelPricing(0, 0, PerImage: 15m));
        var sut = CreateSut(media, pricingResolver: pricing);

        var result = await sut.FillAsync(
            [
                new LessonMediaGapItem(node1.Key, "Image", "Numbers."),
                new LessonMediaGapItem(node2.Key, "Image", "Flags."),
            ],
            new LessonMediaGapFillOptions(CostCeilingUsd: 20m)); // one $15 image fits, a second wouldn't

        result.StoppedForCostCeiling.Should().BeTrue();
        media.GenerateCalls.Should().Be(1);
    }

    private sealed class StubMediaService : IGeneratedMediaAssetService
    {
        public int GenerateCalls { get; private set; }
        public int AttachCalls { get; private set; }

        public Task<GeneratedMediaAssetDto> GenerateAsync(
            GenerateMediaRequest request, Guid? createdByUserId, CancellationToken ct = default)
        {
            GenerateCalls++;
            return Task.FromResult(new GeneratedMediaAssetDto(
                Guid.NewGuid(), request.MediaType, request.SourceText, request.Tags ?? [],
                "/api/lesson-media/fake-key.png", "image/png", "fake", "fake", null, null,
                "Generated", DateTime.UtcNow));
        }

        public Task<GeneratedMediaAssetDto?> MarkAttachedAsync(Guid id, CancellationToken ct = default)
        {
            AttachCalls++;
            return Task.FromResult<GeneratedMediaAssetDto?>(null);
        }

        public Task<GeneratedMediaAssetDto?> SetManuallyReviewedAsync(Guid id, bool value, CancellationToken ct = default) =>
            Task.FromResult<GeneratedMediaAssetDto?>(null);

        public Task<IReadOnlyList<GeneratedMediaAssetDto>> ListAsync(
            string? mediaType = null, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<GeneratedMediaAssetDto>>([]);

        public Task<GeneratedMediaAssetDto?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult<GeneratedMediaAssetDto?>(null);

        public Task<GeneratedMediaAssetDto?> GetByUrlAsync(string url, CancellationToken ct = default) =>
            Task.FromResult<GeneratedMediaAssetDto?>(null);

        public Task<GeneratedMediaAssetDto?> UpdateMetadataAsync(
            Guid id, UpdateMediaAssetRequest request, CancellationToken ct = default) =>
            Task.FromResult<GeneratedMediaAssetDto?>(null);

        public Task<bool> DeleteAsync(Guid id, CancellationToken ct = default) => Task.FromResult(false);

        public Task<IReadOnlyList<MediaUsageDto>> GetUsagesAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<MediaUsageDto>>([]);

        public Task<GeneratedMediaAssetDto?> ReplaceFileAsync(
            Guid id, Stream fileStream, string contentType, CancellationToken ct = default) =>
            Task.FromResult<GeneratedMediaAssetDto?>(null);

        public Task<RegeneratePreviewResultDto?> RegeneratePreviewAsync(
            Guid id, string newSourceText, CancellationToken ct = default) =>
            throw new NotSupportedException("Not used by LessonMediaGapFillService.");

        public Task<GeneratedMediaAssetDto?> RegenerateConfirmAsync(
            Guid id, RegenerateConfirmRequest request, CancellationToken ct = default) =>
            Task.FromResult<GeneratedMediaAssetDto?>(null);

        public Task<ImageEditChatResultDto> EditChatAsync(
            Guid id, ImageEditChatRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("Not used by LessonMediaGapFillService.");

        public Task<GeneratedMediaAssetDto> RegisterUploadedAssetAsync(
            RegisterUploadedAssetRequest request, Guid? createdByUserId, CancellationToken ct = default) =>
            throw new NotSupportedException("Not used by LessonMediaGapFillService.");

        public Task<GeneratedMediaAssetDto> RegisterExistingByUrlAsync(
            string url, string sourceText, IReadOnlyList<string>? tags, string? content,
            Guid? createdByUserId, CancellationToken ct = default) =>
            throw new NotSupportedException("Not used by LessonMediaGapFillService.");
    }

    private sealed class StubProviderResolver : IAiProviderResolver
    {
        public AiProviderPair ResolveLlm(string featureKey, string categoryKey) =>
            throw new NotSupportedException("Not used by LessonMediaGapFillService.");

        public AiTtsProviderSelection ResolveTts(string featureKey, string categoryKey) =>
            new("fake", "fake", "fake");

        public AiImageProviderSelection ResolveImage(string featureKey, string categoryKey) =>
            new("fake", "fake");

        public AiVideoProviderSelection ResolveVideo(string featureKey, string categoryKey) =>
            new("fake", "fake");
    }

    private sealed class StubPricingResolver(ResolvedModelPricing? pricing = null) : IAiPricingResolver
    {
        public Task<ResolvedModelPricing?> ResolveAsync(
            string providerName, string modelName, CancellationToken ct = default) =>
            Task.FromResult(pricing);
    }
}
