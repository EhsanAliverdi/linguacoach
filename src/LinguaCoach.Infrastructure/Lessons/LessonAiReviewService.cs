using System.Text.Json;
using AngleSharp;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using LinguaCoach.Application.Ai;
using LinguaCoach.Application.FormIo;
using LinguaCoach.Application.Lessons;
using LinguaCoach.Application.Storage;
using LinguaCoach.Domain.Entities;
using LinguaCoach.Infrastructure.Ai;
using LinguaCoach.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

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

    public async Task<LessonAiReviewResult> ReviewAsync(Guid lessonId, CancellationToken ct = default)
    {
        var lesson = await _db.Lessons.FirstOrDefaultAsync(l => l.Id == lessonId, ct)
            ?? throw new LessonAiReviewException("This Lesson no longer exists.");

        var blocks = await ParseBodyAsync(lesson.Body, ct);
        var images = await LoadImageAttachmentsAsync(blocks, ct);
        var exercises = (await _db.Exercises
            .Where(e => e.LessonId == lessonId && !e.IsArchived)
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
            ["bodyText"] = BuildBodyText(blocks),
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

    // ── Body parsing (mirrors the block shapes lesson-pdf-export.service.ts's TypeScript parser
    // recognizes — the two independently need to agree on what a Lesson body actually contains) ──

    private sealed record LessonBlock(string Kind, string Text, string? Src);

    private static async Task<IReadOnlyList<LessonBlock>> ParseBodyAsync(string html, CancellationToken ct)
    {
        var context = BrowsingContext.New(Configuration.Default);
        var parser = context.GetService<IHtmlParser>()!;
        using var document = await parser.ParseDocumentAsync(html, ct);

        var blocks = new List<LessonBlock>();
        foreach (var el in document.Body?.Children ?? Enumerable.Empty<IElement>())
        {
            blocks.AddRange(ParseElement(el));
        }
        return blocks;
    }

    private static IEnumerable<LessonBlock> ParseElement(IElement el)
    {
        var tag = el.TagName.ToLowerInvariant();

        if (tag is "ul" or "ol")
        {
            foreach (var li in el.QuerySelectorAll(":scope > li"))
            {
                var text = li.TextContent.Trim();
                if (text.Length > 0) yield return new LessonBlock("text", $"• {text}", null);
            }
            yield break;
        }

        if (tag == "figure")
        {
            var audio = el.QuerySelector("audio");
            if (audio is not null)
            {
                var transcript = el.QuerySelector("details")?.TextContent
                    .Replace("Show transcript", "", StringComparison.OrdinalIgnoreCase).Trim();
                yield return new LessonBlock("audio",
                    string.IsNullOrWhiteSpace(transcript) ? "(no transcript)" : transcript, audio.GetAttribute("src"));
                yield break;
            }
            var img = el.QuerySelector("img");
            if (img is not null)
            {
                var caption = el.QuerySelector("figcaption")?.TextContent.Trim();
                yield return new LessonBlock("image", caption ?? "(no caption)", img.GetAttribute("src"));
            }
            yield break;
        }

        var plainText = el.TextContent.Trim();
        if (plainText.Length > 0) yield return new LessonBlock("text", plainText, null);
    }

    private static string BuildBodyText(IReadOnlyList<LessonBlock> blocks)
    {
        var lines = blocks
            .Where(b => b.Kind == "text")
            .Select(b => b.Text)
            .Concat(blocks.Where(b => b.Kind == "image").Select(b => $"[Image caption: {b.Text}]"))
            .Concat(blocks.Where(b => b.Kind == "audio").Select(b => $"[Audio transcript: {b.Text}]"));
        return string.Join("\n", lines);
    }

    /// <summary>Reads each embedded image's actual bytes from storage (by the same storage-key
    /// identity every embed's src is built from — see GeneratedMediaAssetService.GetByUrlAsync)
    /// for real visual inspection. A missing/unreadable file is skipped rather than failing the
    /// whole review — the text-only content is still worth reviewing.</summary>
    private async Task<List<AiImageAttachment>> LoadImageAttachmentsAsync(
        IReadOnlyList<LessonBlock> blocks, CancellationToken ct)
    {
        const string prefix = "/api/lesson-media/";
        var attachments = new List<AiImageAttachment>();

        foreach (var block in blocks.Where(b => b.Kind == "image" && !string.IsNullOrWhiteSpace(b.Src)))
        {
            var src = block.Src!;
            var index = src.IndexOf(prefix, StringComparison.Ordinal);
            if (index < 0) continue;
            var storageKey = src[(index + prefix.Length)..];

            try
            {
                await using var stream = await _storage.ReadAsync(storageKey, ct);
                using var ms = new MemoryStream();
                await stream.CopyToAsync(ms, ct);
                attachments.Add(new AiImageAttachment(ms.ToArray(), MimeTypeFor(storageKey)));
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not read image {StorageKey} for Lesson AI Review; reviewing without it.", storageKey);
            }
        }

        return attachments;
    }

    private static string MimeTypeFor(string storageKey) => storageKey.ToLowerInvariant() switch
    {
        var k when k.EndsWith(".jpg") || k.EndsWith(".jpeg") => "image/jpeg",
        var k when k.EndsWith(".webp") => "image/webp",
        _ => "image/png",
    };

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
        return cleaned;
    }
}
