using System.Text.Json;
using LinguaCoach.Application.FormIo;
using LinguaCoach.Application.Placement;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace LinguaCoach.Persistence.Seed;

/// <summary>
/// 2026-08-12 — backfills <c>Exercise.AuthoringSchemaJson</c> for every row that predates the Quiz
/// tab (i.e. every Exercise that existed before this field was added): re-embeds its existing
/// <c>ScoringRulesJson</c> onto its <c>FormSchemaJson</c> as per-component "quiz" annotations
/// (<see cref="FormIoQuizAnnotationCodec.Embed"/>), so opening it in the admin edit page's Form.io
/// builder shows its real saved answers under each component's Quiz tab instead of "Disabled" —
/// which is exactly the bug this seeder exists to fix (the Quiz tab looked entirely turned off on
/// every pre-existing Exercise, even ones with real scoring rules already saved).
///
/// 2026-08-13 — also backfills per-component CorrectFeedback/IncorrectFeedback from the Exercise's
/// legacy whole-exercise FeedbackPlanJson (<c>{"correctFeedback":"...","incorrectFeedback":"..."}</c>
/// — every ExerciseGenerationService/AiExerciseGenerationService Compose* method wrote this at
/// generation time, but nothing ever read it back into ScoringRulesJson once feedback became
/// per-component). Every component still missing its own feedback gets the exercise's one generic
/// message — the best available source, since the legacy shape was never per-component to begin
/// with. Writes the enriched ScoringRulesJson back via SetScoringRulesJson (no ReviewStatus
/// side-effect, unlike UpdateDraft) before embedding it, so both the Quiz tab AND actual Preview/
/// student-facing scoring (ComponentFeedbackResolver reads ScoringRulesJson directly) see it.
///
/// Idempotent, same convention as <see cref="PlacementItemBankSeeder"/>/<see cref="OnboardingTemplateSeeder"/>'s
/// own AuthoringSchemaJson backfills: only touches rows where AuthoringSchemaJson is still null —
/// never overwrites a row an admin has since re-authored through the Quiz tab (which always sets
/// AuthoringSchemaJson non-null, even to an authoring schema with every question left unscored, or
/// intentionally left without feedback). Exercises have no fixed seed catalog of their own (unlike
/// Placement items) — every row is either AI-generated or hand-authored — so this walks the live
/// table directly instead of reconciling against a DefaultItems list.
/// </summary>
public static class ExerciseAuthoringSchemaBackfillSeeder
{
    private static readonly JsonSerializerOptions CamelCaseJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static async Task SeedAsync(LinguaCoachDbContext db, ILogger logger)
    {
        var candidates = await db.Exercises
            .Where(e => e.AuthoringSchemaJson == null && e.FormSchemaJson != null)
            .ToListAsync();

        if (candidates.Count == 0) return;

        var backfilled = 0;
        foreach (var exercise in candidates)
        {
            try
            {
                var scoringRulesJson = BackfillLegacyFeedback(exercise.ScoringRulesJson, exercise.FeedbackPlanJson);
                if (scoringRulesJson != exercise.ScoringRulesJson)
                    exercise.SetScoringRulesJson(scoringRulesJson);

                exercise.SetAuthoringSchema(FormIoQuizAnnotationCodec.Embed(exercise.FormSchemaJson!, scoringRulesJson));
                backfilled++;
            }
            catch (Exception ex)
            {
                // A malformed FormSchemaJson/ScoringRulesJson on some pre-existing row is a
                // separate, existing concern (ExerciseRepairService's territory) — skip it rather
                // than fail the whole startup backfill over one bad row.
                logger.LogWarning(ex, "Could not backfill AuthoringSchemaJson for Exercise {ExerciseId} — leaving it null.", exercise.Id);
            }
        }

        if (backfilled > 0)
        {
            await db.SaveChangesAsync();
            logger.LogInformation("Backfilled AuthoringSchemaJson for {Count} pre-existing Exercise(s).", backfilled);
        }
    }

    /// <summary>Fills CorrectFeedback/IncorrectFeedback on every component that's still missing
    /// them, from the legacy top-level FeedbackPlanJson — returns the ScoringRulesJson unchanged
    /// (same reference) if there's nothing to backfill, so the caller can cheaply detect "no
    /// change" without a value comparison.</summary>
    private static string? BackfillLegacyFeedback(string? scoringRulesJson, string? feedbackPlanJson)
    {
        var (legacyCorrect, legacyIncorrect) = ParseLegacyFeedbackPlan(feedbackPlanJson);
        if (legacyCorrect is null && legacyIncorrect is null)
            return scoringRulesJson;

        var rules = FormIoQuizAnnotationCodec.ParseScoringRules(scoringRulesJson);
        if (rules.Count == 0)
            return scoringRulesJson;

        var changed = false;
        var updated = new Dictionary<string, ComponentScoringRule>(rules, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, rule) in rules)
        {
            var fillsCorrect = string.IsNullOrWhiteSpace(rule.CorrectFeedback) && legacyCorrect is not null;
            var fillsIncorrect = string.IsNullOrWhiteSpace(rule.IncorrectFeedback) && legacyIncorrect is not null;
            if (!fillsCorrect && !fillsIncorrect) continue;

            updated[key] = rule with
            {
                CorrectFeedback = fillsCorrect ? legacyCorrect : rule.CorrectFeedback,
                IncorrectFeedback = fillsIncorrect ? legacyIncorrect : rule.IncorrectFeedback,
            };
            changed = true;
        }

        if (!changed) return scoringRulesJson;
        return JsonSerializer.Serialize(new ScoringRulesDocument(updated), CamelCaseJson);
    }

    private static (string? Correct, string? Incorrect) ParseLegacyFeedbackPlan(string? feedbackPlanJson)
    {
        if (string.IsNullOrWhiteSpace(feedbackPlanJson)) return (null, null);
        try
        {
            using var doc = JsonDocument.Parse(feedbackPlanJson);
            var root = doc.RootElement;
            string? Get(string name) =>
                root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;
            return (Get("correctFeedback"), Get("incorrectFeedback"));
        }
        catch (JsonException)
        {
            return (null, null);
        }
    }
}
