using FluentAssertions;
using LinguaCoach.Infrastructure.Lessons;

namespace LinguaCoach.UnitTests.Lessons;

/// <summary>Rich-text rebuild — HTML sanitization applied to Lesson Body/UsageNotes/Examples/
/// CommonMistakes on every create/update, before persistence.</summary>
public sealed class LessonHtmlSanitizerTests
{
    [Fact]
    public void Sanitize_keeps_toolbar_formatting_tags()
    {
        var html = "<p><strong>Bold</strong> and <em>italic</em>, plus <a href=\"https://example.com\">a link</a>.</p>";

        var result = LessonHtmlSanitizer.Sanitize(html);

        result.Should().Contain("<strong>Bold</strong>");
        result.Should().Contain("<em>italic</em>");
        result.Should().Contain("href=\"https://example.com\"");
    }

    [Fact]
    public void Sanitize_keeps_lesson_media_embeds()
    {
        var html = "<p>See below.</p><img src=\"/api/lesson-media/lesson-media/abc/1.png\" alt=\"diagram\">"
            + "<audio controls src=\"/api/lesson-media/lesson-media/abc/2.weba\"></audio>"
            + "<video controls src=\"/api/lesson-media/lesson-media/abc/3.mp4\"></video>";

        var result = LessonHtmlSanitizer.Sanitize(html);

        result.Should().Contain("<img");
        result.Should().Contain("<audio");
        result.Should().Contain("<video");
        result.Should().Contain("/api/lesson-media/lesson-media/abc/1.png");
    }

    [Fact]
    public void Sanitize_strips_script_tags_and_event_handlers()
    {
        var html = "<p onclick=\"alert(1)\">Click me</p><script>alert('xss')</script>";

        var result = LessonHtmlSanitizer.Sanitize(html);

        result.Should().NotContain("<script");
        result.Should().NotContain("onclick");
        result.Should().NotContain("alert");
    }

    [Fact]
    public void Sanitize_passes_through_plain_text_with_no_tags_unchanged_in_content()
    {
        var result = LessonHtmlSanitizer.Sanitize("Used for past actions with present relevance.");

        result.Should().Contain("Used for past actions with present relevance.");
    }

    [Fact]
    public void SanitizeAll_sanitizes_each_array_item_independently()
    {
        var items = new[] { "<p>Example one</p>", "<script>bad()</script><p>Example two</p>" };

        var result = LessonHtmlSanitizer.SanitizeAll(items);

        result.Should().HaveCount(2);
        result[0].Should().Contain("Example one");
        result[1].Should().Contain("Example two");
        result[1].Should().NotContain("<script");
    }

    [Fact]
    public void SanitizeAll_returns_empty_list_for_null_input()
    {
        LessonHtmlSanitizer.SanitizeAll(null).Should().BeEmpty();
    }

    // 2026-08-19: regression coverage for the sanitizer-gap fix — every toolbar feature below
    // round-tripped fine inside the TipTap editor but was silently deleted on save because the
    // allow-list only ever covered a bold/italic/underline/lists/links/media subset. See
    // docs/reviews/2026-08-19-rich-text-editor-sanitizer-gap-review.md.

    [Fact]
    public void Sanitize_keeps_headings_and_their_text()
    {
        var html = "<h1>Big</h1><h2>Medium</h2><h3>Small</h3>";

        var result = LessonHtmlSanitizer.Sanitize(html);

        result.Should().Contain("<h1>Big</h1>");
        result.Should().Contain("<h2>Medium</h2>");
        result.Should().Contain("<h3>Small</h3>");
    }

    [Fact]
    public void Sanitize_keeps_resized_image_width_style()
    {
        var html = "<img src=\"/api/lesson-media/lesson-media/abc/1.png\" style=\"width: 240px\">";

        var result = LessonHtmlSanitizer.Sanitize(html);

        result.Replace(" ", string.Empty).Should().Contain("width:240px");
    }

    [Fact]
    public void Sanitize_keeps_resized_video_width_style()
    {
        var html = "<figure><video controls src=\"/api/lesson-media/lesson-media/abc/3.mp4\" style=\"width: 480px\"></video></figure>";

        var result = LessonHtmlSanitizer.Sanitize(html);

        result.Replace(" ", string.Empty).Should().Contain("width:480px");
    }

    [Fact]
    public void Sanitize_keeps_text_color_and_highlight_style()
    {
        var html = "<p><span style=\"color: #ff0000\">red text</span> "
            + "<mark data-color=\"#fff176\" style=\"background-color: #fff176; color: inherit\">highlighted</mark></p>";

        var result = LessonHtmlSanitizer.Sanitize(html);

        result.Should().Contain("color");
        result.Should().Contain("<mark");
        result.Should().Contain("highlighted");
    }

    [Fact]
    public void Sanitize_keeps_blockquote_code_and_subsuperscript()
    {
        var html = "<blockquote><p>Quoted</p></blockquote><p><code>inline code</code></p>"
            + "<pre><code>block code</code></pre><p>H<sub>2</sub>O and x<sup>2</sup></p>";

        var result = LessonHtmlSanitizer.Sanitize(html);

        result.Should().Contain("<blockquote>");
        result.Should().Contain("<code>inline code</code>");
        result.Should().Contain("<pre>");
        result.Should().Contain("<sub>2</sub>");
        result.Should().Contain("<sup>2</sup>");
    }

    [Fact]
    public void Sanitize_keeps_ordered_list_items_and_task_list_checkboxes()
    {
        var html = "<ol><li>First</li><li>Second</li></ol>"
            + "<ul data-type=\"taskList\"><li data-type=\"taskItem\" data-checked=\"true\">"
            + "<label><input type=\"checkbox\" checked></label><div>Done thing</div></li></ul>";

        var result = LessonHtmlSanitizer.Sanitize(html);

        result.Should().Contain("<ol>");
        result.Should().Contain("<li>First</li>");
        result.Should().Contain("data-type=\"taskList\"");
        result.Should().Contain("type=\"checkbox\"");
        result.Should().Contain("Done thing");
    }

    [Fact]
    public void Sanitize_strips_dangerous_css_expressions_from_style_attribute()
    {
        var html = "<p style=\"color: red; behavior: url(evil.htc); width: expression(alert(1))\">text</p>";

        var result = LessonHtmlSanitizer.Sanitize(html);

        result.Should().NotContain("behavior");
        result.Should().NotContain("expression");
    }
}
