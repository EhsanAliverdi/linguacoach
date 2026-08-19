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

/// <summary>Exercises ModuleAiFixService's full pipeline (prompt variables → AI call → response
/// parsing) against a stub IAiProvider, per CLAUDE.md's "tests use fake/mock providers, never real
/// AI" rule. Never persists anything — ProposeFixAsync is preview-only by design (see
/// IModuleAiFixService's doc comment).</summary>
public sealed class ModuleAiFixServiceTests : IDisposable
{
    private readonly LinguaCoachDbContext _db;

    public ModuleAiFixServiceTests()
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

    private ModuleAiFixService CreateSut(IAiProvider provider) =>
        new(_db,
            new StubContextBuilder(),
            new AiExecutionService(_db, new StubResolver(provider), quota: null!, NullLogger<AiExecutionService>.Instance),
            NullLogger<ModuleAiFixService>.Instance);

    private static readonly ModuleAiReviewFinding SampleFinding = new(
        "Style", "Suggestion", "The description is vague.", "Say what the student practices.");

    [Fact]
    public async Task ProposeFixAsync_returns_a_proposal_without_persisting_anything()
    {
        var module = new Module("Present Perfect Module", ModuleSourceMode.Manual, description: "Practice stuff.");
        _db.Modules.Add(module);
        await _db.SaveChangesAsync();

        var sut = CreateSut(new StubAiProvider("""
            { "explanation": "Made the description more specific.",
              "title": "Present Perfect Module",
              "description": "Practice forming and using the present perfect tense.",
              "feedbackPlanJson": null }
            """));

        var proposal = await sut.ProposeFixAsync(module.Id, SampleFinding);

        proposal.Title.Should().Be("Present Perfect Module");
        proposal.Description.Should().Contain("present perfect tense");
        proposal.Explanation.Should().Contain("specific");

        // Preview only — the Module itself must be untouched.
        var reloaded = await _db.Modules.AsNoTracking().FirstAsync(m => m.Id == module.Id);
        reloaded.Description.Should().Be("Practice stuff.");
    }

    [Fact]
    public async Task ProposeFixAsync_throws_a_clear_error_for_an_unknown_module()
    {
        var sut = CreateSut(new StubAiProvider("""{ "explanation": "x", "title": "x" }"""));

        var act = () => sut.ProposeFixAsync(Guid.NewGuid(), SampleFinding);

        await act.Should().ThrowAsync<ModuleAiFixException>();
    }

    [Fact]
    public async Task ProposeFixAsync_retries_once_on_bad_json_then_throws_if_still_bad()
    {
        var module = new Module("Broken Module", ModuleSourceMode.Manual);
        _db.Modules.Add(module);
        await _db.SaveChangesAsync();

        var provider = new StubAiProvider("not json at all");
        var sut = CreateSut(provider);

        var act = () => sut.ProposeFixAsync(module.Id, SampleFinding);

        await act.Should().ThrowAsync<ModuleAiFixException>();
        provider.CallCount.Should().Be(2); // one retry, per LessonAiFixService's precedent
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
}
