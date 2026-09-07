using System.Security.Claims;
using LinguaCoach.Application.Exercises;
using LinguaCoach.Application.Lessons;
using LinguaCoach.Application.Media;
using LinguaCoach.Application.Modules;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace LinguaCoach.Api.Controllers;

/// <summary>
/// Phase H3 — Lesson foundation. Reviewable teaching/explanation blocks generated from (or
/// manually authored about) selected published Resource Bank rows — the "Learn" half of a future
/// Module. Every create/generate action stages a pending-review row; only <see cref="Approve"/>/
/// <see cref="Reject"/> change that. Never creates an Activity/Module row, never assigns anything
/// to a student.
/// </summary>
[ApiController]
[Route("api/admin/lessons")]
[Authorize(Roles = "Admin")]
public sealed class AdminLessonController : ControllerBase
{
    private readonly IAdminLessonListQuery _listQuery;
    private readonly IAdminLessonKpiSummaryQuery _kpiSummaryQuery;
    private readonly IAdminLessonGetQuery _getQuery;
    private readonly IAdminCreateLessonHandler _createHandler;
    private readonly IAdminUpdateLessonHandler _updateHandler;
    private readonly IAdminApproveLessonHandler _approveHandler;
    private readonly IAdminRejectLessonHandler _rejectHandler;
    private readonly IGenerateLessonFromResourcesHandler _generateHandler;
    private readonly IGenerateLessonFromResourcesWithAiHandler _generateWithAiHandler;
    private readonly ILessonArchiveHandler _archiveHandler;
    private readonly ILessonRepairService _repairService;
    private readonly ILessonMediaService _mediaService;
    private readonly IGeneratedMediaAssetService _generatedMediaAssetService;
    private readonly ILessonContentQualityValidator _contentQualityValidator;
    private readonly ILessonAiReviewService _aiReviewService;
    private readonly ILessonAiFixService _aiFixService;
    private readonly ILessonLinkedExercisesQuery _linkedExercisesQuery;
    private readonly ILessonPronunciationSoundService _pronunciationSoundService;
    private readonly IAdminSetLessonManuallyReviewedHandler _setManuallyReviewedHandler;
    private readonly IAdminExportLessonQuery _exportLessonQuery;
    private readonly IAdminImportLessonHandler _importLessonHandler;
    private readonly IAdminExportLessonAllQuery _exportLessonAllQuery;
    private readonly IAdminImportLessonAllHandler _importLessonAllHandler;
    private readonly ILogger<AdminLessonController> _logger;

    public AdminLessonController(
        IAdminLessonListQuery listQuery,
        IAdminLessonKpiSummaryQuery kpiSummaryQuery,
        IAdminLessonGetQuery getQuery,
        IAdminCreateLessonHandler createHandler,
        IAdminUpdateLessonHandler updateHandler,
        IAdminApproveLessonHandler approveHandler,
        IAdminRejectLessonHandler rejectHandler,
        IGenerateLessonFromResourcesHandler generateHandler,
        IGenerateLessonFromResourcesWithAiHandler generateWithAiHandler,
        ILessonArchiveHandler archiveHandler,
        ILessonRepairService repairService,
        ILessonMediaService mediaService,
        IGeneratedMediaAssetService generatedMediaAssetService,
        ILessonContentQualityValidator contentQualityValidator,
        ILessonAiReviewService aiReviewService,
        ILessonAiFixService aiFixService,
        ILessonLinkedExercisesQuery linkedExercisesQuery,
        ILessonPronunciationSoundService pronunciationSoundService,
        IAdminSetLessonManuallyReviewedHandler setManuallyReviewedHandler,
        IAdminExportLessonQuery exportLessonQuery,
        IAdminImportLessonHandler importLessonHandler,
        IAdminExportLessonAllQuery exportLessonAllQuery,
        IAdminImportLessonAllHandler importLessonAllHandler,
        ILogger<AdminLessonController> logger)
    {
        _listQuery = listQuery;
        _kpiSummaryQuery = kpiSummaryQuery;
        _getQuery = getQuery;
        _createHandler = createHandler;
        _updateHandler = updateHandler;
        _approveHandler = approveHandler;
        _rejectHandler = rejectHandler;
        _generateHandler = generateHandler;
        _generateWithAiHandler = generateWithAiHandler;
        _archiveHandler = archiveHandler;
        _repairService = repairService;
        _mediaService = mediaService;
        _generatedMediaAssetService = generatedMediaAssetService;
        _contentQualityValidator = contentQualityValidator;
        _aiReviewService = aiReviewService;
        _aiFixService = aiFixService;
        _linkedExercisesQuery = linkedExercisesQuery;
        _pronunciationSoundService = pronunciationSoundService;
        _setManuallyReviewedHandler = setManuallyReviewedHandler;
        _exportLessonQuery = exportLessonQuery;
        _importLessonHandler = importLessonHandler;
        _exportLessonAllQuery = exportLessonAllQuery;
        _importLessonAllHandler = importLessonAllHandler;
        _logger = logger;
    }

    // GET api/admin/lessons?page=&pageSize=&status=&cefrLevel=&skill=&subskill=&contextTag=&
    //   focusTag=&difficultyBand=&search=&resourceType=&resourceId=
    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, [FromQuery] string? status = null,
        [FromQuery] string? cefrLevel = null, [FromQuery] string? skill = null, [FromQuery] string? subskill = null,
        [FromQuery] string? contextTag = null, [FromQuery] string? focusTag = null,
        [FromQuery] int? difficultyBand = null, [FromQuery] string? search = null,
        [FromQuery] string? resourceType = null, [FromQuery] Guid? resourceId = null,
        [FromQuery] bool? manuallyReviewed = null,
        CancellationToken ct = default)
    {
        var result = await _listQuery.HandleAsync(new ListLessonsQuery(
            page, pageSize, status, cefrLevel, skill, subskill, contextTag, focusTag,
            difficultyBand, search, resourceType, resourceId, manuallyReviewed), ct);
        return Ok(result);
    }

    // GET api/admin/lessons/kpi-summary — 2026-09-04: the Lessons list page's KPI strip. Counts
    // every non-archived Lesson regardless of the list's own current page/filters.
    [HttpGet("kpi-summary")]
    public async Task<IActionResult> KpiSummary(CancellationToken ct)
    {
        var result = await _kpiSummaryQuery.HandleAsync(ct);
        return Ok(result);
    }

    // GET api/admin/lessons/{id}
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var result = await _getQuery.HandleAsync(new GetLessonQuery(id), ct);
        return result is null ? NotFound() : Ok(result);
    }

    // POST api/admin/lessons
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateLessonRequestBody body, CancellationToken ct)
    {
        try
        {
            var result = await _createHandler.HandleAsync(new CreateLessonCommand(
                body.Title, body.Body, body.CefrLevel, body.Skill, body.Subskill,
                body.ContextTags, body.FocusTags, body.Examples, body.CommonMistakes,
                body.UsageNotes, body.DifficultyBand, body.EstimatedMinutes, body.Links, GetCurrentUserId()), ct);
            return Ok(result);
        }
        catch (LessonValidationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    // POST api/admin/lessons/generate-from-resources
    [HttpPost("generate-from-resources")]
    public async Task<IActionResult> GenerateFromResources(
        [FromBody] GenerateLessonFromResourcesRequestBody body, CancellationToken ct)
    {
        try
        {
            var result = await _generateHandler.HandleAsync(new GenerateLessonFromResourcesRequest(
                body.Resources, body.Title, body.DefaultCefrLevel, body.DefaultSkill, body.DefaultSubskill,
                body.DefaultContextTags, body.DefaultFocusTags, body.DefaultDifficultyBand, body.Notes,
                GetCurrentUserId()), ct);
            return Ok(result);
        }
        catch (LessonValidationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    // POST api/admin/lessons/generate-from-resources/ai
    // Phase J2a — AI-assisted alternative to the deterministic action above. A separate action:
    // the deterministic action is untouched and always available, regardless of AI availability.
    [HttpPost("generate-from-resources/ai")]
    public async Task<IActionResult> GenerateFromResourcesWithAi(
        [FromBody] GenerateLessonFromResourcesRequestBody body, CancellationToken ct)
    {
        try
        {
            var result = await _generateWithAiHandler.HandleAsync(new GenerateLessonFromResourcesRequest(
                body.Resources, body.Title, body.DefaultCefrLevel, body.DefaultSkill, body.DefaultSubskill,
                body.DefaultContextTags, body.DefaultFocusTags, body.DefaultDifficultyBand, body.Notes,
                GetCurrentUserId()), ct);
            return Ok(result);
        }
        catch (LessonValidationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    // PUT api/admin/lessons/{id}
    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateLessonRequestBody body, CancellationToken ct)
    {
        try
        {
            var result = await _updateHandler.HandleAsync(new UpdateLessonCommand(
                id, body.Title, body.Body, body.Examples, body.CommonMistakes, body.UsageNotes,
                body.CefrLevel, body.Skill, body.Subskill, body.ContextTags, body.FocusTags,
                body.DifficultyBand, body.EstimatedMinutes), ct);
            return Ok(result);
        }
        catch (LessonValidationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    // GET api/admin/lessons/{id}/export  — 2026-09-03 "Export Lesson as JSON": every editable
    // field of this Lesson in a round-trippable shape (see IAdminExportLessonQuery's doc comment).
    [HttpGet("{id:guid}/export")]
    public async Task<IActionResult> ExportLesson(Guid id, CancellationToken ct)
    {
        try
        {
            var result = await _exportLessonQuery.HandleAsync(new ExportLessonQuery(id), ct);
            return Ok(result);
        }
        catch (LessonValidationException ex)
        {
            return NotFound(new { error = ex.Message });
        }
    }

    // POST api/admin/lessons/import  — 2026-09-03 "Import Lesson from JSON": a LessonId that still
    // resolves to a real Lesson is updated in place; anything else creates a new one. The frontend
    // shows an admin-confirmed before/after preview before calling this.
    [HttpPost("import")]
    public async Task<IActionResult> ImportLesson([FromBody] ImportLessonRequestBody body, CancellationToken ct)
    {
        try
        {
            var result = await _importLessonHandler.HandleAsync(new ImportLessonCommand(
                body.LessonId, body.Title, body.Body, body.Examples, body.CommonMistakes, body.Remember,
                body.UsageNotes, body.CefrLevel, body.Skill, body.Subskill, body.ContextTags, body.FocusTags,
                body.DifficultyBand, body.EstimatedMinutes, GetCurrentUserId()), ct);
            return Ok(result);
        }
        catch (LessonValidationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    // GET api/admin/lessons/{id}/export-all  — 2026-09-03 "Export All": this Lesson plus every
    // non-archived Exercise linked to it, in one file.
    [HttpGet("{id:guid}/export-all")]
    public async Task<IActionResult> ExportLessonAll(Guid id, CancellationToken ct)
    {
        try
        {
            var result = await _exportLessonAllQuery.HandleAsync(new ExportLessonAllQuery(id), ct);
            return Ok(result);
        }
        catch (LessonValidationException ex)
        {
            return NotFound(new { error = ex.Message });
        }
    }

    // POST api/admin/lessons/import-all  — 2026-09-03 "Import All": imports the Lesson (create-or-
    // update, same as .../import), then batch-imports the Exercises against the resulting Lesson id
    // (same as POST api/admin/exercises/import-batch). The frontend shows an admin-confirmed
    // before/after preview — covering both the Lesson fields and each Exercise row — before this
    // is ever called.
    [HttpPost("import-all")]
    public async Task<IActionResult> ImportLessonAll([FromBody] ImportLessonAllRequestBody body, CancellationToken ct)
    {
        try
        {
            var userId = GetCurrentUserId();
            var result = await _importLessonAllHandler.HandleAsync(new ImportLessonAllCommand(
                new ImportLessonCommand(
                    body.Lesson.LessonId, body.Lesson.Title, body.Lesson.Body, body.Lesson.Examples,
                    body.Lesson.CommonMistakes, body.Lesson.Remember, body.Lesson.UsageNotes,
                    body.Lesson.CefrLevel, body.Lesson.Skill, body.Lesson.Subskill, body.Lesson.ContextTags,
                    body.Lesson.FocusTags, body.Lesson.DifficultyBand, body.Lesson.EstimatedMinutes, userId),
                body.Exercises.Select(i => new ImportExerciseBatchItemCommand(
                    i.ExerciseId, i.Title, i.ActivityType, i.RendererType, i.Description, i.AuthoringSchemaJson,
                    i.CefrLevel, i.Skill, i.Subskill, i.ContextTags, i.FocusTags, i.DifficultyBand, i.EstimatedMinutes)).ToList(),
                userId), ct);
            return Ok(result);
        }
        catch (LessonValidationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
        catch (ExerciseValidationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
        catch (ModuleValidationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    // POST api/admin/lessons/media  (multipart/form-data: file, description, tags?, content?)
    // Uploads an image/audio/video file for embedding in a Lesson's rich-text fields (Body,
    // UsageNotes, Examples, CommonMistakes). Returns a stable serving URL — never the raw
    // storage-provider URL, since that gets embedded permanently in saved HTML.
    // 2026-08-19: also registers the upload as a GeneratedMediaAsset (Provider "Manual Upload") so
    // it shows up in the admin Media Library and is resolvable by GetByUrlAsync — before this,
    // only AI-generated media got a Media Library row, and a manually-uploaded image/audio embed
    // had no editor entry at all ("This image was not generated through the Media Library").
    // 2026-09-04: `description` is required (renamed from `sourceText` — an upload has no AI
    // prompt, only a description of what it is/depicts); `content` is the separate, optional
    // verbatim transcript/exact-contents field.
    [HttpPost("media")]
    [RequestSizeLimit(150 * 1024 * 1024)] // matches LessonMediaService's video ceiling
    public async Task<IActionResult> UploadMedia(
        IFormFile file, [FromForm] string description, [FromForm] string? tags, [FromForm] string? content,
        CancellationToken ct)
    {
        if (file is null || file.Length == 0)
            return BadRequest(new { error = "A file is required." });
        if (string.IsNullOrWhiteSpace(description))
            return BadRequest(new { error = "A description is required." });

        var mimeType = file.ContentType?.Split(';')[0].Trim() ?? string.Empty;
        if (!_mediaService.IsAllowedMimeType(mimeType))
            return BadRequest(new { error = $"Media type '{mimeType}' is not supported." });

        var maxBytes = _mediaService.GetMaxBytes(mimeType);
        if (file.Length > maxBytes)
            return BadRequest(new { error = $"File is too large. Maximum size is {maxBytes / (1024 * 1024)} MB." });

        await using var stream = file.OpenReadStream();
        var currentUserId = GetCurrentUserId();
        var result = await _mediaService.UploadAsync(stream, mimeType, currentUserId, ct);

        var mediaType = mimeType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) ? "Audio"
            : mimeType.StartsWith("video/", StringComparison.OrdinalIgnoreCase) ? "Video"
            : "Image";
        var tagList = string.IsNullOrWhiteSpace(tags)
            ? null
            : tags.Split(',').Select(t => t.Trim()).Where(t => t.Length > 0).ToList();

        try
        {
            await _generatedMediaAssetService.RegisterUploadedAssetAsync(
                new RegisterUploadedAssetRequest(mediaType, description, result.StorageKey, mimeType, tagList, content),
                currentUserId, ct);
        }
        catch (GeneratedMediaGenerationException ex)
        {
            // The file is already safely in storage and usable — a Media Library registration
            // failure (should only happen on a malformed mediaType, which can't occur here) must
            // never make the upload itself fail and strand the admin mid-insert.
            _logger.LogWarning(ex, "Failed to register uploaded Lesson media as a Media Library asset");
        }

        return Ok(result);
    }

    // POST api/admin/lessons/{id}/approve  { notes? }
    [HttpPost("{id:guid}/approve")]
    public async Task<IActionResult> Approve(Guid id, [FromBody] ApproveLessonRequestBody body, CancellationToken ct)
    {
        try
        {
            var result = await _approveHandler.HandleAsync(new ApproveLessonCommand(id, GetCurrentUserId(), body.Notes), ct);
            return Ok(result);
        }
        catch (LessonValidationException ex)
        {
            return NotFound(new { error = ex.Message });
        }
    }

    // POST api/admin/lessons/{id}/reject  { reason }
    [HttpPost("{id:guid}/reject")]
    public async Task<IActionResult> Reject(Guid id, [FromBody] RejectLessonRequestBody body, CancellationToken ct)
    {
        try
        {
            var result = await _rejectHandler.HandleAsync(new RejectLessonCommand(id, body.Reason, GetCurrentUserId()), ct);
            return Ok(result);
        }
        catch (LessonValidationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    // PATCH api/admin/lessons/{id}/manually-reviewed  { value }
    [HttpPatch("{id:guid}/manually-reviewed")]
    public async Task<IActionResult> SetManuallyReviewed(Guid id, [FromBody] SetManuallyReviewedRequestBody body, CancellationToken ct)
    {
        try
        {
            var result = await _setManuallyReviewedHandler.HandleAsync(new SetLessonManuallyReviewedCommand(id, body.Value), ct);
            return Ok(result);
        }
        catch (LessonValidationException ex)
        {
            return NotFound(new { error = ex.Message });
        }
    }

    // GET api/admin/lessons/{id}/diagnostics
    // Phase K8 — issues found on this Lesson (e.g. missing Body/Examples).
    [HttpGet("{id:guid}/diagnostics")]
    public async Task<IActionResult> Diagnose(Guid id, CancellationToken ct)
    {
        try
        {
            var result = await _repairService.DiagnoseAsync(id, ct);
            return Ok(result);
        }
        catch (LessonValidationException ex)
        {
            return NotFound(new { error = ex.Message });
        }
    }

    // POST api/admin/lessons/{id}/repair
    // Phase K8 — AI-fills the missing core field(s) found by Diagnose above.
    [HttpPost("{id:guid}/repair")]
    public async Task<IActionResult> Repair(Guid id, CancellationToken ct)
    {
        try
        {
            var result = await _repairService.RepairAsync(id, ct);
            return Ok(result);
        }
        catch (LessonValidationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    // POST api/admin/lessons/{id}/ai-review
    // 2026-08-10 — on-demand, AI-judged audit of content/media/structure/style/pedagogy. Persists
    // as the Lesson's latest review (see Lesson.RecordAiReview) — GET the Lesson itself to see it
    // again without re-running.
    [HttpPost("{id:guid}/ai-review")]
    public async Task<IActionResult> AiReview(Guid id, CancellationToken ct)
    {
        try
        {
            var result = await _aiReviewService.ReviewAsync(id, ct: ct);
            return Ok(new
            {
                lessonId = result.LessonId,
                verdict = result.Verdict,
                findings = result.Findings.Select(f => new { f.Category, f.Severity, f.Summary, f.Detail }),
                provider = result.Provider,
                model = result.Model,
                reviewedAtUtc = result.ReviewedAtUtc,
            });
        }
        catch (LessonAiReviewException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    // GET api/admin/lessons/{id}/linked-exercises
    // 2026-08-10 — Exercises generated from (mandatorily linked to via Exercise.LessonId) this
    // Lesson, so an admin can see what practice already exists for it.
    [HttpGet("{id:guid}/linked-exercises")]
    public async Task<IActionResult> LinkedExercises(Guid id, CancellationToken ct)
        => Ok(await _linkedExercisesQuery.HandleAsync(id, ct));

    // POST api/admin/lessons/{id}/pronunciation-sounds/propose
    // 2026-08-17 — Phase 3 of video support: AI-extracts the distinct sounds this Lesson teaches.
    // Preview-only — nothing is saved until the admin calls the save endpoint below.
    [HttpPost("{id:guid}/pronunciation-sounds/propose")]
    public async Task<IActionResult> ProposeTargetSounds(Guid id, CancellationToken ct)
    {
        try
        {
            var sounds = await _pronunciationSoundService.ProposeTargetSoundsAsync(id, ct);
            return Ok(sounds.Select(s => new { s.Ipa, s.ExampleWord }));
        }
        catch (LessonPronunciationSoundException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    // GET api/admin/lessons/{id}/pronunciation-sounds
    [HttpGet("{id:guid}/pronunciation-sounds")]
    public async Task<IActionResult> ListTargetSounds(Guid id, CancellationToken ct)
        => Ok(await _pronunciationSoundService.ListForLessonAsync(id, ct));

    // PUT api/admin/lessons/{id}/pronunciation-sounds  { sounds: [{ipa, exampleWord}, ...] }
    // 2026-08-17 — persists an admin-reviewed sound list: sets Lesson.TargetSoundsJson and
    // reconciles the LessonPronunciationVideo work-queue rows Phase 4's batch job drains.
    [HttpPut("{id:guid}/pronunciation-sounds")]
    public async Task<IActionResult> SaveTargetSounds(Guid id, [FromBody] SaveTargetSoundsRequestBody body, CancellationToken ct)
    {
        try
        {
            var sounds = (body.Sounds ?? []).Select(s => new TargetSoundDto(s.Ipa, s.ExampleWord)).ToList();
            var result = await _pronunciationSoundService.SaveTargetSoundsAsync(id, sounds, ct);
            return Ok(result);
        }
        catch (LessonPronunciationSoundException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    // POST api/admin/lessons/pronunciation-sounds/{videoId}/retry
    // 2026-08-17 — Phase 4: requeues a Failed (or Generated, for a manual re-generate) pronunciation
    // video row so the batch job picks it up again next tick.
    [HttpPost("pronunciation-sounds/{videoId:guid}/retry")]
    public async Task<IActionResult> RetryPronunciationVideo(Guid videoId, CancellationToken ct)
    {
        try
        {
            return Ok(await _pronunciationSoundService.RetryAsync(videoId, ct));
        }
        catch (LessonPronunciationSoundException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    // POST api/admin/lessons/pronunciation-sounds/{videoId}/video  (multipart/form-data, field "file")
    // 2026-08-19 — manual video upload/replace for a pronunciation sound line: bypasses AI
    // generation entirely and works on any row regardless of status (Pending/Failed included, not
    // just Generated) — the admin's own recording/clip stands in for (or replaces) Phase 4's
    // batch-generated one.
    [HttpPost("pronunciation-sounds/{videoId:guid}/video")]
    [RequestSizeLimit(150 * 1024 * 1024)] // matches LessonMediaService's video ceiling
    public async Task<IActionResult> UploadPronunciationVideo(Guid videoId, IFormFile file, CancellationToken ct)
    {
        if (file is null || file.Length == 0)
            return BadRequest(new { error = "A video file is required." });

        var contentType = file.ContentType?.Split(';')[0].Trim() ?? string.Empty;
        if (!string.Equals(contentType, "video/mp4", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(contentType, "video/webm", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new { error = "Only MP4 or WebM video files are supported." });

        try
        {
            await using var stream = file.OpenReadStream();
            return Ok(await _pronunciationSoundService.UploadVideoAsync(videoId, stream, contentType, ct));
        }
        catch (LessonPronunciationSoundException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    // DELETE api/admin/lessons/pronunciation-sounds/{videoId}/video
    // 2026-08-19 — explicit "Delete video" action: clears this row's attached video (and deletes
    // the underlying Media Library asset/file) but keeps the sound itself, resetting to Pending so
    // the batch job generates a fresh one. Distinct from PUT .../pronunciation-sounds dropping a
    // sound from the list entirely, which — by design — never touches a row once its video has
    // started generating; this is the admin override for that case.
    [HttpDelete("pronunciation-sounds/{videoId:guid}/video")]
    public async Task<IActionResult> DeletePronunciationVideo(Guid videoId, CancellationToken ct)
    {
        try
        {
            return Ok(await _pronunciationSoundService.DeleteVideoAsync(videoId, ct));
        }
        catch (LessonPronunciationSoundException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    // GET api/admin/lessons/pronunciation-sounds/needing-attention
    // 2026-08-17 — Phase 4: every Pending/Failed pronunciation video row across all Lessons, backs
    // the Lesson Audit page's "Pronunciation videos" section.
    [HttpGet("pronunciation-sounds/needing-attention")]
    public async Task<IActionResult> PronunciationVideosNeedingAttention(CancellationToken ct)
        => Ok(await _pronunciationSoundService.ListNeedingAttentionAsync(ct));

    // POST api/admin/lessons/{id}/ai-review/fix  { category, severity, summary, detail }
    // 2026-08-10 — proposes a fix for one AI Review finding. Preview-only: never writes to the
    // Lesson. The admin reviews/tweaks the proposal client-side and applies it via the existing
    // PUT /api/admin/lessons/{id} update endpoint, same as any other manual edit.
    [HttpPost("{id:guid}/ai-review/fix")]
    public async Task<IActionResult> ProposeAiFix(Guid id, [FromBody] LessonAiFixRequestBody body, CancellationToken ct)
    {
        try
        {
            var finding = new LessonAiReviewFinding(body.Category, body.Severity, body.Summary, body.Detail);
            var proposal = await _aiFixService.ProposeFixAsync(id, finding, ct);
            return Ok(new
            {
                lessonId = proposal.LessonId,
                explanation = proposal.Explanation,
                title = proposal.Title,
                body = proposal.Body,
                examples = proposal.Examples,
                commonMistakes = proposal.CommonMistakes,
                usageNotes = proposal.UsageNotes,
                provider = proposal.Provider,
                model = proposal.Model,
            });
        }
        catch (LessonAiFixException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    // POST api/admin/lessons/{id}/ai-review/fix-all  { findings: [{category,severity,summary,detail}] }
    // 2026-08-17 — "Fix All with AI": resolves every current finding in one call and returns a
    // complete, archived draft Lesson to compare side by side against the original. Never writes
    // to the original — confirm/discard below decide what happens to the draft.
    [HttpPost("{id:guid}/ai-review/fix-all")]
    public async Task<IActionResult> ProposeFullFix(Guid id, [FromBody] LessonAiFixAllRequestBody body, CancellationToken ct)
    {
        try
        {
            var findings = body.Findings
                .Select(f => new LessonAiReviewFinding(f.Category, f.Severity, f.Summary, f.Detail))
                .ToList();
            var proposal = await _aiFixService.ProposeFullFixAsync(id, findings, ct);
            return Ok(new
            {
                originalLessonId = proposal.OriginalLessonId,
                draftLesson = proposal.DraftLesson,
                explanation = proposal.Explanation,
                mediaRegenerated = proposal.MediaRegenerated,
                provider = proposal.Provider,
                model = proposal.Model,
                allIssuesResolved = proposal.AllIssuesResolved,
                remainingFindings = proposal.RemainingFindings.Select(f => new { f.Category, f.Severity, f.Summary, f.Detail }),
            });
        }
        catch (LessonAiFixException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    // POST api/admin/lessons/{id}/ai-review/fix-all/confirm  { draftLessonId }
    // Accepts a previously-proposed full fix: repoints links to the draft, archives the original.
    [HttpPost("{id:guid}/ai-review/fix-all/confirm")]
    public async Task<IActionResult> ConfirmFullFix(Guid id, [FromBody] LessonFullFixConfirmRequestBody body, CancellationToken ct)
    {
        try
        {
            var result = await _aiFixService.ConfirmFullFixAsync(id, body.DraftLessonId, ct);
            return Ok(result);
        }
        catch (LessonAiFixException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    // POST api/admin/lessons/{id}/ai-review/fix-all/discard  { draftLessonId }
    // Rejects a previously-proposed full fix: permanently deletes the still-archived draft.
    [HttpPost("{id:guid}/ai-review/fix-all/discard")]
    public async Task<IActionResult> DiscardFullFix(Guid id, [FromBody] LessonFullFixConfirmRequestBody body, CancellationToken ct)
    {
        try
        {
            await _aiFixService.DiscardFullFixAsync(body.DraftLessonId, ct);
            return Ok(new { success = true });
        }
        catch (LessonAiFixException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    // POST api/admin/lessons/archive  { ids: [...] }
    // Phase K6 — soft-delete: hides the row(s) from the default list without breaking any
    // Exercise/Module that already references them.
    [HttpPost("archive")]
    public async Task<IActionResult> Archive([FromBody] LessonIdsRequest request, CancellationToken ct)
    {
        var result = await _archiveHandler.ArchiveAsync(new ArchiveLessonsCommand(request.Ids), ct);
        return Ok(result);
    }

    // POST api/admin/lessons/unarchive  { ids: [...] }
    [HttpPost("unarchive")]
    public async Task<IActionResult> Unarchive([FromBody] LessonIdsRequest request, CancellationToken ct)
    {
        var result = await _archiveHandler.UnarchiveAsync(new UnarchiveLessonsCommand(request.Ids), ct);
        return Ok(result);
    }

    private Guid? GetCurrentUserId()
    {
        var raw = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return Guid.TryParse(raw, out var id) ? id : null;
    }

    // GET api/admin/lessons/issues-summary
    [HttpGet("issues-summary")]
    public async Task<IActionResult> IssuesSummary(CancellationToken ct)
    {
        var result = await _repairService.GetIssuesSummaryAsync(ct);
        return Ok(result);
    }

    // GET api/admin/lessons/with-issues
    [HttpGet("with-issues")]
    public async Task<IActionResult> ListWithIssues(CancellationToken ct)
    {
        var result = await _repairService.ListWithIssuesAsync(ct);
        return Ok(result);
    }

    // POST api/admin/lessons/repair-all
    [HttpPost("repair-all")]
    public async Task<IActionResult> RepairAll(CancellationToken ct)
    {
        var result = await _repairService.RepairAllAsync(ct);
        return Ok(result);
    }

    // GET api/admin/lessons/content-quality-issues — 2026-08-07 Starter/A1 audit follow-up.
    // Deterministic, read-only: Lesson body/media/exercise consistency (the exact class of bug
    // the "Daniel Cole" phone-number lesson had). Advisory only — no auto-fix, since a content
    // mismatch requires human judgement about which side (body/audio/exercise) is wrong.
    [HttpGet("content-quality-issues")]
    public async Task<IActionResult> ContentQualityIssues(CancellationToken ct)
    {
        var issues = await _contentQualityValidator.ValidateAllAsync(ct);
        return Ok(new { totalCount = issues.Count, issues });
    }

    public sealed record LessonIdsRequest(IReadOnlyList<Guid> Ids);

    public sealed record CreateLessonRequestBody(
        string Title, string Body, string? CefrLevel = null, string? Skill = null, string? Subskill = null,
        IReadOnlyList<string>? ContextTags = null, IReadOnlyList<string>? FocusTags = null,
        IReadOnlyList<string>? Examples = null, IReadOnlyList<string>? CommonMistakes = null,
        string? UsageNotes = null, int? DifficultyBand = null, int? EstimatedMinutes = null,
        IReadOnlyList<LessonResourceLinkInput>? Links = null
    );

    public sealed record GenerateLessonFromResourcesRequestBody(
        IReadOnlyList<LessonResourceLinkInput> Resources,
        string? Title = null, string? DefaultCefrLevel = null, string? DefaultSkill = null,
        string? DefaultSubskill = null, IReadOnlyList<string>? DefaultContextTags = null,
        IReadOnlyList<string>? DefaultFocusTags = null, int? DefaultDifficultyBand = null,
        string? Notes = null
    );

    public sealed record UpdateLessonRequestBody(
        string Title, string Body, IReadOnlyList<string>? Examples = null, IReadOnlyList<string>? CommonMistakes = null,
        string? UsageNotes = null, string? CefrLevel = null, string? Skill = null, string? Subskill = null,
        IReadOnlyList<string>? ContextTags = null, IReadOnlyList<string>? FocusTags = null,
        int? DifficultyBand = null, int? EstimatedMinutes = null
    );

    // 2026-09-03 — "Export/Import Lesson as JSON" and "Export/Import All" request bodies.
    public sealed record ImportLessonRequestBody(
        string Title, string Body, Guid? LessonId = null,
        IReadOnlyList<string>? Examples = null, IReadOnlyList<string>? CommonMistakes = null,
        IReadOnlyList<string>? Remember = null, string? UsageNotes = null,
        string? CefrLevel = null, string? Skill = null, string? Subskill = null,
        IReadOnlyList<string>? ContextTags = null, IReadOnlyList<string>? FocusTags = null,
        int? DifficultyBand = null, int? EstimatedMinutes = null
    );

    public sealed record ImportLessonAllRequestBody(
        ImportLessonRequestBody Lesson,
        IReadOnlyList<AdminExerciseController.ImportExerciseBatchItemRequestBody> Exercises
    );

    public sealed record ApproveLessonRequestBody(string? Notes = null);
    public sealed record SetManuallyReviewedRequestBody(bool Value);
    public sealed record RejectLessonRequestBody(string Reason);
    public sealed record LessonAiFixRequestBody(string Category, string Severity, string Summary, string? Detail);
    public sealed record LessonAiFixFindingInput(string Category, string Severity, string Summary, string? Detail);
    public sealed record LessonAiFixAllRequestBody(IReadOnlyList<LessonAiFixFindingInput> Findings);
    public sealed record LessonFullFixConfirmRequestBody(Guid DraftLessonId);
    public sealed record TargetSoundInput(string Ipa, string ExampleWord);
    public sealed record SaveTargetSoundsRequestBody(IReadOnlyList<TargetSoundInput>? Sounds);
}
