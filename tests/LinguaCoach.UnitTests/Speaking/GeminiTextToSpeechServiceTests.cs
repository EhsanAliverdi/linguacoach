using FluentAssertions;
using LinguaCoach.Infrastructure.Speaking;

namespace LinguaCoach.UnitTests.Speaking;

/// <summary>
/// 2026-08-05 AEF Starter media review finding — a real two-person exchange read by one flat
/// voice sounds unnatural. <see cref="GeminiTextToSpeechService.DetectDialogueSpeakers"/> is the
/// gate that decides single-voice vs. multi-speaker synthesis; covered directly since it's a pure
/// function (no HTTP call involved).
/// </summary>
public sealed class GeminiTextToSpeechServiceTests
{
    [Fact]
    public void Detects_two_distinct_speakers_in_a_labeled_dialogue()
    {
        var speakers = GeminiTextToSpeechService.DetectDialogueSpeakers(
            "Sara: Hi, I'm Sara. Nice to meet you.\nAlex: Hello, I'm Alex. Nice to meet you too.");

        speakers.Should().Equal("Sara", "Alex");
    }

    [Fact]
    public void Returns_null_for_a_single_person_monologue()
    {
        var speakers = GeminiTextToSpeechService.DetectDialogueSpeakers(
            "My apartment is small but nice. It has one bedroom, a kitchen, and a living room.");

        speakers.Should().BeNull();
    }

    [Fact]
    public void Returns_null_when_only_one_speaker_label_repeats()
    {
        var speakers = GeminiTextToSpeechService.DetectDialogueSpeakers(
            "Teacher: Open your books, please.\nTeacher: Look at page ten.");

        speakers.Should().BeNull();
    }

    [Fact]
    public void Caps_at_two_speakers_when_a_transcript_names_more()
    {
        var speakers = GeminiTextToSpeechService.DetectDialogueSpeakers(
            "Anna: Hi.\nBen: Hello.\nChris: Hey there.");

        speakers.Should().HaveCount(2);
        speakers.Should().Equal("Anna", "Ben");
    }

    [Fact]
    public void Returns_null_for_plain_text_with_a_colon_that_is_not_dialogue()
    {
        var speakers = GeminiTextToSpeechService.DetectDialogueSpeakers(
            "Note: this is just one sentence with a colon in it.");

        speakers.Should().BeNull();
    }
}
