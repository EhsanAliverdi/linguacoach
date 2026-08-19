using AngleSharp;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace LinguaCoach.Infrastructure.Lessons;

/// <summary>
/// 2026-08-13 — promoted out of <c>LessonAiReviewService</c> (its original, only caller) so
/// <c>ModuleAiReviewService</c> can reuse the exact same Lesson-body parsing for each of a
/// Module's linked Lessons, without duplicating it. Mirrors the block shapes
/// lesson-pdf-export.service.ts's TypeScript parser recognizes — the two independently need to
/// agree on what a Lesson body actually contains.
/// </summary>
internal static class LessonBodyParser
{
    public sealed record LessonBlock(string Kind, string Text, string? Src);

    public static async Task<IReadOnlyList<LessonBlock>> ParseBodyAsync(string html, CancellationToken ct)
    {
        var context = BrowsingContext.New(Configuration.Default);
        var parser = context.GetService<IHtmlParser>()!;
        using var document = await parser.ParseDocumentAsync(html, ct);

        var blocks = new List<LessonBlock>();
        foreach (var el in document.Body?.Children ?? Enumerable.Empty<IElement>())
        {
            blocks.AddRange(ParseElement(el));
        }
        return blocks;
    }

    private static IEnumerable<LessonBlock> ParseElement(IElement el)
    {
        var tag = el.TagName.ToLowerInvariant();

        if (tag is "ul" or "ol")
        {
            foreach (var li in el.QuerySelectorAll(":scope > li"))
            {
                var text = li.TextContent.Trim();
                if (text.Length > 0) yield return new LessonBlock("text", $"• {text}", null);
            }
            yield break;
        }

        if (tag == "figure")
        {
            var audio = el.QuerySelector("audio");
            if (audio is not null)
            {
                var transcript = el.QuerySelector("details")?.TextContent
                    .Replace("Show transcript", "", StringComparison.OrdinalIgnoreCase).Trim();
                yield return new LessonBlock("audio",
                    string.IsNullOrWhiteSpace(transcript) ? "(no transcript)" : transcript, audio.GetAttribute("src"));
                yield break;
            }
            var video = el.QuerySelector("video");
            if (video is not null)
            {
                // 2026-08-17 — unlike an image, a video's actual frames are never sent to the
                // reviewer (no vision-over-video pipeline exists) — only its caption, so the AI
                // at least knows a video is there and what it's meant to show, rather than the
                // figure being silently invisible to the review the way it was before this block
                // existed (parsed as neither audio nor img, matched nothing, yielded nothing).
                var caption = el.QuerySelector("figcaption")?.TextContent.Trim();
                yield return new LessonBlock("video", caption ?? "(no caption)", video.GetAttribute("src"));
                yield break;
            }
            var img = el.QuerySelector("img");
            if (img is not null)
            {
                var caption = el.QuerySelector("figcaption")?.TextContent.Trim();
                yield return new LessonBlock("image", caption ?? "(no caption)", img.GetAttribute("src"));
            }
            yield break;
        }

        var plainText = el.TextContent.Trim();
        if (plainText.Length > 0) yield return new LessonBlock("text", plainText, null);
    }

    public static string BuildBodyText(IReadOnlyList<LessonBlock> blocks)
    {
        var lines = blocks
            .Where(b => b.Kind == "text")
            .Select(b => b.Text)
            .Concat(blocks.Where(b => b.Kind == "image").Select(b => $"[Image caption: {b.Text}]"))
            .Concat(blocks.Where(b => b.Kind == "audio").Select(b => $"[Audio transcript: {b.Text}]"))
            .Concat(blocks.Where(b => b.Kind == "video").Select(b => $"[Video caption: {b.Text}]"));
        return string.Join("\n", lines);
    }

    /// <summary>Every image `src` in the given blocks — feed straight into
    /// <c>AiImageExtractionHelper.LoadImageAttachmentsFromLessonMediaAsync</c>.</summary>
    public static IEnumerable<string?> ImageSrcs(IReadOnlyList<LessonBlock> blocks) =>
        blocks.Where(b => b.Kind == "image").Select(b => b.Src);

    /// <summary>Every video `src` in the given blocks. No vision-over-video pipeline exists yet
    /// (unlike <see cref="ImageSrcs"/>, nothing currently reads these bytes) — exposed so a future
    /// caller (e.g. a frame-sampling reviewer) has a ready-made list, and so callers can at least
    /// recognize "this Lesson has N videos" without re-parsing the body themselves.</summary>
    public static IEnumerable<string?> VideoSrcs(IReadOnlyList<LessonBlock> blocks) =>
        blocks.Where(b => b.Kind == "video").Select(b => b.Src);

    /// <summary>Every audio transcript text in the given blocks (already collapsed to plain text
    /// by <see cref="ParseElement"/> — "(no transcript)" if a block has none).</summary>
    public static IEnumerable<string> AudioTranscripts(IReadOnlyList<LessonBlock> blocks) =>
        blocks.Where(b => b.Kind == "audio").Select(b => b.Text);
}
