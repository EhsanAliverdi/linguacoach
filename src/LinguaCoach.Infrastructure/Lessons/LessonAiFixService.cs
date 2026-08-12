using System.Text.Json;
using LinguaCoach.Application.Ai;
using LinguaCoach.Application.Lessons;
using LinguaCoach.Infrastructure.Ai;
using LinguaCoach.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace LinguaCoach.Infrastructure.Lessons;

/// <summary>
/// Proposes a targeted fix for one AI Review finding — see <see cref="ILessonAiFixService"/>'s doc
/// comment for the preview-then-apply-via-existing-update-path shape. Mirrors
/// <see cref="AiLessonGenerationService"/>'s retry-once-on-bad-JSON pattern and parse helpers (a
/// synchronous admin-triggered action the admin is actively waiting on).
/// </summary>
public sealed class LessonAiFixService : ILessonAiFixService
{
    public const string FeatureKey = "lesson_ai_fix";

    private readonly LinguaCoachDbContext _db;
    private readonly IAiContextBuilder _contextBuilder;
    private readonly AiExecutionService _aiExecution;
    private readonly ILogger<LessonAiFixService> _logger;

    public LessonAiFixService(
        LinguaCoachDbContext db,
        IAiContextBuilder contextBuilder,
        AiExecutionService aiExecution,
        ILogger<LessonAiFixService> logger)
    {
        _db = db;
        _contextBuilder = contextBuilder;
        _aiExecution = aiExecution;
        _logger = logger;
    }

    public async Task<LessonAiFixProposal> ProposeFixAsync(
        Guid lessonId, LessonAiReviewFinding finding, CancellationToken ct = default)
    {
        var lesson = await _db.Lessons.FirstOrDefaultAsync(l => l.Id == lessonId, ct)
            ?? throw new LessonAiFixException("This Lesson no longer exists.");

        var (proseHtml, mediaSuffix) = SplitBodyForFix(lesson.Body);

        var variables = new Dictionary<string, string>
        {
            ["cefrLevel"] = lesson.CefrLevel ?? "(not set)",
            ["skill"] = lesson.Skill ?? "(not set)",
            ["subskill"] = lesson.Subskill ?? "(not set)",
            ["title"] = lesson.Title,
            ["bodyHtml"] = proseHtml,
            ["examples"] = JoinOrNone(ParseJsonArray(lesson.ExamplesJson)),
            ["commonMistakes"] = JoinOrNone(ParseJsonArray(lesson.CommonMistakesJson)),
            ["remember"] = JoinOrNone(ParseJsonArray(lesson.RememberJson)),
            ["usageNotes"] = lesson.UsageNotes ?? "(none)",
            ["issueCategory"] = finding.Category,
            ["issueSeverity"] = finding.Severity,
            ["issueSummary"] = finding.Summary,
            ["issueDetail"] = finding.Detail ?? "(none)",
        };

        var correlationId = Guid.NewGuid().ToString("N")[..16];
        AiRequest request;
        try
        {
            request = await _contextBuilder.BuildAsync(FeatureKey, variables, ct);
        }
        catch (Exception ex) when (ex is AiConfigurationUnavailableException or TokenBudgetExceededException)
        {
            throw new LessonAiFixException($"Lesson AI Fix is not available right now: {ex.Message}");
        }

        var executed = await ExecuteWithRetryAsync(request, correlationId, ct);
        var parsed = TryParseOutput(executed.ResponseJson, out var parseError)
            ?? throw new LessonAiFixException($"The AI fix response could not be parsed: {parseError}");

        var sanitizedBody = LessonHtmlSanitizer.Sanitize(parsed.Body) + mediaSuffix;

        return new LessonAiFixProposal(
            lessonId,
            parsed.Explanation,
            parsed.Title,
            sanitizedBody,
            LessonHtmlSanitizer.SanitizeAll(parsed.Examples),
            LessonHtmlSanitizer.SanitizeAll(parsed.CommonMistakes),
            LessonHtmlSanitizer.SanitizeAll(parsed.Remember),
            parsed.UsageNotes is null ? null : LessonHtmlSanitizer.Sanitize(parsed.UsageNotes),
            executed.ProviderName,
            executed.ModelName);
    }

    private async Task<AiExecutionResult> ExecuteWithRetryAsync(AiRequest request, string correlationId, CancellationToken ct)
    {
        try
        {
            var result = await _aiExecution.ExecuteWithMetaAsync(FeatureKey, request, studentProfileId: null, correlationId, ct);
            if (TryParseOutput(result.ResponseJson, out _) is not null) return result;

            // Retry exactly once on bad/invalid JSON, same as AiLessonGenerationService.
            return await _aiExecution.ExecuteWithMetaAsync(FeatureKey, request, studentProfileId: null, correlationId, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Lesson AI Fix call failed. CorrelationId={CorrelationId}", correlationId);
            throw new LessonAiFixException($"The AI fix call failed: {ex.Message}");
        }
    }

    /// <summary>Splits a Lesson body into the editable prose (everything before the first embedded
    /// media block) and the media block itself (kept byte-for-byte, spliced back onto the proposal
    /// unchanged). Every media embed in this app — <c>LessonMediaGapFillService</c>, the rich-text
    /// editor's image/audio insert — appends to the end of Body, so the first
    /// marker-comment/&lt;figure&gt; found is always the start of "everything media" for a real
    /// Lesson body; there is nothing to reassemble in between.</summary>
    private static (string Prose, string MediaSuffix) SplitBodyForFix(string body)
    {
        var markerIndex = body.IndexOf("<!-- lesson-media-gap", StringComparison.Ordinal);
        var figureIndex = body.IndexOf("<figure", StringComparison.Ordinal);
        var candidates = new[] { markerIndex, figureIndex }.Where(i => i >= 0).ToList();
        if (candidates.Count == 0) return (body, "");

        var splitIndex = candidates.Min();
        return (body[..splitIndex], body[splitIndex..]);
    }

    private static string JoinOrNone(IReadOnlyList<string> items) =>
        items.Count > 0 ? string.Join("; ", items) : "(none)";

    private static List<string> ParseJsonArray(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<string>>(json) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private sealed record LessonAiFixOutput(
        string Explanation, string Title, string Body,
        List<string> Examples, List<string> CommonMistakes, List<string> Remember, string? UsageNotes);

    private static LessonAiFixOutput? TryParseOutput(string rawResponse, out string? parseError)
    {
        parseError = null;
        var cleaned = CleanJson(rawResponse);

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(cleaned);
        }
        catch (JsonException ex)
        {
            parseError = $"Response is not valid JSON: {ex.Message}";
            return null;
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                parseError = "Response is not a JSON object.";
                return null;
            }

            var root = doc.RootElement;
            var title = GetString(root, "title");
            var body = GetString(root, "body");
            var explanation = GetString(root, "explanation");

            if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(body) || string.IsNullOrWhiteSpace(explanation))
            {
                parseError = "Response is missing a non-empty 'title', 'body', or 'explanation'.";
                return null;
            }

            return new LessonAiFixOutput(
                explanation.Trim(), title.Trim(), body.Trim(),
                GetStringArray(root, "examples").ToList(),
                GetStringArray(root, "commonMistakes").ToList(),
                GetStringArray(root, "remember").ToList(),
                GetString(root, "usageNotes"));
        }
    }

    private static string? GetString(JsonElement root, string prop) =>
        root.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString()
            : null;

    private static IReadOnlyList<string> GetStringArray(JsonElement root, string prop)
    {
        if (!root.TryGetProperty(prop, out var el) || el.ValueKind != JsonValueKind.Array)
            return [];

        var list = new List<string>();
        foreach (var item in el.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                list.Add(item.GetString()!.Trim());
        }
        return list;
    }

    private static string CleanJson(string raw)
    {
        var cleaned = raw.Trim();
        if (cleaned.StartsWith("```"))
        {
            var firstNewline = cleaned.IndexOf('\n');
            var lastFence = cleaned.LastIndexOf("```");
            if (firstNewline > 0 && lastFence > firstNewline)
                cleaned = cleaned[(firstNewline + 1)..lastFence].Trim();
        }
        return cleaned;
    }
}
