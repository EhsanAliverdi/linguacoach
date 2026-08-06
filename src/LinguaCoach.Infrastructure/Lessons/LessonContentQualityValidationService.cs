using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using LinguaCoach.Application.Lessons;
using LinguaCoach.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LinguaCoach.Infrastructure.Lessons;

/// <summary>
/// Deterministic (no AI) Lesson/media/exercise consistency checks. Built after finding a live
/// Lesson whose body described one scenario while its attached audio and Exercise answer keys
/// were about a different one entirely (see docs/reviews/2026-08-07-starter-a1-full-audit-and-
/// batch-plan.md). Read-only — never mutates a Lesson, Exercise, or media asset.
/// </summary>
public sealed class LessonContentQualityValidationService : ILessonContentQualityValidator
{
    // Practice-page markup/phrasing that must never appear in a teaching Lesson's Body — a
    // scored question belongs on the Practice page, never inside what the Lesson teaches.
    private static readonly string[] ScoredContentMarkers =
    [
        "type=\"radio\"", "type=\"checkbox\"", "type=\"textfield\"", "<input",
        "complete the conversation", "fill in the blank", "fill in the gap",
        "choose the correct answer", "match the following",
    ];

    private static readonly Regex AudioSrcPattern = new(
        "<audio[^>]*\\ssrc=\"([^\"]+)\"", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex TranscriptPattern = new(
        "<summary>\\s*Show transcript\\s*</summary>(.*?)</details>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    // Listening content routinely spells numbers/symbols out as words ("oh-four-one-two" for
    // "0412", "at"/"dot" for "@"/"."). A plain substring check against the answer key's digit/
    // symbol form would false-positive on exactly the kind of correct content this validator
    // exists to protect (see the phone-number/email Lesson this was built for) — so the
    // transcript is normalized into the same digit/symbol form before comparing.
    private static readonly Dictionary<string, string> SpokenDigitWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["oh"] = "0", ["zero"] = "0", ["one"] = "1", ["two"] = "2", ["three"] = "3", ["four"] = "4",
        ["five"] = "5", ["six"] = "6", ["seven"] = "7", ["eight"] = "8", ["nine"] = "9",
    };

    private static readonly Regex SpokenWordPattern = new(
        @"\b(oh|zero|one|two|three|four|five|six|seven|eight|nine|at|dot)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly LinguaCoachDbContext _db;

    public LessonContentQualityValidationService(LinguaCoachDbContext db) => _db = db;

    public async Task<IReadOnlyList<LessonContentQualityIssue>> ValidateAllAsync(CancellationToken ct = default)
    {
        var issues = new List<LessonContentQualityIssue>();

        var lessons = await _db.Lessons.AsNoTracking()
            .Where(l => !l.IsArchived)
            .Select(l => new { l.Id, l.Title, l.Body, l.Skill })
            .ToListAsync(ct);

        var assets = await _db.GeneratedMediaAssets.AsNoTracking()
            .Select(a => new { a.StorageKey, a.SourceText, a.Content })
            .ToListAsync(ct);
        var assetByStorageKey = assets
            .GroupBy(a => a.StorageKey)
            .ToDictionary(g => g.Key, g => g.First());

        var exercisesByLessonId = (await _db.Exercises.AsNoTracking()
            .Select(e => new { e.LessonId, e.Title, e.AnswerKeyJson })
            .ToListAsync(ct))
            .GroupBy(e => e.LessonId)
            .ToDictionary(g => g.Key, g => g.ToList());

        foreach (var lesson in lessons)
        {
            var lowerBody = lesson.Body.ToLowerInvariant();
            foreach (var marker in ScoredContentMarkers)
            {
                if (lowerBody.Contains(marker, StringComparison.Ordinal))
                {
                    issues.Add(new LessonContentQualityIssue(
                        lesson.Id, lesson.Title, LessonContentQualityCodes.ScoredContentInLessonBody,
                        $"Lesson body contains Practice-style content ('{marker}') — scored questions belong only on the Practice page."));
                    break;
                }
            }

            // Every <audio src="..."> in the body should resolve to a known media asset, and the
            // collapsed "Show transcript" text should match what was actually fed to the TTS
            // engine — the exact gap that let the Daniel Cole/phone-number mismatch happen.
            var audioMatch = AudioSrcPattern.Match(lesson.Body);
            if (!audioMatch.Success) continue;

            var storageKey = ExtractStorageKey(audioMatch.Groups[1].Value);
            if (storageKey is null || !assetByStorageKey.TryGetValue(storageKey, out var asset))
                continue; // Orphaned/unresolvable media reference — a separate audit concern, not this check's job.

            var transcriptMatch = TranscriptPattern.Match(lesson.Body);
            var transcript = transcriptMatch.Success
                ? WebUtility.HtmlDecode(transcriptMatch.Groups[1].Value).Trim()
                : null;
            var script = asset.SourceText?.Trim();

            if (transcript is not null && script is not null
                && !string.Equals(Normalize(transcript), Normalize(script), StringComparison.OrdinalIgnoreCase))
            {
                issues.Add(new LessonContentQualityIssue(
                    lesson.Id, lesson.Title, LessonContentQualityCodes.TranscriptScriptMismatch,
                    "The Lesson's displayed transcript does not match the script the audio was generated from."));
            }

            // Listening-skill exercise answers should be traceable to what the audio actually
            // says — an answer key that names facts absent from the transcript is the other half
            // of the same class of bug (the old exercise tested "Daniel Cole"/"nurse", which never
            // appeared in the audio at all).
            if (!string.Equals(lesson.Skill, "listening", StringComparison.OrdinalIgnoreCase) || transcript is null)
                continue;
            if (!exercisesByLessonId.TryGetValue(lesson.Id, out var exercises))
                continue;

            var normalizedTranscript = NormalizeSpokenForm(transcript);
            foreach (var exercise in exercises)
            {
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
                    if (!normalizedTranscript.Contains(NormalizeSpokenForm(answer), StringComparison.OrdinalIgnoreCase))
                    {
                        issues.Add(new LessonContentQualityIssue(
                            lesson.Id, lesson.Title, LessonContentQualityCodes.ExerciseAnswerUnsupportedByTranscript,
                            $"Exercise '{exercise.Title}' answer '{key}'='{answer}' is not found in the Lesson's audio transcript."));
                    }
                }
            }
        }

        return issues;
    }

    private static string? ExtractStorageKey(string src)
    {
        // Embeds are always "/api/lesson-media/generated-media/{owner}/{fileName}" — the asset's
        // StorageKey is "generated-media/{owner}/{fileName}" (matches GeneratedMediaAssetService's
        // GetUsagesAsync substring-match convention: l.Body.Contains(asset.StorageKey)).
        const string marker = "/lesson-media/";
        var idx = src.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        return idx < 0 ? null : src[(idx + marker.Length)..];
    }

    private static string Normalize(string text) =>
        Regex.Replace(text, @"\s+", " ").Trim();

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
}
