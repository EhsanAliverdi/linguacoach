using System.Text.Json;
using LinguaCoach.Application.ExerciseLaunch;
using LinguaCoach.Application.Exercises;
using LinguaCoach.Application.FormIo;
using LinguaCoach.Application.Placement;
using LinguaCoach.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LinguaCoach.Infrastructure.Exercises;

/// <summary>
/// Phase K7 — admin "preview as a learner" for a standalone Exercise, mirroring
/// <see cref="Modules.AdminModulePreviewService"/>'s submit-scoring logic exactly (same
/// <see cref="ComponentAnswerScorer"/>), but reached directly from the Exercise detail page rather
/// than through a Module. Never creates a LearningActivity/ActivityAttempt.
///
/// 2026-08-13 — per-component feedback now comes from each component's own
/// <see cref="ComponentScoringRule"/> (CorrectFeedback/IncorrectFeedback/OptionFeedback, authored
/// in the Quiz tab) via <see cref="ComponentFeedbackResolver"/>, not from Exercise.FeedbackPlanJson
/// — that field is a denormalized-for-display copy (AdminUpdateExerciseHandler), and reading it
/// here for the top-level correct/incorrect message stopped matching what the Quiz tab actually
/// authors once feedback became per-component. The top-level FeedbackMessage is now just a plain
/// summary; the real feedback surfaces per question in Components below.
/// </summary>
public sealed class AdminExercisePreviewService : IAdminExercisePreviewSubmitHandler
{
    private readonly LinguaCoachDbContext _db;

    public AdminExercisePreviewService(LinguaCoachDbContext db) => _db = db;

    public async Task<ExercisePreviewSubmitResult> HandleAsync(ExercisePreviewSubmitRequest request, CancellationToken ct = default)
    {
        var exercise = await _db.Exercises.AsNoTracking().FirstOrDefaultAsync(a => a.Id == request.ExerciseId, ct)
            ?? throw new ExerciseValidationException($"Exercise '{request.ExerciseId}' was not found.");

        var eligibility = ExerciseLaunchEligibility.Evaluate(exercise);
        if (!eligibility.CanLaunch)
            return new ExercisePreviewSubmitResult(
                Scored: false, UnscorableReason: eligibility.UnsupportedReason,
                ScorePercent: null, AllCorrect: null, Components: [], FeedbackMessage: null);

        var components = FormIoQuizAnnotationCodec.ParseScoringRules(exercise.ScoringRulesJson);
        if (components.Count == 0)
            return new ExercisePreviewSubmitResult(
                Scored: false, UnscorableReason: "This activity has no usable scoring rules.",
                ScorePercent: null, AllCorrect: null, Components: [], FeedbackMessage: null);

        var results = new List<ExercisePreviewComponentResult>();
        foreach (var (key, rule) in components)
        {
            var value = request.Answers.TryGetValue(key, out var v) ? v : default;
            var scored = ComponentAnswerScorer.Score(key, rule, value);
            var feedback = ComponentFeedbackResolver.Resolve(rule, scored);
            results.Add(new ExercisePreviewComponentResult(key, scored.IsCorrect, scored.PointsEarned, scored.MaxPoints, feedback));
        }

        var totalEarned = results.Sum(r => r.PointsEarned);
        var totalMax = results.Sum(r => r.MaxPoints);
        var scorePercent = totalMax > 0 ? totalEarned / totalMax * 100.0 : 0.0;
        var allCorrect = results.Count > 0 && results.All(r => r.IsCorrect);
        var correctCount = results.Count(r => r.IsCorrect);
        var feedbackMessage = allCorrect
            ? "Nice work — all correct!"
            : $"{correctCount} of {results.Count} correct — see the feedback under each question.";

        return new ExercisePreviewSubmitResult(
            Scored: true, UnscorableReason: null, ScorePercent: scorePercent, AllCorrect: allCorrect,
            Components: results, FeedbackMessage: feedbackMessage);
    }
}
