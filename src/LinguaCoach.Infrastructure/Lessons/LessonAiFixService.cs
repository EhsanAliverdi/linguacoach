using System.Text.Json;
using System.Text.RegularExpressions;
using LinguaCoach.Application.Ai;
using LinguaCoach.Application.Lessons;
using LinguaCoach.Application.Media;
using LinguaCoach.Application.Storage;
using LinguaCoach.Domain.Entities;
using LinguaCoach.Domain.Enums;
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
///
/// 2026-08-17 — also implements "Fix All with AI" (<see cref="ProposeFullFixAsync"/>/
/// <see cref="ConfirmFullFixAsync"/>/<see cref="DiscardFullFixAsync"/>), mirroring
/// <c>ExerciseAiFixService</c>'s fork-verify-replace pattern: resolve every open finding in one AI
/// call, materialize the result as a new archived Lesson row (never edit the original), generate
/// audio/image media when the fix calls for it, self-verify with the same on-demand AI Review used
/// everywhere else, and let the admin confirm (repoint links, archive original) or discard.
/// </summary>
public sealed class LessonAiFixService : ILessonAiFixService
{
    public const string FeatureKey = "lesson_ai_fix";
    public const string FeatureKeyAll = "lesson_ai_fix_all";

    /// <summary>"Fix All"'s self-verification bound — mirrors
    /// <c>ExerciseAiFixService.MaxFixAllAttempts</c>'s identical rationale: the model's own
    /// "explanation" text isn't trustworthy on its own, so the draft is re-reviewed with the same
    /// audit used everywhere else and fed back in for one corrective pass if it still finds
    /// something. Bounded to keep cost/latency predictable.</summary>
    private const int MaxFixAllAttempts = 2;

    private static readonly Regex LessonMediaFigureRegex = new(
        "<figure class=\"lesson-media\">.*?</figure>", RegexOptions.Singleline | RegexOptions.Compiled);

    private readonly LinguaCoachDbContext _db;
    private readonly IAiContextBuilder _contextBuilder;
    private readonly AiExecutionService _aiExecution;
    private readonly IGeneratedMediaAssetService _mediaService;
    private readonly ILessonAiReviewService _aiReviewService;
    private readonly IFileStorageService _storage;
    private readonly ILogger<LessonAiFixService> _logger;

    public LessonAiFixService(
        LinguaCoachDbContext db,
        IAiContextBuilder contextBuilder,
        AiExecutionService aiExecution,
        IGeneratedMediaAssetService mediaService,
        ILessonAiReviewService aiReviewService,
        IFileStorageService storage,
        ILogger<LessonAiFixService> logger)
    {
        _db = db;
        _contextBuilder = contextBuilder;
        _aiExecution = aiExecution;
        _mediaService = mediaService;
        _aiReviewService = aiReviewService;
        _storage = storage;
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

    private async Task<AiExecutionResult> ExecuteWithRetryAsync(AiRequest request, string correlationId, CancellationToken ct) =>
        await ExecuteWithRetryAsync(FeatureKey, request, correlationId, r => TryParseOutput(r, out _) is not null, ct);

    private async Task<AiExecutionResult> ExecuteWithRetryAsync(
        string featureKey, AiRequest request, string correlationId, Func<string, bool> isParsable, CancellationToken ct)
    {
        try
        {
            var result = await _aiExecution.ExecuteWithMetaAsync(featureKey, request, studentProfileId: null, correlationId, ct);
            if (isParsable(result.ResponseJson)) return result;

            // Retry exactly once on bad/invalid JSON, same as AiLessonGenerationService.
            return await _aiExecution.ExecuteWithMetaAsync(featureKey, request, studentProfileId: null, correlationId, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Lesson AI Fix call failed. FeatureKey={FeatureKey} CorrelationId={CorrelationId}", featureKey, correlationId);
            throw new LessonAiFixException($"The AI fix call failed: {ex.Message}");
        }
    }

    // ── "Fix All with AI" ────────────────────────────────────────────────────────────────────

    public async Task<LessonFullFixProposal> ProposeFullFixAsync(
        Guid lessonId, IReadOnlyList<LessonAiReviewFinding> findings, CancellationToken ct = default)
    {
        if (findings.Count == 0)
            throw new LessonAiFixException("No findings to fix — run an AI Review first.");

        var lesson = await _db.Lessons.AsNoTracking().FirstOrDefaultAsync(l => l.Id == lessonId, ct)
            ?? throw new LessonAiFixException("This Lesson no longer exists.");

        Lesson? draft = null;
        FixedLessonContent? generated = null;
        var pendingFindings = findings;
        var skippedVideoFindings = new List<LessonAiReviewFinding>();
        IReadOnlyList<LessonAiReviewFinding> remainingFindings = [];
        var verified = false;

        for (var attempt = 1; attempt <= MaxFixAllAttempts; attempt++)
        {
            var baseline = draft is null
                ? (lesson.Title, lesson.Body, lesson.ExamplesJson, lesson.CommonMistakesJson, lesson.RememberJson, lesson.UsageNotes)
                : (draft.Title, draft.Body, draft.ExamplesJson, draft.CommonMistakesJson, draft.RememberJson, draft.UsageNotes);

            try
            {
                generated = await GenerateFixedContentAsync(
                    lessonId, baseline.Item1, baseline.Item2, baseline.Item3, baseline.Item4, baseline.Item5, baseline.Item6,
                    lesson.CefrLevel, lesson.Skill, lesson.Subskill, pendingFindings, ct);
            }
            catch (LessonAiFixException) when (attempt < MaxFixAllAttempts)
            {
                // 2026-08-17 — a transient failure this attempt (e.g. the TTS/image provider
                // returning a 500) shouldn't abort the whole Fix All when a retry is still budgeted
                // — same rationale as ExerciseAiFixService's identical guard. Re-run the exact same
                // pendingFindings again rather than losing the attempt.
                continue;
            }
            catch (LessonAiFixException) when (draft is not null)
            {
                // Retry budget exhausted but an earlier attempt already produced a usable, persisted
                // draft — surface it with whatever its own self-verification still found, rather
                // than discarding real progress over the final attempt's failure.
                break;
            }

            if (generated.SkippedVideoFinding is not null)
                skippedVideoFindings.Add(generated.SkippedVideoFinding);

            if (draft is null)
            {
                try
                {
                    draft = new Lesson(
                        generated.Title, generated.Body, LessonSourceMode.Manual,
                        lesson.CefrLevel, lesson.Skill, lesson.Subskill, lesson.ContextTagsJson, lesson.FocusTagsJson,
                        generated.ExamplesJson, generated.CommonMistakesJson, generated.UsageNotes,
                        lesson.DifficultyBand, lesson.EstimatedMinutes,
                        generationProvider: generated.Provider, generationModel: generated.Model,
                        rememberJson: generated.RememberJson);
                }
                catch (ArgumentException ex)
                {
                    throw new LessonAiFixException($"The AI fix produced an invalid Lesson: {ex.Message}");
                }

                // Archived immediately — hidden from the normal Lessons list until the admin
                // explicitly confirms or discards it via the Lesson Audit page. Deliberately does
                // NOT carry over lesson.SkillGraphNodeId — the filtered unique index on that column
                // isn't scoped to non-archived rows, so both rows holding the same leaf id would be
                // rejected even while this one is archived. ConfirmFullFixAsync hands the leaf off.
                draft.Archive();
                _db.Lessons.Add(draft);
            }
            else
            {
                draft.UpdateDraft(
                    generated.Title, generated.Body, generated.ExamplesJson, generated.CommonMistakesJson,
                    generated.UsageNotes, draft.CefrLevel, draft.Skill, draft.Subskill,
                    draft.ContextTagsJson, draft.FocusTagsJson, draft.DifficultyBand, draft.EstimatedMinutes,
                    generated.RememberJson);
            }
            await _db.SaveChangesAsync(ct);

            // Self-verification — same rationale as ExerciseAiFixService.ProposeFullFixAsync:
            // don't trust the model's own "explanation" text, re-run the real AI Review against
            // what was actually persisted. A skipped-video finding is excluded from "blocking" —
            // it can never be resolved by this feature, so it must never drive a retry.
            var review = await TryReviewDraftAsync(draft.Id, lessonId, ct);
            if (review is null)
            {
                verified = false;
                remainingFindings = [];
                break;
            }
            verified = true;
            remainingFindings = review.Findings;
            if (review.Verdict == "Pass") break;

            var blocking = remainingFindings
                .Where(f => f.Severity != "Suggestion" && !IsVideoFinding(f))
                .ToList();
            if (blocking.Count == 0) break;
            pendingFindings = blocking;
        }

        var dto = LessonMappers.ToDto(draft!, links: []);
        var final = generated!;
        var allRemaining = remainingFindings.Count > 0
            ? remainingFindings
            : (IReadOnlyList<LessonAiReviewFinding>)skippedVideoFindings;
        return new LessonFullFixProposal(
            lessonId, dto, final.Explanation, final.MediaRegenerated, final.Provider, final.Model,
            AllIssuesResolved: verified && allRemaining.All(f => f.Severity == "Suggestion" || IsVideoFinding(f)),
            allRemaining);
    }

    public async Task<LessonDto> ConfirmFullFixAsync(Guid originalLessonId, Guid draftLessonId, CancellationToken ct = default)
    {
        var original = await _db.Lessons.FirstOrDefaultAsync(l => l.Id == originalLessonId, ct)
            ?? throw new LessonAiFixException("The original Lesson no longer exists.");
        var draft = await _db.Lessons.FirstOrDefaultAsync(l => l.Id == draftLessonId, ct)
            ?? throw new LessonAiFixException("The proposed replacement Lesson no longer exists — propose the fix again.");

        // SkillGraphNodeId hand-off happens first, in its own SaveChanges, so the filtered unique
        // index on that column (not scoped to non-archived rows) never sees both rows holding the
        // same non-null leaf id at once.
        var leafId = original.SkillGraphNodeId;
        if (leafId.HasValue)
        {
            original.ReleaseLeafAssignment();
            await _db.SaveChangesAsync(ct);
            draft.AssignToLeaf(leafId.Value);
        }

        var moduleLinks = await _db.ModuleLessonLinks.Where(l => l.LessonId == originalLessonId).ToListAsync(ct);
        foreach (var link in moduleLinks)
            link.RepointLesson(draftLessonId);

        var childExercises = await _db.Exercises.Where(e => e.LessonId == originalLessonId).ToListAsync(ct);
        foreach (var exercise in childExercises)
            exercise.RepointLesson(draftLessonId);

        // LessonResourceLink intentionally NOT repointed — those rows are provenance of the
        // ORIGINAL content, not the AI-fixed replacement's (mirrors ExerciseAiFixService's
        // identical non-repointing of ExerciseResourceLink).

        // A live Module's Lesson shouldn't regress to PendingReview just because the admin
        // accepted an AI-proposed swap for it — carry the original's Approved status over.
        if (original.ReviewStatus == AdminReviewStatus.Approved)
            draft.Approve(reviewedByUserId: null, notes: $"Auto-approved — AI Fix All replacement for '{original.Title}'.");

        draft.Unarchive();
        original.Archive();
        await _db.SaveChangesAsync(ct);

        var draftLinks = await _db.LessonResourceLinks.Where(l => l.LessonId == draftLessonId).ToListAsync(ct);
        return LessonMappers.ToDto(draft, draftLinks);
    }

    public async Task DiscardFullFixAsync(Guid draftLessonId, CancellationToken ct = default)
    {
        var draft = await _db.Lessons.FirstOrDefaultAsync(l => l.Id == draftLessonId, ct)
            ?? throw new LessonAiFixException("The proposed replacement Lesson no longer exists.");
        if (!draft.IsArchived)
            throw new LessonAiFixException("This Lesson is already live — it can't be discarded.");

        // Best-effort: delete any media asset generated for this draft during the fix, so repeated
        // Fix All attempts on the same Lesson don't pile up orphan Media Library rows. Never blocks
        // the discard itself.
        try
        {
            foreach (var src in ExtractMediaSrcs(draft.Body))
            {
                var asset = await _mediaService.GetByUrlAsync(src, ct);
                if (asset is not null) await _mediaService.DeleteAsync(asset.Id, ct);
            }
        }
        catch
        {
            // Never blocks the discard.
        }

        _db.Lessons.Remove(draft);
        await _db.SaveChangesAsync(ct);
    }

    /// <summary>Re-reviews the draft with the same on-demand AI Review every Lesson gets — the
    /// only trustworthy check for whether a "Fix All" pass actually resolved everything, since the
    /// model's own "explanation" text is not verified against what it actually returned. Returns
    /// null (verification skipped, not failed) if the review call itself fails — never blocks the
    /// fix over that.
    /// <paramref name="originalLessonId"/> is passed through as the review's
    /// <c>exercisesLessonId</c> — the draft's own id has no Exercise pointing to it yet (that only
    /// happens in <see cref="ConfirmFullFixAsync"/>), so without this every already-exercised
    /// Lesson would get a false "no Exercises linked" finding on every Fix All, forever blocking
    /// <c>AllIssuesResolved</c> for a problem that doesn't actually exist.</summary>
    private async Task<LessonAiReviewResult?> TryReviewDraftAsync(Guid draftId, Guid originalLessonId, CancellationToken ct)
    {
        try
        {
            return await _aiReviewService.ReviewAsync(draftId, originalLessonId, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Fix All's self-verification review failed for draft {DraftId}; proceeding unverified.", draftId);
            return null;
        }
    }

    private static bool IsVideoFinding(LessonAiReviewFinding finding) =>
        finding.Category == "Media" &&
        (finding.Summary.Contains("video", StringComparison.OrdinalIgnoreCase)
            || (finding.Detail?.Contains("video", StringComparison.OrdinalIgnoreCase) ?? false));

    private sealed record FixedLessonContent(
        string Explanation, string Title, string Body, string ExamplesJson, string CommonMistakesJson,
        string RememberJson, string? UsageNotes, bool MediaRegenerated, string Provider, string? Model,
        LessonAiReviewFinding? SkippedVideoFinding);

    /// <summary>One AI generation pass for "Fix All": resolves <paramref name="findings"/> against
    /// the given current content, generating/replacing audio or image media when the model signals
    /// it's needed. A <c>needsVideo</c> signal is never acted on — no video generation provider
    /// exists anywhere in the app — the triggering finding is returned via
    /// <see cref="FixedLessonContent.SkippedVideoFinding"/> instead. Stateless — the caller decides
    /// whether the result becomes a new Lesson or updates an existing draft.</summary>
    private async Task<FixedLessonContent> GenerateFixedContentAsync(
        Guid lessonId, string currentTitle, string currentBody, string currentExamplesJson,
        string currentCommonMistakesJson, string currentRememberJson, string? currentUsageNotes,
        string? cefrLevel, string? skill, string? subskill,
        IReadOnlyList<LessonAiReviewFinding> findings, CancellationToken ct)
    {
        var (proseHtml, mediaSuffix) = SplitBodyForFix(currentBody);
        var exercises = (await _db.Exercises
            .Where(e => e.LessonId == lessonId && !e.IsArchived)
            .Select(e => new { e.Title, e.ActivityType, e.Description })
            .ToListAsync(ct));
        var findingsText = string.Join("\n\n", findings.Select((f, i) =>
            $"{i + 1}. [{f.Category}/{f.Severity}] {f.Summary}" + (f.Detail is not null ? $"\n   {f.Detail}" : "")));

        // Load the actual embedded image's bytes (not just a "there's an image" text hint) so the
        // model can genuinely reconcile the fixed word list/examples against what the image really
        // shows — mirrors LessonAiReviewService's own vision setup. Without this, a Content/Media
        // finding about a text-vs-image mismatch can never actually be resolved by this call: the
        // model would just be guessing at what the image contains, producing another mismatch on
        // the next self-verification pass and permanently blocking AllIssuesResolved.
        var mediaBlocks = await LessonBodyParser.ParseBodyAsync(mediaSuffix, ct);
        var images = await AiImageExtractionHelper.LoadImageAttachmentsFromLessonMediaAsync(
            _storage, LessonBodyParser.ImageSrcs(mediaBlocks), _logger, ct);

        var variables = new Dictionary<string, string>
        {
            ["cefrLevel"] = cefrLevel ?? "(not set)",
            ["skill"] = skill ?? "(not set)",
            ["subskill"] = subskill ?? "(not set)",
            ["title"] = currentTitle,
            ["bodyHtml"] = proseHtml,
            ["examples"] = JoinOrNone(ParseJsonArray(currentExamplesJson)),
            ["commonMistakes"] = JoinOrNone(ParseJsonArray(currentCommonMistakesJson)),
            ["remember"] = JoinOrNone(ParseJsonArray(currentRememberJson)),
            ["usageNotes"] = currentUsageNotes ?? "(none)",
            ["images"] = images.Count > 0
                ? "This Lesson already has an embedded image, attached below — inspect it for real; " +
                  "the fixed word list/examples/captions must match exactly what it actually shows."
                : currentBody.Contains("<img", StringComparison.Ordinal)
                    ? "This Lesson already has an embedded image (could not be read for inspection)."
                    : "No image embedded in this Lesson yet.",
            ["exercises"] = exercises.Count > 0
                ? string.Join("\n", exercises.Select(e => $"- [{e.ActivityType}] {e.Title}: {e.Description ?? "(no description)"}"))
                : "(no Exercises linked to this Lesson yet)",
            ["findingsText"] = findingsText,
        };

        var correlationId = Guid.NewGuid().ToString("N")[..16];
        AiRequest request;
        try
        {
            request = await _contextBuilder.BuildAsync(FeatureKeyAll, variables, ct);
        }
        catch (Exception ex) when (ex is AiConfigurationUnavailableException or TokenBudgetExceededException)
        {
            throw new LessonAiFixException($"Lesson AI Fix All is not available right now: {ex.Message}");
        }
        request = request with { ImageAttachments = images.Count > 0 ? images : null };

        var executed = await ExecuteWithRetryAsync(
            FeatureKeyAll, request, correlationId, r => TryParseFullFixOutput(r, out _) is not null, ct);
        var parsed = TryParseFullFixOutput(executed.ResponseJson, out var parseError)
            ?? throw new LessonAiFixException($"The AI fix response could not be parsed: {parseError}");

        // Splice the original media block back on by default — the AI only ever sees/edits the
        // prose (SplitBodyForFix above), so unless a needsAudio/needsImage regeneration replaces
        // it below, the existing media must survive unchanged. Mirrors ProposeFixAsync's identical
        // "sanitizedBody + mediaSuffix" shape; without this, any Lesson with embedded audio/image
        // silently lost its media block on every "Fix All" that didn't also regenerate media.
        var fixedBody = LessonHtmlSanitizer.Sanitize(parsed.Body) + mediaSuffix;
        var mediaRegenerated = false;
        LessonAiReviewFinding? skippedVideoFinding = null;

        if (parsed.NeedsVideo)
        {
            skippedVideoFinding = new LessonAiReviewFinding(
                "Media", "Warning", "This fix needs new video, which isn't supported yet.",
                parsed.VideoNote ?? "A human needs to produce/record this video content manually.");
        }

        if (parsed.NeedsAudio && !string.IsNullOrWhiteSpace(parsed.AudioScript))
        {
            GeneratedMediaAssetDto asset;
            try
            {
                asset = await _mediaService.GenerateAsync(
                    new GenerateMediaRequest("audio", parsed.AudioScript, Content: parsed.AudioScript),
                    createdByUserId: null, ct);
            }
            catch (GeneratedMediaGenerationException ex)
            {
                throw new LessonAiFixException($"Generating the new audio failed: {ex.Message}");
            }

            var transcript = System.Net.WebUtility.HtmlEncode(parsed.AudioScript);
            var audioHtml = $"<p><strong>🎧 Listen:</strong> play the audio, then check the transcript below if you need it.</p>\n"
                + $"<figure class=\"lesson-media\">\n<audio controls src=\"{asset.Url}\"></audio>\n"
                + $"<figcaption><details><summary>Show transcript</summary>{transcript}</details></figcaption>\n</figure>";
            fixedBody = ReplaceLessonMediaFigures(fixedBody, "<audio", audioHtml);
            mediaRegenerated = true;
        }

        if (parsed.NeedsImage && !string.IsNullOrWhiteSpace(parsed.ImagePrompt))
        {
            GeneratedMediaAssetDto asset;
            try
            {
                asset = await _mediaService.GenerateAsync(
                    new GenerateMediaRequest("image", parsed.ImagePrompt), createdByUserId: null, ct);
            }
            catch (GeneratedMediaGenerationException ex)
            {
                throw new LessonAiFixException($"Generating the new image failed: {ex.Message}");
            }

            // "One image per Lesson" policy (docs/architecture/2026-08-06-media-editor-and-single-
            // image-lessons-plan.md) — replace any existing embedded image rather than adding a
            // second one, avoiding the exact "image vs word-list mismatch" class of bug the AI
            // Review findings this feature exists to fix already call out.
            var imageHtml = $"<figure class=\"lesson-media\">\n<img src=\"{asset.Url}\" alt=\"\" />\n</figure>";
            fixedBody = ReplaceLessonMediaFigures(fixedBody, "<img", imageHtml);
            mediaRegenerated = true;
        }

        return new FixedLessonContent(
            parsed.Explanation, parsed.Title, fixedBody,
            JsonSerializer.Serialize(LessonHtmlSanitizer.SanitizeAll(parsed.Examples)),
            JsonSerializer.Serialize(LessonHtmlSanitizer.SanitizeAll(parsed.CommonMistakes)),
            JsonSerializer.Serialize(LessonHtmlSanitizer.SanitizeAll(parsed.Remember)),
            parsed.UsageNotes is null ? null : LessonHtmlSanitizer.Sanitize(parsed.UsageNotes),
            mediaRegenerated, executed.ProviderName, executed.ModelName, skippedVideoFinding);
    }

    /// <summary>Removes any existing <c>lesson-media</c> figure containing <paramref name="tagToMatch"/>
    /// (e.g. "&lt;audio" or "&lt;img") from <paramref name="body"/>, then appends
    /// <paramref name="newFigureHtml"/> — used so a regenerated audio/image replaces the old one
    /// instead of piling up a second copy.</summary>
    private static string ReplaceLessonMediaFigures(string body, string tagToMatch, string newFigureHtml)
    {
        var stripped = LessonMediaFigureRegex.Replace(
            body, m => m.Value.Contains(tagToMatch, StringComparison.Ordinal) ? "" : m.Value);
        return $"{stripped.TrimEnd()}\n{newFigureHtml}";
    }

    private static IEnumerable<string> ExtractMediaSrcs(string body)
    {
        foreach (Match m in Regex.Matches(body, "(?:src)=\"([^\"]+)\""))
            yield return m.Groups[1].Value;
    }

    private sealed record LessonAiFixAllOutput(
        string Explanation, string Title, string Body, List<string> Examples, List<string> CommonMistakes,
        List<string> Remember, string? UsageNotes, bool NeedsAudio, string? AudioScript,
        bool NeedsImage, string? ImagePrompt, bool NeedsVideo, string? VideoNote);

    private static LessonAiFixAllOutput? TryParseFullFixOutput(string rawResponse, out string? parseError)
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

            return new LessonAiFixAllOutput(
                explanation.Trim(), title.Trim(), body.Trim(),
                GetStringArray(root, "examples").ToList(),
                GetStringArray(root, "commonMistakes").ToList(),
                GetStringArray(root, "remember").ToList(),
                GetString(root, "usageNotes"),
                root.TryGetProperty("needsAudio", out var na) && na.ValueKind == JsonValueKind.True,
                GetString(root, "audioScript"),
                root.TryGetProperty("needsImage", out var ni) && ni.ValueKind == JsonValueKind.True,
                GetString(root, "imagePrompt"),
                root.TryGetProperty("needsVideo", out var nv) && nv.ValueKind == JsonValueKind.True,
                GetString(root, "videoNote"));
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
