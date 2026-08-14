using System.Text.Json;
using LinguaCoach.Application.Ai;
using LinguaCoach.Application.FormIo;
using LinguaCoach.Application.Modules;
using LinguaCoach.Infrastructure.Ai;
using LinguaCoach.Infrastructure.Exercises;
using LinguaCoach.Infrastructure.Lessons;
using LinguaCoach.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace LinguaCoach.Infrastructure.Modules;

/// <summary>
/// Runs an on-demand AI audit of a Module — see <see cref="IModuleAiReviewService"/>'s doc comment
/// for the cross-entity scope. Pulls every linked, non-archived Lesson's body text/images/audio
/// transcript (via <see cref="LessonBodyParser"/>) and every linked, non-archived Exercise's schema
/// text/images (via <see cref="ExerciseAiReviewService.ExtractSchemaTextAndImages"/>), sends the
/// combined bundle to whichever provider is configured for the `llm.module-review` category, and
/// persists the result as the Module's latest review.
/// </summary>
public sealed class ModuleAiReviewService : IModuleAiReviewService
{
    private const string FeatureKey = "module_ai_review";
    private static readonly JsonSerializerOptions CamelCaseJsonOptions =
        new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static readonly string[] KnownVerdicts = ["Pass", "NeedsWork", "Fail"];
    private static readonly string[] KnownCategories = ["Content", "Media", "Structure", "Style", "Pedagogy"];
    private static readonly string[] KnownSeverities = ["Critical", "Warning", "Suggestion"];

    private readonly LinguaCoachDbContext _db;
    private readonly IAiContextBuilder _contextBuilder;
    private readonly AiExecutionService _aiExecution;
    private readonly Application.Storage.IFileStorageService _storage;
    private readonly ILogger<ModuleAiReviewService> _logger;

    public ModuleAiReviewService(
        LinguaCoachDbContext db,
        IAiContextBuilder contextBuilder,
        AiExecutionService aiExecution,
        Application.Storage.IFileStorageService storage,
        ILogger<ModuleAiReviewService> logger)
    {
        _db = db;
        _contextBuilder = contextBuilder;
        _aiExecution = aiExecution;
        _storage = storage;
        _logger = logger;
    }

    public async Task<ModuleAiReviewResult> ReviewAsync(Guid moduleId, CancellationToken ct = default)
    {
        var module = await _db.Modules.FirstOrDefaultAsync(m => m.Id == moduleId, ct)
            ?? throw new ModuleAiReviewException("This Module no longer exists.");

        var lessonIds = await _db.ModuleLessonLinks.Where(l => l.ModuleId == moduleId)
            .Select(l => l.LessonId).ToListAsync(ct);
        var exerciseIds = await _db.ModuleExerciseLinks.Where(l => l.ModuleId == moduleId)
            .Select(l => l.ExerciseId).ToListAsync(ct);

        var lessons = await _db.Lessons.Where(l => lessonIds.Contains(l.Id) && !l.IsArchived)
            .Select(l => new { l.Id, l.Title, l.Body }).ToListAsync(ct);
        var exercises = await _db.Exercises.Where(e => exerciseIds.Contains(e.Id) && !e.IsArchived)
            .Select(e => new { e.Id, e.Title, e.FormSchemaJson }).ToListAsync(ct);

        var lessonSections = new List<string>();
        var imgSrcs = new List<string?>();
        foreach (var lesson in lessons)
        {
            var blocks = await LessonBodyParser.ParseBodyAsync(lesson.Body, ct);
            var bodyText = LessonBodyParser.BuildBodyText(blocks);
            imgSrcs.AddRange(LessonBodyParser.ImageSrcs(blocks));
            var transcripts = string.Join(" ", LessonBodyParser.AudioTranscripts(blocks));
            lessonSections.Add($"### Lesson: {lesson.Title}\n{bodyText}"
                + (transcripts.Length > 0 ? $"\n[Audio transcript: {transcripts}]" : ""));
        }

        var exerciseSections = new List<string>();
        var totalQuestionCount = 0;
        foreach (var exercise in exercises)
        {
            var (schemaText, exerciseImgSrcs, questionCount) = ExerciseAiReviewService.ExtractSchemaTextAndImages(exercise.FormSchemaJson);
            imgSrcs.AddRange(exerciseImgSrcs);
            totalQuestionCount += questionCount;
            // 2026-08-13 — question count per Exercise, so the reviewer can judge whether the
            // linked Exercises collectively cover the breadth of what the linked Lesson(s) teach
            // (the "Coverage" Pedagogy criterion) instead of guessing from prose alone.
            exerciseSections.Add($"### Exercise: {exercise.Title} ({questionCount} question(s))\n{schemaText}");
        }

        // Dedup by src so the same image reused across a linked Lesson and Exercise isn't fetched
        // or sent to the vision model twice.
        var images = await AiImageExtractionHelper.LoadImageAttachmentsFromLessonMediaAsync(
            _storage, imgSrcs.Distinct(), _logger, ct);

        var variables = new Dictionary<string, string>
        {
            ["title"] = module.Title,
            ["description"] = module.Description ?? "(none)",
            ["cefrLevel"] = module.CefrLevel ?? "(not set)",
            ["skill"] = module.Skill ?? "(not set)",
            ["subskill"] = module.Subskill ?? "(not set)",
            ["lessonBundle"] = lessonSections.Count > 0 ? string.Join("\n\n", lessonSections) : "(no Lessons linked)",
            ["exerciseBundle"] = exerciseSections.Count > 0 ? string.Join("\n\n", exerciseSections) : "(no Exercises linked)",
            ["totalQuestionCount"] = totalQuestionCount.ToString(),
            ["images"] = images.Count > 0
                ? $"{images.Count} image(s) attached below for visual inspection."
                : "No images embedded in this Module's linked content.",
        };

        var correlationId = Guid.NewGuid().ToString("N")[..16];
        AiRequest request;
        try
        {
            request = await _contextBuilder.BuildAsync(FeatureKey, variables, ct);
        }
        catch (Exception ex) when (ex is AiConfigurationUnavailableException or TokenBudgetExceededException)
        {
            throw new ModuleAiReviewException($"Module AI Review is not available right now: {ex.Message}");
        }
        request = request with { ImageAttachments = images.Count > 0 ? images : null };

        AiExecutionResult executed;
        try
        {
            executed = await _aiExecution.ExecuteWithMetaAsync(FeatureKey, request, studentProfileId: null, correlationId, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Module AI Review call failed for Module {ModuleId} CorrelationId={CorrelationId}", moduleId, correlationId);
            throw new ModuleAiReviewException($"The AI review call failed: {ex.Message}");
        }

        var (verdict, findings) = ParseResponse(executed.ResponseJson);
        var findingsJson = JsonSerializer.Serialize(findings, CamelCaseJsonOptions);

        module.RecordAiReview(verdict, findingsJson, executed.ProviderName, executed.ModelName);
        await _db.SaveChangesAsync(ct);

        return new ModuleAiReviewResult(moduleId, verdict, findings, executed.ProviderName, executed.ModelName, DateTimeOffset.UtcNow);
    }

    // ── Response parsing (mirrors LessonAiReviewService.ParseResponse) ──────────────────────────

    private static (string Verdict, List<ModuleAiReviewFinding> Findings) ParseResponse(string rawResponse)
    {
        var cleaned = CleanJson(rawResponse);
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(cleaned);
        }
        catch (JsonException ex)
        {
            throw new ModuleAiReviewException($"The AI review response was not valid JSON: {ex.Message}");
        }
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("verdict", out var verdictEl)
                || verdictEl.ValueKind != JsonValueKind.String)
            {
                throw new ModuleAiReviewException("The AI review response did not include a 'verdict' string.");
            }

            var verdict = verdictEl.GetString()!.Trim();
            if (!KnownVerdicts.Contains(verdict, StringComparer.OrdinalIgnoreCase))
                throw new ModuleAiReviewException($"The AI review returned an unrecognized verdict '{verdict}'.");

            var findings = new List<ModuleAiReviewFinding>();
            if (doc.RootElement.TryGetProperty("findings", out var findingsEl) && findingsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in findingsEl.EnumerateArray())
                {
                    var category = ReadString(item, "category") ?? "Content";
                    var severity = ReadString(item, "severity") ?? "Suggestion";
                    var summary = ReadString(item, "summary");
                    if (string.IsNullOrWhiteSpace(summary)) continue;

                    findings.Add(new ModuleAiReviewFinding(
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
