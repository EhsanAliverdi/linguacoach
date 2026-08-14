using System.Text.Json;
using LinguaCoach.Application.Ai;
using LinguaCoach.Application.Modules;
using LinguaCoach.Infrastructure.Ai;
using LinguaCoach.Infrastructure.Lessons;
using LinguaCoach.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace LinguaCoach.Infrastructure.Modules;

/// <summary>
/// Proposes a targeted fix for one AI Review finding — see <see cref="IModuleAiFixService"/>'s doc
/// comment for the preview-then-apply-via-existing-update-path shape, and why the fix scope is
/// deliberately limited to Title/Description/FeedbackPlanJson. Mirrors
/// <see cref="LessonAiFixService"/>'s retry-once-on-bad-JSON pattern.
/// </summary>
public sealed class ModuleAiFixService : IModuleAiFixService
{
    public const string FeatureKey = "module_ai_fix";

    private readonly LinguaCoachDbContext _db;
    private readonly IAiContextBuilder _contextBuilder;
    private readonly AiExecutionService _aiExecution;
    private readonly ILogger<ModuleAiFixService> _logger;

    public ModuleAiFixService(
        LinguaCoachDbContext db,
        IAiContextBuilder contextBuilder,
        AiExecutionService aiExecution,
        ILogger<ModuleAiFixService> logger)
    {
        _db = db;
        _contextBuilder = contextBuilder;
        _aiExecution = aiExecution;
        _logger = logger;
    }

    public async Task<ModuleAiFixProposal> ProposeFixAsync(
        Guid moduleId, ModuleAiReviewFinding finding, CancellationToken ct = default)
    {
        var module = await _db.Modules.FirstOrDefaultAsync(m => m.Id == moduleId, ct)
            ?? throw new ModuleAiFixException("This Module no longer exists.");

        var variables = new Dictionary<string, string>
        {
            ["title"] = module.Title,
            ["description"] = module.Description ?? "(none)",
            ["feedbackPlanJson"] = module.FeedbackPlanJson ?? "(none)",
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
            throw new ModuleAiFixException($"Module AI Fix is not available right now: {ex.Message}");
        }

        var executed = await ExecuteWithRetryAsync(request, correlationId, ct);
        var parsed = TryParseOutput(executed.ResponseJson, out var parseError)
            ?? throw new ModuleAiFixException($"The AI fix response could not be parsed: {parseError}");

        return new ModuleAiFixProposal(
            moduleId,
            parsed.Explanation,
            parsed.Title,
            parsed.Description,
            parsed.FeedbackPlanJson,
            executed.ProviderName,
            executed.ModelName);
    }

    private async Task<AiExecutionResult> ExecuteWithRetryAsync(AiRequest request, string correlationId, CancellationToken ct)
    {
        try
        {
            var result = await _aiExecution.ExecuteWithMetaAsync(FeatureKey, request, studentProfileId: null, correlationId, ct);
            if (TryParseOutput(result.ResponseJson, out _) is not null) return result;

            // Retry exactly once on bad/invalid JSON, same as LessonAiFixService/AiLessonGenerationService.
            return await _aiExecution.ExecuteWithMetaAsync(FeatureKey, request, studentProfileId: null, correlationId, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Module AI Fix call failed. CorrelationId={CorrelationId}", correlationId);
            throw new ModuleAiFixException($"The AI fix call failed: {ex.Message}");
        }
    }

    private sealed record ModuleAiFixOutput(string Explanation, string Title, string? Description, string? FeedbackPlanJson);

    private static ModuleAiFixOutput? TryParseOutput(string rawResponse, out string? parseError)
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
            var explanation = GetString(root, "explanation");

            if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(explanation))
            {
                parseError = "Response is missing a non-empty 'title' or 'explanation'.";
                return null;
            }

            return new ModuleAiFixOutput(explanation.Trim(), title.Trim(), GetString(root, "description"), GetString(root, "feedbackPlanJson"));
        }
    }

    private static string? GetString(JsonElement root, string prop) =>
        root.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String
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
