using System.Text.Json;
using FluentAssertions;
using LinguaCoach.Application.Exercises;
using LinguaCoach.Application.Placement;
using LinguaCoach.Domain.Entities;
using LinguaCoach.Domain.Enums;
using LinguaCoach.Infrastructure.Exercises;
using LinguaCoach.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LinguaCoach.UnitTests.Exercises;

/// <summary>2026-08-13 — covers ComponentFeedbackResolver wiring: per-component
/// correct/incorrect/option-specific feedback, the default-incorrect fallback, and that a
/// PascalCase-serialized ScoringRulesJson (the real generation-time shape) still scores and
/// resolves feedback correctly.</summary>
public sealed class AdminExercisePreviewServiceTests : IDisposable
{
    private readonly LinguaCoachDbContext _db;
    private readonly AdminExercisePreviewService _sut;

    public AdminExercisePreviewServiceTests()
    {
        var options = new DbContextOptionsBuilder<LinguaCoachDbContext>()
            .UseSqlite("DataSource=:memory:")
            .Options;
        _db = new LinguaCoachDbContext(options);
        _db.Database.OpenConnection();
        _db.Database.EnsureCreated();
        _sut = new AdminExercisePreviewService(_db);
    }

    public void Dispose()
    {
        _db.Database.CloseConnection();
        _db.Dispose();
    }

    private const string FormSchemaJson = """{"components":[{"type":"radio","key":"q1","label":"Pick","values":[{"label":"A","value":"opt_a"},{"label":"B","value":"opt_b"},{"label":"C","value":"opt_c"}]}]}""";

    private Exercise SeedExercise(string scoringRulesJson)
    {
        var exercise = new Exercise(
            "Title", "Instructions", "multiple_choice_single", ExerciseRendererType.Formio, ExerciseSourceMode.Manual,
            formSchemaJson: FormSchemaJson, scoringRulesJson: scoringRulesJson, lessonId: Guid.NewGuid());
        exercise.Approve(null); // ExerciseLaunchEligibility.Evaluate requires Approved for preview scoring.
        _db.Exercises.Add(exercise);
        _db.SaveChanges();
        return exercise;
    }

    private static Dictionary<string, JsonElement> Answer(string value) =>
        new() { ["q1"] = JsonSerializer.SerializeToElement(value) };

    [Fact]
    public async Task Correct_answer_resolves_CorrectFeedback()
    {
        var rules = JsonSerializer.Serialize(new ScoringRulesDocument(
            new Dictionary<string, ComponentScoringRule>
            {
                ["q1"] = new(ScoringRuleKinds.SingleChoice, CorrectAnswer: "opt_a", CorrectFeedback: "Nice, that's right."),
            }));
        var exercise = SeedExercise(rules);

        var result = await _sut.HandleAsync(new ExercisePreviewSubmitRequest(exercise.Id, Answer("opt_a")));

        result.Components.Single().Feedback.Should().Be("Nice, that's right.");
    }

    [Fact]
    public async Task Wrong_answer_with_specific_option_feedback_wins_over_generic_incorrect()
    {
        var rules = JsonSerializer.Serialize(new ScoringRulesDocument(
            new Dictionary<string, ComponentScoringRule>
            {
                ["q1"] = new(
                    ScoringRuleKinds.SingleChoice, CorrectAnswer: "opt_a",
                    IncorrectFeedback: "Generic wrong-answer message.",
                    OptionFeedback: new Dictionary<string, string> { ["opt_b"] = "B is a common mix-up — remember it means the opposite." }),
            }));
        var exercise = SeedExercise(rules);

        var result = await _sut.HandleAsync(new ExercisePreviewSubmitRequest(exercise.Id, Answer("opt_b")));

        result.Components.Single().Feedback.Should().Be("B is a common mix-up — remember it means the opposite.");
    }

    [Fact]
    public async Task Wrong_answer_with_no_option_specific_feedback_falls_back_to_generic_incorrect()
    {
        var rules = JsonSerializer.Serialize(new ScoringRulesDocument(
            new Dictionary<string, ComponentScoringRule>
            {
                ["q1"] = new(
                    ScoringRuleKinds.SingleChoice, CorrectAnswer: "opt_a",
                    IncorrectFeedback: "Generic wrong-answer message.",
                    OptionFeedback: new Dictionary<string, string> { ["opt_b"] = "Specific to B only." }),
            }));
        var exercise = SeedExercise(rules);

        // Picks opt_c, which has no entry in OptionFeedback.
        var result = await _sut.HandleAsync(new ExercisePreviewSubmitRequest(exercise.Id, Answer("opt_c")));

        result.Components.Single().Feedback.Should().Be("Generic wrong-answer message.");
    }

    [Fact]
    public async Task Wrong_answer_with_nothing_authored_falls_back_to_the_default_message()
    {
        var rules = JsonSerializer.Serialize(new ScoringRulesDocument(
            new Dictionary<string, ComponentScoringRule> { ["q1"] = new(ScoringRuleKinds.SingleChoice, CorrectAnswer: "opt_a") }));
        var exercise = SeedExercise(rules);

        var result = await _sut.HandleAsync(new ExercisePreviewSubmitRequest(exercise.Id, Answer("opt_b")));

        result.Components.Single().Feedback.Should().Be(LinguaCoach.Application.FormIo.ComponentFeedbackResolver.DefaultIncorrectFeedback);
    }

    /// <summary>Real production shape (2026-08-12 bug) — ExerciseGenerationService/AiExerciseGenerationService
    /// serialize ScoringRulesDocument with no camelCase options, so this is what's actually stored.
    /// Before the FormIoQuizAnnotationCodec.ParseScoringRules fix, this deserialized fine via
    /// JsonSerializer.Deserialize&lt;ScoringRulesDocument&gt;() (case-sensitive matches PascalCase
    /// exactly) — this test locks in that switching the preview service to ParseScoringRules
    /// didn't regress that case.</summary>
    [Fact]
    public async Task PascalCase_ScoringRulesJson_still_scores_and_resolves_feedback()
    {
        const string pascalCaseRules =
            """{"Components":{"q1":{"Kind":"single_choice","CorrectAnswer":"opt_a","CorrectAnswers":null,"Points":1,"Skill":null,"CefrLevel":null,"RequiresManualOrAiEvaluation":false,"CorrectOrder":null,"CorrectFeedback":"Well done!","IncorrectFeedback":null,"OptionFeedback":null}},"ListeningAudioScript":null}""";
        var exercise = SeedExercise(pascalCaseRules);

        var result = await _sut.HandleAsync(new ExercisePreviewSubmitRequest(exercise.Id, Answer("opt_a")));

        result.Scored.Should().BeTrue();
        result.AllCorrect.Should().BeTrue();
        result.Components.Single().Feedback.Should().Be("Well done!");
    }
}
