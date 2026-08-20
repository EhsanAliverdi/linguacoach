using FluentAssertions;
using LinguaCoach.Infrastructure.Speaking;

namespace LinguaCoach.UnitTests.Speaking;

/// <summary>Unit tests for <c>OpenAiTextToSpeechService.SplitPromptModeInput</c> — the parser that
/// separates a free-form generation brief's "Script:" section (what gets spoken) from everything
/// else ("Purpose:", "Generation instructions:", etc., which become steering `instructions`).
/// Real provider round-trips need a live API key, so only the pure parsing logic is covered here —
/// mirrors GeminiTextToSpeechServiceTests' "DetectDialogueSpeakers" unit-only coverage for the same
/// reason.</summary>
public sealed class OpenAiTextToSpeechServiceTests
{
    [Fact]
    public void SplitPromptModeInput_extracts_the_script_section_as_input()
    {
        const string prompt = """
            Purpose:
            Model the six target souvenir words clearly.

            Script:
            Postcard.

            Fridge magnet.

            Generation instructions:
            Speak slowly and clearly for an A1 learner.
            """;

        var (input, instructions) = OpenAiTextToSpeechService.SplitPromptModeInput(prompt);

        input.Should().Contain("Postcard.").And.Contain("Fridge magnet.");
        input.Should().NotContain("Purpose").And.NotContain("Generation instructions");
        instructions.Should().Contain("Purpose").And.Contain("Speak slowly and clearly for an A1 learner.");
        instructions.Should().NotContain("Postcard.");
    }

    [Fact]
    public void SplitPromptModeInput_supports_inline_content_after_the_header_colon()
    {
        const string prompt = "Script: Hello there.\nGeneration instructions: Warm and friendly tone.";

        var (input, instructions) = OpenAiTextToSpeechService.SplitPromptModeInput(prompt);

        input.Trim().Should().Be("Hello there.");
        instructions.Should().Contain("Warm and friendly tone.");
    }

    [Fact]
    public void SplitPromptModeInput_falls_back_to_the_whole_prompt_when_there_is_no_script_header()
    {
        const string prompt = "Just read this sentence aloud in a cheerful voice.";

        var (input, instructions) = OpenAiTextToSpeechService.SplitPromptModeInput(prompt);

        input.Should().Be(prompt);
        instructions.Should().BeNull();
    }

    [Fact]
    public void SplitPromptModeInput_returns_null_instructions_when_script_is_the_only_section()
    {
        const string prompt = "Script:\nOnly the words to say.";

        var (input, instructions) = OpenAiTextToSpeechService.SplitPromptModeInput(prompt);

        input.Trim().Should().Be("Only the words to say.");
        instructions.Should().BeNull();
    }
}
