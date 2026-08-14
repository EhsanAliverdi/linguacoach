using System.Text.Json;
using System.Text.RegularExpressions;

namespace LinguaCoach.Application.FormIo;

/// <summary>
/// 2026-08-13 — Exercise.Instructions no longer exists as its own stored field (see that
/// entity's own doc comments): every Exercise's FormSchemaJson already carries a
/// `{"type":"content","key":"instructions","html":"..."}` component (every Compose* generator
/// authors one; Exercise's constructor guarantees it for anything created since), so a separate
/// stored copy was pure duplication — the student page rendered the exact same text twice, once
/// as its own paragraph and once inside the form itself.
///
/// This is the one place that still needs "the instructions as plain text" (search indexing, AI
/// review prompt variables, a few DTOs downstream callers haven't been weaned off yet) — extracts
/// it from FormSchemaJson instead. Not the source of truth for *display*: FormioRendererComponent
/// already renders the content component inline as part of the form, so most UI should just stop
/// reading a separate instructions value at all rather than call this.
/// </summary>
public static class FormIoInstructionsExtractor
{
    private static readonly Regex HtmlTagPattern = new("<[^>]+>", RegexOptions.Compiled);

    public static string Extract(string? formSchemaJson)
    {
        if (string.IsNullOrWhiteSpace(formSchemaJson)) return string.Empty;

        try
        {
            using var doc = JsonDocument.Parse(formSchemaJson);
            if (!doc.RootElement.TryGetProperty("components", out var components) || components.ValueKind != JsonValueKind.Array)
                return string.Empty;

            foreach (var component in components.EnumerateArray())
            {
                if (component.TryGetProperty("key", out var keyEl) && keyEl.ValueKind == JsonValueKind.String
                    && keyEl.GetString() == "instructions"
                    && component.TryGetProperty("html", out var htmlEl) && htmlEl.ValueKind == JsonValueKind.String)
                {
                    return StripHtml(htmlEl.GetString() ?? string.Empty);
                }
            }
        }
        catch (JsonException)
        {
            // Malformed schema — a separate, existing concern (ExerciseRepairService's territory).
        }

        return string.Empty;
    }

    private static string StripHtml(string html) =>
        System.Net.WebUtility.HtmlDecode(HtmlTagPattern.Replace(html, string.Empty)).Trim();
}
