using System.Text.Json;
using LinguaCoach.Application.Ai;
using LinguaCoach.Application.Exercises;
using LinguaCoach.Application.FormIo;
using LinguaCoach.Application.Media;
using LinguaCoach.Domain.Entities;
using LinguaCoach.Domain.Enums;
using LinguaCoach.Infrastructure.Ai;
using LinguaCoach.Infrastructure.Lessons;
using LinguaCoach.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace LinguaCoach.Infrastructure.Exercises;

/// <summary>
/// Proposes a targeted fix for one AI Review finding — see <see cref="IExerciseAiFixService"/>'s
/// doc comment for the preview-then-apply-via-existing-update-path shape. Mirrors
/// <see cref="LessonAiFixService"/>'s retry-once-on-bad-JSON pattern.
///
/// 2026-08-13 — hardened after a live incident: a "too short" Structure fix added two new radio
/// questions to a listening Exercise's schema with real answer options, but no matching
/// ScoringRulesJson entries at all (they'd never be gradeable) — and the new questions' content
/// ("ten past six", "a quarter past eight") didn't match the one recorded audio clip ("five
/// fifteen") at all, since the AI had no way to actually produce or verify new spoken audio. Two
/// guardrails now close this: (1) the proposal always carries a ScoringRulesJson that's verified
/// server-side to have a rule for every scorable component in the proposed schema — never applied
/// stale/mismatched; (2) the prompt explicitly forbids inventing new audio-dependent content, and a
/// finding that genuinely needs new audio comes back as <see cref="ExerciseAiFixProposal.RequiresManualWork"/>
/// with the schema/scoring left untouched and an explanation of what a human needs to do instead.
/// </summary>
public sealed class ExerciseAiFixService : IExerciseAiFixService
{
    public const string FeatureKey = "exercise_ai_fix";
    public const string FeatureKeyAll = "exercise_ai_fix_all";

    /// <summary>2026-08-14 — "Fix All"'s self-verification bound: how many total AI generation
    /// passes a single ProposeFullFixAsync call will make (the first pass, plus retries against the
    /// draft's own re-review findings). Found live: the model's own "explanation" text can claim a
    /// fix it didn't actually make (e.g. "added a third blank" while the returned schema still had
    /// only two) — trusting that text was never safe, so the draft is re-reviewed with the SAME
    /// audit used everywhere else, and fed back in for one corrective pass if it still finds
    /// something. Bounded, not unbounded, to keep cost/latency predictable.</summary>
    private const int MaxFixAllAttempts = 2;

    private readonly LinguaCoachDbContext _db;
    private readonly IAiContextBuilder _contextBuilder;
    private readonly AiExecutionService _aiExecution;
    private readonly IGeneratedMediaAssetService _mediaService;
    private readonly IAdminUpdateExerciseHandler _updateHandler;
    private readonly IExerciseAiReviewService _aiReviewService;
    private readonly ILogger<ExerciseAiFixService> _logger;

    public ExerciseAiFixService(
        LinguaCoachDbContext db,
        IAiContextBuilder contextBuilder,
        AiExecutionService aiExecution,
        IGeneratedMediaAssetService mediaService,
        IAdminUpdateExerciseHandler updateHandler,
        IExerciseAiReviewService aiReviewService,
        ILogger<ExerciseAiFixService> logger)
    {
        _db = db;
        _contextBuilder = contextBuilder;
        _aiExecution = aiExecution;
        _mediaService = mediaService;
        _updateHandler = updateHandler;
        _aiReviewService = aiReviewService;
        _logger = logger;
    }

    public async Task<ExerciseAiFixProposal> ProposeFixAsync(
        Guid exerciseId, ExerciseAiReviewFinding finding, CancellationToken ct = default)
    {
        var exercise = await _db.Exercises.FirstOrDefaultAsync(e => e.Id == exerciseId, ct)
            ?? throw new ExerciseAiFixException("This Exercise no longer exists.");

        var (schemaText, _, _) = ExerciseAiReviewService.ExtractSchemaTextAndImages(exercise.FormSchemaJson);
        var hasAudio = ExerciseAiReviewService.HasAudioContent(exercise.FormSchemaJson);
        // 2026-08-13 — resolved once up front (not just in the guardrail-override branch below) so
        // the model itself can see what the current recording actually says when it honestly
        // declines with requiresManualWork — its own suggestedAudioScript needs this to write a
        // full replacement script, not just the new content in isolation.
        var originalAudioScript = hasAudio ? await TryGetOriginalAudioScriptAsync(exercise.FormSchemaJson, ct) : null;

        var variables = new Dictionary<string, string>
        {
            ["title"] = exercise.Title,
            ["description"] = exercise.Description ?? "(none)",
            ["activityType"] = exercise.ActivityType,
            ["cefrLevel"] = exercise.CefrLevel ?? "(not set)",
            ["skill"] = exercise.Skill ?? "(not set)",
            ["subskill"] = exercise.Subskill ?? "(not set)",
            ["formSchemaJson"] = exercise.FormSchemaJson ?? "{}",
            ["scoringRulesJson"] = exercise.ScoringRulesJson ?? "{}",
            ["schemaText"] = schemaText,
            ["hasAudio"] = hasAudio ? "yes — this Exercise plays a fixed, already-recorded audio clip" : "no",
            ["originalAudioScript"] = originalAudioScript ?? "(not available — the current recording's original script could not be resolved)",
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
            throw new ExerciseAiFixException($"Exercise AI Fix is not available right now: {ex.Message}");
        }

        var executed = await ExecuteWithRetryAsync(request, correlationId, ct);
        var parsed = TryParseOutput(executed.ResponseJson, out var parseError)
            ?? throw new ExerciseAiFixException($"The AI fix response could not be parsed: {parseError}");

        if (parsed.RequiresManualWork)
        {
            // Defense in depth: never trust whatever the AI put in formSchemaJson/scoringRulesJson
            // for a manual-work response — force both back to the Exercise's current, known-good
            // values regardless of what the model returned.
            return new ExerciseAiFixProposal(
                exerciseId, parsed.Explanation, parsed.Title, parsed.Description,
                exercise.FormSchemaJson ?? "{}", exercise.ScoringRulesJson ?? "{}",
                RequiresManualWork: true, parsed.SuggestedAudioScript, executed.ProviderName, executed.ModelName);
        }

        // Unlike Lesson's fix (free HTML), Exercise's fix returns a complete Form.io schema — this
        // must be well-formed JSON before it's ever handed back to the admin/Apply flow, or Apply
        // would silently corrupt the Exercise's FormSchemaJson.
        try
        {
            using var _ = JsonDocument.Parse(parsed.FormSchemaJson);
        }
        catch (JsonException ex)
        {
            throw new ExerciseAiFixException($"The AI fix returned an invalid Form.io schema: {ex.Message}");
        }

        // 2026-08-13 — deterministic guardrail, not just a prompt instruction: found live (twice)
        // that the prompt's "don't invent new audio-dependent content" rule doesn't reliably stop
        // the model from adding new questions to a listening Exercise anyway (e.g. "what time does
        // the bus leave?" for audio that never said anything about a bus). Prompt instructions are
        // advisory at best — this check can't be talked out of firing. Any Exercise with a fixed
        // recorded clip that would gain new scorable questions is forced into manual-work,
        // discarding the AI's schema/scoring entirely, regardless of what it decided on its own.
        if (hasAudio)
        {
            var originalKeys = ExerciseAiReviewService.ExtractScorableComponentKeys(exercise.FormSchemaJson);
            var proposedKeys = ExerciseAiReviewService.ExtractScorableComponentKeys(parsed.FormSchemaJson);
            var newKeys = proposedKeys.Except(originalKeys).ToList();
            if (newKeys.Count > 0)
            {
                // The model already told us what it thought each new question should test (its own
                // labels + the correct answers it invented for them, best-effort parsed from its
                // otherwise-rejected scoringRulesJson) — reuse that as a starting draft for what the
                // replacement/extended recording needs to say, instead of leaving the admin with
                // nothing to work from.
                //
                // 2026-08-13 — regression: this draft used to be just a bullet list of WHAT the new
                // audio needs to establish ("Something establishing the answer X for: qN") — not
                // actual words a TTS engine (or a human) could read aloud, and it never included the
                // EXISTING recording's own content at all. Since regenerating audio always replaces
                // the whole clip (never appends), a script missing the original content would silently
                // drop it — reported live: the admin correctly noticed the draft "will generate the
                // same audio" wrong / couldn't actually be used. Fixed: prepend the asset's own
                // SourceText (the actual script that produced the CURRENT recording — the closest
                // thing to a transcript this app tracks) and phrase new content as real spoken
                // sentences, not descriptions.
                var suggestedScript = BuildSuggestedAudioScript(originalAudioScript, parsed.FormSchemaJson, parsed.ScoringRulesJson, newKeys);

                // 2026-08-13 — the model's discarded schema/scoring can still be offered for
                // one-click auto-apply once matching audio exists, but only if it's independently
                // safe to apply on its own merits: well-formed JSON and internally consistent
                // (every scorable component scored, no orphan rules) — the exact same bar the
                // normal path enforces below. If it fails that bar too, PendingFormSchemaJson stays
                // null and the admin only gets the manual script draft, no auto-apply option.
                string? pendingSchema = null;
                string? pendingScoring = null;
                if (IsConsistentSchemaAndScoring(parsed.FormSchemaJson, parsed.ScoringRulesJson))
                {
                    pendingSchema = SanitizeContentBlocks(parsed.FormSchemaJson);
                    pendingScoring = parsed.ScoringRulesJson;
                }

                return new ExerciseAiFixProposal(
                    exerciseId,
                    $"This Exercise has fixed, already-recorded audio — adding {newKeys.Count} more question(s) "
                    + "would require new spoken content that doesn't exist in the recording, which can't be "
                    + "safely auto-generated. A human needs to extend/re-record the audio to cover the additional "
                    + "content, then add matching questions manually."
                    + (suggestedScript is not null ? " A draft of what the new audio could say is below — review and correct it before recording anything." : "")
                    + (pendingSchema is not null ? " Accepting the script below will regenerate the audio to match and apply the new questions in one step." : "")
                    + $" (The AI's own attempted explanation: {parsed.Explanation})",
                    exercise.Title, exercise.Description,
                    exercise.FormSchemaJson ?? "{}", exercise.ScoringRulesJson ?? "{}",
                    RequiresManualWork: true, suggestedScript, executed.ProviderName, executed.ModelName,
                    pendingSchema, pendingScoring);
            }
        }

        try
        {
            using var _ = JsonDocument.Parse(parsed.ScoringRulesJson);
        }
        catch (JsonException ex)
        {
            throw new ExerciseAiFixException($"The AI fix returned invalid scoring rules: {ex.Message}");
        }

        // The hard guarantee: every scorable component in the proposed schema must have a matching
        // scoring rule, and vice versa — no orphan question, no orphan rule. This is what actually
        // prevents the live incident's class of bug, independent of whether the prompt is obeyed.
        var schemaKeys = ExerciseAiReviewService.ExtractScorableComponentKeys(parsed.FormSchemaJson);
        var scoredKeys = ExtractScoredComponentKeys(parsed.ScoringRulesJson);
        var missingScores = schemaKeys.Except(scoredKeys).ToList();
        var orphanScores = scoredKeys.Except(schemaKeys).ToList();
        if (missingScores.Count > 0 || orphanScores.Count > 0)
        {
            throw new ExerciseAiFixException(
                "The AI fix's proposed schema and scoring rules don't agree with each other "
                + (missingScores.Count > 0 ? $"(no scoring rule for: {string.Join(", ", missingScores)}) " : "")
                + (orphanScores.Count > 0 ? $"(scoring rule for a component that no longer exists: {string.Join(", ", orphanScores)}) " : "")
                + "— discarded rather than risk an unscoreable question. Try again or edit this Exercise manually.");
        }

        var sanitizedSchema = SanitizeContentBlocks(parsed.FormSchemaJson);

        return new ExerciseAiFixProposal(
            exerciseId, parsed.Explanation, parsed.Title, parsed.Description,
            sanitizedSchema, parsed.ScoringRulesJson,
            RequiresManualWork: false, SuggestedAudioScript: null, executed.ProviderName, executed.ModelName);
    }

    /// <summary>Non-throwing version of the schema/scoring consistency check the normal path
    /// enforces (well-formed JSON on both + every scorable component scored and vice versa) — used
    /// to decide whether the audio guardrail's discarded proposal is still safe to offer as a
    /// one-click pending apply once matching audio exists.</summary>
    private static bool IsConsistentSchemaAndScoring(string formSchemaJson, string scoringRulesJson)
    {
        try
        {
            using var _ = JsonDocument.Parse(formSchemaJson);
            using var __ = JsonDocument.Parse(scoringRulesJson);
        }
        catch (JsonException)
        {
            return false;
        }

        var schemaKeys = ExerciseAiReviewService.ExtractScorableComponentKeys(formSchemaJson);
        var scoredKeys = ExtractScoredComponentKeys(scoringRulesJson);
        return schemaKeys.SetEquals(scoredKeys);
    }

    public async Task<ExerciseAiFixAudioPreview> PreviewAudioFixAsync(Guid exerciseId, string script, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(script))
            throw new ExerciseAiFixException("The audio script can't be empty.");

        var exercise = await _db.Exercises.FirstOrDefaultAsync(e => e.Id == exerciseId, ct)
            ?? throw new ExerciseAiFixException("This Exercise no longer exists.");

        var assetId = await ResolveSingleAudioAssetIdAsync(exercise.FormSchemaJson, ct);

        RegeneratePreviewResultDto? preview;
        try
        {
            preview = await _mediaService.RegeneratePreviewAsync(assetId, script, ct);
        }
        catch (GeneratedMediaGenerationException ex)
        {
            throw new ExerciseAiFixException($"Generating the new audio failed: {ex.Message}");
        }
        if (preview is null)
            throw new ExerciseAiFixException("The Exercise's audio asset no longer exists.");

        return new ExerciseAiFixAudioPreview(assetId, preview.DataUrl, preview.ContentType);
    }

    public async Task<ExerciseDto> ConfirmAudioFixAsync(Guid exerciseId, ExerciseAiFixAudioConfirmRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.Script))
            throw new ExerciseAiFixException("The audio script can't be empty.");

        var exercise = await _db.Exercises.AsNoTracking().FirstOrDefaultAsync(e => e.Id == exerciseId, ct)
            ?? throw new ExerciseAiFixException("This Exercise no longer exists.");

        // Defense in depth: never trust a client-supplied schema/scoring pair blind — re-run the
        // exact consistency check ProposeFixAsync's normal path enforces, in case the request was
        // stale, tampered with, or hand-crafted against this endpoint directly.
        try
        {
            using var _ = JsonDocument.Parse(request.FormSchemaJson);
            using var __ = JsonDocument.Parse(request.ScoringRulesJson);
        }
        catch (JsonException ex)
        {
            throw new ExerciseAiFixException($"The pending schema/scoring is not valid JSON: {ex.Message}");
        }
        var schemaKeys = ExerciseAiReviewService.ExtractScorableComponentKeys(request.FormSchemaJson);
        var scoredKeys = ExtractScoredComponentKeys(request.ScoringRulesJson);
        var missingScores = schemaKeys.Except(scoredKeys).ToList();
        var orphanScores = scoredKeys.Except(schemaKeys).ToList();
        if (missingScores.Count > 0 || orphanScores.Count > 0)
        {
            throw new ExerciseAiFixException(
                "The pending schema and scoring rules don't agree with each other "
                + (missingScores.Count > 0 ? $"(no scoring rule for: {string.Join(", ", missingScores)}) " : "")
                + (orphanScores.Count > 0 ? $"(scoring rule for a component that no longer exists: {string.Join(", ", orphanScores)}) " : "")
                + "— discarded rather than risk an unscoreable question.");
        }

        // Confirm the already-generated preview first — if this fails, nothing about the Exercise
        // itself has changed yet.
        var confirmed = await _mediaService.RegenerateConfirmAsync(
            request.AssetId, new RegenerateConfirmRequest(request.DataUrl, request.Script, Content: request.Script), ct);
        if (confirmed is null)
            throw new ExerciseAiFixException("The Exercise's audio asset no longer exists.");

        var sanitizedSchema = SanitizeContentBlocks(request.FormSchemaJson);
        return await _updateHandler.HandleAsync(new UpdateExerciseCommand(
            exerciseId, exercise.Title, exercise.Description,
            sanitizedSchema, AnswerKeyJson: null, request.ScoringRulesJson, FeedbackPlanJson: null,
            exercise.CefrLevel, exercise.Skill, exercise.Subskill,
            DeserializeTags(exercise.ContextTagsJson), DeserializeTags(exercise.FocusTagsJson),
            exercise.DifficultyBand, exercise.EstimatedMinutes), ct);
    }

    // ── "Fix All with AI" — resolves every current finding in one call and materializes the result
    // as a brand-new, separate Exercise row, including regenerating audio from scratch when needed.
    // See IExerciseAiFixService.ProposeFullFixAsync's doc comment for why this is safe to do fully
    // automatically where the single-finding path (ProposeFixAsync above) has to bail to manual
    // work: a whole-exercise rewrite can narrate the WHOLE new schema coherently, so there's no
    // "old recording says X, new questions imply Y" mismatch to guard against. ──────────────────

    public async Task<ExerciseFullFixProposal> ProposeFullFixAsync(
        Guid exerciseId, IReadOnlyList<ExerciseAiReviewFinding> findings, CancellationToken ct = default)
    {
        if (findings.Count == 0)
            throw new ExerciseAiFixException("No findings to fix — run an AI Review first.");

        var exercise = await _db.Exercises.AsNoTracking().FirstOrDefaultAsync(e => e.Id == exerciseId, ct)
            ?? throw new ExerciseAiFixException("This Exercise no longer exists.");

        Exercise? draft = null;
        FixedContent? generated = null;
        var pendingFindings = findings;
        IReadOnlyList<ExerciseAiReviewFinding> remainingFindings = [];
        var verified = false;

        for (var attempt = 1; attempt <= MaxFixAllAttempts; attempt++)
        {
            var baseline = draft is null
                ? (exercise.Title, exercise.Description, exercise.FormSchemaJson, exercise.ScoringRulesJson)
                : (draft.Title, draft.Description, draft.FormSchemaJson, draft.ScoringRulesJson);

            try
            {
                generated = await GenerateFixedContentAsync(
                    baseline.Item1, baseline.Item2, exercise.ActivityType, exercise.CefrLevel, exercise.Skill,
                    exercise.Subskill, baseline.Item3, baseline.Item4, pendingFindings, ct);
            }
            catch (ExerciseAiFixException ex) when (
                ex.Message.Contains("don't agree with each other", StringComparison.Ordinal) && attempt < MaxFixAllAttempts)
            {
                // 2026-08-17 — the model's own schema/scoring output was internally inconsistent
                // (a generation defect the hard validation above correctly refused to persist, not
                // a genuine unresolved review finding). Rather than aborting the whole Fix All over
                // one bad generation, spend the retry budget on a corrective pass that names the
                // exact mismatch, same as the self-verification retry below does for real findings.
                pendingFindings = [new ExerciseAiReviewFinding(
                    "Structure", "Critical",
                    "Your previous attempt's formSchemaJson and scoringRulesJson did not match.", ex.Message)];
                continue;
            }
            catch (ExerciseAiFixException) when (draft is not null)
            {
                // Retry budget exhausted (or the mismatch recurred) but an earlier attempt already
                // produced a usable, persisted draft — surface that draft with whatever its own
                // self-verification still found, rather than discarding real progress over the
                // final attempt's bad output.
                break;
            }

            // 2026-08-14 — this path builds/updates the Exercise directly rather than going through
            // IAdminUpdateExerciseHandler, so AnswerKeyJson/FeedbackPlanJson must be derived from
            // the freshly-generated ScoringRulesJson here too — see ExerciseScoringDerivation's own
            // doc comment for the live bug this fixes (a "missing answer key" diagnostic firing on
            // a replacement that plainly had one).
            var rules = FormIoQuizAnnotationCodec.ParseScoringRules(generated.ScoringRulesJson);
            var answerKeyJson = ExerciseScoringDerivation.DeriveAnswerKeyJson(rules);
            var feedbackPlanJson = ExerciseScoringDerivation.DeriveFeedbackPlanJson(rules);

            if (draft is null)
            {
                var instructions = FormIoInstructionsExtractor.Extract(generated.FormSchemaJson);
                if (string.IsNullOrWhiteSpace(instructions))
                    instructions = FormIoInstructionsExtractor.Extract(exercise.FormSchemaJson);
                if (string.IsNullOrWhiteSpace(instructions))
                    instructions = generated.Title;

                try
                {
                    draft = new Exercise(
                        generated.Title, instructions, exercise.ActivityType, exercise.RendererType, ExerciseSourceMode.Manual,
                        generated.Description, exercise.PatternKey, generated.FormSchemaJson, answerKeyJson, generated.ScoringRulesJson,
                        feedbackPlanJson, exercise.CefrLevel, exercise.Skill, exercise.Subskill,
                        exercise.ContextTagsJson, exercise.FocusTagsJson, exercise.DifficultyBand, exercise.EstimatedMinutes,
                        exercise.LessonId, generationProvider: generated.Provider, generationModel: generated.Model);
                }
                catch (ArgumentException ex)
                {
                    throw new ExerciseAiFixException($"The AI fix produced an invalid Exercise: {ex.Message}");
                }

                // Archived immediately — hidden from the normal Exercises list until the admin
                // explicitly confirms or discards it via the Exercise Audit page.
                draft.Archive();
                _db.Exercises.Add(draft);
            }
            else
            {
                draft.UpdateDraft(
                    generated.Title, generated.Description, generated.FormSchemaJson, answerKeyJson,
                    generated.ScoringRulesJson, feedbackPlanJson, draft.CefrLevel, draft.Skill, draft.Subskill,
                    draft.ContextTagsJson, draft.FocusTagsJson, draft.DifficultyBand, draft.EstimatedMinutes);
            }
            await _db.SaveChangesAsync(ct);

            // Self-verification: don't trust the model's own "explanation" text — re-run the exact
            // same AI Review audit against what was actually persisted. If it still finds something
            // and attempts remain, feed those findings back in for one corrective pass.
            //
            // 2026-08-14 — "resolved" is judged by the review's own Verdict ("Pass" only if there
            // are no Critical/Warning findings — the same bar the review prompt itself uses, see
            // ExerciseAiReviewContent), not by an empty findings list. A pure-Suggestion finding
            // (e.g. "could include an even wider variety of examples") is optional polish with no
            // natural stopping point — requiring literally zero findings meant the retry loop (and
            // an admin re-clicking Fix All) could keep growing an already-correct Exercise forever,
            // chasing a goalpost that never resolves. Only a genuine Critical/Warning problem drives
            // the retry; Suggestions are still surfaced to the admin, just not treated as blocking.
            var review = await TryReviewDraftAsync(draft.Id, ct);
            if (review is null)
            {
                verified = false;
                remainingFindings = [];
                break;
            }
            verified = true;
            remainingFindings = review.Findings;
            if (review.Verdict == "Pass") break;
            // Feed back only the blocking findings — re-litigating an already-accepted Suggestion
            // alongside them risks the corrective pass "fixing" it into a Critical/Warning problem.
            var blocking = remainingFindings.Where(f => f.Severity != "Suggestion").ToList();
            pendingFindings = blocking.Count > 0 ? blocking : remainingFindings;
        }

        var dto = ExerciseMappers.ToDto(draft!, links: []);
        var final = generated!;
        return new ExerciseFullFixProposal(
            exerciseId, dto, final.Explanation, final.AudioRegenerated, final.Provider, final.Model,
            AllIssuesResolved: verified && remainingFindings.All(f => f.Severity == "Suggestion"), remainingFindings);
    }

    /// <summary>Re-reviews the draft with the same on-demand AI Review every Exercise gets (see
    /// <see cref="IExerciseAiReviewService"/>) — the only trustworthy check for whether a "Fix All"
    /// pass actually resolved everything, since the model's own "explanation" text is not
    /// verified against what it actually returned. Returns null (verification skipped, not
    /// failed) if the review call itself fails — never blocks the fix over that.</summary>
    private async Task<ExerciseAiReviewResult?> TryReviewDraftAsync(Guid draftId, CancellationToken ct)
    {
        try
        {
            return await _aiReviewService.ReviewAsync(draftId, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Fix All's self-verification review failed for draft {DraftId}; proceeding unverified.", draftId);
            return null;
        }
    }

    private sealed record FixedContent(
        string Explanation, string Title, string? Description, string FormSchemaJson, string ScoringRulesJson,
        bool AudioRegenerated, string Provider, string? Model);

    /// <summary>One AI generation pass for "Fix All": resolves <paramref name="findings"/> against
    /// the given current content, validates the result, and regenerates audio from scratch when the
    /// model says it's needed. Stateless — the caller decides whether the result becomes a new
    /// Exercise or updates an existing draft, and whether to call this again with a fresh set of
    /// findings (the self-verification retry in <see cref="ProposeFullFixAsync"/>).</summary>
    private async Task<FixedContent> GenerateFixedContentAsync(
        string currentTitle, string? currentDescription, string activityType, string? cefrLevel, string? skill,
        string? subskill, string? currentFormSchemaJson, string? currentScoringRulesJson,
        IReadOnlyList<ExerciseAiReviewFinding> findings, CancellationToken ct)
    {
        var (schemaText, _, _) = ExerciseAiReviewService.ExtractSchemaTextAndImages(currentFormSchemaJson);
        var hasAudio = ExerciseAiReviewService.HasAudioContent(currentFormSchemaJson);
        var originalAudioScript = hasAudio ? await TryGetOriginalAudioScriptAsync(currentFormSchemaJson, ct) : null;
        var findingsText = string.Join("\n\n", findings.Select((f, i) =>
            $"{i + 1}. [{f.Category}/{f.Severity}] {f.Summary}" + (f.Detail is not null ? $"\n   {f.Detail}" : "")));

        var variables = new Dictionary<string, string>
        {
            ["title"] = currentTitle,
            ["description"] = currentDescription ?? "(none)",
            ["activityType"] = activityType,
            ["cefrLevel"] = cefrLevel ?? "(not set)",
            ["skill"] = skill ?? "(not set)",
            ["subskill"] = subskill ?? "(not set)",
            ["formSchemaJson"] = currentFormSchemaJson ?? "{}",
            ["scoringRulesJson"] = currentScoringRulesJson ?? "{}",
            ["schemaText"] = schemaText,
            ["hasAudio"] = hasAudio ? "yes — this Exercise plays a fixed, already-recorded audio clip" : "no",
            ["originalAudioScript"] = originalAudioScript ?? "(not available — the current recording's original script could not be resolved)",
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
            throw new ExerciseAiFixException($"Exercise AI Fix All is not available right now: {ex.Message}");
        }

        var executed = await ExecuteWithRetryAsync(
            FeatureKeyAll, request, correlationId, r => TryParseFullFixOutput(r, out _) is not null, ct);
        var parsed = TryParseFullFixOutput(executed.ResponseJson, out var parseError)
            ?? throw new ExerciseAiFixException($"The AI fix response could not be parsed: {parseError}");

        try
        {
            using var _ = JsonDocument.Parse(parsed.FormSchemaJson);
            using var __ = JsonDocument.Parse(parsed.ScoringRulesJson);
        }
        catch (JsonException ex)
        {
            throw new ExerciseAiFixException($"The AI fix returned invalid JSON: {ex.Message}");
        }

        var schemaKeys = ExerciseAiReviewService.ExtractScorableComponentKeys(parsed.FormSchemaJson);
        var scoredKeys = ExtractScoredComponentKeys(parsed.ScoringRulesJson);
        var missingScores = schemaKeys.Except(scoredKeys).ToList();
        var orphanScores = scoredKeys.Except(schemaKeys).ToList();
        if (missingScores.Count > 0 || orphanScores.Count > 0)
        {
            throw new ExerciseAiFixException(
                "The AI fix's proposed schema and scoring rules don't agree with each other "
                + (missingScores.Count > 0 ? $"(no scoring rule for: {string.Join(", ", missingScores)}) " : "")
                + (orphanScores.Count > 0 ? $"(scoring rule for a component that no longer exists: {string.Join(", ", orphanScores)}) " : "")
                + "— discarded rather than risk an unscoreable question. Try again or use the per-finding fix instead.");
        }

        var fixedSchema = SanitizeContentBlocks(parsed.FormSchemaJson);
        var audioRegenerated = false;

        if (parsed.NeedsAudio)
        {
            if (string.IsNullOrWhiteSpace(parsed.AudioScript))
                throw new ExerciseAiFixException("The AI fix said new audio is needed but did not provide a script.");

            // Same restriction as PreviewAudioFixAsync for the "replace an existing clip" case —
            // only a single, unambiguous existing audio clip can be safely swapped out (more than
            // one is ambiguous — which one would the new script even replace?). 2026-08-14 — an
            // Exercise with NO existing audio is no longer unsupported: this is a brand-new
            // Exercise-shaped clip with nothing to conflict with, so it's safe to generate one from
            // scratch and embed it as a new audio_player component.
            var existingSrcs = ExerciseAiReviewService.ExtractAudioSrcs(currentFormSchemaJson).Distinct().ToList();
            if (existingSrcs.Count > 1)
            {
                throw new ExerciseAiFixException(
                    "This fix needs new audio, but this Exercise embeds more than one audio clip — automated regeneration isn't supported for that yet. Use the per-finding fix instead.");
            }

            GeneratedMediaAssetDto asset;
            try
            {
                asset = await _mediaService.GenerateAsync(
                    new GenerateMediaRequest("audio", parsed.AudioScript, Content: parsed.AudioScript),
                    createdByUserId: null, ct);
            }
            catch (GeneratedMediaGenerationException ex)
            {
                throw new ExerciseAiFixException($"Generating the new audio failed: {ex.Message}");
            }

            fixedSchema = existingSrcs.Count == 1
                ? fixedSchema.Replace(existingSrcs[0], asset.Url)
                : InsertAudioComponent(fixedSchema, asset.Url);
            audioRegenerated = true;
        }

        return new FixedContent(
            parsed.Explanation, parsed.Title, parsed.Description, fixedSchema, parsed.ScoringRulesJson,
            audioRegenerated, executed.ProviderName, executed.ModelName);
    }

    public async Task<ExerciseDto> ConfirmFullFixAsync(Guid originalExerciseId, Guid draftExerciseId, CancellationToken ct = default)
    {
        var original = await _db.Exercises.FirstOrDefaultAsync(e => e.Id == originalExerciseId, ct)
            ?? throw new ExerciseAiFixException("The original Exercise no longer exists.");
        var draft = await _db.Exercises.FirstOrDefaultAsync(e => e.Id == draftExerciseId, ct)
            ?? throw new ExerciseAiFixException("The proposed replacement Exercise no longer exists — propose the fix again.");

        var links = await _db.ModuleExerciseLinks.Where(l => l.ExerciseId == originalExerciseId).ToListAsync(ct);
        foreach (var link in links)
            link.RepointExercise(draftExerciseId);

        // A live Module's Exercise shouldn't regress to PendingReview just because the admin
        // accepted an AI-proposed swap for it — carry the original's Approved status over. Any
        // other status (PendingReview/Rejected) leaves the draft as the PendingReview it already is.
        if (original.ReviewStatus == AdminReviewStatus.Approved)
            draft.Approve(reviewedByUserId: null, notes: $"Auto-approved — AI Fix All replacement for '{original.Title}'.");

        draft.Unarchive();
        original.Archive();
        await _db.SaveChangesAsync(ct);

        var draftLinks = await _db.ExerciseResourceLinks.Where(l => l.ExerciseId == draftExerciseId).ToListAsync(ct);
        return ExerciseMappers.ToDto(draft, draftLinks);
    }

    public async Task DiscardFullFixAsync(Guid draftExerciseId, CancellationToken ct = default)
    {
        var draft = await _db.Exercises.FirstOrDefaultAsync(e => e.Id == draftExerciseId, ct)
            ?? throw new ExerciseAiFixException("The proposed replacement Exercise no longer exists.");
        if (!draft.IsArchived)
            throw new ExerciseAiFixException("This Exercise is already live — it can't be discarded.");

        // Best-effort: delete the audio asset generated for this draft, if any, so repeated
        // Fix All attempts on the same Exercise don't pile up orphan Media Library rows. Never
        // blocks the discard itself.
        try
        {
            var srcs = ExerciseAiReviewService.ExtractAudioSrcs(draft.FormSchemaJson).Distinct().ToList();
            if (srcs.Count == 1)
            {
                var asset = await _mediaService.GetByUrlAsync(srcs[0], ct);
                if (asset is not null) await _mediaService.DeleteAsync(asset.Id, ct);
            }
        }
        catch
        {
            // Never blocks the discard.
        }

        _db.Exercises.Remove(draft);
        await _db.SaveChangesAsync(ct);
    }

    private sealed record ExerciseAiFixAllOutput(
        string Explanation, string Title, string? Description, string FormSchemaJson, string ScoringRulesJson,
        bool NeedsAudio, string? AudioScript);

    private static ExerciseAiFixAllOutput? TryParseFullFixOutput(string rawResponse, out string? parseError)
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
            var formSchemaJson = GetRawJson(root, "formSchemaJson");
            var scoringRulesJson = GetRawJson(root, "scoringRulesJson");
            var needsAudio = root.TryGetProperty("needsAudio", out var needsAudioEl) && needsAudioEl.ValueKind == JsonValueKind.True;

            if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(explanation)
                || string.IsNullOrWhiteSpace(formSchemaJson) || string.IsNullOrWhiteSpace(scoringRulesJson))
            {
                parseError = "Response is missing a non-empty 'title', 'explanation', 'formSchemaJson', or 'scoringRulesJson'.";
                return null;
            }

            return new ExerciseAiFixAllOutput(
                explanation.Trim(), title.Trim(), GetString(root, "description"),
                formSchemaJson, scoringRulesJson, needsAudio, GetString(root, "audioScript"));
        }
    }

    private static IReadOnlyList<string>? DeserializeTags(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<string>>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Best-effort fetch of the Exercise's existing audio's own SourceText (the script
    /// that produced the CURRENT recording) — used to seed the suggested-audio-script draft with
    /// the original content, so it reads as a full replacement script rather than an addendum that
    /// would silently drop everything the current recording already says. Never throws — a missing/
    /// unresolvable asset just means the draft starts from nothing, same as before this existed.</summary>
    private async Task<string?> TryGetOriginalAudioScriptAsync(string? formSchemaJson, CancellationToken ct)
    {
        try
        {
            var srcs = ExerciseAiReviewService.ExtractAudioSrcs(formSchemaJson).Distinct().ToList();
            if (srcs.Count != 1) return null;
            var asset = await _mediaService.GetByUrlAsync(srcs[0], ct);
            return string.IsNullOrWhiteSpace(asset?.SourceText) ? null : asset.SourceText;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Resolves the single <c>GeneratedMediaAsset</c> backing this Exercise's embedded
    /// audio. Throws if there's no audio, or more than one distinct audio src (ambiguous — which
    /// one would the new script even replace?), or the src doesn't resolve to a known asset (e.g. a
    /// manually-uploaded file with no matching row).</summary>
    private async Task<Guid> ResolveSingleAudioAssetIdAsync(string? formSchemaJson, CancellationToken ct)
    {
        var srcs = ExerciseAiReviewService.ExtractAudioSrcs(formSchemaJson).Distinct().ToList();
        if (srcs.Count == 0)
            throw new ExerciseAiFixException("This Exercise has no embedded audio to regenerate.");
        if (srcs.Count > 1)
            throw new ExerciseAiFixException("This Exercise embeds more than one audio clip — automated regeneration isn't supported for that yet.");

        var asset = await _mediaService.GetByUrlAsync(srcs[0], ct)
            ?? throw new ExerciseAiFixException("This Exercise's audio isn't a generated asset this tool can regenerate (e.g. it was manually uploaded).");
        return asset.Id;
    }

    private static HashSet<string> ExtractScoredComponentKeys(string scoringRulesJson)
    {
        var keys = new HashSet<string>();
        try
        {
            using var doc = JsonDocument.Parse(scoringRulesJson);
            if (doc.RootElement.TryGetProperty("components", out var components) && components.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in components.EnumerateObject()) keys.Add(prop.Name);
            }
        }
        catch (JsonException)
        {
            // Already validated well-formed by the caller before this is invoked.
        }
        return keys;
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

            // Retry exactly once on bad/invalid JSON, same as LessonAiFixService/AiLessonGenerationService.
            return await _aiExecution.ExecuteWithMetaAsync(featureKey, request, studentProfileId: null, correlationId, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Exercise AI Fix call failed. FeatureKey={FeatureKey} CorrelationId={CorrelationId}", featureKey, correlationId);
            throw new ExerciseAiFixException($"The AI fix call failed: {ex.Message}");
        }
    }

    /// <summary>2026-08-14 — embeds a brand-new audio clip into a schema that has none yet, as a
    /// content component matching the exact shape every other Exercise's audio embed already uses
    /// (see e.g. ExerciseAiReviewService.HasAudioContent/ExtractAudioSrcs, which look for this same
    /// &lt;audio&gt; tag). Inserted right after the "instructions" component if one exists (matching
    /// where every hand-authored/generated Exercise already puts its own audio_player), otherwise at
    /// the very start. Falls back to appending the raw component list unchanged if the schema can't
    /// be parsed (defensive only — the caller already validated it well-formed).</summary>
    private static string InsertAudioComponent(string formSchemaJson, string audioUrl)
    {
        try
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(formSchemaJson) is not System.Text.Json.Nodes.JsonObject root
                || root["components"] is not System.Text.Json.Nodes.JsonArray components)
                return formSchemaJson;

            var audioComponent = new System.Text.Json.Nodes.JsonObject
            {
                ["key"] = "audio_player",
                ["html"] = $"<figure class=\"lesson-media\"><audio controls=\"\" src=\"{audioUrl}\"></audio></figure>",
                ["type"] = "content",
                ["input"] = false,
                ["tableView"] = false,
                ["label"] = "Content",
            };

            var instructionsIndex = -1;
            for (var i = 0; i < components.Count; i++)
            {
                if (components[i] is System.Text.Json.Nodes.JsonObject co
                    && co["key"] is System.Text.Json.Nodes.JsonValue kv && kv.TryGetValue<string>(out var k) && k == "instructions")
                {
                    instructionsIndex = i;
                    break;
                }
            }
            components.Insert(instructionsIndex >= 0 ? instructionsIndex + 1 : 0, audioComponent);

            return root.ToJsonString();
        }
        catch (System.Text.Json.JsonException)
        {
            return formSchemaJson; // already validated well-formed by the caller; defensive only
        }
    }

    /// <summary>Defense in depth: sanitize any content/htmlelement component's html the AI
    /// returned, same as Lesson's body sanitization, in case the AI introduced a script tag or
    /// similar — the Form.io renderer already controls what's rendered, but this Exercise's schema
    /// is persisted and re-rendered in the admin builder too.</summary>
    private static string SanitizeContentBlocks(string formSchemaJson)
    {
        try
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(formSchemaJson);
            if (node is null) return formSchemaJson;
            SanitizeNode(node);
            return node.ToJsonString();
        }
        catch (JsonException)
        {
            return formSchemaJson; // already validated well-formed by the caller; defensive only
        }
    }

    private static void SanitizeNode(System.Text.Json.Nodes.JsonNode node)
    {
        if (node is System.Text.Json.Nodes.JsonObject obj)
        {
            var type = obj.TryGetPropertyValue("type", out var typeNode) ? typeNode?.GetValue<string>() : null;
            if (type is "content" or "htmlelement" && obj.TryGetPropertyValue("html", out var htmlNode)
                && htmlNode is not null)
            {
                obj["html"] = LessonHtmlSanitizer.Sanitize(htmlNode.GetValue<string>());
            }
            foreach (var prop in obj)
            {
                if (prop.Value is not null) SanitizeNode(prop.Value);
            }
        }
        else if (node is System.Text.Json.Nodes.JsonArray arr)
        {
            foreach (var item in arr)
            {
                if (item is not null) SanitizeNode(item);
            }
        }
    }

    private sealed record ExerciseAiFixOutput(
        string Explanation, string Title, string? Description, string FormSchemaJson, string ScoringRulesJson,
        bool RequiresManualWork, string? SuggestedAudioScript);

    /// <summary>Best-effort draft of a FULL replacement script for the Exercise's audio.
    ///
    /// 2026-08-13 — regression: for a gap_fill Exercise (the actual live case reported), new
    /// questions are new BLANKS inside the SAME single "gapFillCloze" component (a "template" string
    /// with "{{key}}" tokens — see GapFillClozeComponent's own doc comment), not separate top-level
    /// components with their own "label". The old flat, non-recursive label walker below found no
    /// label for those keys and fell back to the raw key name, producing garbage like "q2? 6:30."
    /// instead of real spoken text. Fixed: prefer reconstructing straight from the cloze template
    /// (substituting every "{{key}}" with its correct answer) when one covers the new keys — this
    /// naturally reproduces a coherent, natural sentence for old AND new content in one shot, since
    /// the AI extended the SAME template rather than writing disconnected fragments. Falls back to
    /// the label+answer sentence approach (now recursive, for nested containers) only when no cloze
    /// component covers the new keys.</summary>
    private static string? BuildSuggestedAudioScript(string? originalScript, string proposedFormSchemaJson, string proposedScoringRulesJson, IReadOnlyCollection<string> newKeys)
    {
        var clozeScript = TryBuildGapFillClozeScript(proposedFormSchemaJson, proposedScoringRulesJson, newKeys);
        if (clozeScript is not null)
        {
            return "DRAFT — unverified, review before recording. Full replacement script, reconstructed by filling "
                + "in the exercise's own gap-fill template with each blank's correct answer — re-check it still "
                + "reads naturally and matches how the current recording actually phrased things before recording "
                + "anything:\n\n" + clozeScript;
        }

        var answersByKey = new Dictionary<string, string>();
        try
        {
            using var scoringDoc = JsonDocument.Parse(proposedScoringRulesJson);
            if (scoringDoc.RootElement.TryGetProperty("components", out var components) && components.ValueKind == JsonValueKind.Object)
            {
                foreach (var key in newKeys)
                {
                    if (!components.TryGetProperty(key, out var rule)) continue;
                    var answer = rule.TryGetProperty("correctAnswer", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(answer)) answersByKey[key] = answer!;
                }
            }
        }
        catch (JsonException)
        {
            // Tolerated — this data is a bonus hint, not load-bearing.
        }

        var labelsByKey = new Dictionary<string, string>();
        try
        {
            using var schemaDoc = JsonDocument.Parse(proposedFormSchemaJson);
            if (schemaDoc.RootElement.TryGetProperty("components", out var components) && components.ValueKind == JsonValueKind.Array)
            {
                CollectLabelsByKey(components, newKeys, labelsByKey);
            }
        }
        catch (JsonException)
        {
            return null;
        }

        // Real spoken sentences (a question stated, then its answer) — not a description of what
        // audio "should establish". Still a rough draft (the model's own invented answers, not
        // verified against anything real), but these are actual words a TTS engine or a human
        // narrator can read aloud as-is, unlike the old bullet-point hints.
        var newSentences = newKeys
            .Where(k => labelsByKey.ContainsKey(k) || answersByKey.ContainsKey(k))
            .Select(k => answersByKey.TryGetValue(k, out var ans)
                ? $"{labelsByKey.GetValueOrDefault(k, k).TrimEnd('?', '.', ' ')}? {ans}."
                : $"[new spoken content needed for: {labelsByKey.GetValueOrDefault(k, k)}]")
            .ToList();
        if (newSentences.Count == 0 && originalScript is null) return null;

        var fullScript = string.Join(" ", new[] { originalScript?.Trim() }.Concat(newSentences).Where(s => !string.IsNullOrWhiteSpace(s)));

        return (originalScript is not null
            ? "DRAFT — unverified, review before recording. Full replacement script (starts with what the current recording already says, plus new sentences for the new questions):\n\n"
            : "DRAFT — unverified, review before recording. This Exercise's current audio asset couldn't be resolved automatically, so this draft is ONLY the new content — "
              + "you MUST prepend what the current recording already says yourself before using this as a replacement script:\n\n")
            + fullScript;
    }

    /// <summary>Recursively collects each requested key's "label" (mirrors the traversal shape of
    /// <see cref="ExerciseAiReviewService"/>'s ContainsAudioTag/CollectScorableKeys) — the old
    /// version only looked at top-level components, silently missing any new question nested inside
    /// a panel/columns container.</summary>
    private static void CollectLabelsByKey(JsonElement components, IReadOnlyCollection<string> wantedKeys, Dictionary<string, string> labelsByKey)
    {
        foreach (var component in components.EnumerateArray())
        {
            if (component.TryGetProperty("key", out var keyEl) && keyEl.ValueKind == JsonValueKind.String)
            {
                var key = keyEl.GetString()!;
                if (wantedKeys.Contains(key) && component.TryGetProperty("label", out var labelEl) && labelEl.ValueKind == JsonValueKind.String)
                    labelsByKey[key] = labelEl.GetString()!;
            }

            foreach (var containerProp in new[] { "components", "columns", "rows" })
            {
                if (!component.TryGetProperty(containerProp, out var nested) || nested.ValueKind != JsonValueKind.Array) continue;
                foreach (var child in nested.EnumerateArray())
                {
                    if (child.ValueKind == JsonValueKind.Object && child.TryGetProperty("components", out var childComponents)
                        && childComponents.ValueKind == JsonValueKind.Array)
                        CollectLabelsByKey(childComponents, wantedKeys, labelsByKey);
                    if (child.ValueKind == JsonValueKind.Array)
                        CollectLabelsByKey(child, wantedKeys, labelsByKey);
                }
            }
        }
    }

    /// <summary>If a "gapFillCloze" component's blanks cover any of <paramref name="newKeys"/>,
    /// reconstructs the full narration by substituting every "{{key}}" token in its "template" with
    /// that key's correct answer from <paramref name="scoringRulesJson"/> — covering EVERY blank in
    /// that template (old and new alike), since the AI extended the same template rather than
    /// writing the new content as a separate fragment. Returns null if no cloze component covers any
    /// new key, or on any parse failure (tolerant — this is a best-effort draft, never load-bearing).</summary>
    private static string? TryBuildGapFillClozeScript(string formSchemaJson, string scoringRulesJson, IReadOnlyCollection<string> newKeys)
    {
        try
        {
            using var schemaDoc = JsonDocument.Parse(formSchemaJson);
            if (!schemaDoc.RootElement.TryGetProperty("components", out var components) || components.ValueKind != JsonValueKind.Array)
                return null;
            var found = FindGapFillClozeCovering(components, newKeys);
            if (found is null) return null;
            var (template, blankKeys) = found.Value;

            using var scoringDoc = JsonDocument.Parse(scoringRulesJson);
            if (!scoringDoc.RootElement.TryGetProperty("components", out var scoringComponents) || scoringComponents.ValueKind != JsonValueKind.Object)
                return null;

            var result = template;
            foreach (var key in blankKeys)
            {
                var replacement = $"[{key}]";
                if (scoringComponents.TryGetProperty(key, out var rule))
                {
                    if (rule.TryGetProperty("correctAnswer", out var ans) && ans.ValueKind == JsonValueKind.String
                        && !string.IsNullOrWhiteSpace(ans.GetString()))
                    {
                        replacement = ans.GetString()!;
                    }
                    else if (rule.TryGetProperty("correctAnswers", out var answers) && answers.ValueKind == JsonValueKind.Array
                        && answers.GetArrayLength() > 0 && answers[0].ValueKind == JsonValueKind.String)
                    {
                        replacement = answers[0].GetString() ?? replacement;
                    }
                }
                result = result.Replace("{{" + key + "}}", replacement);
            }
            return result.Replace("\r\n", " ").Replace("\n", " ").Trim();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static (string Template, List<string> BlankKeys)? FindGapFillClozeCovering(JsonElement components, IReadOnlyCollection<string> newKeys)
    {
        foreach (var component in components.EnumerateArray())
        {
            var type = component.TryGetProperty("type", out var typeEl) && typeEl.ValueKind == JsonValueKind.String ? typeEl.GetString() : null;
            if (type == "gapFillCloze"
                && component.TryGetProperty("template", out var templateEl) && templateEl.ValueKind == JsonValueKind.String
                && component.TryGetProperty("blanks", out var blanksEl) && blanksEl.ValueKind == JsonValueKind.Array)
            {
                var blankKeys = blanksEl.EnumerateArray()
                    .Select(b => b.TryGetProperty("key", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString() : null)
                    .Where(k => k is not null)
                    .Select(k => k!)
                    .ToList();
                if (blankKeys.Any(newKeys.Contains))
                    return (templateEl.GetString()!, blankKeys);
            }

            foreach (var containerProp in new[] { "components", "columns", "rows" })
            {
                if (!component.TryGetProperty(containerProp, out var nested) || nested.ValueKind != JsonValueKind.Array) continue;
                foreach (var child in nested.EnumerateArray())
                {
                    if (child.ValueKind == JsonValueKind.Object && child.TryGetProperty("components", out var childComponents)
                        && childComponents.ValueKind == JsonValueKind.Array)
                    {
                        var found = FindGapFillClozeCovering(childComponents, newKeys);
                        if (found is not null) return found;
                    }
                    if (child.ValueKind == JsonValueKind.Array)
                    {
                        var found = FindGapFillClozeCovering(child, newKeys);
                        if (found is not null) return found;
                    }
                }
            }
        }
        return null;
    }

    private static ExerciseAiFixOutput? TryParseOutput(string rawResponse, out string? parseError)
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
            var requiresManualWork = root.TryGetProperty("requiresManualWork", out var manualEl)
                && manualEl.ValueKind == JsonValueKind.True;

            if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(explanation))
            {
                parseError = "Response is missing a non-empty 'title' or 'explanation'.";
                return null;
            }

            if (requiresManualWork)
            {
                // formSchemaJson/scoringRulesJson are ignored entirely for a manual-work response
                // (ProposeFixAsync forces the Exercise's own current values instead) — no need to
                // require or even parse them here.
                return new ExerciseAiFixOutput(
                    explanation.Trim(), title.Trim(), GetString(root, "description"), "", "", true,
                    GetString(root, "suggestedAudioScript"));
            }

            var formSchemaJson = GetRawJson(root, "formSchemaJson");
            var scoringRulesJson = GetRawJson(root, "scoringRulesJson");
            if (string.IsNullOrWhiteSpace(formSchemaJson) || string.IsNullOrWhiteSpace(scoringRulesJson))
            {
                parseError = "Response is missing a non-empty 'formSchemaJson' or 'scoringRulesJson' (and did not set requiresManualWork).";
                return null;
            }

            return new ExerciseAiFixOutput(
                explanation.Trim(), title.Trim(), GetString(root, "description"), formSchemaJson, scoringRulesJson, false, null);
        }
    }

    private static string? GetString(JsonElement root, string prop) =>
        root.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString()
            : null;

    /// <summary>The AI may return a JSON field either as a JSON string (escaped) or as a nested
    /// JSON object directly — accept both, always yielding a JSON string to persist.</summary>
    private static string? GetRawJson(JsonElement root, string prop)
    {
        if (!root.TryGetProperty(prop, out var el)) return null;
        return el.ValueKind switch
        {
            JsonValueKind.String => el.GetString(),
            JsonValueKind.Object or JsonValueKind.Array => el.GetRawText(),
            _ => null,
        };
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
