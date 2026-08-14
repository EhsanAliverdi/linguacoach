using System.Text.RegularExpressions;

namespace LinguaCoach.Application.FormIo;

/// <summary>
/// 2026-08-13 — pulls every `&lt;img src="..."&gt;` out of an arbitrary HTML fragment. Used by
/// Exercise's AI Review (walking `FormSchemaJson`'s `content`/`htmlelement` components' `html`
/// fields for embedded images) and reused by Module's AI Review for the same purpose across its
/// linked Exercises. Deliberately a plain regex, not a full HTML parser — the fragments this reads
/// are small, single-purpose content blocks, not full documents (see
/// <see cref="FormIoInstructionsExtractor"/>, the sibling helper this mirrors).
/// </summary>
public static class FormIoHtmlImageSrcExtractor
{
    private static readonly Regex ImgSrcPattern = new(
        "<img[^>]*\\ssrc=\"([^\"]+)\"", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static IReadOnlyList<string> ExtractImgSrcs(string? html)
    {
        if (string.IsNullOrWhiteSpace(html)) return [];
        return ImgSrcPattern.Matches(html).Select(m => m.Groups[1].Value).ToList();
    }
}
