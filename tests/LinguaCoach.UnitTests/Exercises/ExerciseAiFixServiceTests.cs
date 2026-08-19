using FluentAssertions;
using LinguaCoach.Application.Ai;
using LinguaCoach.Application.Exercises;
using LinguaCoach.Application.Media;
using LinguaCoach.Domain.Entities;
using LinguaCoach.Domain.Enums;
using LinguaCoach.Infrastructure.Ai;
using LinguaCoach.Infrastructure.Exercises;
using LinguaCoach.Infrastructure.FormIo;
using LinguaCoach.Infrastructure.Onboarding;
using LinguaCoach.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace LinguaCoach.UnitTests.Exercises;

/// <summary>Exercises ExerciseAiFixService's full pipeline (schema extraction → prompt variables →
/// AI call → response parsing/validation) against a stub IAiProvider, per CLAUDE.md's "tests use
/// fake/mock providers, never real AI" rule. Never persists anything — ProposeFixAsync is
/// preview-only by design (see IExerciseAiFixService's doc comment).
///
/// 2026-08-13 — several tests here lock in the hardening that followed a live incident: a "too
/// short" fix once added new questions with no matching scoring rule at all, and invented spoken
/// content that didn't match the Exercise's one real recorded audio clip. See
/// ExerciseAiFixService's own doc comment for the two guardrails this now enforces.</summary>
public sealed class ExerciseAiFixServiceTests : IDisposable
{
    private readonly LinguaCoachDbContext _db;

    public ExerciseAiFixServiceTests()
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

    private ExerciseAiFixService CreateSut(
        IAiProvider provider, IGeneratedMediaAssetService? mediaService = null, IExerciseAiReviewService? aiReviewService = null) =>
        new(_db,
            new StubContextBuilder(),
            new AiExecutionService(_db, new StubResolver(provider), quota: null!, NullLogger<AiExecutionService>.Instance),
            mediaService ?? new NotImplementedMediaService(),
            new AdminUpdateExerciseHandler(_db, new FormIoQuizSchemaSplitter(), new FormIoSchemaValidationService()),
            aiReviewService ?? new NotImplementedAiReviewService(),
            NullLogger<ExerciseAiFixService>.Instance);

    /// <summary>None of the existing tests here exercise ProposeFullFixAsync's self-verification
    /// step (only ProposeFixAsync/PreviewAudioFixAsync/ConfirmAudioFixAsync, per this file's own
    /// doc comment) — this just throws if a future test accidentally reaches it without swapping in
    /// a real stub.</summary>
    private sealed class NotImplementedAiReviewService : IExerciseAiReviewService
    {
        public Task<ExerciseAiReviewResult> ReviewAsync(Guid exerciseId, CancellationToken ct = default) => throw new NotImplementedException();
    }

    /// <summary>None of the existing tests here exercise the audio-generation flow — only
    /// ProposeFixAsync, which never touches IGeneratedMediaAssetService — so every member just
    /// throws if a future test accidentally reaches it without swapping in a real stub.</summary>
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

    private static readonly ExerciseAiReviewFinding SampleFinding = new(
        "Style", "Suggestion", "The question wording is unclear.", "Rephrase for clarity.");

    private const string SimpleSchema = """{"components":[{"type":"textfield","key":"q1","label":"Old label"}]}""";
    private const string SimpleScoring = """{"components":{"q1":{"kind":"text_exact","correctAnswer":"x","points":1}}}""";

    private Lesson SeedLesson()
    {
        var lesson = new Lesson("Present Perfect", "<p>Body.</p>", LessonSourceMode.Manual);
        _db.Lessons.Add(lesson);
        _db.SaveChanges();
        return lesson;
    }

    private Exercise SeedExercise(string schemaJson, string scoringJson, string? formSchemaJsonOverride = null)
    {
        var lesson = SeedLesson();
        var exercise = new Exercise(
            "Gap Fill", "Fill in the blank.", "gap_fill",
            ExerciseRendererType.Formio, ExerciseSourceMode.Manual,
            formSchemaJson: schemaJson, scoringRulesJson: scoringJson, lessonId: lesson.Id);
        _db.Exercises.Add(exercise);
        _db.SaveChanges();
        return exercise;
    }

    [Fact]
    public async Task ProposeFixAsync_returns_a_proposal_without_persisting_anything()
    {
        var exercise = SeedExercise(SimpleSchema, SimpleScoring);
        var persistedSchemaBeforeFix = (await _db.Exercises.AsNoTracking().FirstAsync(e => e.Id == exercise.Id)).FormSchemaJson;

        const string revisedSchema = """{"components":[{"type":"textfield","key":"q1","label":"New clearer label"}]}""";
        var sut = CreateSut(new StubAiProvider($$"""
            { "explanation": "Clarified the question wording.",
              "title": "Gap Fill",
              "description": null,
              "formSchemaJson": {{JsonEscape(revisedSchema)}},
              "scoringRulesJson": {{JsonEscape(SimpleScoring)}} }
            """));

        var proposal = await sut.ProposeFixAsync(exercise.Id, SampleFinding);

        proposal.Title.Should().Be("Gap Fill");
        proposal.FormSchemaJson.Should().Contain("New clearer label");
        proposal.Explanation.Should().Contain("Clarified");
        proposal.RequiresManualWork.Should().BeFalse();

        // Preview only — the Exercise itself must be untouched.
        var reloaded = await _db.Exercises.AsNoTracking().FirstAsync(e => e.Id == exercise.Id);
        reloaded.FormSchemaJson.Should().Be(persistedSchemaBeforeFix);
    }

    /// <summary>2026-08-13 regression — locks in the fix for the exact live incident: a proposal
    /// that adds a new scorable question but doesn't add a matching scoring rule for it must be
    /// rejected, never handed to the admin as something safe to apply.</summary>
    [Fact]
    public async Task ProposeFixAsync_throws_when_the_proposed_schema_has_a_question_with_no_matching_scoring_rule()
    {
        var exercise = SeedExercise(SimpleSchema, SimpleScoring);

        const string schemaWithNewUnscoredQuestion = """
            {"components":[
              {"type":"textfield","key":"q1","label":"Old label"},
              {"type":"textfield","key":"q2","label":"New question with no scoring rule"}
            ]}
            """;
        var sut = CreateSut(new StubAiProvider($$"""
            { "explanation": "Added a question.",
              "title": "Gap Fill",
              "formSchemaJson": {{JsonEscape(schemaWithNewUnscoredQuestion)}},
              "scoringRulesJson": {{JsonEscape(SimpleScoring)}} }
            """));

        var act = () => sut.ProposeFixAsync(exercise.Id, SampleFinding);

        await act.Should().ThrowAsync<ExerciseAiFixException>();
    }

    /// <summary>2026-08-13 regression — a scoring rule for a component that no longer exists in
    /// the schema (e.g. the AI removed a question but forgot to remove its rule) must also be
    /// rejected, not silently left as an orphan rule.</summary>
    [Fact]
    public async Task ProposeFixAsync_throws_when_the_proposed_scoring_has_an_orphan_rule_not_in_the_schema()
    {
        var exercise = SeedExercise(SimpleSchema, SimpleScoring);

        const string orphanScoring = """{"components":{"q1":{"kind":"text_exact","correctAnswer":"x"},"q2":{"kind":"text_exact","correctAnswer":"y"}}}""";
        var sut = CreateSut(new StubAiProvider($$"""
            { "explanation": "x", "title": "Gap Fill",
              "formSchemaJson": {{JsonEscape(SimpleSchema)}},
              "scoringRulesJson": {{JsonEscape(orphanScoring)}} }
            """));

        var act = () => sut.ProposeFixAsync(exercise.Id, SampleFinding);

        await act.Should().ThrowAsync<ExerciseAiFixException>();
    }

    /// <summary>2026-08-13 — the audio-safety guardrail: when the AI declines with
    /// requiresManualWork, the proposal must carry the Exercise's own current schema/scoring
    /// unchanged (never trust whatever the model happened to put in those fields for this shape),
    /// and RequiresManualWork must be true so the UI knows not to offer Apply.</summary>
    [Fact]
    public async Task ProposeFixAsync_returns_the_original_schema_unchanged_when_the_ai_requires_manual_work()
    {
        var exercise = SeedExercise(SimpleSchema, SimpleScoring);
        var persisted = await _db.Exercises.AsNoTracking().FirstAsync(e => e.Id == exercise.Id);

        var sut = CreateSut(new StubAiProvider("""
            { "explanation": "This needs 2 more spoken times added to the audio before more questions can be added.",
              "title": "Gap Fill",
              "requiresManualWork": true }
            """));

        var proposal = await sut.ProposeFixAsync(exercise.Id, SampleFinding);

        proposal.RequiresManualWork.Should().BeTrue();
        proposal.Explanation.Should().Contain("audio");
        proposal.FormSchemaJson.Should().Be(persisted.FormSchemaJson);
        proposal.ScoringRulesJson.Should().Be(persisted.ScoringRulesJson);
    }

    /// <summary>2026-08-13 regression — found live TWICE: the prompt's "don't invent new
    /// audio-dependent content" instruction doesn't reliably stop the model from adding new
    /// questions to a listening Exercise anyway (once with multiple_choice options for spoken
    /// times never in the recording, once with gap-fill blanks for a bus/meeting/train the audio
    /// never mentioned). This is the deterministic, code-level guardrail that can't be talked out
    /// of firing regardless of what the model decides on its own: any Exercise with fixed recorded
    /// audio that would gain new scorable questions is forced into manual-work.</summary>
    [Fact]
    public async Task ProposeFixAsync_forces_manual_work_when_the_ai_adds_new_questions_to_an_exercise_with_audio_anyway()
    {
        const string schemaWithAudio = """
            {"components":[
              {"type":"content","key":"audio_player","html":"<figure><audio src=\"/api/lesson-media/generated-media/system/x.wav\"></audio></figure>"},
              {"type":"textfield","key":"q1","label":"What time did you hear?"}
            ]}
            """;
        const string scoringForOneQuestion = """{"components":{"q1":{"kind":"text_normalized","correctAnswer":"5:15"}}}""";
        var exercise = SeedExercise(schemaWithAudio, scoringForOneQuestion);
        var persisted = await _db.Exercises.AsNoTracking().FirstAsync(e => e.Id == exercise.Id);

        // The model ignores the "don't invent audio content" instruction and adds two new
        // questions anyway, WITHOUT setting requiresManualWork — exactly what was observed live.
        const string schemaWithTwoMoreQuestions = """
            {"components":[
              {"type":"content","key":"audio_player","html":"<figure><audio src=\"/api/lesson-media/generated-media/system/x.wav\"></audio></figure>"},
              {"type":"textfield","key":"q1","label":"What time did you hear?"},
              {"type":"textfield","key":"q2","label":"What time does the bus leave?"},
              {"type":"textfield","key":"q3","label":"What time is the meeting?"}
            ]}
            """;
        const string scoringForThreeQuestions = """
            {"components":{"q1":{"kind":"text_normalized","correctAnswer":"5:15"},"q2":{"kind":"text_normalized","correctAnswer":"9:00"},"q3":{"kind":"text_normalized","correctAnswer":"2:30"}}}
            """;
        var sut = CreateSut(new StubAiProvider($$"""
            { "explanation": "Added two more gap-fill questions to cover more time expressions.",
              "title": "Write the time",
              "formSchemaJson": {{JsonEscape(schemaWithTwoMoreQuestions)}},
              "scoringRulesJson": {{JsonEscape(scoringForThreeQuestions)}} }
            """));

        var proposal = await sut.ProposeFixAsync(exercise.Id, SampleFinding);

        proposal.RequiresManualWork.Should().BeTrue("the deterministic guardrail must override the model's own (wrong) decision");
        proposal.Explanation.Should().Contain("audio");
        proposal.FormSchemaJson.Should().Be(persisted.FormSchemaJson);
        proposal.ScoringRulesJson.Should().Be(persisted.ScoringRulesJson);

        // 2026-08-13 — the model's discarded schema/scoring WAS internally consistent (every
        // scorable component in q1/q2/q3 has a matching rule and vice versa), so it should still be
        // retained as a pending one-click apply once matching audio exists.
        proposal.PendingFormSchemaJson.Should().Contain("q2").And.Contain("q3");
        proposal.PendingScoringRulesJson.Should().Contain("q2").And.Contain("q3");
        proposal.SuggestedAudioScript.Should().NotBeNull();
    }

    /// <summary>2026-08-13 regression — reported live: the synthesized draft script used to be a
    /// bullet list of WHAT the audio should establish ("Something establishing the answer X for:
    /// qN"), which is not actual speakable text and (since regenerating always replaces the whole
    /// clip) silently dropped the current recording's own content entirely. It must now start with
    /// the current asset's own SourceText and phrase new content as real spoken sentences.</summary>
    [Fact]
    public async Task ProposeFixAsync_suggested_audio_script_is_a_full_replacement_not_a_bullet_list()
    {
        const string audioUrl = "/api/lesson-media/generated-media/system/x.wav";
        var schemaWithAudio = $$"""
            {"components":[
              {"type":"content","key":"audio_player","html":"<figure><audio src=\"{{audioUrl}}\"></audio></figure>"},
              {"type":"textfield","key":"q1","label":"What time did you hear?"}
            ]}
            """;
        const string scoringForOneQuestion = """{"components":{"q1":{"kind":"text_normalized","correctAnswer":"5:15"}}}""";
        var exercise = SeedExercise(schemaWithAudio, scoringForOneQuestion);

        var schemaWithOneMoreQuestion = $$"""
            {"components":[
              {"type":"content","key":"audio_player","html":"<figure><audio src=\"{{audioUrl}}\"></audio></figure>"},
              {"type":"textfield","key":"q1","label":"What time did you hear?"},
              {"type":"textfield","key":"q2","label":"What time does the bus leave?"}
            ]}
            """;
        const string scoringForTwoQuestions = """{"components":{"q1":{"kind":"text_normalized","correctAnswer":"5:15"},"q2":{"kind":"text_normalized","correctAnswer":"half past ten"}}}""";
        var sut = CreateSut(new StubAiProvider($$"""
            { "explanation": "Added a question.",
              "title": "Write the time",
              "formSchemaJson": {{JsonEscape(schemaWithOneMoreQuestion)}},
              "scoringRulesJson": {{JsonEscape(scoringForTwoQuestions)}} }
            """), new FakeMediaService
        {
            AssetByUrl = { [audioUrl] = new GeneratedMediaAssetDto(
                Guid.NewGuid(), "audio", "The time is five fifteen.", [], audioUrl,
                "audio/wav", "openai", "tts-1", "alloy", 1000, "Generated", DateTime.UtcNow) },
        });

        var proposal = await sut.ProposeFixAsync(exercise.Id, SampleFinding);

        proposal.SuggestedAudioScript.Should().Contain("The time is five fifteen.", "the current recording's own content must not be silently dropped");
        proposal.SuggestedAudioScript.Should().Contain("half past ten");
        proposal.SuggestedAudioScript.Should().NotContain("Something establishing", "the draft must be real spoken text, not a description of what the audio should contain");
    }

    /// <summary>2026-08-13 regression — reported live: for a gap_fill Exercise (a single
    /// "gapFillCloze" component whose new blanks live inside its own "template" string, not as
    /// separate top-level components with a "label"), the old flat label walker found nothing for
    /// the new blank keys and fell back to raw key names, producing "q2? 6:30. q3? 7:00." — not
    /// speakable text. Must now reconstruct from the template's own "{{key}}" substitution instead.</summary>
    [Fact]
    public async Task ProposeFixAsync_suggested_audio_script_reconstructs_gapFillCloze_blanks_from_the_template()
    {
        const string audioUrl = "/api/lesson-media/generated-media/system/bus.wav";
        const string schemaWithCloze = """
            {"components":[
              {"type":"content","key":"audio_player","html":"<figure><audio src=\"/api/lesson-media/generated-media/system/bus.wav\"></audio></figure>"},
              {"type":"gapFillCloze","key":"cloze","template":"Announcer: The next bus leaves at {{q1}}.","blanks":[{"key":"q1"}]}
            ]}
            """;
        const string scoringForOneBlank = """{"components":{"q1":{"kind":"text_normalized","correctAnswer":"five fifteen"}}}""";
        var exercise = SeedExercise(schemaWithCloze, scoringForOneBlank);

        // The model extends the SAME cloze template/blanks array with two more blanks — exactly the
        // live shape, not separate top-level components.
        const string schemaWithMoreBlanks = """
            {"components":[
              {"type":"content","key":"audio_player","html":"<figure><audio src=\"/api/lesson-media/generated-media/system/bus.wav\"></audio></figure>"},
              {"type":"gapFillCloze","key":"cloze","template":"Announcer: The next bus leaves at {{q1}}. The train leaves at {{q2}}. The show starts at {{q3}}.","blanks":[{"key":"q1"},{"key":"q2"},{"key":"q3"}]}
            ]}
            """;
        const string scoringForThreeBlanks = """
            {"components":{"q1":{"kind":"text_normalized","correctAnswer":"five fifteen"},"q2":{"kind":"text_normalized","correctAnswer":"half past ten"},"q3":{"kind":"text_normalized","correctAnswer":"a quarter to six"}}}
            """;
        var sut = CreateSut(new StubAiProvider($$"""
            { "explanation": "Added two more blanks to the gap-fill passage.",
              "title": "Write the time",
              "formSchemaJson": {{JsonEscape(schemaWithMoreBlanks)}},
              "scoringRulesJson": {{JsonEscape(scoringForThreeBlanks)}} }
            """), new FakeMediaService
        {
            AssetByUrl = { [audioUrl] = new GeneratedMediaAssetDto(
                Guid.NewGuid(), "audio", "Announcer: The next bus leaves at five fifteen.", [], audioUrl,
                "audio/wav", "openai", "tts-1", "alloy", 1000, "Generated", DateTime.UtcNow) },
        });

        var proposal = await sut.ProposeFixAsync(exercise.Id, SampleFinding);

        proposal.SuggestedAudioScript.Should().Contain("The next bus leaves at five fifteen.");
        proposal.SuggestedAudioScript.Should().Contain("The train leaves at half past ten.");
        proposal.SuggestedAudioScript.Should().Contain("The show starts at a quarter to six.");
        proposal.SuggestedAudioScript.Should().NotContain("q2?").And.NotContain("q3?", "raw key names must never leak into the spoken draft");
        proposal.SuggestedAudioScript.Should().NotContain("{{", "every template token must be substituted");
    }

    /// <summary>2026-08-13 — if the model's discarded proposal is ALSO internally inconsistent
    /// (here: q3 has no scoring rule), the audio guardrail must not offer it as a pending one-click
    /// apply — only the manual script draft, no PendingFormSchemaJson/PendingScoringRulesJson.</summary>
    [Fact]
    public async Task ProposeFixAsync_leaves_pending_fields_null_when_the_discarded_proposal_is_itself_inconsistent()
    {
        const string schemaWithAudio = """
            {"components":[
              {"type":"content","key":"audio_player","html":"<figure><audio src=\"/api/lesson-media/generated-media/system/x.wav\"></audio></figure>"},
              {"type":"textfield","key":"q1","label":"What time did you hear?"}
            ]}
            """;
        const string scoringForOneQuestion = """{"components":{"q1":{"kind":"text_normalized","correctAnswer":"5:15"}}}""";
        var exercise = SeedExercise(schemaWithAudio, scoringForOneQuestion);

        const string schemaWithTwoMoreQuestions = """
            {"components":[
              {"type":"content","key":"audio_player","html":"<figure><audio src=\"/api/lesson-media/generated-media/system/x.wav\"></audio></figure>"},
              {"type":"textfield","key":"q1","label":"What time did you hear?"},
              {"type":"textfield","key":"q2","label":"What time does the bus leave?"},
              {"type":"textfield","key":"q3","label":"What time is the meeting?"}
            ]}
            """;
        // q3 is missing its scoring rule — internally inconsistent, even setting audio aside.
        const string incompleteScoring = """{"components":{"q1":{"kind":"text_normalized","correctAnswer":"5:15"},"q2":{"kind":"text_normalized","correctAnswer":"9:00"}}}""";
        var sut = CreateSut(new StubAiProvider($$"""
            { "explanation": "Added two more questions.",
              "title": "Write the time",
              "formSchemaJson": {{JsonEscape(schemaWithTwoMoreQuestions)}},
              "scoringRulesJson": {{JsonEscape(incompleteScoring)}} }
            """));

        var proposal = await sut.ProposeFixAsync(exercise.Id, SampleFinding);

        proposal.RequiresManualWork.Should().BeTrue();
        proposal.PendingFormSchemaJson.Should().BeNull();
        proposal.PendingScoringRulesJson.Should().BeNull();
    }

    [Fact]
    public async Task ProposeFullFixAsync_retries_when_the_first_attempts_schema_and_scoring_disagree_instead_of_aborting()
    {
        // Regression test: a schema/scoring mismatch on generation attempt 1 used to bubble
        // straight out of ProposeFullFixAsync and abort the whole call — even though a retry was
        // still budgeted. It should instead spend that retry on a corrective pass.
        var exercise = SeedExercise(SimpleSchema, SimpleScoring);
        const string mismatchedResponse = """
            { "explanation": "Fixed the wording.", "title": "Gap Fill", "description": null,
              "formSchemaJson": "{\"components\":[{\"type\":\"textfield\",\"key\":\"q1\",\"label\":\"New label\"}]}",
              "scoringRulesJson": "{\"components\":{\"q2\":{\"kind\":\"text_exact\",\"correctAnswer\":\"x\",\"points\":1}}}",
              "needsAudio": false, "audioScript": null }
            """;
        const string consistentResponse = """
            { "explanation": "Fixed the wording.", "title": "Gap Fill", "description": null,
              "formSchemaJson": "{\"components\":[{\"type\":\"textfield\",\"key\":\"q1\",\"label\":\"New label\"}]}",
              "scoringRulesJson": "{\"components\":{\"q1\":{\"kind\":\"text_exact\",\"correctAnswer\":\"x\",\"points\":1}}}",
              "needsAudio": false, "audioScript": null }
            """;
        var provider = new QueuedStubAiProvider(mismatchedResponse, consistentResponse);
        var review = new FakeAiReviewService { NextVerdict = "Pass", NextFindings = [] };
        var sut = CreateSut(provider, aiReviewService: review);

        var proposal = await sut.ProposeFullFixAsync(exercise.Id, [SampleFinding]);

        provider.CallCount.Should().Be(2, "the mismatched first attempt must consume a retry, not abort the call");
        proposal.DraftExercise.FormSchemaJson.Should().Contain("q1");
        proposal.AllIssuesResolved.Should().BeTrue();
    }

    private sealed class FakeAiReviewService : IExerciseAiReviewService
    {
        public string NextVerdict { get; set; } = "Pass";
        public IReadOnlyList<ExerciseAiReviewFinding> NextFindings { get; set; } = [];

        public Task<ExerciseAiReviewResult> ReviewAsync(Guid exerciseId, CancellationToken ct = default) =>
            Task.FromResult(new ExerciseAiReviewResult(exerciseId, NextVerdict, NextFindings, "stub-provider", "stub-model", DateTimeOffset.UtcNow));
    }

    private sealed class QueuedStubAiProvider(params string[] responses) : IAiProvider
    {
        private int _index;
        public int CallCount { get; private set; }
        public string ProviderName => "stub-provider";

        public Task<AiResponse> CompleteAsync(AiRequest request, CancellationToken ct = default)
        {
            CallCount++;
            var response = responses[Math.Min(_index, responses.Length - 1)];
            _index++;
            return Task.FromResult(new AiResponse(response, 10, 10, 0m, "stub-model", ProviderName));
        }
    }

    [Fact]
    public async Task ProposeFixAsync_throws_a_clear_error_for_an_unknown_exercise()
    {
        var sut = CreateSut(new StubAiProvider("""{ "explanation": "x", "title": "x", "requiresManualWork": true }"""));

        var act = () => sut.ProposeFixAsync(Guid.NewGuid(), SampleFinding);

        await act.Should().ThrowAsync<ExerciseAiFixException>();
    }

    [Fact]
    public async Task ProposeFixAsync_retries_once_on_bad_json_then_throws_if_still_bad()
    {
        var exercise = SeedExercise(SimpleSchema, SimpleScoring);
        var provider = new StubAiProvider("not json at all");
        var sut = CreateSut(provider);

        var act = () => sut.ProposeFixAsync(exercise.Id, SampleFinding);

        await act.Should().ThrowAsync<ExerciseAiFixException>();
        provider.CallCount.Should().Be(2); // one retry, per LessonAiFixService's precedent
    }

    [Fact]
    public async Task ProposeFixAsync_throws_when_the_ai_returns_a_non_json_schema()
    {
        var exercise = SeedExercise(SimpleSchema, SimpleScoring);

        var badResponse = """{ "explanation": "x", "title": "Gap Fill", "formSchemaJson": "not a valid schema {{{", "scoringRulesJson": """
            + JsonEscape(SimpleScoring) + " }";
        var sut = CreateSut(new StubAiProvider(badResponse));

        var act = () => sut.ProposeFixAsync(exercise.Id, SampleFinding);

        await act.Should().ThrowAsync<ExerciseAiFixException>();
    }

    // ── Audio-generation automation (2026-08-13) ────────────────────────────────────────────────

    private const string SchemaWithOneAudio = """
        {"components":[
          {"type":"content","key":"audio_player","html":"<figure><audio src=\"/api/lesson-media/generated-media/system/x.wav\"></audio></figure>"},
          {"type":"textfield","key":"q1","label":"What time did you hear?"}
        ]}
        """;

    [Fact]
    public async Task PreviewAudioFixAsync_throws_when_the_exercise_has_no_audio()
    {
        var exercise = SeedExercise(SimpleSchema, SimpleScoring);
        var sut = CreateSut(new StubAiProvider("{}"), new FakeMediaService());

        var act = () => sut.PreviewAudioFixAsync(exercise.Id, "New script.");

        await act.Should().ThrowAsync<ExerciseAiFixException>();
    }

    [Fact]
    public async Task PreviewAudioFixAsync_resolves_the_asset_and_returns_the_preview()
    {
        var exercise = SeedExercise(SchemaWithOneAudio, SimpleScoring);
        var assetId = Guid.NewGuid();
        var media = new FakeMediaService
        {
            AssetByUrl = { ["/api/lesson-media/generated-media/system/x.wav"] = new GeneratedMediaAssetDto(
                assetId, "audio", "old script", [], "/api/lesson-media/generated-media/system/x.wav",
                "audio/wav", "openai", "tts-1", "alloy", 1000, "Generated", DateTime.UtcNow) },
            PreviewResult = new RegeneratePreviewResultDto("data:audio/wav;base64,AAAA", "audio/wav"),
        };
        var sut = CreateSut(new StubAiProvider("{}"), media);

        var preview = await sut.PreviewAudioFixAsync(exercise.Id, "New script.");

        preview.AssetId.Should().Be(assetId);
        preview.DataUrl.Should().Be("data:audio/wav;base64,AAAA");
        media.LastPreviewScript.Should().Be("New script.");
    }

    [Fact]
    public async Task ConfirmAudioFixAsync_persists_the_audio_and_applies_the_pending_schema_and_scoring()
    {
        var exercise = SeedExercise(SchemaWithOneAudio, SimpleScoring);
        var assetId = Guid.NewGuid();
        var media = new FakeMediaService();
        var sut = CreateSut(new StubAiProvider("{}"), media);

        const string newSchema = """
            {"components":[
              {"type":"content","key":"audio_player","html":"<figure><audio src=\"/api/lesson-media/generated-media/system/x.wav\"></audio></figure>"},
              {"type":"textfield","key":"q1","label":"What time did you hear?"},
              {"type":"textfield","key":"q2","label":"What time does the bus leave?"}
            ]}
            """;
        const string newScoring = """{"components":{"q1":{"kind":"text_normalized","correctAnswer":"5:15"},"q2":{"kind":"text_normalized","correctAnswer":"9:00"}}}""";

        var dto = await sut.ConfirmAudioFixAsync(exercise.Id, new ExerciseAiFixAudioConfirmRequest(
            assetId, "data:audio/wav;base64,AAAA", "Five fifteen. The bus leaves at nine.", newSchema, newScoring));

        dto.FormSchemaJson.Should().Contain("q2");
        media.ConfirmedAssetId.Should().Be(assetId);
        media.ConfirmedRequest!.SourceText.Should().Be("Five fifteen. The bus leaves at nine.");

        var reloaded = await _db.Exercises.AsNoTracking().FirstAsync(e => e.Id == exercise.Id);
        reloaded.FormSchemaJson.Should().Contain("q2");
        reloaded.ScoringRulesJson.Should().Contain("q2");
    }

    [Fact]
    public async Task ConfirmAudioFixAsync_throws_when_the_schema_and_scoring_dont_agree()
    {
        var exercise = SeedExercise(SchemaWithOneAudio, SimpleScoring);
        var sut = CreateSut(new StubAiProvider("{}"), new FakeMediaService());

        const string schemaWithOrphanQuestion = """
            {"components":[
              {"type":"content","key":"audio_player","html":"<figure><audio src=\"/api/lesson-media/generated-media/system/x.wav\"></audio></figure>"},
              {"type":"textfield","key":"q1","label":"What time did you hear?"},
              {"type":"textfield","key":"q2","label":"No matching rule for this one"}
            ]}
            """;

        var act = () => sut.ConfirmAudioFixAsync(exercise.Id, new ExerciseAiFixAudioConfirmRequest(
            Guid.NewGuid(), "data:audio/wav;base64,AAAA", "New script.", schemaWithOrphanQuestion, SimpleScoring));

        await act.Should().ThrowAsync<ExerciseAiFixException>();
    }

    private sealed class FakeMediaService : IGeneratedMediaAssetService
    {
        public Dictionary<string, GeneratedMediaAssetDto> AssetByUrl { get; } = new();
        public RegeneratePreviewResultDto? PreviewResult { get; set; }
        public string? LastPreviewScript { get; private set; }
        public Guid? ConfirmedAssetId { get; private set; }
        public RegenerateConfirmRequest? ConfirmedRequest { get; private set; }

        public Task<GeneratedMediaAssetDto?> GetByUrlAsync(string url, CancellationToken ct = default) =>
            Task.FromResult(AssetByUrl.TryGetValue(url, out var dto) ? dto : null);

        public Task<RegeneratePreviewResultDto?> RegeneratePreviewAsync(Guid id, string newSourceText, CancellationToken ct = default)
        {
            LastPreviewScript = newSourceText;
            return Task.FromResult(PreviewResult);
        }

        public Task<GeneratedMediaAssetDto?> RegenerateConfirmAsync(Guid id, RegenerateConfirmRequest request, CancellationToken ct = default)
        {
            ConfirmedAssetId = id;
            ConfirmedRequest = request;
            return Task.FromResult<GeneratedMediaAssetDto?>(new GeneratedMediaAssetDto(
                id, "audio", request.SourceText, [], "/api/lesson-media/generated-media/system/x.wav",
                "audio/wav", "openai", "tts-1", "alloy", 1000, "Generated", DateTime.UtcNow));
        }

        public Task<GeneratedMediaAssetDto> GenerateAsync(GenerateMediaRequest request, Guid? createdByUserId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<GeneratedMediaAssetDto?> MarkAttachedAsync(Guid id, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<GeneratedMediaAssetDto?> SetManuallyReviewedAsync(Guid id, bool value, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<GeneratedMediaAssetDto>> ListAsync(string? mediaType = null, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<GeneratedMediaAssetDto?> GetByIdAsync(Guid id, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<GeneratedMediaAssetDto?> UpdateMetadataAsync(Guid id, UpdateMediaAssetRequest request, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<bool> DeleteAsync(Guid id, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<MediaUsageDto>> GetUsagesAsync(Guid id, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<GeneratedMediaAssetDto?> ReplaceFileAsync(Guid id, Stream fileStream, string contentType, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ImageEditChatResultDto> EditChatAsync(Guid id, ImageEditChatRequest request, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<GeneratedMediaAssetDto> RegisterUploadedAssetAsync(RegisterUploadedAssetRequest request, Guid? createdByUserId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<GeneratedMediaAssetDto> RegisterExistingByUrlAsync(string url, string sourceText, IReadOnlyList<string>? tags, string? content, Guid? createdByUserId, CancellationToken ct = default) => throw new NotImplementedException();
    }

    private static string JsonEscape(string raw) => System.Text.Json.JsonSerializer.Serialize(raw);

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
