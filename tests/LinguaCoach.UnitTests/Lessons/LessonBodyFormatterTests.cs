using FluentAssertions;
using LinguaCoach.Infrastructure.Lessons;

namespace LinguaCoach.UnitTests.Lessons;

/// <summary>2026-08-06 — every seeded Lesson.Body was plain text with zero HTML (blank-line
/// paragraphs, "• " bullets), so paragraph breaks and bullets both collapsed to nothing in the
/// browser. LessonBodyFormatter converts that shape into the semantic HTML the renderer/sanitizer
/// already expect. Uses the real "Giving directions" Lesson body (functional_language.directions.
/// giving_directions) as the sample text — live-pulled from the dev DB, not invented.</summary>
public sealed class LessonBodyFormatterTests
{
    private const string GivingDirectionsBody =
        "In this lesson, you'll learn the fixed phrases for giving someone directions to a place — turning your location vocabulary into clear step-by-step instructions.\n\n" +
        "Giving directions:\n\n" +
        "• Turn left. / Turn right. / Go straight ahead.\n" +
        "• Turn left when you leave the station.\n" +
        "• Go straight for a bit, then turn right.\n\n" +
        "Describing the final location:\n\n" +
        "• It's on the corner of King Street and East Road.\n" +
        "• It's on the right.\n\n" +
        "By the end of this lesson, you'll be able to give someone clear, step-by-step directions to a nearby place.\n\n" +
        "<!-- lesson-media-gap:functional_language.directions.giving_directions:audio:v2 -->\n" +
        "<figure class=\"lesson-media\">\n" +
        "<audio controls src=\"/api/lesson-media/generated-media/system/c5e854012c9b41d5b5ca72d4f10e38c4.wav\"></audio>\n" +
        "<figcaption>Visitor: Excuse me, where's the nearest supermarket?\nLocal: Go straight on, then turn right at the corner. It's on your left, next to the pharmacy. You can't miss it.</figcaption>\n" +
        "</figure>";

    [Fact]
    public void Format_wraps_intro_and_closing_paragraphs_in_p_tags()
    {
        var result = LessonBodyFormatter.Format(GivingDirectionsBody);

        result.Should().Contain("<p>In this lesson, you&#39;ll learn the fixed phrases");
        result.Should().Contain("clear, step-by-step directions to a nearby place.</p>");
    }

    [Fact]
    public void Format_turns_mini_headers_into_bold_paragraphs()
    {
        var result = LessonBodyFormatter.Format(GivingDirectionsBody);

        result.Should().Contain("<p><strong>Giving directions:</strong></p>");
        result.Should().Contain("<p><strong>Describing the final location:</strong></p>");
    }

    [Fact]
    public void Format_turns_bullet_blocks_into_real_lists()
    {
        var result = LessonBodyFormatter.Format(GivingDirectionsBody);

        result.Should().Contain("<ul>");
        result.Should().Contain("<li>Turn left. / Turn right. / Go straight ahead.</li>");
        result.Should().Contain("<li>It's on the right.</li>".Replace("'", "&#39;"));
    }

    [Fact]
    public void Format_leaves_the_media_marker_and_figure_untouched_except_for_audio_framing()
    {
        var result = LessonBodyFormatter.Format(GivingDirectionsBody);

        result.Should().Contain("<!-- lesson-media-gap:functional_language.directions.giving_directions:audio:v2 -->");
        result.Should().Contain("<figure class=\"lesson-media\">");
        result.Should().Contain("<audio controls src=\"/api/lesson-media/generated-media/system/c5e854012c9b41d5b5ca72d4f10e38c4.wav\"></audio>");
    }

    [Fact]
    public void Format_adds_a_listen_framing_line_before_the_audio_figure()
    {
        var result = LessonBodyFormatter.Format(GivingDirectionsBody);

        result.Should().Contain("<p><strong>🎧 Listen:</strong>");
        var framingIndex = result.IndexOf("🎧 Listen", StringComparison.Ordinal);
        var figureIndex = result.IndexOf("<figure", StringComparison.Ordinal);
        framingIndex.Should().BeLessThan(figureIndex);
    }

    [Fact]
    public void Format_folds_the_transcript_into_a_collapsed_details_disclosure()
    {
        var result = LessonBodyFormatter.Format(GivingDirectionsBody);

        result.Should().Contain("<details><summary>Show transcript</summary>");
        result.Should().Contain("Visitor: Excuse me, where's the nearest supermarket?");
        result.Should().Contain("</details>");
        // the raw transcript text must be *inside* the details tag, not visible outside it
        result.IndexOf("<details>", StringComparison.Ordinal)
            .Should().BeLessThan(result.IndexOf("Visitor:", StringComparison.Ordinal));
    }

    [Fact]
    public void Format_is_idempotent_on_a_second_pass()
    {
        var once = LessonBodyFormatter.Format(GivingDirectionsBody);
        var twice = LessonBodyFormatter.Format(once);

        twice.Should().Be(once);
    }

    [Fact]
    public void Format_html_encodes_plain_text_but_never_double_encodes_existing_html()
    {
        var result = LessonBodyFormatter.Format(GivingDirectionsBody);

        result.Should().NotContain("&amp;lt;");
        result.Should().NotContain("&amp;#39;");
    }
}
