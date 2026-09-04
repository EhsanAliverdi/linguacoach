using LinguaCoach.Application.FormIo;
using LinguaCoach.Application.Lessons;
using LinguaCoach.Domain.Enums;
using LinguaCoach.Persistence;
using Microsoft.EntityFrameworkCore;

namespace LinguaCoach.Infrastructure.Lessons;

public sealed class AdminLessonListQueryHandler : IAdminLessonListQuery
{
    private const int MaxPageSize = 200;
    private readonly LinguaCoachDbContext _db;

    public AdminLessonListQueryHandler(LinguaCoachDbContext db) => _db = db;

    public async Task<LessonListResult> HandleAsync(ListLessonsQuery query, CancellationToken ct = default)
    {
        var page = Math.Max(query.Page, 1);
        var pageSize = Math.Clamp(query.PageSize, 1, MaxPageSize);

        var filtered = _db.Lessons.Where(i => !i.IsArchived);

        if (!string.IsNullOrWhiteSpace(query.Status)
            && Enum.TryParse<AdminReviewStatus>(query.Status, ignoreCase: true, out var status))
            filtered = filtered.Where(i => i.ReviewStatus == status);
        if (!string.IsNullOrWhiteSpace(query.CefrLevel))
            filtered = filtered.Where(i => i.CefrLevel == query.CefrLevel.Trim().ToUpperInvariant());
        if (!string.IsNullOrWhiteSpace(query.Skill))
            filtered = filtered.Where(i => i.Skill == query.Skill.Trim());
        if (!string.IsNullOrWhiteSpace(query.Subskill))
            filtered = filtered.Where(i => i.Subskill == query.Subskill.Trim());
        if (query.DifficultyBand.HasValue)
            filtered = filtered.Where(i => i.DifficultyBand == query.DifficultyBand.Value);
        if (query.ManuallyReviewed.HasValue)
            filtered = filtered.Where(i => i.ManuallyReviewed == query.ManuallyReviewed.Value);
        if (!string.IsNullOrWhiteSpace(query.ContextTag))
        {
            var needle = TagNeedle(query.ContextTag);
            filtered = filtered.Where(i => i.ContextTagsJson.ToLower().Contains(needle));
        }
        if (!string.IsNullOrWhiteSpace(query.FocusTag))
        {
            var needle = TagNeedle(query.FocusTag);
            filtered = filtered.Where(i => i.FocusTagsJson.ToLower().Contains(needle));
        }
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var search = query.Search.Trim().ToLowerInvariant();
            filtered = filtered.Where(i => i.Title.ToLower().Contains(search) || i.Body.ToLower().Contains(search));
        }

        if (query.ResourceId.HasValue || !string.IsNullOrWhiteSpace(query.ResourceType))
        {
            var linkQuery = _db.LessonResourceLinks.AsQueryable();
            if (query.ResourceId.HasValue)
                linkQuery = linkQuery.Where(l => l.ResourceId == query.ResourceId.Value);
            if (!string.IsNullOrWhiteSpace(query.ResourceType)
                && Enum.TryParse<PublishedResourceType>(query.ResourceType, ignoreCase: true, out var resourceType))
                linkQuery = linkQuery.Where(l => l.ResourceType == resourceType);

            var matchingLessonIds = linkQuery.Select(l => l.LessonId).Distinct();
            filtered = filtered.Where(i => matchingLessonIds.Contains(i.Id));
        }

        var totalCount = await filtered.CountAsync(ct);

        var items = await filtered
            .OrderByDescending(i => i.CreatedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        var itemIds = items.Select(i => i.Id).ToList();
        var links = await _db.LessonResourceLinks
            .Where(l => itemIds.Contains(l.LessonId))
            .ToListAsync(ct);
        var linksByItem = links.ToLookup(l => l.LessonId);

        return new LessonListResult(
            items.Select(i => LessonMappers.ToDto(i, linksByItem[i.Id].ToList())).ToList(),
            totalCount);
    }

    private static string TagNeedle(string tag) => $"\"{tag.Trim().ToLowerInvariant()}\"";
}

// ── 2026-09-04 — Lessons list page KPI strip — see IAdminLessonKpiSummaryQuery's doc comment. ────
public sealed class AdminLessonKpiSummaryQueryHandler : IAdminLessonKpiSummaryQuery
{
    private readonly LinguaCoachDbContext _db;

    public AdminLessonKpiSummaryQueryHandler(LinguaCoachDbContext db) => _db = db;

    public async Task<LessonKpiSummaryDto> HandleAsync(CancellationToken ct = default)
    {
        var nonArchived = _db.Lessons.Where(i => !i.IsArchived);

        var total = await nonArchived.CountAsync(ct);
        var approved = await nonArchived.CountAsync(i => i.ReviewStatus == AdminReviewStatus.Approved, ct);
        var pendingReview = await nonArchived.CountAsync(i => i.ReviewStatus == AdminReviewStatus.PendingReview, ct);
        var rejected = await nonArchived.CountAsync(i => i.ReviewStatus == AdminReviewStatus.Rejected, ct);
        var manuallyReviewed = await nonArchived.CountAsync(i => i.ManuallyReviewed, ct);

        var bySourceMode = await nonArchived
            .GroupBy(i => i.SourceMode)
            .Select(g => new LessonSourceModeCountDto(g.Key.ToString(), g.Count()))
            .ToListAsync(ct);

        return new LessonKpiSummaryDto(total, approved, pendingReview, rejected, manuallyReviewed, bySourceMode);
    }
}

public sealed class AdminLessonGetQueryHandler : IAdminLessonGetQuery
{
    private readonly LinguaCoachDbContext _db;

    public AdminLessonGetQueryHandler(LinguaCoachDbContext db) => _db = db;

    public async Task<LessonDto?> HandleAsync(GetLessonQuery query, CancellationToken ct = default)
    {
        var item = await _db.Lessons.FirstOrDefaultAsync(i => i.Id == query.Id, ct);
        if (item is null) return null;

        var links = await _db.LessonResourceLinks.Where(l => l.LessonId == item.Id).ToListAsync(ct);
        return LessonMappers.ToDto(item, links);
    }
}

public sealed class LessonLinkedExercisesQueryHandler : ILessonLinkedExercisesQuery
{
    private readonly LinguaCoachDbContext _db;

    public LessonLinkedExercisesQueryHandler(LinguaCoachDbContext db) => _db = db;

    public async Task<IReadOnlyList<LessonLinkedExerciseDto>> HandleAsync(Guid lessonId, CancellationToken ct = default)
    {
        // 2026-08-27 — archived (soft-deleted) Exercises are hidden here by default, matching the
        // main Exercise/Lesson list pages (both already `!IsArchived`-filtered) — this table used
        // to be the one place an archived Exercise still showed up (with just an "Archived" badge).
        // Also fixes the Lesson PDF export (LessonPdfExportService), which renders this same list.
        var rows = await _db.Exercises
            .Where(e => e.LessonId == lessonId && !e.IsArchived)
            .OrderByDescending(e => e.CreatedAt)
            .Select(e => new { e.Id, e.Title, e.ActivityType, e.ReviewStatus, e.IsArchived, e.Description, e.FormSchemaJson, e.ManuallyReviewed })
            .ToListAsync(ct);

        // Instructions is no longer its own column (see Exercise.cs) — derived here from
        // FormSchemaJson's own "instructions" content component, since the PDF export
        // (LessonPdfExportService) still prints it as its own line alongside the exercise summary.
        return rows.Select(e => new LessonLinkedExerciseDto(
            e.Id, e.Title, e.ActivityType, e.ReviewStatus.ToString(), e.IsArchived,
            e.Description, FormIoInstructionsExtractor.Extract(e.FormSchemaJson), e.FormSchemaJson,
            e.ManuallyReviewed))
            .ToList();
    }
}
