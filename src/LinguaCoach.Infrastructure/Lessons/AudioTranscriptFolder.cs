using System.Text.RegularExpressions;

namespace LinguaCoach.Infrastructure.Lessons;

/// <summary>
/// Adds student-facing framing to an audio media embed inside a Lesson body: a short lead-in line
/// explaining why the audio is there (2026-08-06 finding — a bare `&lt;audio&gt;` player with no
/// context, e.g. a listening dialogue dropped into a "Giving directions" speaking lesson with no
/// explanation, reads as random unexplained content), and folds the transcript into a
/// `&lt;details&gt;` disclosure so it's hidden until the student asks for it rather than always
/// visible under the player. Idempotent: a figure whose transcript is already wrapped in
/// `&lt;details&gt;` is left alone.
/// </summary>
public static class AudioTranscriptFolder
{
    private static readonly Regex AudioFigure = new(
        @"<figure class=""lesson-media"">\s*<audio controls src=""([^""]+)""></audio>\s*<figcaption>(?<transcript>(?!<details>)[\s\S]*?)</figcaption>\s*</figure>",
        RegexOptions.Compiled);

    public static string FoldAudioFigures(string body) =>
        AudioFigure.Replace(body, match =>
            $"<p><strong>🎧 Listen:</strong> play the audio, then check the transcript below if you need it.</p>\n"
            + $"<figure class=\"lesson-media\">\n<audio controls src=\"{match.Groups[1].Value}\"></audio>\n"
            + $"<figcaption><details><summary>Show transcript</summary>{match.Groups["transcript"].Value}</details></figcaption>\n</figure>");
}
