using System.Text.Json.Nodes;
using System.Linq;
using FluentAssertions;
using LinguaCoach.Domain.Entities;
using LinguaCoach.Domain.Enums;
using LinguaCoach.Persistence;
using LinguaCoach.Persistence.Seed;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace LinguaCoach.UnitTests.Exercises;

/// <summary>2026-08-12 — covers the bug this seeder exists to fix: an Exercise saved before the
/// Quiz tab existed has real ScoringRulesJson but no AuthoringSchemaJson, so opening it in the
/// edit page's builder showed every question's Quiz tab as "Disabled" even though an answer was
/// already saved.</summary>
public sealed class ExerciseAuthoringSchemaBackfillSeederTests : IDisposable
{
    private readonly LinguaCoachDbContext _db;

    public ExerciseAuthoringSchemaBackfillSeederTests()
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

    private const string FormSchemaJson = """{"display":"form","components":[{"type":"radio","key":"q1","label":"Pick one","input":true}]}""";
    private const string ScoringRulesJson = """{"components":{"q1":{"kind":"single_choice","correctAnswer":"A","points":1}}}""";

    private Exercise SeedExercise(
        string? authoringSchemaJson = null, string? scoringRulesJson = null, string? feedbackPlanJson = null)
    {
        var exercise = new Exercise(
            "Title", "Instructions", "multiple_choice_single", ExerciseRendererType.Formio, ExerciseSourceMode.Manual,
            formSchemaJson: FormSchemaJson, scoringRulesJson: scoringRulesJson ?? ScoringRulesJson,
            feedbackPlanJson: feedbackPlanJson, lessonId: Guid.NewGuid());
        if (authoringSchemaJson is not null)
            exercise.SetAuthoringSchema(authoringSchemaJson);

        _db.Exercises.Add(exercise);
        _db.SaveChanges();
        return exercise;
    }

    [Fact]
    public async Task Backfills_authoring_schema_with_embedded_quiz_annotation()
    {
        var exercise = SeedExercise();

        await ExerciseAuthoringSchemaBackfillSeeder.SeedAsync(_db, NullLogger.Instance);

        var reloaded = await _db.Exercises.AsNoTracking().SingleAsync(e => e.Id == exercise.Id);
        reloaded.AuthoringSchemaJson.Should().NotBeNullOrWhiteSpace();

        var root = JsonNode.Parse(reloaded.AuthoringSchemaJson!)!;
        // 2026-08-13 — Exercise's constructor now guarantees a leading "instructions" content
        // component (see Exercise.EnsureInstructionsEmbedded), so "q1" is no longer necessarily
        // index 0 — find it by key instead of assuming position.
        var component = root["components"]!.AsArray().Single(c => c!["key"]!.GetValue<string>() == "q1")!;
        component["quiz"]!["enabled"]!.GetValue<bool>().Should().BeTrue();
        component["quiz"]!["rule"]!["correctAnswer"]!.GetValue<string>().Should().Be("A");
    }

    [Fact]
    public async Task Never_overwrites_a_row_that_already_has_an_authoring_schema()
    {
        const string alreadyAuthored = """{"display":"form","components":[]}""";
        var exercise = SeedExercise(alreadyAuthored);

        await ExerciseAuthoringSchemaBackfillSeeder.SeedAsync(_db, NullLogger.Instance);

        var reloaded = await _db.Exercises.AsNoTracking().SingleAsync(e => e.Id == exercise.Id);
        reloaded.AuthoringSchemaJson.Should().Be(alreadyAuthored);
    }

    /// <summary>2026-08-13 — every ExerciseGenerationService/AiExerciseGenerationService Compose*
    /// method wrote a legacy whole-exercise FeedbackPlanJson at generation time, but nothing ever
    /// carried it into ScoringRulesJson once feedback became per-component — so it just sat there
    /// unused. This backfills it into every component still missing its own feedback.</summary>
    [Fact]
    public async Task Backfills_legacy_whole_exercise_feedback_into_every_component_missing_its_own()
    {
        const string legacyFeedback = """{"correctFeedback":"Correct!","incorrectFeedback":"Not quite — check the answer key."}""";
        var exercise = SeedExercise(feedbackPlanJson: legacyFeedback);

        await ExerciseAuthoringSchemaBackfillSeeder.SeedAsync(_db, NullLogger.Instance);

        var reloaded = await _db.Exercises.AsNoTracking().SingleAsync(e => e.Id == exercise.Id);
        reloaded.ScoringRulesJson.Should().Contain("Correct!").And.Contain("Not quite");

        var root = JsonNode.Parse(reloaded.AuthoringSchemaJson!)!;
        var component = root["components"]!.AsArray().Single(c => c!["key"]!.GetValue<string>() == "q1")!;
        var rule = component["quiz"]!["rule"]!;
        rule["correctFeedback"]!.GetValue<string>().Should().Be("Correct!");
        rule["incorrectFeedback"]!.GetValue<string>().Should().Be("Not quite — check the answer key.");
    }

    [Fact]
    public async Task Never_overwrites_a_components_own_feedback_with_the_legacy_generic_message()
    {
        const string legacyFeedback = """{"correctFeedback":"Generic correct.","incorrectFeedback":"Generic incorrect."}""";
        const string scoringWithOwnFeedback =
            """{"components":{"q1":{"kind":"single_choice","correctAnswer":"A","points":1,"correctFeedback":"Specific to this question."}}}""";
        var exercise = SeedExercise(scoringRulesJson: scoringWithOwnFeedback, feedbackPlanJson: legacyFeedback);

        await ExerciseAuthoringSchemaBackfillSeeder.SeedAsync(_db, NullLogger.Instance);

        var reloaded = await _db.Exercises.AsNoTracking().SingleAsync(e => e.Id == exercise.Id);
        reloaded.ScoringRulesJson.Should().Contain("Specific to this question.").And.NotContain("Generic correct.");
        // IncorrectFeedback was genuinely missing, so it's still backfilled from the legacy message.
        reloaded.ScoringRulesJson.Should().Contain("Generic incorrect.");
    }

    [Fact]
    public async Task Is_idempotent_across_repeated_runs()
    {
        var exercise = SeedExercise();

        await ExerciseAuthoringSchemaBackfillSeeder.SeedAsync(_db, NullLogger.Instance);
        var afterFirst = (await _db.Exercises.AsNoTracking().SingleAsync(e => e.Id == exercise.Id)).AuthoringSchemaJson;

        await ExerciseAuthoringSchemaBackfillSeeder.SeedAsync(_db, NullLogger.Instance);
        var afterSecond = (await _db.Exercises.AsNoTracking().SingleAsync(e => e.Id == exercise.Id)).AuthoringSchemaJson;

        afterSecond.Should().Be(afterFirst);
    }
}
