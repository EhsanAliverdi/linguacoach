using System.Text;
using System.Text.RegularExpressions;

namespace LinguaCoach.Infrastructure.Speaking;

/// <summary>
/// Shared parser for a prompt-mode generation brief (see <see
/// cref="LinguaCoach.Application.Speaking.TextToSpeechOptions.PromptMode"/>) — the free-form
/// "Purpose / Script / Generation instructions" style document an admin writes in the Media
/// Library's Prompt mode. Both <see cref="OpenAiTextToSpeechService"/> and
/// <see cref="GeminiTextToSpeechService"/> need the same split: the literal words to speak
/// (<c>Script</c>) separated from delivery direction (<c>Purpose</c>/<c>Generation
/// instructions</c>/etc.), with pure admin metadata (<c>Type</c>, <c>Tags</c>) dropped entirely
/// rather than forwarded to a provider that has no use for it and, in Gemini's case, can
/// misinterpret a document full of unrelated headers as a request to compose a written response
/// instead of narrate — see <see cref="GeminiTextToSpeechService"/>'s prompt-mode branch for the
/// "Model tried to generate text" 400 this caused (2026-08-20) before this parser existed.
/// </summary>
internal static class PromptModeBriefParser
{
    /// <summary>Matches a section header line, tolerating the Markdown decoration a brief pasted
    /// from a chat/doc often carries — leading "**", "__", "#", "-", "&gt;", trailing "**"/"__"
    /// before the colon — e.g. "Script:", "**Script:**", "## Script:", "- Script:" all match.
    /// Optionally captures content trailing the colon on the same line.</summary>
    private static readonly Regex SectionHeader = new(
        @"^\s*[\*_#>\-\s]*([A-Za-z][A-Za-z ]{0,40}?)[\*_#\s]*:\s*(.*)$", RegexOptions.Compiled);

    /// <summary>Section names folded into <c>Instructions</c> — genuine delivery/style direction.
    /// Everything else that isn't "Script" (e.g. "Type", "Tags") is admin metadata and dropped.</summary>
    private static readonly HashSet<string> InstructionSectionNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "purpose", "generation instructions", "instructions", "style", "delivery", "tone", "voice",
    };

    /// <summary>Splits a brief into its literal spoken <c>Script</c> and its delivery
    /// <c>Instructions</c> (joined from any of <see cref="InstructionSectionNames"/> present; null
    /// if none). Returns <c>Script: null</c> when no "Script:" header is found at all — an
    /// unstructured, header-free prompt (a plain sentence, or free prose with no explicit
    /// sections) that callers should handle as a single block rather than force-split.</summary>
    internal static (string? Script, string? Instructions) Parse(string prompt)
    {
        var sections = new List<(string Name, StringBuilder Body)>();
        foreach (var rawLine in prompt.Replace("\r\n", "\n").Split('\n'))
        {
            var match = SectionHeader.Match(rawLine);
            if (match.Success)
            {
                var name = match.Groups[1].Value.Trim();
                var body = new StringBuilder();
                var inline = match.Groups[2].Value.Trim();
                if (inline.Length > 0) body.AppendLine(inline);
                sections.Add((name, body));
            }
            else if (sections.Count > 0)
            {
                sections[^1].Body.AppendLine(rawLine);
            }
            // Text before the first recognized header (if any) is discarded — a structured brief
            // always opens with a header in practice, and there's nowhere principled to route
            // stray preamble between "spoken" and "instructions".
        }

        var scriptSection = sections.FirstOrDefault(s =>
            string.Equals(s.Name, "script", StringComparison.OrdinalIgnoreCase));
        if (scriptSection.Body is null || string.IsNullOrWhiteSpace(scriptSection.Body.ToString()))
            return (null, null);

        var script = scriptSection.Body.ToString().Trim();
        var instructions = string.Join("\n\n", sections
            .Where(s => InstructionSectionNames.Contains(s.Name))
            .Select(s => $"{s.Name}: {s.Body.ToString().Trim()}")
            .Where(s => !string.IsNullOrWhiteSpace(s)));

        return (script, string.IsNullOrWhiteSpace(instructions) ? null : instructions);
    }
}
