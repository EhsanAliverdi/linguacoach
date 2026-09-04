using System.Text.Json;
using LinguaCoach.Application.Lessons;
using LinguaCoach.Domain.Entities;
using LinguaCoach.Domain.Enums;
using LinguaCoach.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LinguaCoach.Infrastructure.Lessons;

public sealed class AdminCreateLessonHandler : IAdminCreateLessonHandler
{
    private readonly LinguaCoachDbContext _db;

    public AdminCreateLessonHandler(LinguaCoachDbContext db) => _db = db;

    public async Task<LessonDto> HandleAsync(CreateLessonCommand command, CancellationToken ct = default)
    {
        Lesson item;
        try
        {
            item = new Lesson(
                command.Title, LessonHtmlSanitizer.Sanitize(command.Body), LessonSourceMode.Manual,
                command.CefrLevel, command.Skill, command.Subskill,
                ToJsonArray(command.ContextTags), ToJsonArray(command.FocusTags),
                ToJsonArray(LessonHtmlSanitizer.SanitizeAll(command.Examples)),
                ToJsonArray(LessonHtmlSanitizer.SanitizeAll(command.CommonMistakes)),
                command.UsageNotes is null ? null : LessonHtmlSanitizer.Sanitize(command.UsageNotes),
                command.DifficultyBand, command.EstimatedMinutes,
                generationProvider: null, generationModel: null, createdByUserId: command.CreatedByUserId,
                rememberJson: ToJsonArray(LessonHtmlSanitizer.SanitizeAll(command.Remember)));
        }
        catch (ArgumentException ex)
        {
            throw new LessonValidationException(ex.Message);
        }

        _db.Lessons.Add(item);
        await _db.SaveChangesAsync(ct);

        var links = await LessonLinkBuilder.BuildAndAddAsync(_db, item.Id, command.Links, ct);
        if (links.Count > 0)
            await _db.SaveChangesAsync(ct);

        return LessonMappers.ToDto(item, links);
    }

    private static string ToJsonArray(IReadOnlyList<string>? values) =>
        values is { Count: > 0 } ? JsonSerializer.Serialize(values) : "[]";
}

public sealed class AdminUpdateLessonHandler : IAdminUpdateLessonHandler
{
    private readonly LinguaCoachDbContext _db;

    public AdminUpdateLessonHandler(LinguaCoachDbContext db) => _db = db;

    public async Task<LessonDto> HandleAsync(UpdateLessonCommand command, CancellationToken ct = default)
    {
        var item = await _db.Lessons.FirstOrDefaultAsync(i => i.Id == command.Id, ct)
            ?? throw new LessonValidationException($"Lesson '{command.Id}' was not found.");

        try
        {
            item.UpdateDraft(
                command.Title, LessonHtmlSanitizer.Sanitize(command.Body),
                ToJsonArray(LessonHtmlSanitizer.SanitizeAll(command.Examples)),
                ToJsonArray(LessonHtmlSanitizer.SanitizeAll(command.CommonMistakes)),
                command.UsageNotes is null ? null : LessonHtmlSanitizer.Sanitize(command.UsageNotes),
                command.CefrLevel, command.Skill, command.Subskill,
                ToJsonArray(command.ContextTags), ToJsonArray(command.FocusTags),
                command.DifficultyBand, command.EstimatedMinutes,
                rememberJson: ToJsonArray(LessonHtmlSanitizer.SanitizeAll(command.Remember)));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            throw new LessonValidationException(ex.Message);
        }

        await _db.SaveChangesAsync(ct);

        var links = await _db.LessonResourceLinks.Where(l => l.LessonId == item.Id).ToListAsync(ct);
        return LessonMappers.ToDto(item, links);
    }

    private static string ToJsonArray(IReadOnlyList<string>? values) =>
        values is { Count: > 0 } ? JsonSerializer.Serialize(values) : "[]";
}

public sealed class AdminApproveLessonHandler : IAdminApproveLessonHandler
{
    private readonly LinguaCoachDbContext _db;

    public AdminApproveLessonHandler(LinguaCoachDbContext db) => _db = db;

    public async Task<LessonDto> HandleAsync(ApproveLessonCommand command, CancellationToken ct = default)
    {
        var item = await _db.Lessons.FirstOrDefaultAsync(i => i.Id == command.Id, ct)
            ?? throw new LessonValidationException($"Lesson '{command.Id}' was not found.");

        item.Approve(command.ReviewedByUserId, command.Notes);
        await _db.SaveChangesAsync(ct);

        var links = await _db.LessonResourceLinks.Where(l => l.LessonId == item.Id).ToListAsync(ct);
        return LessonMappers.ToDto(item, links);
    }
}

public sealed class AdminRejectLessonHandler : IAdminRejectLessonHandler
{
    private readonly LinguaCoachDbContext _db;

    public AdminRejectLessonHandler(LinguaCoachDbContext db) => _db = db;

    public async Task<LessonDto> HandleAsync(RejectLessonCommand command, CancellationToken ct = default)
    {
        var item = await _db.Lessons.FirstOrDefaultAsync(i => i.Id == command.Id, ct)
            ?? throw new LessonValidationException($"Lesson '{command.Id}' was not found.");

        try
        {
            item.Reject(command.Reason, command.ReviewedByUserId);
        }
        catch (ArgumentException ex)
        {
            throw new LessonValidationException(ex.Message);
        }

        await _db.SaveChangesAsync(ct);

        var links = await _db.LessonResourceLinks.Where(l => l.LessonId == item.Id).ToListAsync(ct);
        return LessonMappers.ToDto(item, links);
    }
}

public sealed class AdminSetLessonManuallyReviewedHandler : IAdminSetLessonManuallyReviewedHandler
{
    private readonly LinguaCoachDbContext _db;

    public AdminSetLessonManuallyReviewedHandler(LinguaCoachDbContext db) => _db = db;

    public async Task<LessonDto> HandleAsync(SetLessonManuallyReviewedCommand command, CancellationToken ct = default)
    {
        var item = await _db.Lessons.FirstOrDefaultAsync(i => i.Id == command.Id, ct)
            ?? throw new LessonValidationException($"Lesson '{command.Id}' was not found.");

        item.SetManuallyReviewed(command.Value);
        await _db.SaveChangesAsync(ct);

        var links = await _db.LessonResourceLinks.Where(l => l.LessonId == item.Id).ToListAsync(ct);
        return LessonMappers.ToDto(item, links);
    }
}

/// <summary>2026-09-03 — see <see cref="IAdminExportLessonQuery"/>'s doc comment. Read-only.</summary>
public sealed class AdminExportLessonQueryHandler : IAdminExportLessonQuery
{
    private readonly LinguaCoachDbContext _db;

    public AdminExportLessonQueryHandler(LinguaCoachDbContext db) => _db = db;

    public async Task<LessonExportJson> HandleAsync(ExportLessonQuery query, CancellationToken ct = default)
    {
        var item = await _db.Lessons.FirstOrDefaultAsync(l => l.Id == query.LessonId, ct)
            ?? throw new LessonValidationException($"Lesson '{query.LessonId}' was not found.");

        return ToExportJson(item);
    }

    internal static LessonExportJson ToExportJson(Lesson item) => new(
        FormatVersion: 1,
        LessonId: item.Id,
        ExportedAtUtc: DateTimeOffset.UtcNow,
        Title: item.Title,
        Body: item.Body,
        Examples: DeserializeTags(item.ExamplesJson),
        CommonMistakes: DeserializeTags(item.CommonMistakesJson),
        Remember: DeserializeTags(item.RememberJson),
        UsageNotes: item.UsageNotes,
        CefrLevel: item.CefrLevel,
        Skill: item.Skill,
        Subskill: item.Subskill,
        ContextTags: DeserializeTags(item.ContextTagsJson),
        FocusTags: DeserializeTags(item.FocusTagsJson),
        DifficultyBand: item.DifficultyBand,
        EstimatedMinutes: item.EstimatedMinutes);

    internal static IReadOnlyList<string> DeserializeTags(string json)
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

/// <summary>2026-09-03 — see <see cref="IAdminImportLessonHandler"/>'s doc comment. Deliberately
/// its own handler rather than reusing <see cref="AdminCreateLessonHandler"/>/
/// <see cref="AdminUpdateLessonHandler"/> directly: a single call must pick create vs. update
/// based on whether <see cref="ImportLessonCommand.LessonId"/> still resolves to a real row.</summary>
public sealed class AdminImportLessonHandler : IAdminImportLessonHandler
{
    private readonly LinguaCoachDbContext _db;

    public AdminImportLessonHandler(LinguaCoachDbContext db) => _db = db;

    public async Task<ImportLessonResult> HandleAsync(ImportLessonCommand command, CancellationToken ct = default)
    {
        var existing = command.LessonId is { } id ? await _db.Lessons.FirstOrDefaultAsync(l => l.Id == id, ct) : null;

        if (existing is not null)
        {
            try
            {
                existing.UpdateDraft(
                    command.Title, LessonHtmlSanitizer.Sanitize(command.Body),
                    ToJsonArray(LessonHtmlSanitizer.SanitizeAll(command.Examples)),
                    ToJsonArray(LessonHtmlSanitizer.SanitizeAll(command.CommonMistakes)),
                    command.UsageNotes is null ? null : LessonHtmlSanitizer.Sanitize(command.UsageNotes),
                    command.CefrLevel, command.Skill, command.Subskill,
                    ToJsonArray(command.ContextTags), ToJsonArray(command.FocusTags),
                    command.DifficultyBand, command.EstimatedMinutes,
                    rememberJson: ToJsonArray(LessonHtmlSanitizer.SanitizeAll(command.Remember)));
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                throw new LessonValidationException(ex.Message);
            }

            await _db.SaveChangesAsync(ct);

            var links = await _db.LessonResourceLinks.Where(l => l.LessonId == existing.Id).ToListAsync(ct);
            return new ImportLessonResult(LessonMappers.ToDto(existing, links), "Updated");
        }

        Lesson created;
        try
        {
            created = new Lesson(
                command.Title, LessonHtmlSanitizer.Sanitize(command.Body), LessonSourceMode.Imported,
                command.CefrLevel, command.Skill, command.Subskill,
                ToJsonArray(command.ContextTags), ToJsonArray(command.FocusTags),
                ToJsonArray(LessonHtmlSanitizer.SanitizeAll(command.Examples)),
                ToJsonArray(LessonHtmlSanitizer.SanitizeAll(command.CommonMistakes)),
                command.UsageNotes is null ? null : LessonHtmlSanitizer.Sanitize(command.UsageNotes),
                command.DifficultyBand, command.EstimatedMinutes,
                generationProvider: null, generationModel: null, createdByUserId: command.CreatedByUserId,
                rememberJson: ToJsonArray(LessonHtmlSanitizer.SanitizeAll(command.Remember)));
        }
        catch (ArgumentException ex)
        {
            throw new LessonValidationException(ex.Message);
        }

        _db.Lessons.Add(created);
        await _db.SaveChangesAsync(ct);

        return new ImportLessonResult(LessonMappers.ToDto(created, links: Array.Empty<LessonResourceLink>()), "Created");
    }

    private static string ToJsonArray(IReadOnlyList<string>? values) =>
        values is { Count: > 0 } ? JsonSerializer.Serialize(values) : "[]";
}

/// <summary>2026-09-03 — see <see cref="IAdminExportLessonAllQuery"/>'s doc comment. Composes
/// <see cref="AdminExportLessonQueryHandler"/>'s shape with every non-archived Exercise linked to
/// the Lesson, same Exercise fields as <see cref="LinguaCoach.Application.Exercises.ExerciseExportItemDto"/>.</summary>
public sealed class AdminExportLessonAllQueryHandler : IAdminExportLessonAllQuery
{
    private readonly LinguaCoachDbContext _db;

    public AdminExportLessonAllQueryHandler(LinguaCoachDbContext db) => _db = db;

    public async Task<LessonWithExercisesExportJson> HandleAsync(ExportLessonAllQuery query, CancellationToken ct = default)
    {
        var item = await _db.Lessons.FirstOrDefaultAsync(l => l.Id == query.LessonId, ct)
            ?? throw new LessonValidationException($"Lesson '{query.LessonId}' was not found.");

        var exercises = await _db.Exercises
            .Where(e => e.LessonId == query.LessonId && !e.IsArchived)
            .OrderBy(e => e.Title)
            .ToListAsync(ct);

        var exerciseDtos = exercises.Select(e => new LinguaCoach.Application.Exercises.ExerciseExportItemDto(
            e.Id, e.Title, e.Description, e.ActivityType, e.RendererType.ToString(),
            e.AuthoringSchemaJson ?? e.FormSchemaJson ?? "{\"display\":\"form\",\"components\":[]}",
            e.CefrLevel, e.Skill, e.Subskill,
            AdminExportLessonQueryHandler.DeserializeTags(e.ContextTagsJson),
            AdminExportLessonQueryHandler.DeserializeTags(e.FocusTagsJson),
            e.DifficultyBand, e.EstimatedMinutes)).ToList();

        return new LessonWithExercisesExportJson(1, AdminExportLessonQueryHandler.ToExportJson(item), exerciseDtos);
    }
}

/// <summary>2026-09-03 — see <see cref="IAdminImportLessonAllHandler"/>'s doc comment: imports the
/// Lesson, then (if any Exercise rows are present) batch-imports the Exercises against the
/// resulting Lesson id.</summary>
public sealed class AdminImportLessonAllHandler : IAdminImportLessonAllHandler
{
    private readonly IAdminImportLessonHandler _importLesson;
    private readonly LinguaCoach.Application.Exercises.IAdminImportExercisesBatchHandler _importExercisesBatch;

    public AdminImportLessonAllHandler(
        IAdminImportLessonHandler importLesson,
        LinguaCoach.Application.Exercises.IAdminImportExercisesBatchHandler importExercisesBatch)
    {
        _importLesson = importLesson;
        _importExercisesBatch = importExercisesBatch;
    }

    public async Task<ImportLessonAllResult> HandleAsync(ImportLessonAllCommand command, CancellationToken ct = default)
    {
        var lessonResult = await _importLesson.HandleAsync(command.Lesson, ct);

        if (command.Exercises.Count == 0)
            return new ImportLessonAllResult(lessonResult, ExercisesResult: null);

        var exercisesResult = await _importExercisesBatch.HandleAsync(
            new LinguaCoach.Application.Exercises.ImportExercisesBatchCommand(
                lessonResult.Lesson.Id, command.Exercises, command.CreatedByUserId), ct);

        return new ImportLessonAllResult(lessonResult, exercisesResult);
    }
}

/// <summary>Shared link-creation logic for <see cref="AdminCreateLessonHandler"/> and
/// <see cref="LessonGenerationService"/>: parses/validates each requested
/// <see cref="LessonResourceLinkInput"/>, looks up the referenced published row, and stages a
/// <see cref="LessonResourceLink"/> (added to the context, not yet saved) for each one that
/// resolves. Throws <see cref="LessonValidationException"/> on the first invalid type/role or
/// not-found resource — never silently drops a bad reference.</summary>
internal static class LessonLinkBuilder
{
    public static async Task<List<LessonResourceLink>> BuildAndAddAsync(
        LinguaCoachDbContext db, Guid lessonId, IReadOnlyList<LessonResourceLinkInput>? inputs, CancellationToken ct)
    {
        var links = new List<LessonResourceLink>();
        if (inputs is null) return links;

        foreach (var input in inputs)
        {
            if (!LessonResourceLookup.TryParseResourceType(input.ResourceType, out var resourceType))
                throw new LessonValidationException($"Unsupported resource type '{input.ResourceType}'.");
            if (!LessonResourceLookup.TryParseRole(input.Role, out var role))
                throw new LessonValidationException($"Unsupported resource link role '{input.Role}'.");

            var snapshot = await LessonResourceLookup.FindAsync(db, resourceType, input.ResourceId, ct)
                ?? throw new LessonValidationException(
                    $"Resource '{input.ResourceType}:{input.ResourceId}' was not found in the published Resource Bank.");

            var link = new LessonResourceLink(
                lessonId, resourceType, input.ResourceId, role, snapshot.Title, snapshot.ContentFingerprint);
            links.Add(link);
            db.LessonResourceLinks.Add(link);
        }

        return links;
    }
}
