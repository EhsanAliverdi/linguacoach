using System.Text.Json;
using System.Text.RegularExpressions;
using LinguaCoach.Application.Modules;
using LinguaCoach.Infrastructure.Lessons;
using LinguaCoach.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LinguaCoach.Infrastructure.Modules;

/// <summary>
/// Deterministic (no AI) Lesson+Exercise cross-entity check, scoped to what a Module actually
/// links together — see <see cref="IModuleContentQualityValidator"/>'s doc comment. Moved out of
/// LessonContentQualityValidationService on 2026-08-13 (previously ran unscoped against every
/// Exercise.LessonId-linked pair; Lesson Audit and Exercise Audit now only ever audit their own
/// entity). Read-only — never mutates a Module, Lesson, or Exercise.
/// </summary>
public sealed class ModuleContentQualityValidationService : IModuleContentQualityValidator
{
    // Listening content routinely spells numbers/symbols out as words ("oh-four-one-two" for
    // "0412", "at"/"dot" for "@"/"."). A plain substring check against the answer key's digit/
    // symbol form would false-positive on exactly the kind of correct content this validator
    // exists to protect — so the transcript is normalized into the same digit/symbol form before
    // comparing.
    private static readonly Dictionary<string, string> SpokenDigitWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["oh"] = "0", ["zero"] = "0", ["one"] = "1", ["two"] = "2", ["three"] = "3", ["four"] = "4",
        ["five"] = "5", ["six"] = "6", ["seven"] = "7", ["eight"] = "8", ["nine"] = "9",
        ["ten"] = "10", ["eleven"] = "11", ["twelve"] = "12", ["thirteen"] = "13", ["fourteen"] = "14",
        ["fifteen"] = "15", ["sixteen"] = "16", ["seventeen"] = "17", ["eighteen"] = "18", ["nineteen"] = "19",
        ["twenty"] = "20", ["thirty"] = "30", ["forty"] = "40", ["fifty"] = "50", ["sixty"] = "60",
        ["seventy"] = "70", ["eighty"] = "80", ["ninety"] = "90",
        // Ordinals — needed for spoken dates ("July the ninth").
        ["first"] = "1", ["second"] = "2", ["third"] = "3", ["fourth"] = "4", ["fifth"] = "5",
        ["sixth"] = "6", ["seventh"] = "7", ["eighth"] = "8", ["ninth"] = "9", ["tenth"] = "10",
        ["eleventh"] = "11", ["twelfth"] = "12", ["thirteenth"] = "13", ["fourteenth"] = "14",
        ["fifteenth"] = "15", ["sixteenth"] = "16", ["seventeenth"] = "17", ["eighteenth"] = "18",
        ["nineteenth"] = "19", ["twentieth"] = "20", ["thirtieth"] = "30", ["at"] = "@", ["dot"] = ".",
    };

    private static readonly Regex SpokenWordPattern = new(
        @"\b(" + string.Join('|', SpokenDigitWords.Keys) + @")\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // Connector words that appear in a spoken transcript but never in a short answer key value
    // ("July the ninth" vs. answer "July 9") — ignored when token-matching an answer, not when
    // exact-comparing a transcript against its audio script.
    private static readonly HashSet<string> Stopwords = new(StringComparer.OrdinalIgnoreCase)
        { "the", "a", "an", "is", "it", "on", "in", "of", "at", "that's", "its" };

    private static readonly Regex WordToken = new(@"[A-Za-z0-9]+", RegexOptions.Compiled);

    private readonly LinguaCoachDbContext _db;

    public ModuleContentQualityValidationService(LinguaCoachDbContext db) => _db = db;

    public async Task<IReadOnlyList<ModuleContentQualityIssue>> ValidateAllAsync(CancellationToken ct = default)
    {
        var issues = new List<ModuleContentQualityIssue>();

        var modules = await _db.Modules.AsNoTracking()
            .Where(m => !m.IsArchived)
            .Select(m => new { m.Id, m.Title })
            .ToListAsync(ct);
        if (modules.Count == 0) return issues;

        var moduleIds = modules.Select(m => m.Id).ToList();
        var lessonLinks = await _db.ModuleLessonLinks.AsNoTracking()
            .Where(l => moduleIds.Contains(l.ModuleId))
            .Select(l => new { l.ModuleId, l.LessonId })
            .ToListAsync(ct);
        var exerciseLinks = await _db.ModuleExerciseLinks.AsNoTracking()
            .Where(l => moduleIds.Contains(l.ModuleId))
            .Select(l => new { l.ModuleId, l.ExerciseId })
            .ToListAsync(ct);
        if (lessonLinks.Count == 0 || exerciseLinks.Count == 0) return issues;

        var lessonIds = lessonLinks.Select(l => l.LessonId).Distinct().ToList();
        var exerciseIds = exerciseLinks.Select(l => l.ExerciseId).Distinct().ToList();

        var lessonsById = (await _db.Lessons.AsNoTracking()
            .Where(l => lessonIds.Contains(l.Id))
            .Select(l => new { l.Id, l.Title, l.Body, l.Skill })
            .ToListAsync(ct)).ToDictionary(l => l.Id);
        var exercisesById = (await _db.Exercises.AsNoTracking()
            .Where(e => exerciseIds.Contains(e.Id))
            .Select(e => new { e.Id, e.Title, e.AnswerKeyJson })
            .ToListAsync(ct)).ToDictionary(e => e.Id);

        var lessonLinksByModule = lessonLinks.GroupBy(l => l.ModuleId).ToDictionary(g => g.Key, g => g.Select(l => l.LessonId).ToList());
        var exerciseLinksByModule = exerciseLinks.GroupBy(l => l.ModuleId).ToDictionary(g => g.Key, g => g.Select(l => l.ExerciseId).ToList());

        foreach (var module in modules)
        {
            if (!lessonLinksByModule.TryGetValue(module.Id, out var moduleLessonIds)) continue;
            if (!exerciseLinksByModule.TryGetValue(module.Id, out var moduleExerciseIds)) continue;

            foreach (var lessonId in moduleLessonIds)
            {
                if (!lessonsById.TryGetValue(lessonId, out var lesson)) continue;
                if (!string.Equals(lesson.Skill, "listening", StringComparison.OrdinalIgnoreCase)) continue;

                var transcript = LessonTranscriptParsing.ExtractTranscript(lesson.Body);
                if (transcript is null) continue;
                var normalizedTranscript = NormalizeSpokenForm(transcript);

                foreach (var exerciseId in moduleExerciseIds)
                {
                    if (!exercisesById.TryGetValue(exerciseId, out var exercise)) continue;

                    // AnswerKeyJson is null for plenty of legitimate Exercises (any type with no
                    // deterministic answer key) — JsonSerializer.Deserialize throws
                    // ArgumentNullException (not JsonException) for a null json string, so this
                    // must be guarded explicitly rather than relying on the catch below.
                    if (string.IsNullOrWhiteSpace(exercise.AnswerKeyJson)) continue;

                    Dictionary<string, string>? answers;
                    try
                    {
                        answers = JsonSerializer.Deserialize<Dictionary<string, string>>(exercise.AnswerKeyJson);
                    }
                    catch (JsonException)
                    {
                        continue; // Malformed JSON is a separate, existing concern (ExerciseRepairService's territory).
                    }

                    foreach (var (key, answer) in answers ?? [])
                    {
                        if (string.IsNullOrWhiteSpace(answer)) continue;
                        var exactMatch = normalizedTranscript.Contains(NormalizeSpokenForm(answer), StringComparison.OrdinalIgnoreCase);
                        if (!exactMatch && !AnswerTokensSupportedByTranscript(answer, transcript))
                        {
                            issues.Add(new ModuleContentQualityIssue(
                                module.Id, module.Title, lesson.Id, lesson.Title, exercise.Id, exercise.Title,
                                ModuleContentQualityCodes.ExerciseAnswerUnsupportedByTranscript,
                                $"Exercise '{exercise.Title}' answer '{key}'='{answer}' is not found in linked Lesson '{lesson.Title}''s audio transcript."));
                        }
                    }
                }
            }
        }

        return issues;
    }

    /// <summary>Collapses a string to its spoken-form-normalized shape: digit-words become
    /// digits, "at"/"dot" become "@"/".", and everything else (spaces, punctuation, remaining
    /// words) is stripped — so "0412 556 789" and "oh-four-one-two, five-five-six, seven-eight-
    /// nine" normalize to the same digit run, and "anna.lee@mail.com" and "anna dot lee at mail
    /// dot com" normalize to the same string.</summary>
    private static string NormalizeSpokenForm(string text)
    {
        var withSymbols = SpokenWordPattern.Replace(text.ToLowerInvariant(), m =>
        {
            var word = m.Value.ToLowerInvariant();
            return word switch
            {
                "at" => "@",
                "dot" => ".",
                _ => SpokenDigitWords[word],
            };
        });
        return new string(withSymbols.Where(c => char.IsLetterOrDigit(c) || c is '@' or '.').ToArray());
    }

    /// <summary>Second, looser pass for cases the contiguous digit-run check above can't handle —
    /// compound number words ("fifty," "ninth") each stand for a whole multi-digit value as one
    /// token, and connector words in natural speech ("July <b>the</b> ninth") don't appear in a
    /// short answer key value ("July 9") at all. Requires every non-connector token of the answer
    /// to appear somewhere in the transcript's token set (order-independent) after the same
    /// word-to-digit conversion — still deterministic, no NLP, just a bigger lookup table.</summary>
    private static bool AnswerTokensSupportedByTranscript(string answer, string transcript)
    {
        var transcriptTokens = TokenizeWithWordToDigit(transcript);
        var answerTokens = WordToken.Matches(answer.ToLowerInvariant())
            .Select(m => m.Value)
            .Where(t => !Stopwords.Contains(t))
            .ToList();
        return answerTokens.Count > 0 && answerTokens.All(t => transcriptTokens.Contains(t));
    }

    private static HashSet<string> TokenizeWithWordToDigit(string text) =>
        WordToken.Matches(text.ToLowerInvariant())
            .Select(m => SpokenDigitWords.GetValueOrDefault(m.Value, m.Value))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
}
