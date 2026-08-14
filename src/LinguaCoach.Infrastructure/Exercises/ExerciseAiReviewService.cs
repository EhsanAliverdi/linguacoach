using System.Text.Json;
using LinguaCoach.Application.Ai;
using LinguaCoach.Application.Exercises;
using LinguaCoach.Application.FormIo;
using LinguaCoach.Infrastructure.Ai;
using LinguaCoach.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace LinguaCoach.Infrastructure.Exercises;

/// <summary>
/// Runs an on-demand AI audit of an Exercise — see <see cref="IExerciseAiReviewService"/>'s doc
/// comment for scope. Extracts the Form.io schema's instructions/question text and any embedded
/// image bytes (for real visual inspection), pulls the parent Lesson's title/CEFR/skill for
/// context, sends them to whichever provider is configured for the `llm.exercise-review` category
/// via the same <see cref="AiExecutionService"/>/<see cref="IAiContextBuilder"/> pipeline every
/// other AI feature in this app uses, and persists the result as the Exercise's latest review.
/// </summary>
public sealed class ExerciseAiReviewService : IExerciseAiReviewService
{
    private const string FeatureKey = "exercise_ai_review";
    private static readonly JsonSerializerOptions CamelCaseJsonOptions =
        new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static readonly string[] KnownVerdicts = ["Pass", "NeedsWork", "Fail"];
    private static readonly string[] KnownCategories = ["Content", "Media", "Structure", "Style", "Pedagogy"];
    private static readonly string[] KnownSeverities = ["Critical", "Warning", "Suggestion"];

    private readonly LinguaCoachDbContext _db;
    private readonly IAiContextBuilder _contextBuilder;
    private readonly AiExecutionService _aiExecution;
    private readonly Application.Storage.IFileStorageService _storage;
    private readonly ILogger<ExerciseAiReviewService> _logger;

    public ExerciseAiReviewService(
        LinguaCoachDbContext db,
        IAiContextBuilder contextBuilder,
        AiExecutionService aiExecution,
        Application.Storage.IFileStorageService storage,
        ILogger<ExerciseAiReviewService> logger)
    {
        _db = db;
        _contextBuilder = contextBuilder;
        _aiExecution = aiExecution;
        _storage = storage;
        _logger = logger;
    }

    public async Task<ExerciseAiReviewResult> ReviewAsync(Guid exerciseId, CancellationToken ct = default)
    {
        var exercise = await _db.Exercises.FirstOrDefaultAsync(e => e.Id == exerciseId, ct)
            ?? throw new ExerciseAiReviewException("This Exercise no longer exists.");

        var lesson = await _db.Lessons.Where(l => l.Id == exercise.LessonId)
            .Select(l => new { l.Title, l.Body, l.ExamplesJson, l.CommonMistakesJson })
            .FirstOrDefaultAsync(ct);
        var lessonTitle = lesson?.Title ?? "(parent Lesson not found)";

        var instructions = FormIoInstructionsExtractor.Extract(exercise.FormSchemaJson);
        var (schemaText, imgSrcs, questionCount) = ExtractSchemaTextAndImages(exercise.FormSchemaJson);
        var images = await AiImageExtractionHelper.LoadImageAttachmentsFromLessonMediaAsync(
            _storage, imgSrcs, _logger, ct);
        // 2026-08-14 — schemaText deliberately never describes audio (see ExtractSchemaTextAndImages'
        // own doc comment), which used to leave the reviewer with no way to tell a genuinely
        // audio-less Exercise apart from one that plays a real embedded clip — it would see
        // instructions saying "listen to the audio above" either way and flag "no audio provided"
        // even when one was right there. Found live: this false positive kept an AI Fix All
        // replacement's self-verification from ever passing, since regenerating audio for the fix
        // never changed what the reviewer itself could see.
        var hasAudio = HasAudioContent(exercise.FormSchemaJson);

        var variables = new Dictionary<string, string>
        {
            ["title"] = exercise.Title,
            ["description"] = exercise.Description ?? "(none)",
            ["activityType"] = exercise.ActivityType,
            ["cefrLevel"] = exercise.CefrLevel ?? "(not set)",
            ["skill"] = exercise.Skill ?? "(not set)",
            ["subskill"] = exercise.Subskill ?? "(not set)",
            ["lessonTitle"] = lessonTitle,
            // 2026-08-13 — enough of the parent Lesson's own scope (plain text, tags stripped) for
            // the reviewer to judge whether this Exercise's length/coverage is proportionate to
            // what it's meant to practice — a Lesson covering several distinct points needs more
            // than one trivial question to actually be practiced.
            ["lessonScope"] = BuildLessonScopeSummary(lesson?.Body, lesson?.ExamplesJson, lesson?.CommonMistakesJson),
            ["instructions"] = string.IsNullOrWhiteSpace(instructions) ? "(none)" : instructions,
            ["schemaText"] = schemaText,
            ["questionCount"] = questionCount.ToString(),
            ["images"] = images.Count > 0
                ? $"{images.Count} image(s) attached below for visual inspection."
                : "No images embedded in this Exercise.",
            ["answerKeySummary"] = Truncate(exercise.AnswerKeyJson ?? "(no answer key)", 500),
            ["hasAudio"] = hasAudio
                ? "yes — a playable audio clip is embedded directly in this Exercise's own schema"
                : "no — this Exercise has no embedded audio",
        };

        var correlationId = Guid.NewGuid().ToString("N")[..16];
        AiRequest request;
        try
        {
            request = await _contextBuilder.BuildAsync(FeatureKey, variables, ct);
        }
        catch (Exception ex) when (ex is AiConfigurationUnavailableException or TokenBudgetExceededException)
        {
            throw new ExerciseAiReviewException($"Exercise AI Review is not available right now: {ex.Message}");
        }
        request = request with { ImageAttachments = images.Count > 0 ? images : null };

        AiExecutionResult executed;
        try
        {
            executed = await _aiExecution.ExecuteWithMetaAsync(FeatureKey, request, studentProfileId: null, correlationId, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Exercise AI Review call failed for Exercise {ExerciseId} CorrelationId={CorrelationId}", exerciseId, correlationId);
            throw new ExerciseAiReviewException($"The AI review call failed: {ex.Message}");
        }

        var (verdict, findings) = ParseResponse(executed.ResponseJson);
        // camelCase explicitly — same reasoning as LessonAiReviewService: this JSON is re-parsed
        // client-side against the same ExerciseAiReviewFinding shape the fresh-review HTTP
        // response already returns camelCased. Serializing without this option would emit
        // PascalCase, silently breaking every re-opened "Last review".
        var findingsJson = JsonSerializer.Serialize(findings, CamelCaseJsonOptions);

        exercise.RecordAiReview(verdict, findingsJson, executed.ProviderName, executed.ModelName);
        await _db.SaveChangesAsync(ct);

        return new ExerciseAiReviewResult(exerciseId, verdict, findings, executed.ProviderName, executed.ModelName, DateTimeOffset.UtcNow);
    }

    /// <summary>Walks every component in the schema (recursing into panel/columns/table/datagrid
    /// containers) collecting label/prompt text for the review prompt, plus every embedded `&lt;img&gt;`
    /// src from any content/htmlelement component's html — Exercise has no independent audio of its
    /// own to inspect (any listening context lives on its parent Lesson, already covered by
    /// ModuleContentQualityValidationService's cross-check). Extension point: if per-Exercise audio
    /// components are ever added, extract their transcript the same way LessonBodyParser does for a
    /// Lesson body's own &lt;audio&gt;/&lt;details&gt; blocks.</summary>
    internal static (string SchemaText, List<string> ImgSrcs, int QuestionCount) ExtractSchemaTextAndImages(string? formSchemaJson)
    {
        var texts = new List<string>();
        var imgSrcs = new List<string>();
        var questionCount = 0;
        if (string.IsNullOrWhiteSpace(formSchemaJson)) return ("(no schema)", imgSrcs, 0);

        try
        {
            using var doc = JsonDocument.Parse(formSchemaJson);
            if (doc.RootElement.TryGetProperty("components", out var components) && components.ValueKind == JsonValueKind.Array)
            {
                WalkComponents(components, texts, imgSrcs, ref questionCount);
            }
        }
        catch (JsonException)
        {
            return ("(schema could not be parsed)", imgSrcs, 0);
        }

        return (texts.Count > 0 ? string.Join("\n", texts) : "(no readable content)", imgSrcs, questionCount);
    }

    /// <summary>2026-08-13 — every component key that needs a scoring rule (everything
    /// ExtractSchemaTextAndImages counts as a "question": labeled input components plus one key
    /// per gapFillCloze blank — content/instructions blocks excluded). Used by
    /// <c>ExerciseAiFixService</c> to verify a proposed schema and its proposed scoring rules
    /// actually agree with each other before a fix is ever handed to an admin — the exact gap that
    /// once let "add more questions" silently produce unscored orphan questions (found live: two
    /// AI-added radio questions with real answer options but no matching ScoringRulesJson entry at
    /// all, so they'd never be gradeable).</summary>
    internal static HashSet<string> ExtractScorableComponentKeys(string? formSchemaJson)
    {
        var keys = new HashSet<string>();
        if (string.IsNullOrWhiteSpace(formSchemaJson)) return keys;
        try
        {
            using var doc = JsonDocument.Parse(formSchemaJson);
            if (doc.RootElement.TryGetProperty("components", out var components) && components.ValueKind == JsonValueKind.Array)
            {
                CollectScorableKeys(components, keys);
            }
        }
        catch (JsonException)
        {
            // Malformed schema is a separate concern the caller already guards against elsewhere.
        }
        return keys;
    }

    /// <summary>2026-08-13 — whether any content/htmlelement component's html embeds an
    /// &lt;audio&gt; tag. Deliberately parses the schema and inspects each decoded html string
    /// (JsonElement.GetString() already un-escapes JSON's own `<` encoding) rather than doing
    /// a raw substring search on the stored JSON text — `System.Text.Json`'s default encoder
    /// escapes `&lt;`/`&gt;` to `<`/`>` on any re-serialize (e.g.
    /// Exercise.EnsureInstructionsEmbedded's JsonNode round-trip), which would silently make a
    /// naive `Contains("&lt;audio")` check on the raw JSON string return false for a schema that
    /// genuinely has an audio embed — exactly the class of bug this exists to avoid repeating.</summary>
    internal static bool HasAudioContent(string? formSchemaJson)
    {
        if (string.IsNullOrWhiteSpace(formSchemaJson)) return false;
        try
        {
            using var doc = JsonDocument.Parse(formSchemaJson);
            if (doc.RootElement.TryGetProperty("components", out var components) && components.ValueKind == JsonValueKind.Array)
            {
                return ContainsAudioTag(components);
            }
        }
        catch (JsonException)
        {
            // Malformed schema is a separate concern the caller already guards against elsewhere.
        }
        return false;
    }

    /// <summary>2026-08-13 — every distinct `&lt;audio src="..."&gt;` embedded across the schema's
    /// content/htmlelement components, in document order — the audio-fix automation flow's way to
    /// find which <c>GeneratedMediaAsset</c> to regenerate (via
    /// <c>IGeneratedMediaAssetService.GetByUrlAsync</c>) without the Exercise needing a separate
    /// "primary audio" field. Same decode-then-parse approach as <see cref="HasAudioContent"/> for
    /// the same reason.</summary>
    internal static IReadOnlyList<string> ExtractAudioSrcs(string? formSchemaJson)
    {
        var srcs = new List<string>();
        if (string.IsNullOrWhiteSpace(formSchemaJson)) return srcs;
        try
        {
            using var doc = JsonDocument.Parse(formSchemaJson);
            if (doc.RootElement.TryGetProperty("components", out var components) && components.ValueKind == JsonValueKind.Array)
                CollectAudioSrcs(components, srcs);
        }
        catch (JsonException)
        {
            // Malformed schema is a separate concern the caller already guards against elsewhere.
        }
        return srcs;
    }

    private static readonly System.Text.RegularExpressions.Regex AudioSrcPattern = new(
        "<audio[^>]*\\ssrc=\"([^\"]+)\"",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    private static void CollectAudioSrcs(JsonElement components, List<string> srcs)
    {
        foreach (var component in components.EnumerateArray())
        {
            var type = component.TryGetProperty("type", out var typeEl) && typeEl.ValueKind == JsonValueKind.String
                ? typeEl.GetString() : null;
            if (type is "content" or "htmlelement" && component.TryGetProperty("html", out var htmlEl)
                && htmlEl.ValueKind == JsonValueKind.String)
            {
                foreach (System.Text.RegularExpressions.Match m in AudioSrcPattern.Matches(htmlEl.GetString() ?? ""))
                    srcs.Add(m.Groups[1].Value);
            }

            foreach (var containerProp in new[] { "components", "columns", "rows" })
            {
                if (!component.TryGetProperty(containerProp, out var nested) || nested.ValueKind != JsonValueKind.Array) continue;
                foreach (var child in nested.EnumerateArray())
                {
                    if (child.ValueKind == JsonValueKind.Object && child.TryGetProperty("components", out var childComponents)
                        && childComponents.ValueKind == JsonValueKind.Array)
                        CollectAudioSrcs(childComponents, srcs);
                    if (child.ValueKind == JsonValueKind.Array)
                        CollectAudioSrcs(child, srcs);
                }
            }
        }
    }

    private static bool ContainsAudioTag(JsonElement components)
    {
        foreach (var component in components.EnumerateArray())
        {
            var type = component.TryGetProperty("type", out var typeEl) && typeEl.ValueKind == JsonValueKind.String
                ? typeEl.GetString() : null;
            if (type is "content" or "htmlelement" && component.TryGetProperty("html", out var htmlEl)
                && htmlEl.ValueKind == JsonValueKind.String
                && (htmlEl.GetString() ?? "").Contains("<audio", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            foreach (var containerProp in new[] { "components", "columns", "rows" })
            {
                if (!component.TryGetProperty(containerProp, out var nested) || nested.ValueKind != JsonValueKind.Array) continue;
                foreach (var child in nested.EnumerateArray())
                {
                    if (child.ValueKind == JsonValueKind.Object && child.TryGetProperty("components", out var childComponents)
                        && childComponents.ValueKind == JsonValueKind.Array && ContainsAudioTag(childComponents))
                    {
                        return true;
                    }
                    if (child.ValueKind == JsonValueKind.Array && ContainsAudioTag(child))
                    {
                        return true;
                    }
                }
            }
        }
        return false;
    }

    private static void CollectScorableKeys(JsonElement components, HashSet<string> keys)
    {
        foreach (var component in components.EnumerateArray())
        {
            var type = component.TryGetProperty("type", out var typeEl) && typeEl.ValueKind == JsonValueKind.String
                ? typeEl.GetString() : null;
            var key = component.TryGetProperty("key", out var keyEl) && keyEl.ValueKind == JsonValueKind.String
                ? keyEl.GetString() : null;

            if (type is "content" or "htmlelement" or "button")
            {
                // Not scorable — instructions/passage blocks, or the submit button (Form.io buttons
                // commonly carry a "label" like "Submit", which would otherwise false-positive
                // through the generic labeled-component branch below — found live: an AI Fix All
                // proposal that added an explicit submit button component got rejected as an
                // "orphan" scorable key with no scoring rule, when a submit button was never
                // supposed to need one).
            }
            else if (type == "gapFillCloze" && component.TryGetProperty("blanks", out var blanksEl) && blanksEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var blank in blanksEl.EnumerateArray())
                {
                    if (blank.TryGetProperty("key", out var blankKeyEl) && blankKeyEl.ValueKind == JsonValueKind.String)
                        keys.Add(blankKeyEl.GetString()!);
                }
            }
            else if (component.TryGetProperty("label", out var labelEl) && labelEl.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(labelEl.GetString()) && !string.IsNullOrWhiteSpace(key))
            {
                keys.Add(key!);
            }

            foreach (var containerProp in new[] { "components", "columns", "rows" })
            {
                if (!component.TryGetProperty(containerProp, out var nested) || nested.ValueKind != JsonValueKind.Array) continue;
                foreach (var child in nested.EnumerateArray())
                {
                    if (child.ValueKind == JsonValueKind.Object && child.TryGetProperty("components", out var childComponents)
                        && childComponents.ValueKind == JsonValueKind.Array)
                    {
                        CollectScorableKeys(childComponents, keys);
                    }
                    else if (child.ValueKind == JsonValueKind.Array)
                    {
                        CollectScorableKeys(child, keys);
                    }
                }
            }
        }
    }

    private static void WalkComponents(JsonElement components, List<string> texts, List<string> imgSrcs, ref int questionCount)
    {
        foreach (var component in components.EnumerateArray())
        {
            var type = component.TryGetProperty("type", out var typeEl) && typeEl.ValueKind == JsonValueKind.String
                ? typeEl.GetString() : null;

            if (type is "content" or "htmlelement" && component.TryGetProperty("html", out var htmlEl)
                && htmlEl.ValueKind == JsonValueKind.String)
            {
                var html = htmlEl.GetString() ?? "";
                imgSrcs.AddRange(FormIoHtmlImageSrcExtractor.ExtractImgSrcs(html));
                var stripped = System.Net.WebUtility.HtmlDecode(
                    System.Text.RegularExpressions.Regex.Replace(html, "<[^>]+>", "")).Trim();
                if (stripped.Length > 0) texts.Add(stripped);
            }
            else if (type == "gapFillCloze" && component.TryGetProperty("blanks", out var blanksEl) && blanksEl.ValueKind == JsonValueKind.Array)
            {
                // 2026-08-13 — a gapFillCloze scores per-blank (each blank is its own question, see
                // FormIoQuizAnnotationCodec.SplitGapFillClozeBlanks) — count each one so a long
                // passage with many blanks isn't mistaken for a single-question Exercise.
                var blankCount = blanksEl.GetArrayLength();
                questionCount += blankCount;
                texts.Add($"[gap-fill-cloze passage with {blankCount} blank(s)]");
            }
            else if (component.TryGetProperty("label", out var labelEl) && labelEl.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(labelEl.GetString()))
            {
                var line = labelEl.GetString()!;
                // 2026-08-13 — regression fix: radio/select/selectboxes/checkbox questions store
                // their actual answer choices in "values" (e.g. [{"label":"$8.50",...}, ...]), not
                // in the label. This walker previously extracted only the question label and
                // silently dropped every option — so the AI review prompt genuinely never saw the
                // choices, and correctly (from what little it was given) reported "no answer
                // options provided" on exercises that had them all along. Confirmed against real
                // DB rows: the schema has real options, the extraction was the bug, not the AI.
                if (component.TryGetProperty("values", out var valuesEl) && valuesEl.ValueKind == JsonValueKind.Array)
                {
                    var options = valuesEl.EnumerateArray()
                        .Select(v => v.TryGetProperty("label", out var optLabel) && optLabel.ValueKind == JsonValueKind.String
                            ? optLabel.GetString() : null)
                        .Where(o => !string.IsNullOrWhiteSpace(o))
                        .ToList();
                    if (options.Count > 0) line += " — Options: " + string.Join(" | ", options);
                }
                texts.Add(line);
                // 2026-08-13 — one countable question per labeled input component (radio/select/
                // selectboxes/checkbox/textfield/textarea/number/email/datagrid-reorder/etc.) — the
                // ground-truth signal the review prompt uses to judge whether an Exercise is long
                // enough to meaningfully practice what its Lesson teaches, instead of guessing from
                // prose alone (see the "Coverage/length" Structure criterion in the prompt).
                questionCount++;
            }

            foreach (var containerProp in new[] { "components", "columns", "rows" })
            {
                if (!component.TryGetProperty(containerProp, out var nested) || nested.ValueKind != JsonValueKind.Array) continue;
                foreach (var child in nested.EnumerateArray())
                {
                    if (child.ValueKind == JsonValueKind.Object && child.TryGetProperty("components", out var childComponents)
                        && childComponents.ValueKind == JsonValueKind.Array)
                    {
                        WalkComponents(childComponents, texts, imgSrcs, ref questionCount);
                    }
                    else if (child.ValueKind == JsonValueKind.Array)
                    {
                        WalkComponents(child, texts, imgSrcs, ref questionCount);
                    }
                }
            }
        }
    }

    /// <summary>Plain-text summary of the parent Lesson's own scope (body, tags stripped, plus
    /// example/common-mistake counts) — just enough for the reviewer to judge whether this
    /// Exercise's question count is proportionate, without re-sending the whole Lesson body
    /// verbatim (that's ILessonAiReviewService's own job to review).</summary>
    private static string BuildLessonScopeSummary(string? lessonBody, string? examplesJson, string? commonMistakesJson)
    {
        if (string.IsNullOrWhiteSpace(lessonBody)) return "(parent Lesson has no body)";
        var stripped = System.Net.WebUtility.HtmlDecode(
            System.Text.RegularExpressions.Regex.Replace(lessonBody, "<[^>]+>", " ")).Trim();
        stripped = System.Text.RegularExpressions.Regex.Replace(stripped, @"\s+", " ");
        var exampleCount = CountJsonArrayItems(examplesJson);
        var mistakeCount = CountJsonArrayItems(commonMistakesJson);
        return $"{Truncate(stripped, 800)} ({exampleCount} example(s), {mistakeCount} common mistake(s) listed separately)";
    }

    private static int CountJsonArrayItems(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return 0;
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.GetArrayLength() : 0;
        }
        catch (JsonException)
        {
            return 0;
        }
    }

    private static string Truncate(string text, int maxLength) =>
        text.Length <= maxLength ? text : text[..maxLength] + "…";

    // ── Response parsing (mirrors LessonAiReviewService.ParseResponse) ──────────────────────────

    private static (string Verdict, List<ExerciseAiReviewFinding> Findings) ParseResponse(string rawResponse)
    {
        var cleaned = CleanJson(rawResponse);
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(cleaned);
        }
        catch (JsonException ex)
        {
            throw new ExerciseAiReviewException($"The AI review response was not valid JSON: {ex.Message}");
        }
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("verdict", out var verdictEl)
                || verdictEl.ValueKind != JsonValueKind.String)
            {
                throw new ExerciseAiReviewException("The AI review response did not include a 'verdict' string.");
            }

            var verdict = verdictEl.GetString()!.Trim();
            if (!KnownVerdicts.Contains(verdict, StringComparer.OrdinalIgnoreCase))
                throw new ExerciseAiReviewException($"The AI review returned an unrecognized verdict '{verdict}'.");

            var findings = new List<ExerciseAiReviewFinding>();
            if (doc.RootElement.TryGetProperty("findings", out var findingsEl) && findingsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in findingsEl.EnumerateArray())
                {
                    var category = ReadString(item, "category") ?? "Content";
                    var severity = ReadString(item, "severity") ?? "Suggestion";
                    var summary = ReadString(item, "summary");
                    if (string.IsNullOrWhiteSpace(summary)) continue;

                    findings.Add(new ExerciseAiReviewFinding(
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
