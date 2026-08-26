using System.Security.Claims;
using System.Text.Json;
using LinguaCoach.Application.Exercises;
using LinguaCoach.Application.Modules;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LinguaCoach.Api.Controllers;

/// <summary>
/// Phase H4 — Activity foundation. Reviewable, editable practice task designs generated from (or
/// manually authored about) selected published Resource Bank rows, optionally linked to a Learn
/// Item — the "Practice" half of a future Module. Distinct from the existing runtime
/// <c>LearningActivity</c> (per-student delivery record) — see <c>Exercise</c>'s doc
/// comment. The legacy <c>ActivityTemplate</c> Form.io pilot this used to be contrasted against
/// was removed in Phase I2A; see
/// docs/reviews/2026-07-10-phase-i2a-practice-gym-legacy-deletion-review.md.
/// Every create/generate action stages a pending-review row; only <see cref="Approve"/>/
/// <see cref="Reject"/> change that. Never creates a Module row, never assigns anything to a
/// student, never changes Today/Practice Gym runtime selection.
/// </summary>
[ApiController]
[Route("api/admin/exercises")]
[Authorize(Roles = "Admin")]
public sealed class AdminExerciseController : ControllerBase
{
    private readonly IAdminExerciseListQuery _listQuery;
    private readonly IAdminExerciseGetQuery _getQuery;
    private readonly IAdminCreateExerciseHandler _createHandler;
    private readonly IAdminImportExerciseHandler _importHandler;
    private readonly IAdminExportLessonExercisesQuery _exportLessonExercisesQuery;
    private readonly IAdminImportExercisesBatchHandler _importBatchHandler;
    private readonly IAdminUpdateExerciseHandler _updateHandler;
    private readonly IAdminApproveExerciseHandler _approveHandler;
    private readonly IAdminRejectExerciseHandler _rejectHandler;
    private readonly IGenerateActivityFromLessonHandler _generateFromLessonHandler;
    private readonly IGenerateActivitiesFromLessonHandler _generateActivitiesFromLessonHandler;
    private readonly IExerciseArchiveHandler _archiveHandler;
    private readonly IAdminExercisePreviewSubmitHandler _previewSubmitHandler;
    private readonly IExerciseRepairService _repairService;
    private readonly IExerciseAiReviewService _aiReviewService;
    private readonly IExerciseAiFixService _aiFixService;
    private readonly IAdminSetExerciseManuallyReviewedHandler _setManuallyReviewedHandler;

    public AdminExerciseController(
        IAdminExerciseListQuery listQuery,
        IAdminExerciseGetQuery getQuery,
        IAdminCreateExerciseHandler createHandler,
        IAdminImportExerciseHandler importHandler,
        IAdminExportLessonExercisesQuery exportLessonExercisesQuery,
        IAdminImportExercisesBatchHandler importBatchHandler,
        IAdminUpdateExerciseHandler updateHandler,
        IAdminApproveExerciseHandler approveHandler,
        IAdminRejectExerciseHandler rejectHandler,
        IGenerateActivityFromLessonHandler generateFromLessonHandler,
        IGenerateActivitiesFromLessonHandler generateActivitiesFromLessonHandler,
        IExerciseArchiveHandler archiveHandler,
        IAdminExercisePreviewSubmitHandler previewSubmitHandler,
        IExerciseRepairService repairService,
        IExerciseAiReviewService aiReviewService,
        IExerciseAiFixService aiFixService,
        IAdminSetExerciseManuallyReviewedHandler setManuallyReviewedHandler)
    {
        _listQuery = listQuery;
        _getQuery = getQuery;
        _createHandler = createHandler;
        _importHandler = importHandler;
        _exportLessonExercisesQuery = exportLessonExercisesQuery;
        _importBatchHandler = importBatchHandler;
        _updateHandler = updateHandler;
        _approveHandler = approveHandler;
        _rejectHandler = rejectHandler;
        _generateFromLessonHandler = generateFromLessonHandler;
        _generateActivitiesFromLessonHandler = generateActivitiesFromLessonHandler;
        _archiveHandler = archiveHandler;
        _previewSubmitHandler = previewSubmitHandler;
        _repairService = repairService;
        _aiReviewService = aiReviewService;
        _aiFixService = aiFixService;
        _setManuallyReviewedHandler = setManuallyReviewedHandler;
    }

    // GET api/admin/exercises?page=&pageSize=&status=&activityType=&rendererType=&cefrLevel=&
    //   skill=&subskill=&contextTag=&focusTag=&difficultyBand=&lessonId=&search=
    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] int page = 1, [FromQuery] int pageSize = 20, [FromQuery] string? status = null,
        [FromQuery] string? activityType = null, [FromQuery] string? rendererType = null,
        [FromQuery] string? cefrLevel = null, [FromQuery] string? skill = null, [FromQuery] string? subskill = null,
        [FromQuery] string? contextTag = null, [FromQuery] string? focusTag = null,
        [FromQuery] int? difficultyBand = null, [FromQuery] Guid? lessonId = null, [FromQuery] string? search = null,
        [FromQuery] bool? manuallyReviewed = null,
        CancellationToken ct = default)
    {
        var result = await _listQuery.HandleAsync(new ListExercisesQuery(
            page, pageSize, status, activityType, rendererType, cefrLevel, skill, subskill,
            contextTag, focusTag, difficultyBand, lessonId, search, manuallyReviewed), ct);
        return Ok(result);
    }

    // GET api/admin/exercises/{id}
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var result = await _getQuery.HandleAsync(new GetExerciseQuery(id), ct);
        return result is null ? NotFound() : Ok(result);
    }

    // POST api/admin/exercises
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateExerciseRequestBody body, CancellationToken ct)
    {
        try
        {
            var result = await _createHandler.HandleAsync(new CreateExerciseCommand(
                body.Title, body.Instructions, body.ActivityType, body.RendererType, body.Description, body.PatternKey,
                body.FormSchemaJson, body.AnswerKeyJson, body.ScoringRulesJson, body.FeedbackPlanJson,
                body.CefrLevel, body.Skill, body.Subskill, body.ContextTags, body.FocusTags,
                body.DifficultyBand, body.EstimatedMinutes, body.LessonId, body.Links, GetCurrentUserId()), ct);
            return Ok(result);
        }
        catch (ExerciseValidationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    // POST api/admin/exercises/import  — 2026-08-25 "Import Exercise from JSON" at the Lesson's
    // Linked Exercises level: creates a brand-new Exercise from a previously-exported
    // ExerciseExportJson file and auto-links it into this Lesson's Module, same as "Generate
    // Exercises" does — see IAdminImportExerciseHandler's doc comment.
    [HttpPost("import")]
    public async Task<IActionResult> Import([FromBody] ImportExerciseRequestBody body, CancellationToken ct)
    {
        try
        {
            var result = await _importHandler.HandleAsync(new ImportExerciseCommand(
                body.LessonId, body.Title, body.ActivityType, body.RendererType, body.Description,
                body.AuthoringSchemaJson, body.CefrLevel, body.Skill, body.Subskill,
                body.ContextTags, body.FocusTags, body.DifficultyBand, body.EstimatedMinutes,
                GetCurrentUserId()), ct);
            return Ok(result);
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

    // GET api/admin/exercises/export?lessonId=  — 2026-08-26 every non-archived Exercise linked to
    // this Lesson, in the same round-trippable shape as the single-Exercise export.
    [HttpGet("export")]
    public async Task<IActionResult> ExportLessonExercises([FromQuery] Guid lessonId, CancellationToken ct)
    {
        var result = await _exportLessonExercisesQuery.HandleAsync(new ExportLessonExercisesQuery(lessonId), ct);
        return Ok(result);
    }

    // POST api/admin/exercises/import-batch  — 2026-08-26 batch counterpart to POST .../import: an
    // item whose ExerciseId still resolves to a real Exercise is updated in place; every other item
    // is created fresh and auto-linked into this Lesson's Module. The frontend confirms a before/
    // after preview with the admin before ever calling this — everything here persists immediately.
    [HttpPost("import-batch")]
    public async Task<IActionResult> ImportExercisesBatch([FromBody] ImportExercisesBatchRequestBody body, CancellationToken ct)
    {
        try
        {
            var result = await _importBatchHandler.HandleAsync(new ImportExercisesBatchCommand(
                body.LessonId,
                body.Items.Select(i => new ImportExerciseBatchItemCommand(
                    i.ExerciseId, i.Title, i.ActivityType, i.RendererType, i.Description, i.AuthoringSchemaJson,
                    i.CefrLevel, i.Skill, i.Subskill, i.ContextTags, i.FocusTags, i.DifficultyBand, i.EstimatedMinutes)).ToList(),
                GetCurrentUserId()), ct);
            return Ok(result);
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

    // POST api/admin/exercises/generate-from-lesson
    [HttpPost("generate-from-lesson")]
    public async Task<IActionResult> GenerateFromLesson(
        [FromBody] GenerateActivityFromLessonRequestBody body, CancellationToken ct)
    {
        try
        {
            var result = await _generateFromLessonHandler.HandleAsync(new GenerateActivityFromLessonRequest(
                body.LessonId, body.RequestedActivityType, body.Title, body.Notes, GetCurrentUserId()), ct);
            return Ok(result);
        }
        catch (ExerciseValidationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    // POST api/admin/exercises/generate-from-lesson/batch  { lessonId, specs: [{activityType, count}], titlePrefix?, notes? }
    // Phase K5 — admin picks how many Exercises of which type(s) to generate from this Lesson
    // (e.g. 5 gap_fill + 5 multiple_choice_single = 10). Auto-creates-or-extends the Module
    // linking this Lesson to every Exercise it has generated — see
    // IModuleAutoLinkService — there is no separate "Generate Module" step anymore.
    [HttpPost("generate-from-lesson/batch")]
    public async Task<IActionResult> GenerateActivitiesFromLesson(
        [FromBody] GenerateActivitiesFromLessonRequestBody body, CancellationToken ct)
    {
        try
        {
            var result = await _generateActivitiesFromLessonHandler.HandleAsync(new GenerateActivitiesFromLessonRequest(
                body.LessonId,
                body.Specs.Select(s => new ActivityGenerationSpec(s.ActivityType, s.Count)).ToList(),
                body.TitlePrefix, body.Notes, GetCurrentUserId()), ct);
            return Ok(result);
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

    // Phase 2 (2026-07-15) — the single-item "generate-from-resources/ai" endpoint was removed
    // (no Lesson context, and no frontend caller — confirmed dead). AI-preferred Exercise types
    // remain reachable through "generate-from-lesson/batch" below, which already routes to
    // IGenerateActivityFromLessonWithAiHandler internally for those types.

    // PUT api/admin/exercises/{id}
    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateExerciseRequestBody body, CancellationToken ct)
    {
        try
        {
            var result = await _updateHandler.HandleAsync(new UpdateExerciseCommand(
                id, body.Title, body.Description, body.FormSchemaJson, body.AnswerKeyJson,
                body.ScoringRulesJson, body.FeedbackPlanJson, body.CefrLevel, body.Skill, body.Subskill,
                body.ContextTags, body.FocusTags, body.DifficultyBand, body.EstimatedMinutes,
                body.AuthoringSchemaJson), ct);
            return Ok(result);
        }
        catch (ExerciseValidationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    // POST api/admin/exercises/{id}/approve  { notes? }
    [HttpPost("{id:guid}/approve")]
    public async Task<IActionResult> Approve(Guid id, [FromBody] ApproveExerciseRequestBody body, CancellationToken ct)
    {
        try
        {
            var result = await _approveHandler.HandleAsync(new ApproveExerciseCommand(id, GetCurrentUserId(), body.Notes), ct);
            return Ok(result);
        }
        catch (ExerciseValidationException ex)
        {
            return NotFound(new { error = ex.Message });
        }
    }

    // POST api/admin/exercises/{id}/reject  { reason }
    [HttpPost("{id:guid}/reject")]
    public async Task<IActionResult> Reject(Guid id, [FromBody] RejectExerciseRequestBody body, CancellationToken ct)
    {
        try
        {
            var result = await _rejectHandler.HandleAsync(new RejectExerciseCommand(id, body.Reason, GetCurrentUserId()), ct);
            return Ok(result);
        }
        catch (ExerciseValidationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    // POST api/admin/exercises/{id}/preview/submit  { answers: { [componentKey]: value } }
    // Phase K7 — scores a preview submission for a standalone Exercise using the same scoring
    // engine the real student runtime / Module preview uses. Never creates a LearningActivity/
    // ActivityAttempt — read/score-only.
    [HttpPost("{id:guid}/preview/submit")]
    public async Task<IActionResult> PreviewSubmit(Guid id, [FromBody] ExercisePreviewSubmitRequestBody body, CancellationToken ct)
    {
        try
        {
            var result = await _previewSubmitHandler.HandleAsync(
                new ExercisePreviewSubmitRequest(id, body.Answers ?? new Dictionary<string, JsonElement>()), ct);
            return Ok(result);
        }
        catch (ExerciseValidationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    // PATCH api/admin/exercises/{id}/manually-reviewed  { value }
    [HttpPatch("{id:guid}/manually-reviewed")]
    public async Task<IActionResult> SetManuallyReviewed(Guid id, [FromBody] SetManuallyReviewedRequestBody body, CancellationToken ct)
    {
        try
        {
            var result = await _setManuallyReviewedHandler.HandleAsync(new SetExerciseManuallyReviewedCommand(id, body.Value), ct);
            return Ok(result);
        }
        catch (ExerciseValidationException ex)
        {
            return NotFound(new { error = ex.Message });
        }
    }

    // GET api/admin/exercises/{id}/diagnostics
    // Phase K8 — issues found on this Exercise (e.g. missing Instructions, or correctness-critical
    // gaps like a missing schema/scoring rules that are flagged but never auto-fixed).
    [HttpGet("{id:guid}/diagnostics")]
    public async Task<IActionResult> Diagnose(Guid id, CancellationToken ct)
    {
        try
        {
            var result = await _repairService.DiagnoseAsync(id, ct);
            return Ok(result);
        }
        catch (ExerciseValidationException ex)
        {
            return NotFound(new { error = ex.Message });
        }
    }

    // POST api/admin/exercises/{id}/repair
    // Phase K8 — AI-fills missing Instructions/Description only (see ExerciseRepairService).
    [HttpPost("{id:guid}/repair")]
    public async Task<IActionResult> Repair(Guid id, CancellationToken ct)
    {
        try
        {
            var result = await _repairService.RepairAsync(id, ct);
            return Ok(result);
        }
        catch (ExerciseValidationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    // POST api/admin/exercises/archive  { ids: [...] }
    // Phase K6 — soft-delete: hides the row(s) from the default list without breaking any
    // Module that already references them.
    [HttpPost("archive")]
    public async Task<IActionResult> Archive([FromBody] ExerciseIdsRequest request, CancellationToken ct)
    {
        var result = await _archiveHandler.ArchiveAsync(new ArchiveExercisesCommand(request.Ids), ct);
        return Ok(result);
    }

    // POST api/admin/exercises/unarchive  { ids: [...] }
    [HttpPost("unarchive")]
    public async Task<IActionResult> Unarchive([FromBody] ExerciseIdsRequest request, CancellationToken ct)
    {
        var result = await _archiveHandler.UnarchiveAsync(new UnarchiveExercisesCommand(request.Ids), ct);
        return Ok(result);
    }

    private Guid? GetCurrentUserId()
    {
        var raw = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return Guid.TryParse(raw, out var id) ? id : null;
    }

    // GET api/admin/exercises/issues-summary
    [HttpGet("issues-summary")]
    public async Task<IActionResult> IssuesSummary(CancellationToken ct)
    {
        var result = await _repairService.GetIssuesSummaryAsync(ct);
        return Ok(result);
    }

    // GET api/admin/exercises/with-issues
    [HttpGet("with-issues")]
    public async Task<IActionResult> ListWithIssues(CancellationToken ct)
    {
        var result = await _repairService.ListWithIssuesAsync(ct);
        return Ok(result);
    }

    // POST api/admin/exercises/repair-all
    [HttpPost("repair-all")]
    public async Task<IActionResult> RepairAll(CancellationToken ct)
    {
        var result = await _repairService.RepairAllAsync(ct);
        return Ok(result);
    }

    // POST api/admin/exercises/{id}/ai-review
    // 2026-08-13 — on-demand, AI-judged audit of content/media/structure/style/pedagogy. Persists
    // as the Exercise's latest review (see Exercise.RecordAiReview) — GET the Exercise itself to
    // see it again without re-running.
    [HttpPost("{id:guid}/ai-review")]
    public async Task<IActionResult> AiReview(Guid id, CancellationToken ct)
    {
        try
        {
            var result = await _aiReviewService.ReviewAsync(id, ct);
            return Ok(new
            {
                exerciseId = result.ExerciseId,
                verdict = result.Verdict,
                findings = result.Findings.Select(f => new { f.Category, f.Severity, f.Summary, f.Detail }),
                provider = result.Provider,
                model = result.Model,
                reviewedAtUtc = result.ReviewedAtUtc,
            });
        }
        catch (ExerciseAiReviewException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    // POST api/admin/exercises/{id}/ai-review/fix  { category, severity, summary, detail }
    // 2026-08-13 — proposes a fix for one AI Review finding. Preview-only: never writes to the
    // Exercise. The admin reviews/tweaks the proposal client-side and applies it via the existing
    // PUT /api/admin/exercises/{id} update endpoint, same as any other manual edit.
    [HttpPost("{id:guid}/ai-review/fix")]
    public async Task<IActionResult> ProposeAiFix(Guid id, [FromBody] ExerciseAiFixRequestBody body, CancellationToken ct)
    {
        try
        {
            var finding = new ExerciseAiReviewFinding(body.Category, body.Severity, body.Summary, body.Detail);
            var proposal = await _aiFixService.ProposeFixAsync(id, finding, ct);
            return Ok(new
            {
                exerciseId = proposal.ExerciseId,
                explanation = proposal.Explanation,
                title = proposal.Title,
                description = proposal.Description,
                formSchemaJson = proposal.FormSchemaJson,
                scoringRulesJson = proposal.ScoringRulesJson,
                requiresManualWork = proposal.RequiresManualWork,
                suggestedAudioScript = proposal.SuggestedAudioScript,
                provider = proposal.Provider,
                model = proposal.Model,
                pendingFormSchemaJson = proposal.PendingFormSchemaJson,
                pendingScoringRulesJson = proposal.PendingScoringRulesJson,
            });
        }
        catch (ExerciseAiFixException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    // POST api/admin/exercises/{id}/ai-review/fix/audio-preview  { script }
    // 2026-08-13 — generates (but does not persist) what the Exercise's existing embedded audio
    // would sound like with the given script, for the admin to listen to before committing.
    [HttpPost("{id:guid}/ai-review/fix/audio-preview")]
    public async Task<IActionResult> PreviewAudioFix(Guid id, [FromBody] ExerciseAiFixAudioPreviewRequestBody body, CancellationToken ct)
    {
        try
        {
            var preview = await _aiFixService.PreviewAudioFixAsync(id, body.Script, ct);
            return Ok(new { assetId = preview.AssetId, dataUrl = preview.DataUrl, contentType = preview.ContentType });
        }
        catch (ExerciseAiFixException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    // POST api/admin/exercises/{id}/ai-review/fix/audio-confirm
    // 2026-08-13 — persists a previously-previewed audio regeneration in place (same storage key/
    // URL) and applies the paired pending schema/scoring in the same action.
    [HttpPost("{id:guid}/ai-review/fix/audio-confirm")]
    public async Task<IActionResult> ConfirmAudioFix(Guid id, [FromBody] ExerciseAiFixAudioConfirmRequestBody body, CancellationToken ct)
    {
        try
        {
            var result = await _aiFixService.ConfirmAudioFixAsync(id, new ExerciseAiFixAudioConfirmRequest(
                body.AssetId, body.DataUrl, body.Script, body.FormSchemaJson, body.ScoringRulesJson), ct);
            return Ok(result);
        }
        catch (ExerciseAiFixException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    // POST api/admin/exercises/{id}/ai-review/fix-all  { findings: [{category,severity,summary,detail}, ...] }
    // 2026-08-14 — resolves EVERY current AI Review finding in one call and materializes the result
    // as a brand-new, separate Exercise (archived/hidden until confirmed) — never edits the
    // original. See IExerciseAiFixService.ProposeFullFixAsync's doc comment.
    [HttpPost("{id:guid}/ai-review/fix-all")]
    public async Task<IActionResult> ProposeFullFix(Guid id, [FromBody] ExerciseAiFixAllRequestBody body, CancellationToken ct)
    {
        try
        {
            var findings = (body.Findings ?? []).Select(f => new ExerciseAiReviewFinding(f.Category, f.Severity, f.Summary, f.Detail)).ToList();
            var proposal = await _aiFixService.ProposeFullFixAsync(id, findings, ct);
            return Ok(new
            {
                originalExerciseId = proposal.OriginalExerciseId,
                draftExercise = proposal.DraftExercise,
                explanation = proposal.Explanation,
                audioRegenerated = proposal.AudioRegenerated,
                provider = proposal.Provider,
                model = proposal.Model,
                allIssuesResolved = proposal.AllIssuesResolved,
                remainingFindings = proposal.RemainingFindings.Select(f => new { f.Category, f.Severity, f.Summary, f.Detail }),
            });
        }
        catch (ExerciseAiFixException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    // POST api/admin/exercises/{id}/ai-review/fix-all/confirm  { draftExerciseId }
    // 2026-08-14 — accepts a previously-proposed full fix: repoints every Module link, archives the
    // original, unarchives the draft.
    [HttpPost("{id:guid}/ai-review/fix-all/confirm")]
    public async Task<IActionResult> ConfirmFullFix(Guid id, [FromBody] ExerciseAiFixAllConfirmRequestBody body, CancellationToken ct)
    {
        try
        {
            var result = await _aiFixService.ConfirmFullFixAsync(id, body.DraftExerciseId, ct);
            return Ok(result);
        }
        catch (ExerciseAiFixException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    // POST api/admin/exercises/{id}/ai-review/fix-all/discard  { draftExerciseId }
    // 2026-08-14 — rejects a previously-proposed full fix: permanently deletes the still-archived
    // draft.
    [HttpPost("{id:guid}/ai-review/fix-all/discard")]
    public async Task<IActionResult> DiscardFullFix(Guid id, [FromBody] ExerciseAiFixAllConfirmRequestBody body, CancellationToken ct)
    {
        try
        {
            await _aiFixService.DiscardFullFixAsync(body.DraftExerciseId, ct);
            return Ok(new { success = true });
        }
        catch (ExerciseAiFixException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    public sealed record ExerciseAiFixRequestBody(string Category, string Severity, string Summary, string? Detail);

    public sealed record ExerciseAiFixAllRequestBody(IReadOnlyList<ExerciseAiFixRequestBody>? Findings);

    public sealed record ExerciseAiFixAllConfirmRequestBody(Guid DraftExerciseId);

    public sealed record ExerciseAiFixAudioPreviewRequestBody(string Script);

    public sealed record ExerciseAiFixAudioConfirmRequestBody(
        Guid AssetId, string DataUrl, string Script, string FormSchemaJson, string ScoringRulesJson);

    public sealed record ExerciseIdsRequest(IReadOnlyList<Guid> Ids);

    public sealed record CreateExerciseRequestBody(
        string Title, string Instructions, string ActivityType, string RendererType, Guid LessonId,
        string? Description = null, string? PatternKey = null, string? FormSchemaJson = null,
        string? AnswerKeyJson = null, string? ScoringRulesJson = null, string? FeedbackPlanJson = null,
        string? CefrLevel = null, string? Skill = null, string? Subskill = null,
        IReadOnlyList<string>? ContextTags = null, IReadOnlyList<string>? FocusTags = null,
        int? DifficultyBand = null, int? EstimatedMinutes = null,
        IReadOnlyList<ExerciseResourceLinkInput>? Links = null
    );

    // 2026-08-25 — "Import Exercise from JSON" (Linked Exercises level). AuthoringSchemaJson is
    // required (never a raw FormSchemaJson/ScoringRulesJson pair) — see ImportExerciseCommand.
    public sealed record ImportExerciseRequestBody(
        Guid LessonId, string Title, string ActivityType, string RendererType, string AuthoringSchemaJson,
        string? Description = null, string? CefrLevel = null, string? Skill = null, string? Subskill = null,
        IReadOnlyList<string>? ContextTags = null, IReadOnlyList<string>? FocusTags = null,
        int? DifficultyBand = null, int? EstimatedMinutes = null
    );

    // 2026-08-26 — "Export/Import Exercises" batch (Linked Exercises level). One item per Exercise
    // in the uploaded file; ExerciseId null/not-found ⇒ create, found ⇒ update in place.
    public sealed record ImportExerciseBatchItemRequestBody(
        string Title, string ActivityType, string RendererType, string AuthoringSchemaJson,
        Guid? ExerciseId = null, string? Description = null, string? CefrLevel = null,
        string? Skill = null, string? Subskill = null,
        IReadOnlyList<string>? ContextTags = null, IReadOnlyList<string>? FocusTags = null,
        int? DifficultyBand = null, int? EstimatedMinutes = null
    );

    public sealed record ImportExercisesBatchRequestBody(
        Guid LessonId, IReadOnlyList<ImportExerciseBatchItemRequestBody> Items
    );

    public sealed record GenerateActivityFromLessonRequestBody(
        Guid LessonId, string? RequestedActivityType = null, string? Title = null, string? Notes = null
    );

    public sealed record ActivityGenerationSpecBody(string? ActivityType, int Count);

    public sealed record GenerateActivitiesFromLessonRequestBody(
        Guid LessonId, IReadOnlyList<ActivityGenerationSpecBody> Specs,
        string? TitlePrefix = null, string? Notes = null
    );

    public sealed record UpdateExerciseRequestBody(
        string Title, string? Description = null, string? FormSchemaJson = null,
        string? AnswerKeyJson = null, string? ScoringRulesJson = null, string? FeedbackPlanJson = null,
        string? CefrLevel = null, string? Skill = null, string? Subskill = null,
        IReadOnlyList<string>? ContextTags = null, IReadOnlyList<string>? FocusTags = null,
        int? DifficultyBand = null, int? EstimatedMinutes = null,
        // 2026-08-12 — when set (the admin edit page's builder schema, with inline "quiz"
        // annotations), the update handler derives FormSchemaJson/ScoringRulesJson from this via
        // IFormIoQuizSchemaSplitter instead of using the two fields above directly.
        string? AuthoringSchemaJson = null
    );

    public sealed record ApproveExerciseRequestBody(string? Notes = null);
    public sealed record SetManuallyReviewedRequestBody(bool Value);
    public sealed record RejectExerciseRequestBody(string Reason);
    public sealed record ExercisePreviewSubmitRequestBody(Dictionary<string, JsonElement>? Answers = null);
}
