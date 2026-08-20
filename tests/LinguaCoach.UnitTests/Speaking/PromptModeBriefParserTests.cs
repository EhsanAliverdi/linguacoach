using FluentAssertions;
using LinguaCoach.Infrastructure.Speaking;

namespace LinguaCoach.UnitTests.Speaking;

/// <summary>Unit tests for <c>PromptModeBriefParser</c> — the shared Script/Instructions splitter
/// both TTS providers use for prompt mode. Covers the exact Markdown-decorated brief shape
/// (2026-08-20) that previously fell through header matching entirely and caused Gemini to 400
/// with "Model tried to generate text" — see GeminiTextToSpeechService's prompt-mode doc
/// comment.</summary>
public sealed class PromptModeBriefParserTests
{
    [Fact]
    public void Parse_extracts_script_and_instructions_from_plain_headers()
    {
        const string prompt = """
            Purpose:
            Model the six target souvenir words clearly.

            Script:
            Postcard.

            Generation instructions:
            Speak slowly and clearly for an A1 learner.
            """;

        var (script, instructions) = PromptModeBriefParser.Parse(prompt);

        script.Should().Contain("Postcard.");
        script.Should().NotContain("Purpose").And.NotContain("Generation instructions");
        instructions.Should().Contain("Purpose").And.Contain("Speak slowly and clearly for an A1 learner.");
    }

    [Fact]
    public void Parse_handles_markdown_bolded_headers()
    {
        const string prompt = """
            **Type:** Audio

            **Purpose:**
            Model the six target souvenir words clearly.

            **Tags:**
            `a1`, `vocabulary`

            **Script:**

            Postcard.

            [pause 2 seconds]

            Keychain.

            **Generation instructions:**

            Preserve every specified pause.
            """;

        var (script, instructions) = PromptModeBriefParser.Parse(prompt);

        script.Should().Contain("Postcard.").And.Contain("Keychain.").And.Contain("[pause 2 seconds]");
        // Metadata sections irrelevant to narration must never reach the TTS provider.
        script.Should().NotContain("Audio").And.NotContain("a1");
        instructions.Should().Contain("Preserve every specified pause.");
        instructions.Should().NotContain("Type").And.NotContain("Tags").And.NotContain("a1");
    }

    [Fact]
    public void Parse_returns_null_script_for_an_unstructured_prompt_with_no_headers()
    {
        const string prompt = "Just read this sentence aloud in a cheerful voice.";

        var (script, instructions) = PromptModeBriefParser.Parse(prompt);

        script.Should().BeNull();
        instructions.Should().BeNull();
    }

    [Fact]
    public void Parse_drops_unknown_section_names_from_instructions()
    {
        const string prompt = """
            Script:
            Hello.

            Some Random Header:
            This should not leak into instructions.
            """;

        var (script, instructions) = PromptModeBriefParser.Parse(prompt);

        script!.Trim().Should().Be("Hello.");
        instructions.Should().BeNull();
    }
}
