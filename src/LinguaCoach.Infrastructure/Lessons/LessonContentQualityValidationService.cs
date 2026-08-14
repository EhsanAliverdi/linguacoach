using System.Text.RegularExpressions;
using LinguaCoach.Application.Lessons;
using LinguaCoach.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LinguaCoach.Infrastructure.Lessons;

/// <summary>
/// Deterministic (no AI) Lesson-only consistency checks: scored content leaking into a teaching
/// Lesson body, and a displayed transcript that doesn't match what the audio was generated from.
/// Built after finding a live Lesson whose body described one scenario while its attached audio and
/// Exercise answer keys were about a different one entirely (see docs/reviews/2026-08-07-starter-a1-
/// full-audit-and-batch-plan.md). Read-only — never mutates a Lesson or media asset.
///
/// 2026-08-13 — the cross-entity half of that original bug (an Exercise's answer key not traceable
/// to its Lesson's transcript) moved out of here to ModuleContentQualityValidationService, scoped to
/// Lesson+Exercise pairs actually linked into the same Module — this service now audits Lessons
/// only, never reaching into Exercise data (see docs/reviews/... audit-scoping review).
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
            var audioMatch = LessonTranscriptParsing.AudioSrcPattern.Match(lesson.Body);
            if (!audioMatch.Success) continue;

            var storageKey = LessonTranscriptParsing.ExtractStorageKey(audioMatch.Groups[1].Value);
            if (storageKey is null || !assetByStorageKey.TryGetValue(storageKey, out var asset))
                continue; // Orphaned/unresolvable media reference — a separate audit concern, not this check's job.

            var transcript = LessonTranscriptParsing.ExtractTranscript(lesson.Body);
            var script = asset.SourceText?.Trim();

            if (transcript is not null && script is not null
                && !string.Equals(Normalize(transcript), Normalize(script), StringComparison.OrdinalIgnoreCase))
            {
                issues.Add(new LessonContentQualityIssue(
                    lesson.Id, lesson.Title, LessonContentQualityCodes.TranscriptScriptMismatch,
                    "The Lesson's displayed transcript does not match the script the audio was generated from."));
            }
        }

        return issues;
    }

    private static string Normalize(string text) =>
        Regex.Replace(text, @"\s+", " ").Trim();
}
