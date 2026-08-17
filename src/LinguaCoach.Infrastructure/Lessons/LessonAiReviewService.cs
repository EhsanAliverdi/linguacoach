using System.Text.Json;
using LinguaCoach.Application.Ai;
using LinguaCoach.Application.FormIo;
using LinguaCoach.Application.Lessons;
using LinguaCoach.Application.Storage;
using LinguaCoach.Domain.Entities;
using LinguaCoach.Infrastructure.Ai;
using LinguaCoach.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using static LinguaCoach.Infrastructure.Lessons.LessonBodyParser;

namespace LinguaCoach.Infrastructure.Lessons;

/// <summary>
/// Runs an on-demand AI audit of a Lesson — see <see cref="ILessonAiReviewService"/>'s doc comment
/// for scope. Extracts the Lesson body's plain text, embedded image bytes (for real visual
/// inspection, not just presence-checking), and audio transcripts, sends them to whichever
/// provider is configured for the <c>llm.lesson-review</c> category via the same
/// <see cref="AiExecutionService"/>/<see cref="IAiContextBuilder"/> pipeline every other AI feature
/// in this app uses (fallback, usage logging, DB-driven prompt template all included for free),
/// and persists the result as the Lesson's latest review.
/// </summary>
public sealed class LessonAiReviewService : ILessonAiReviewService
{
    private const string FeatureKey = "lesson_ai_review";
    private static readonly JsonSerializerOptions CamelCaseJsonOptions =
        new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static readonly string[] KnownVerdicts = ["Pass", "NeedsWork", "Fail"];
    private static readonly string[] KnownCategories = ["Content", "Media", "Structure", "Style", "Pedagogy"];
    private static readonly string[] KnownSeverities = ["Critical", "Warning", "Suggestion"];

    private readonly LinguaCoachDbContext _db;
    private readonly IAiContextBuilder _contextBuilder;
    private readonly AiExecutionService _aiExecution;
    private readonly IFileStorageService _storage;
    private readonly ILogger<LessonAiReviewService> _logger;

    public LessonAiReviewService(
        LinguaCoachDbContext db,
        IAiContextBuilder contextBuilder,
        AiExecutionService aiExecution,
        IFileStorageService storage,
        ILogger<LessonAiReviewService> logger)
    {
        _db = db;
        _contextBuilder = contextBuilder;
        _aiExecution = aiExecution;
        _storage = storage;
        _logger = logger;
    }

    public async Task<LessonAiReviewResult> ReviewAsync(Guid lessonId, Guid? exercisesLessonId = null, CancellationToken ct = default)
    {
        var lesson = await _db.Lessons.FirstOrDefaultAsync(l => l.Id == lessonId, ct)
            ?? throw new LessonAiReviewException("This Lesson no longer exists.");

        var blocks = await LessonBodyParser.ParseBodyAsync(lesson.Body, ct);
        var images = await AiImageExtractionHelper.LoadImageAttachmentsFromLessonMediaAsync(
            _storage, ImageSrcs(blocks), _logger, ct);
        var exercises = (await _db.Exercises
            .Where(e => e.LessonId == (exercisesLessonId ?? lessonId) && !e.IsArchived)
            .Select(e => new { e.Title, e.ActivityType, e.Description, e.FormSchemaJson })
            .ToListAsync(ct))
            .Select(e => new { e.Title, e.ActivityType, e.Description, Instructions = FormIoInstructionsExtractor.Extract(e.FormSchemaJson) })
            .ToList();

        var variables = new Dictionary<string, string>
        {
            ["cefrLevel"] = lesson.CefrLevel ?? "(not set)",
            ["skill"] = lesson.Skill ?? "(not set)",
            ["subskill"] = lesson.Subskill ?? "(not set)",
            ["difficultyBand"] = lesson.DifficultyBand?.ToString() ?? "(not set)",
            ["title"] = lesson.Title,
            ["bodyText"] = LessonBodyParser.BuildBodyText(blocks),
            ["examples"] = JoinOrNone(ParseJsonArray(lesson.ExamplesJson)),
            ["commonMistakes"] = JoinOrNone(ParseJsonArray(lesson.CommonMistakesJson)),
            ["remember"] = JoinOrNone(ParseJsonArray(lesson.RememberJson)),
            ["usageNotes"] = lesson.UsageNotes ?? "(none)",
            ["images"] = images.Count > 0
                ? $"{images.Count} image(s) attached below for visual inspection."
                : "No images embedded in this Lesson.",
            ["exercises"] = exercises.Count > 0
                ? string.Join("\n", exercises.Select(e =>
                    $"- [{e.ActivityType}] {e.Title}: {Truncate(e.Description ?? e.Instructions, 300)}"))
                : "(no Exercises linked to this Lesson yet)",
        };

        var correlationId = Guid.NewGuid().ToString("N")[..16];
        AiRequest request;
        try
        {
            request = await _contextBuilder.BuildAsync(FeatureKey, variables, ct);
        }
        catch (Exception ex) when (ex is AiConfigurationUnavailableException or TokenBudgetExceededException)
        {
            throw new LessonAiReviewException($"Lesson AI Review is not available right now: {ex.Message}");
        }
        request = request with { ImageAttachments = images.Count > 0 ? images : null };

        AiExecutionResult executed;
        try
        {
            executed = await _aiExecution.ExecuteWithMetaAsync(FeatureKey, request, studentProfileId: null, correlationId, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Lesson AI Review call failed for Lesson {LessonId} CorrelationId={CorrelationId}", lessonId, correlationId);
            throw new LessonAiReviewException($"The AI review call failed: {ex.Message}");
        }

        var (verdict, findings) = ParseResponse(executed.ResponseJson);
        // camelCase explicitly — this JSON is re-parsed client-side by openLastAiReview() against
        // the same LessonAiReviewFinding shape the fresh-review HTTP response already returns
        // camelCased (ASP.NET Core's default output-formatter naming policy). Serialize() with no
        // options here would instead emit PascalCase (matching the C# record's property names
        // exactly), silently breaking every re-opened "Last review" — the verdict/timestamp still
        // showed (separate columns), but every finding's category/severity/summary/detail bound to
        // nothing and rendered blank.
        var findingsJson = JsonSerializer.Serialize(findings, CamelCaseJsonOptions);

        lesson.RecordAiReview(verdict, findingsJson, executed.ProviderName, executed.ModelName);
        await _db.SaveChangesAsync(ct);

        return new LessonAiReviewResult(lessonId, verdict, findings, executed.ProviderName, executed.ModelName, DateTimeOffset.UtcNow);
    }

    // ── Body parsing/image extraction moved to LessonBodyParser/AiImageExtractionHelper
    // (2026-08-13) so ModuleAiReviewService can reuse them for its own linked Lessons — see those
    // types' own doc comments. ──

    private static string Truncate(string text, int maxLength) =>
        text.Length <= maxLength ? text : text[..maxLength] + "…";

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

    // ── Response parsing ─────────────────────────────────────────────────────────────────────

    private static (string Verdict, List<LessonAiReviewFinding> Findings) ParseResponse(string rawResponse)
    {
        var cleaned = CleanJson(rawResponse);
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(cleaned);
        }
        catch (JsonException ex)
        {
            throw new LessonAiReviewException($"The AI review response was not valid JSON: {ex.Message}");
        }
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("verdict", out var verdictEl)
                || verdictEl.ValueKind != JsonValueKind.String)
            {
                throw new LessonAiReviewException("The AI review response did not include a 'verdict' string.");
            }

            var verdict = verdictEl.GetString()!.Trim();
            if (!KnownVerdicts.Contains(verdict, StringComparer.OrdinalIgnoreCase))
                throw new LessonAiReviewException($"The AI review returned an unrecognized verdict '{verdict}'.");

            var findings = new List<LessonAiReviewFinding>();
            if (doc.RootElement.TryGetProperty("findings", out var findingsEl) && findingsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in findingsEl.EnumerateArray())
                {
                    var category = ReadString(item, "category") ?? "Content";
                    var severity = ReadString(item, "severity") ?? "Suggestion";
                    var summary = ReadString(item, "summary");
                    if (string.IsNullOrWhiteSpace(summary)) continue; // skip a malformed entry rather than failing the whole review

                    findings.Add(new LessonAiReviewFinding(
                        KnownCategories.Contains(category, StringComparer.OrdinalIgnoreCase) ? category : "Content",
                        KnownSeverities.Contains(severity, StringComparer.OrdinalIgnoreCase) ? severity : "Suggestion",
                        summary,
                        ReadString(item, "detail")));
                }
            }

            return (verdict, findings);
        }
    }

    private static string? ReadString(JsonElement obj, string property) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(property, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString()
            : null;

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

        // Gemini occasionally writes a JS-style escaped apostrophe (\') inside a string value
        // (e.g. "don\'t") — not a valid JSON escape (JSON only allows \" \\ \/ \b \f \n \r \t
        // \uXXXX), which JsonDocument.Parse rejects outright. A backslash immediately followed by
        // an apostrophe never has any other valid meaning in JSON, so unescaping it in place is
        // safe and recovers an otherwise well-formed response instead of failing the whole review.
        cleaned = cleaned.Replace("\\'", "'");
        return cleaned;
    }
}
