using LinguaCoach.Application.FormIo;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace LinguaCoach.Persistence.Seed;

/// <summary>
/// 2026-08-14 — backfills <c>Exercise.AnswerKeyJson</c> for every row that already has a real,
/// valid <c>ScoringRulesJson</c> but a null/empty <c>AnswerKeyJson</c> — always mechanically
/// derivable from ScoringRulesJson alone (see <see cref="ExerciseScoringDerivation"/>'s own doc
/// comment), never AI-guessed.
///
/// Exists because AI Fix All (<c>ExerciseAiFixService</c>) originally built its replacement Exercise
/// directly rather than through <c>AdminUpdateExerciseHandler</c> (the only place this derivation
/// used to happen), leaving AnswerKeyJson null on every replacement it created before that gap was
/// fixed. The live symptom: <c>ExerciseRepairService</c>'s "missing answer key" diagnostic AND the
/// Exercise AI Review's own "answer key" check both kept firing — correctly, from their own point of
/// view, since AnswerKeyJson genuinely was null — on an Exercise whose rendered Answer Key panel
/// (which reads ScoringRulesJson directly) plainly showed a complete, correct answer key.
///
/// Uses <see cref="Domain.Entities.Exercise.SetAnswerKeyJson"/> (no ReviewStatus side effect, unlike
/// <c>UpdateDraft</c>) so this can backfill an already-Approved Exercise without reopening review —
/// this only fills in metadata that was always implied by data the row already had.
///
/// Idempotent, same convention as <see cref="ExerciseAuthoringSchemaBackfillSeeder"/>: only touches
/// rows where AnswerKeyJson is still empty and a derivable answer actually exists.
/// </summary>
public static class ExerciseAnswerKeyBackfillSeeder
{
    public static async Task SeedAsync(LinguaCoachDbContext db, ILogger logger)
    {
        var candidates = await db.Exercises
            .Where(e => (e.AnswerKeyJson == null || e.AnswerKeyJson == "") && e.ScoringRulesJson != null)
            .ToListAsync();

        if (candidates.Count == 0) return;

        var backfilled = 0;
        foreach (var exercise in candidates)
        {
            try
            {
                var rules = FormIoQuizAnnotationCodec.ParseScoringRules(exercise.ScoringRulesJson);
                var derived = ExerciseScoringDerivation.DeriveAnswerKeyJson(rules);
                if (derived is null) continue; // Nothing derivable — leave as-is, not this seeder's job to guess.

                exercise.SetAnswerKeyJson(derived);
                backfilled++;
            }
            catch (Exception ex)
            {
                // A malformed ScoringRulesJson on some pre-existing row is a separate, existing
                // concern (ExerciseRepairService's territory) — skip it rather than fail the whole
                // startup backfill over one bad row.
                logger.LogWarning(ex, "Could not backfill AnswerKeyJson for Exercise {ExerciseId} — leaving it null.", exercise.Id);
            }
        }

        if (backfilled > 0)
        {
            await db.SaveChangesAsync();
            logger.LogInformation("Backfilled AnswerKeyJson for {Count} pre-existing Exercise(s).", backfilled);
        }
    }
}
