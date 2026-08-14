using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace LinguaCoach.Infrastructure.Lessons;

/// <summary>
/// Converts a Lesson body from the curated-content seed shape (plain text: blank-line-separated
/// paragraphs, "&#8226; " bullet lines, a short "Heading:" line introducing a bullet block) into
/// the semantic HTML the student-facing renderer and admin editor both already expect
/// (<c>&lt;p&gt;</c>/<c>&lt;strong&gt;</c>/<c>&lt;ul&gt;&lt;li&gt;</c>) — see the 2026-08-06
/// "unstyled Lesson body" finding: every seeded Lesson.Body was plain text with zero HTML, so
/// paragraph breaks and bullets both collapsed to nothing in the browser.
///
/// Used from two places so the fix can't regress: <see cref="RichContentSeeder"/>-equivalent
/// seeding code calls this before constructing a new Lesson (fixes future imports), and the
/// one-off <c>reformat-lesson-bodies</c> ContentSeeder command calls it against every existing
/// Lesson (fixes what's already seeded). Deliberately idempotent — a block that already starts
/// with a tag (<c>&lt;p&gt;</c>, <c>&lt;figure&gt;</c>, the marker comment, ...) is passed through
/// unchanged, so re-running this against an already-formatted body is a safe no-op rather than
/// double-wrapping.
/// </summary>
public static class LessonBodyFormatter
{
    private static readonly Regex BulletLine = new(@"^[•\-]\s+", RegexOptions.Compiled);
    private static readonly Regex MiniHeaderLine = new(@"^[^\n]{1,80}:$", RegexOptions.Compiled);

    public static string Format(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return body;

        var blocks = Regex.Split(body.Trim(), @"\r?\n\s*\r?\n");
        var sb = new StringBuilder();

        foreach (var rawBlock in blocks)
        {
            var block = rawBlock.Trim();
            if (block.Length == 0) continue;
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(FormatBlock(block));
        }

        return AudioTranscriptFolder.FoldAudioFigures(sb.ToString());
    }

    private static string FormatBlock(string block)
    {
        // Already HTML (a media-embed figure, the lesson-media-gap marker comment, or a block from
        // a previous run of this formatter) — pass through untouched.
        if (block.StartsWith('<')) return block;

        var lines = block.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        if (lines.Count == 0) return "";

        if (lines.All(l => BulletLine.IsMatch(l)))
        {
            var items = lines.Select(l => $"<li>{Encode(BulletLine.Replace(l, ""))}</li>");
            return $"<ul>\n{string.Join("\n", items)}\n</ul>";
        }

        // A single short line ending in ':' — a mini-heading for the bullet block that follows it
        // (kept as its own block/paragraph; the surrounding blank-line split already separates it
        // from the list that follows).
        if (lines.Count == 1 && MiniHeaderLine.IsMatch(lines[0]))
            return $"<p><strong>{Encode(lines[0])}</strong></p>";

        return $"<p>{Encode(string.Join(" ", lines))}</p>";
    }

    private static string Encode(string text) => WebUtility.HtmlEncode(text);
}
