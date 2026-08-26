using System.Text.Json;
using LinguaCoach.Application.Exercises;
using LinguaCoach.Application.FormIo;
using LinguaCoach.Application.Modules;
using LinguaCoach.Application.Onboarding;
using LinguaCoach.Application.Placement;
using LinguaCoach.Domain.Entities;
using LinguaCoach.Domain.Enums;
using LinguaCoach.Infrastructure.Lessons;
using LinguaCoach.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LinguaCoach.Infrastructure.Exercises;

public sealed class AdminCreateExerciseHandler : IAdminCreateExerciseHandler
{
    private readonly LinguaCoachDbContext _db;

    public AdminCreateExerciseHandler(LinguaCoachDbContext db) => _db = db;

    public async Task<ExerciseDto> HandleAsync(CreateExerciseCommand command, CancellationToken ct = default)
    {
        if (!Enum.TryParse<ExerciseRendererType>(command.RendererType, ignoreCase: true, out var rendererType))
            throw new ExerciseValidationException($"Unsupported renderer type '{command.RendererType}'.");

        if (!await _db.Lessons.AnyAsync(l => l.Id == command.LessonId, ct))
            throw new ExerciseValidationException($"Lesson '{command.LessonId}' was not found.");

        Exercise item;
        try
        {
            item = new Exercise(
                command.Title, command.Instructions, command.ActivityType, rendererType, ExerciseSourceMode.Manual,
                command.Description, command.PatternKey, command.FormSchemaJson, command.AnswerKeyJson,
                command.ScoringRulesJson, command.FeedbackPlanJson, command.CefrLevel, command.Skill, command.Subskill,
                ToJsonArray(command.ContextTags), ToJsonArray(command.FocusTags),
                command.DifficultyBand, command.EstimatedMinutes, command.LessonId,
                generationProvider: null, generationModel: null, createdByUserId: command.CreatedByUserId);
        }
        catch (ArgumentException ex)
        {
            throw new ExerciseValidationException(ex.Message);
        }

        _db.Exercises.Add(item);
        await _db.SaveChangesAsync(ct);

        var links = await ExerciseLinkBuilder.BuildAndAddAsync(_db, item.Id, command.Links, ct);
        if (links.Count > 0)
            await _db.SaveChangesAsync(ct);

        return ExerciseMappers.ToDto(item, links);
    }

    private static string ToJsonArray(IReadOnlyList<string>? values) =>
        values is { Count: > 0 } ? JsonSerializer.Serialize(values) : "[]";
}

/// <summary>2026-08-25 — see <see cref="IAdminImportExerciseHandler"/>'s doc comment. Deliberately
/// its own handler rather than reusing <see cref="AdminCreateExerciseHandler"/>: Create takes a
/// raw FormSchemaJson (no Quiz-tab annotations, no Module linking), while Import always carries an
/// AuthoringSchemaJson round-tripped from a previous Exercise export and must end up Module-linked
/// exactly like a generated Exercise does.</summary>
public sealed class AdminImportExerciseHandler : IAdminImportExerciseHandler
{
    private readonly LinguaCoachDbContext _db;
    private readonly IFormIoQuizSchemaSplitter _splitter;
    private readonly IFormIoSchemaValidationService _validator;
    private readonly IModuleAutoLinkService _moduleAutoLink;

    public AdminImportExerciseHandler(
        LinguaCoachDbContext db, IFormIoQuizSchemaSplitter splitter, IFormIoSchemaValidationService validator,
        IModuleAutoLinkService moduleAutoLink)
    {
        _db = db;
        _splitter = splitter;
        _validator = validator;
        _moduleAutoLink = moduleAutoLink;
    }

    public async Task<ImportExerciseResult> HandleAsync(ImportExerciseCommand command, CancellationToken ct = default)
    {
        if (!Enum.TryParse<ExerciseRendererType>(command.RendererType, ignoreCase: true, out var rendererType))
            throw new ExerciseValidationException($"Unsupported renderer type '{command.RendererType}'.");

        if (!await _db.Lessons.AnyAsync(l => l.Id == command.LessonId, ct))
            throw new ExerciseValidationException($"Lesson '{command.LessonId}' was not found.");

        if (string.IsNullOrWhiteSpace(command.AuthoringSchemaJson))
            throw new ExerciseValidationException("This file has no Form schema — is it an Exercise export?");

        var split = _splitter.Split(command.AuthoringSchemaJson);
        var schemaResult = _validator.ValidateSchema(split.StudentSchemaJson);
        if (!schemaResult.IsValid)
            throw new ExerciseValidationException(schemaResult.Error ?? "Invalid Form.io schema.");

        var rules = FormIoQuizAnnotationCodec.ParseScoringRules(split.ScoringRulesJson);
        var answerKeyJson = ExerciseScoringDerivation.DeriveAnswerKeyJson(rules);
        var feedbackPlanJson = ExerciseScoringDerivation.DeriveFeedbackPlanJson(rules);

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);

        Exercise item;
        try
        {
            // Instructions text is embedded in the schema itself (see Exercise's own doc comment on
            // EnsureInstructionsEmbedded) — an imported schema already has that content component,
            // so this is only a non-empty placeholder to satisfy the constructor's validation.
            item = new Exercise(
                command.Title, command.Title, command.ActivityType, rendererType, ExerciseSourceMode.Imported,
                command.Description, patternKey: null, split.StudentSchemaJson, answerKeyJson,
                split.ScoringRulesJson, feedbackPlanJson, command.CefrLevel, command.Skill, command.Subskill,
                ToJsonArray(command.ContextTags), ToJsonArray(command.FocusTags),
                command.DifficultyBand, command.EstimatedMinutes, command.LessonId,
                generationProvider: null, generationModel: null, createdByUserId: command.CreatedByUserId);
            item.SetAuthoringSchema(command.AuthoringSchemaJson);
        }
        catch (ArgumentException ex)
        {
            throw new ExerciseValidationException(ex.Message);
        }

        _db.Exercises.Add(item);
        await _db.SaveChangesAsync(ct);

        var moduleId = await _moduleAutoLink.EnsureLinkedAsync(
            command.LessonId, new[] { item.Id }, command.CreatedByUserId, ct);

        await transaction.CommitAsync(ct);

        return new ImportExerciseResult(ExerciseMappers.ToDto(item, links: Array.Empty<ExerciseResourceLink>()),
            moduleId, $"/admin/modules/{moduleId}");
    }

    private static string ToJsonArray(IReadOnlyList<string>? values) =>
        values is { Count: > 0 } ? JsonSerializer.Serialize(values) : "[]";
}

/// <summary>2026-08-26 — see <see cref="IAdminExportLessonExercisesQuery"/>'s doc comment. Read-only;
/// AuthoringSchemaJson falls back to FormSchemaJson for Exercises authored before that field
/// existed, same fallback the admin edit page's own single-Exercise export uses.</summary>
public sealed class AdminExportLessonExercisesQueryHandler : IAdminExportLessonExercisesQuery
{
    private readonly LinguaCoachDbContext _db;

    public AdminExportLessonExercisesQueryHandler(LinguaCoachDbContext db) => _db = db;

    public async Task<LessonExercisesExportResult> HandleAsync(ExportLessonExercisesQuery query, CancellationToken ct = default)
    {
        var items = await _db.Exercises
            .Where(e => e.LessonId == query.LessonId && !e.IsArchived)
            .OrderBy(e => e.Title)
            .ToListAsync(ct);

        var dtos = items.Select(e => new ExerciseExportItemDto(
            e.Id, e.Title, e.Description, e.ActivityType, e.RendererType.ToString(),
            e.AuthoringSchemaJson ?? e.FormSchemaJson ?? "{\"display\":\"form\",\"components\":[]}",
            e.CefrLevel, e.Skill, e.Subskill, DeserializeTags(e.ContextTagsJson), DeserializeTags(e.FocusTagsJson),
            e.DifficultyBand, e.EstimatedMinutes)).ToList();

        return new LessonExercisesExportResult(query.LessonId, dtos);
    }

    private static IReadOnlyList<string> DeserializeTags(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<string>>(json) ?? new List<string>();
        }
        catch (JsonException)
        {
            return Array.Empty<string>();
        }
    }
}

/// <summary>2026-08-26 — see <see cref="IAdminImportExercisesBatchHandler"/>'s doc comment. Each
/// item independently takes either the create path (mirrors <see cref="AdminImportExerciseHandler"/>)
/// or the update path (mirrors <see cref="AdminUpdateExerciseHandler"/>) depending on whether its
/// ExerciseId resolves to a real row — one transaction for the whole batch, so a mid-batch failure
/// leaves nothing partially applied.</summary>
public sealed class AdminImportExercisesBatchHandler : IAdminImportExercisesBatchHandler
{
    private readonly LinguaCoachDbContext _db;
    private readonly IFormIoQuizSchemaSplitter _splitter;
    private readonly IFormIoSchemaValidationService _validator;
    private readonly IModuleAutoLinkService _moduleAutoLink;

    public AdminImportExercisesBatchHandler(
        LinguaCoachDbContext db, IFormIoQuizSchemaSplitter splitter, IFormIoSchemaValidationService validator,
        IModuleAutoLinkService moduleAutoLink)
    {
        _db = db;
        _splitter = splitter;
        _validator = validator;
        _moduleAutoLink = moduleAutoLink;
    }

    public async Task<ImportExercisesBatchResult> HandleAsync(ImportExercisesBatchCommand command, CancellationToken ct = default)
    {
        if (!await _db.Lessons.AnyAsync(l => l.Id == command.LessonId, ct))
            throw new ExerciseValidationException($"Lesson '{command.LessonId}' was not found.");

        if (command.Items.Count == 0)
            throw new ExerciseValidationException("No Exercises to import.");

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);

        var results = new List<ImportExerciseBatchItemResult>();
        var createdIds = new List<Guid>();

        foreach (var reqItem in command.Items)
        {
            if (!Enum.TryParse<ExerciseRendererType>(reqItem.RendererType, ignoreCase: true, out var rendererType))
                throw new ExerciseValidationException($"Unsupported renderer type '{reqItem.RendererType}' on '{reqItem.Title}'.");

            if (string.IsNullOrWhiteSpace(reqItem.AuthoringSchemaJson))
                throw new ExerciseValidationException($"'{reqItem.Title}' has no Form schema — is it an Exercise export?");

            var split = _splitter.Split(reqItem.AuthoringSchemaJson);
            var schemaResult = _validator.ValidateSchema(split.StudentSchemaJson);
            if (!schemaResult.IsValid)
                throw new ExerciseValidationException($"'{reqItem.Title}': {schemaResult.Error ?? "Invalid Form.io schema."}");

            var rules = FormIoQuizAnnotationCodec.ParseScoringRules(split.ScoringRulesJson);
            var answerKeyJson = ExerciseScoringDerivation.DeriveAnswerKeyJson(rules);
            var feedbackPlanJson = ExerciseScoringDerivation.DeriveFeedbackPlanJson(rules);

            var existing = reqItem.ExerciseId is { } id ? await _db.Exercises.FirstOrDefaultAsync(e => e.Id == id, ct) : null;

            if (existing is not null)
            {
                try
                {
                    existing.UpdateDraft(
                        reqItem.Title, reqItem.Description, split.StudentSchemaJson, answerKeyJson,
                        split.ScoringRulesJson, feedbackPlanJson, reqItem.CefrLevel, reqItem.Skill, reqItem.Subskill,
                        ToJsonArray(reqItem.ContextTags), ToJsonArray(reqItem.FocusTags),
                        reqItem.DifficultyBand, reqItem.EstimatedMinutes);
                    existing.SetAuthoringSchema(reqItem.AuthoringSchemaJson);
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
                {
                    throw new ExerciseValidationException($"'{reqItem.Title}': {ex.Message}");
                }

                var links = await _db.ExerciseResourceLinks.Where(l => l.ExerciseId == existing.Id).ToListAsync(ct);
                results.Add(new ImportExerciseBatchItemResult(existing.Id, existing.Title, "Updated", ExerciseMappers.ToDto(existing, links)));
            }
            else
            {
                Exercise created;
                try
                {
                    // Instructions text is embedded in the schema itself — see AdminImportExerciseHandler.
                    created = new Exercise(
                        reqItem.Title, reqItem.Title, reqItem.ActivityType, rendererType, ExerciseSourceMode.Imported,
                        reqItem.Description, patternKey: null, split.StudentSchemaJson, answerKeyJson,
                        split.ScoringRulesJson, feedbackPlanJson, reqItem.CefrLevel, reqItem.Skill, reqItem.Subskill,
                        ToJsonArray(reqItem.ContextTags), ToJsonArray(reqItem.FocusTags),
                        reqItem.DifficultyBand, reqItem.EstimatedMinutes, command.LessonId,
                        generationProvider: null, generationModel: null, createdByUserId: command.CreatedByUserId);
                    created.SetAuthoringSchema(reqItem.AuthoringSchemaJson);
                }
                catch (ArgumentException ex)
                {
                    throw new ExerciseValidationException($"'{reqItem.Title}': {ex.Message}");
                }

                _db.Exercises.Add(created);
                createdIds.Add(created.Id);
                results.Add(new ImportExerciseBatchItemResult(created.Id, created.Title, "Created",
                    ExerciseMappers.ToDto(created, links: Array.Empty<ExerciseResourceLink>())));
            }
        }

        await _db.SaveChangesAsync(ct);

        // EnsureLinkedAsync requires at least one Exercise id and throws otherwise — a batch made
        // entirely of updates (no newly created rows) has nothing new to link, so fall back to
        // whatever Module already links this Lesson (if any) instead of calling it.
        Guid? moduleId = createdIds.Count > 0
            ? await _moduleAutoLink.EnsureLinkedAsync(command.LessonId, createdIds, command.CreatedByUserId, ct)
            : await _db.ModuleLessonLinks.Where(l => l.LessonId == command.LessonId)
                .Select(l => (Guid?)l.ModuleId).FirstOrDefaultAsync(ct);

        await transaction.CommitAsync(ct);

        var moduleReviewRoute = moduleId is { } id2 ? $"/admin/modules/{id2}" : $"/admin/lesson-library/{command.LessonId}";
        return new ImportExercisesBatchResult(moduleId ?? Guid.Empty, moduleReviewRoute, results);
    }

    private static string ToJsonArray(IReadOnlyList<string>? values) =>
        values is { Count: > 0 } ? JsonSerializer.Serialize(values) : "[]";
}

public sealed class AdminUpdateExerciseHandler : IAdminUpdateExerciseHandler
{
    private readonly LinguaCoachDbContext _db;
    private readonly IFormIoQuizSchemaSplitter _splitter;
    private readonly IFormIoSchemaValidationService _validator;

    public AdminUpdateExerciseHandler(
        LinguaCoachDbContext db, IFormIoQuizSchemaSplitter splitter, IFormIoSchemaValidationService validator)
    {
        _db = db;
        _splitter = splitter;
        _validator = validator;
    }

    /// <summary>2026-08-12 — when the admin edit page sends <see cref="UpdateExerciseCommand.AuthoringSchemaJson"/>
    /// (the builder's live schema, with inline "quiz" annotations from its Quiz tab), that schema
    /// is the source of truth: it's split into the student-safe FormSchemaJson + backend-only
    /// ScoringRulesJson here, exactly like <c>AdminUpdatePlacementItemHandler</c>. The command's own
    /// FormSchemaJson/ScoringRulesJson are ignored in that case — sending both would let a stale
    /// pass-through silently win over what the admin just set in the builder.
    ///
    /// AnswerKeyJson/FeedbackPlanJson are likewise *derived* from the split ScoringRulesJson here,
    /// not taken from the command — there is no separate UI for authoring either anymore (both used
    /// to be raw-JSON textareas nobody could use safely). AnswerKeyJson stays a flat
    /// componentKey→answer map for <c>LessonContentQualityValidationService</c>'s existing
    /// listening-transcript cross-check; FeedbackPlanJson is a componentKey→{correctFeedback,
    /// incorrectFeedback} map sourced from the same per-component "quiz" annotation.</summary>
    public async Task<ExerciseDto> HandleAsync(UpdateExerciseCommand command, CancellationToken ct = default)
    {
        var item = await _db.Exercises.FirstOrDefaultAsync(a => a.Id == command.Id, ct)
            ?? throw new ExerciseValidationException($"Activity '{command.Id}' was not found.");

        string? formSchemaJson = command.FormSchemaJson;
        string? scoringRulesJson = command.ScoringRulesJson;
        string? answerKeyJson = command.AnswerKeyJson;
        string? feedbackPlanJson = command.FeedbackPlanJson;

        if (command.AuthoringSchemaJson is not null)
        {
            var split = _splitter.Split(command.AuthoringSchemaJson);
            formSchemaJson = split.StudentSchemaJson;
            scoringRulesJson = split.ScoringRulesJson;

            var schemaResult = _validator.ValidateSchema(formSchemaJson);
            if (!schemaResult.IsValid)
                throw new ExerciseValidationException(schemaResult.Error ?? "Invalid Form.io schema.");

            var rules = FormIoQuizAnnotationCodec.ParseScoringRules(scoringRulesJson);
            answerKeyJson = ExerciseScoringDerivation.DeriveAnswerKeyJson(rules);
            feedbackPlanJson = ExerciseScoringDerivation.DeriveFeedbackPlanJson(rules);
        }
        else if (!string.IsNullOrWhiteSpace(scoringRulesJson))
        {
            // 2026-08-13 — any caller providing ScoringRulesJson directly (not via the Quiz-tab
            // AuthoringSchemaJson path) must still get AnswerKeyJson/FeedbackPlanJson derived from
            // it, or those denormalized fields silently go stale relative to the real scoring data.
            // Found live: ExerciseAiFixService's "Apply this fix" flow updates ScoringRulesJson
            // directly (it has no AuthoringSchemaJson to derive from) — without this, a fix that
            // added new scored questions left AnswerKeyJson showing only the original question.
            var rules = FormIoQuizAnnotationCodec.ParseScoringRules(scoringRulesJson);
            answerKeyJson = ExerciseScoringDerivation.DeriveAnswerKeyJson(rules);
            feedbackPlanJson = ExerciseScoringDerivation.DeriveFeedbackPlanJson(rules);
        }

        try
        {
            item.UpdateDraft(
                command.Title, command.Description,
                formSchemaJson, answerKeyJson, scoringRulesJson, feedbackPlanJson,
                command.CefrLevel, command.Skill, command.Subskill,
                ToJsonArray(command.ContextTags), ToJsonArray(command.FocusTags),
                command.DifficultyBand, command.EstimatedMinutes);
            if (command.AuthoringSchemaJson is not null)
                item.SetAuthoringSchema(command.AuthoringSchemaJson);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            throw new ExerciseValidationException(ex.Message);
        }

        await _db.SaveChangesAsync(ct);

        var links = await _db.ExerciseResourceLinks.Where(l => l.ExerciseId == item.Id).ToListAsync(ct);
        return ExerciseMappers.ToDto(item, links);
    }

    private static string ToJsonArray(IReadOnlyList<string>? values) =>
        values is { Count: > 0 } ? JsonSerializer.Serialize(values) : "[]";
}

public sealed class AdminApproveExerciseHandler : IAdminApproveExerciseHandler
{
    private readonly LinguaCoachDbContext _db;

    public AdminApproveExerciseHandler(LinguaCoachDbContext db) => _db = db;

    public async Task<ExerciseDto> HandleAsync(ApproveExerciseCommand command, CancellationToken ct = default)
    {
        var item = await _db.Exercises.FirstOrDefaultAsync(a => a.Id == command.Id, ct)
            ?? throw new ExerciseValidationException($"Activity '{command.Id}' was not found.");

        item.Approve(command.ReviewedByUserId, command.Notes);
        await _db.SaveChangesAsync(ct);

        var links = await _db.ExerciseResourceLinks.Where(l => l.ExerciseId == item.Id).ToListAsync(ct);
        return ExerciseMappers.ToDto(item, links);
    }
}

public sealed class AdminRejectExerciseHandler : IAdminRejectExerciseHandler
{
    private readonly LinguaCoachDbContext _db;

    public AdminRejectExerciseHandler(LinguaCoachDbContext db) => _db = db;

    public async Task<ExerciseDto> HandleAsync(RejectExerciseCommand command, CancellationToken ct = default)
    {
        var item = await _db.Exercises.FirstOrDefaultAsync(a => a.Id == command.Id, ct)
            ?? throw new ExerciseValidationException($"Activity '{command.Id}' was not found.");

        try
        {
            item.Reject(command.Reason, command.ReviewedByUserId);
        }
        catch (ArgumentException ex)
        {
            throw new ExerciseValidationException(ex.Message);
        }

        await _db.SaveChangesAsync(ct);

        var links = await _db.ExerciseResourceLinks.Where(l => l.ExerciseId == item.Id).ToListAsync(ct);
        return ExerciseMappers.ToDto(item, links);
    }
}

public sealed class AdminSetExerciseManuallyReviewedHandler : IAdminSetExerciseManuallyReviewedHandler
{
    private readonly LinguaCoachDbContext _db;

    public AdminSetExerciseManuallyReviewedHandler(LinguaCoachDbContext db) => _db = db;

    public async Task<ExerciseDto> HandleAsync(SetExerciseManuallyReviewedCommand command, CancellationToken ct = default)
    {
        var item = await _db.Exercises.FirstOrDefaultAsync(a => a.Id == command.Id, ct)
            ?? throw new ExerciseValidationException($"Activity '{command.Id}' was not found.");

        item.SetManuallyReviewed(command.Value);
        await _db.SaveChangesAsync(ct);

        var links = await _db.ExerciseResourceLinks.Where(l => l.ExerciseId == item.Id).ToListAsync(ct);
        return ExerciseMappers.ToDto(item, links);
    }
}

/// <summary>Shared link-creation logic for <see cref="AdminCreateExerciseHandler"/> and
/// <see cref="ActivityGenerationService"/>. Mirrors <c>LessonLinkBuilder</c>'s shape exactly,
/// reusing the same <see cref="LessonResourceLookup"/> helper (generic over any published
/// resource type, not Learn-Item-specific despite its namespace) so resource validation/lookup
/// logic exists in exactly one place for both Lessons and Activities.</summary>
internal static class ExerciseLinkBuilder
{
    public static async Task<List<ExerciseResourceLink>> BuildAndAddAsync(
        LinguaCoachDbContext db, Guid exerciseId, IReadOnlyList<ExerciseResourceLinkInput>? inputs, CancellationToken ct)
    {
        var links = new List<ExerciseResourceLink>();
        if (inputs is null) return links;

        foreach (var input in inputs)
        {
            if (!LessonResourceLookup.TryParseResourceType(input.ResourceType, out var resourceType))
                throw new ExerciseValidationException($"Unsupported resource type '{input.ResourceType}'.");
            if (!LessonResourceLookup.TryParseRole(input.Role, out var role))
                throw new ExerciseValidationException($"Unsupported resource link role '{input.Role}'.");

            var snapshot = await LessonResourceLookup.FindAsync(db, resourceType, input.ResourceId, ct)
                ?? throw new ExerciseValidationException(
                    $"Resource '{input.ResourceType}:{input.ResourceId}' was not found in the published Resource Bank.");

            var link = new ExerciseResourceLink(
                exerciseId, resourceType, input.ResourceId, role, snapshot.Title, snapshot.ContentFingerprint);
            links.Add(link);
            db.ExerciseResourceLinks.Add(link);
        }

        return links;
    }
}

