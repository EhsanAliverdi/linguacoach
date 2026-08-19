using Ganss.Xss;

namespace LinguaCoach.Infrastructure.Lessons;

/// <summary>
/// Sanitizes rich-text HTML authored through the admin Lesson editor's TipTap toolbar (Body,
/// UsageNotes, and each Examples/CommonMistakes array item) before it's persisted — defense in
/// depth even though only admins author this content. Allows exactly the tag/attribute set the
/// editor's toolbar can produce: text formatting, headings, lists (incl. task lists), tables,
/// code/blockquote, alignment/color/highlight (all written as inline `style`), and the
/// image/audio/video embeds served through <c>ILessonMediaService</c>'s
/// <c>/api/lesson-media/{key}</c> endpoint.
///
/// 2026-08-19: previously this list only covered a bold/italic/underline/lists/links/media
/// subset — every other toolbar feature (H1-H3, blockquote, code/code block, sub/superscript,
/// highlight, text color, alignment, task lists, tables, and image/video resize width) round-
/// tripped fine inside the editor but was silently deleted on save, because
/// <c>KeepChildNodes=false</c> strips a disallowed tag *and its text*, and `style` was never an
/// allowed attribute at all (so resize/color/alignment — all written as inline style by TipTap —
/// were stripped even on tags that *were* allowed, e.g. a resized `&lt;img&gt;`). See
/// docs/reviews/2026-08-19-rich-text-editor-sanitizer-gap-review.md.
/// </summary>
public static class LessonHtmlSanitizer
{
    private static readonly HtmlSanitizer Sanitizer = BuildSanitizer();

    public static string Sanitize(string html) => Sanitizer.Sanitize(html);

    public static IReadOnlyList<string> SanitizeAll(IReadOnlyList<string>? items) =>
        items is null ? [] : items.Select(Sanitize).ToList();

    private static HtmlSanitizer BuildSanitizer()
    {
        var sanitizer = new HtmlSanitizer();
        sanitizer.AllowedTags.Clear();
        foreach (var tag in new[]
        {
            "p", "br", "strong", "b", "em", "i", "u", "s", "sub", "sup", "mark",
            "h1", "h2", "h3", "h4", "h5", "h6", "blockquote", "code", "pre", "hr",
            "ul", "ol", "li", "a",
            "span", "div", "label", "input",
            "img", "audio", "video", "source",
            "table", "thead", "tbody", "tr", "th", "td",
            // 2026-08-06: figure/figcaption/details/summary added so the media-embed and
            // collapsible-transcript markup LessonBodyFormatter/LessonMediaGapFillService produce
            // survives a normal edit through UpdateLessonCommand instead of being silently
            // stripped (the 2026-08-06 consolidation review's documented sanitizer landmine —
            // KeepChildNodes=false removes a disallowed tag AND its children, so an omission here
            // previously deleted entire media embeds on unrelated body edits).
            "figure", "figcaption", "details", "summary",
        })
        {
            sanitizer.AllowedTags.Add(tag);
        }

        sanitizer.AllowedAttributes.Clear();
        foreach (var attr in new[]
        {
            "href", "target", "rel", "src", "controls", "alt", "type", "class", "style",
            // Task list items (`@tiptap/extension-list` TaskItem): `<li data-type data-checked>`
            // containing `<label><input type=checkbox checked></label>`.
            "data-type", "data-checked", "checked",
            // Highlight mark writes `data-color` alongside its `style` (see AllowedCssProperties
            // below) for lossless re-parsing.
            "data-color",
            // Collapsible content wrapper (rich-text-media-nodes.ts CollapsibleContent).
            "data-collapsible-content",
            "open",
            // Table cells/ordered-list start offset.
            "colspan", "rowspan", "colwidth", "start",
        })
            sanitizer.AllowedAttributes.Add(attr);

        sanitizer.AllowedSchemes.Clear();
        sanitizer.AllowedSchemes.Add("http");
        sanitizer.AllowedSchemes.Add("https");

        // Lesson media embeds always point at this app's own relative serving path
        // (`/api/lesson-media/{key}`, never a raw storage-provider URL) — allow relative URLs so
        // that path validates instead of being stripped as scheme-less.

        // `style` is allowed above, but Ganss.Xss still strips every individual CSS property
        // unless it's separately allowlisted here — these are exactly the properties the editor's
        // extensions ever write (image/video resize width+alignment margins, text/highlight
        // color, text-align). No `position`/`behavior`/`expression`/url(...) properties are ever
        // needed, so nothing broader than this is allowed.
        sanitizer.AllowedCssProperties.Clear();
        foreach (var cssProp in new[]
        {
            "width", "height", "display", "text-align",
            "margin-left", "margin-right", "color", "background-color",
        })
            sanitizer.AllowedCssProperties.Add(cssProp);

        sanitizer.KeepChildNodes = false;

        return sanitizer;
    }
}
