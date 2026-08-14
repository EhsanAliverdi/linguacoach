using System.Net;
using System.Text.RegularExpressions;

namespace LinguaCoach.Infrastructure.Lessons;

/// <summary>
/// Shared audio-embed/transcript extraction, used by both <see cref="LessonContentQualityValidationService"/>
/// (Lesson-only checks) and <c>ModuleContentQualityValidationService</c> (the Lesson+Exercise cross-entity
/// check) — split out of the latter's original home so neither has to duplicate the regexes. Read-only,
/// no state.
/// </summary>
internal static class LessonTranscriptParsing
{
    internal static readonly Regex AudioSrcPattern = new(
        "<audio[^>]*\\ssrc=\"([^\"]+)\"", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    internal static readonly Regex TranscriptPattern = new(
        "<summary>\\s*Show transcript\\s*</summary>(.*?)</details>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    /// <summary>Extracts the "Show transcript" collapsed text from a Lesson body's audio embed, or
    /// null if the body has no such block.</summary>
    internal static string? ExtractTranscript(string lessonBody)
    {
        var match = TranscriptPattern.Match(lessonBody);
        return match.Success ? WebUtility.HtmlDecode(match.Groups[1].Value).Trim() : null;
    }

    /// <summary>Embeds are always "/api/lesson-media/generated-media/{owner}/{fileName}" — the
    /// asset's StorageKey is "generated-media/{owner}/{fileName}" (matches
    /// GeneratedMediaAssetService's GetUsagesAsync substring-match convention:
    /// l.Body.Contains(asset.StorageKey)).</summary>
    internal static string? ExtractStorageKey(string src)
    {
        const string marker = "/lesson-media/";
        var idx = src.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        return idx < 0 ? null : src[(idx + marker.Length)..];
    }
}
