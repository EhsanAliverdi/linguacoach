using System.Text.Json;
using System.Text.Json.Nodes;
using LinguaCoach.Application.Placement;

namespace LinguaCoach.Application.FormIo;

/// <summary>Pure JSON manipulation shared by both directions of Quiz-tab authoring: splitting an
/// admin-annotated schema into student-safe schema + scoring rules (used at save time by the
/// admin handlers), and the reverse — embedding an existing ScoringRulesJson back onto a schema's
/// matching components as "quiz" annotations (used to backfill items/versions that had scoring
/// before the Quiz tab existed, so the builder shows their existing answers instead of "Disabled").
/// No I/O, no DI — callable directly from Persistence's seeders (which cannot reference
/// Infrastructure) as well as from Infrastructure's DI-registered <c>IFormIoQuizSchemaSplitter</c>.</summary>
public static class FormIoQuizAnnotationCodec
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static readonly string[] ContainerComponentArrayProps = { "components", "columns", "rows" };

    /// <summary>Splits an admin-authored Form.io schema (with inline per-component "quiz"
    /// annotations) into a student-safe schema and a backend-only ScoringRulesDocument. Every
    /// "quiz" property is unconditionally deleted from the walked component — by key, not by
    /// round-tripping through a strongly-typed DTO — regardless of its enabled value or shape, so
    /// a malformed or unexpected "quiz" node can never survive into the student-facing schema.</summary>
    public static FormIoQuizSplitResult Split(string authoringSchemaJson)
    {
        var root = JsonNode.Parse(authoringSchemaJson)
            ?? throw new InvalidOperationException("Authoring schema JSON must not be null.");

        var scoringComponents = new Dictionary<string, ComponentScoringRule>(StringComparer.Ordinal);

        if (root is JsonObject rootObj && rootObj["components"] is JsonArray topComponents)
            WalkArray(topComponents, WalkComponentSplit, scoringComponents);
        else if (root is JsonArray bareArray)
            WalkArray(bareArray, WalkComponentSplit, scoringComponents);

        var studentSchemaJson = root.ToJsonString(JsonOptions);
        var scoringDoc = new ScoringRulesDocument(scoringComponents);
        var scoringRulesJson = JsonSerializer.Serialize(scoringDoc, JsonOptions);

        return new FormIoQuizSplitResult(studentSchemaJson, scoringRulesJson);
    }

    /// <summary>The reverse of <see cref="Split"/>: given a student-safe schema and its paired
    /// ScoringRulesJson (in either the current <c>{"components":{...}}</c> shape or the legacy
    /// pre-Quiz-tab flat <c>{"key":{"correctAnswerKey":...}}</c> shape), re-embeds each rule onto
    /// its matching component (by key) as <c>component.quiz = { enabled: true, rule }</c>, so the
    /// Quiz tab shows the existing answer instead of "Disabled". Components whose key has no
    /// matching rule are left untouched. Returns the schema unchanged if there are no rules to embed.</summary>
    public static string Embed(string formIoSchemaJson, string? scoringRulesJson)
    {
        var rules = ParseScoringRules(scoringRulesJson);
        if (rules.Count == 0) return formIoSchemaJson;

        var root = JsonNode.Parse(formIoSchemaJson)
            ?? throw new InvalidOperationException("Form.io schema JSON must not be null.");

        if (root is JsonObject rootObj && rootObj["components"] is JsonArray topComponents)
            WalkArray(topComponents, WalkComponentEmbed, rules);
        else if (root is JsonArray bareArray)
            WalkArray(bareArray, WalkComponentEmbed, rules);

        return root.ToJsonString(JsonOptions);
    }

    /// <summary>Parses a ScoringRulesJson document into the unified per-component rule shape,
    /// supporting both the current <c>{"components": {"key": {"kind":..., "correctAnswer":...}}}</c>
    /// shape and the legacy pre-Quiz-tab flat <c>{"key": {"correctAnswerKey": "..."}}</c> shape
    /// (onboarding-only, never re-migrated — read compatibly forever).</summary>
    /// <summary>Deserializes a component's rule with case-insensitive property matching — see
    /// <see cref="ParseScoringRules"/>'s own doc comment for why (real ScoringRulesJson exists in
    /// both PascalCase and camelCase). <see cref="JsonOptions"/> stays camelCase-only for every
    /// *write* path (Split/Embed always emit camelCase going forward); this is read-only.</summary>
    private static readonly JsonSerializerOptions ReadJsonOptions = new() { PropertyNameCaseInsensitive = true };

    /// <summary>Parses a ScoringRulesJson document into the unified per-component rule shape,
    /// supporting both the current <c>{"components": {"key": {"kind":..., "correctAnswer":...}}}</c>
    /// shape and the legacy pre-Quiz-tab flat <c>{"key": {"correctAnswerKey": "..."}}</c> shape
    /// (onboarding-only, never re-migrated — read compatibly forever).
    ///
    /// 2026-08-12 — real bug found in production data: every ScoringRulesJson written by
    /// ExerciseGenerationService/AiExerciseGenerationService serializes <see cref="ScoringRulesDocument"/>
    /// with <c>JsonSerializer.Serialize(doc)</c> (no options), which emits PascalCase
    /// (<c>"Components"</c>, matching the C# record's own property names) — not the camelCase
    /// <c>"components"</c> this method's <see cref="JsonElement.TryGetProperty"/> lookup expected.
    /// <see cref="JsonElement.TryGetProperty"/> has no case-insensitive overload (unlike
    /// <see cref="JsonSerializer.Deserialize{TValue}"/>, which is why <c>PlacementScoringService</c>'s
    /// own parse — a full <c>Deserialize&lt;ScoringRulesDocument&gt;</c> with
    /// <c>PropertyNameCaseInsensitive = true</c> — was never affected and real student/preview
    /// scoring stayed correct throughout). The mismatch silently pushed every PascalCase document
    /// into the "legacy" fallback below, which then either found nothing (Split/Embed act as if the
    /// Exercise had zero scored components — the underlying reason the Quiz tab looked entirely
    /// "Disabled" on generated Exercises) or outright threw (a stray non-object top-level property,
    /// e.g. <c>"ListeningAudioScript": null</c>, crashing on the unguarded
    /// <c>prop.Value.TryGetProperty(...)</c> call — the exception that surfaced this during the
    /// AuthoringSchemaJson backfill). Fixed by a manual case-insensitive property scan for
    /// "components" and by guarding the legacy loop to only inspect object-valued properties.</summary>
    public static Dictionary<string, ComponentScoringRule> ParseScoringRules(string? scoringRulesJson)
    {
        var empty = new Dictionary<string, ComponentScoringRule>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(scoringRulesJson))
            return empty;

        try
        {
            using var doc = JsonDocument.Parse(scoringRulesJson);
            var root = doc.RootElement;

            if (TryGetPropertyIgnoreCase(root, "components", out var componentsEl) && componentsEl.ValueKind == JsonValueKind.Object)
            {
                var result = new Dictionary<string, ComponentScoringRule>(StringComparer.OrdinalIgnoreCase);
                foreach (var prop in componentsEl.EnumerateObject())
                {
                    var rule = JsonSerializer.Deserialize<ComponentScoringRule>(prop.Value.GetRawText(), ReadJsonOptions);
                    if (rule is not null) result[prop.Name] = rule;
                }
                return result;
            }

            var legacy = new Dictionary<string, ComponentScoringRule>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in root.EnumerateObject())
            {
                // Guard against any non-object property (e.g. a top-level null like
                // "ListeningAudioScript") — TryGetProperty throws on a non-Object JsonElement.
                if (prop.Value.ValueKind != JsonValueKind.Object) continue;
                if (prop.Value.TryGetProperty("correctAnswerKey", out var cak) && cak.ValueKind == JsonValueKind.String)
                    legacy[prop.Name] = new ComponentScoringRule(ScoringRuleKinds.SingleChoice, CorrectAnswer: cak.GetString());
            }
            return legacy;
        }
        catch (JsonException)
        {
            return empty;
        }
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in obj.EnumerateObject())
            {
                if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = prop.Value;
                    return true;
                }
            }
        }
        value = default;
        return false;
    }

    /// <summary>Walks every component in a Form.io schema (recursing into nested
    /// panel/columns/table/wizard containers, same as <see cref="Split"/>/<see cref="Embed"/>) and
    /// returns the set of every component <c>key</c> found. Used to check which
    /// backend-recognized profile-mapped keys
    /// (<see cref="LinguaCoach.Application.Onboarding.OnboardingProfileFieldMapping"/>) a given
    /// onboarding schema actually contains.</summary>
    public static IReadOnlySet<string> CollectComponentKeys(string schemaJson)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var root = JsonNode.Parse(schemaJson);

        void Collect(JsonObject component, HashSet<string> state)
        {
            if (component["key"] is JsonValue keyVal && keyVal.TryGetValue<string>(out var key))
                state.Add(key);
        }

        if (root is JsonObject rootObj && rootObj["components"] is JsonArray topComponents)
            WalkArray(topComponents, Collect, keys);
        else if (root is JsonArray bareArray)
            WalkArray(bareArray, Collect, keys);

        return keys;
    }

    private static void WalkArray<TState>(JsonArray array, Action<JsonObject, TState> visit, TState state)
    {
        foreach (var node in array)
        {
            if (node is JsonObject component)
                WalkComponent(component, visit, state);
        }
    }

    private static void WalkComponent<TState>(JsonObject component, Action<JsonObject, TState> visit, TState state)
    {
        visit(component, state);

        foreach (var arrayProp in ContainerComponentArrayProps)
        {
            if (component[arrayProp] is not JsonArray arr) continue;

            foreach (var child in arr)
            {
                if (child is not JsonObject childObj) continue;

                // "columns"/"rows" in a Columns/Table component are arrays of cell-objects, each
                // with their own "components" array — handle one extra level, mirroring
                // FormIoSchemaValidationService's identical container-walk shape.
                if (childObj["components"] is JsonArray cellComps)
                    WalkArray(cellComps, visit, state);
                else if (childObj["type"] is not null)
                    WalkComponent(childObj, visit, state);
            }
        }
    }

    private static void WalkComponentSplit(JsonObject component, Dictionary<string, ComponentScoringRule> scoringComponents)
    {
        // Capture the quiz node before removing it — the removal itself must happen
        // unconditionally, even if the node is malformed/garbage, so best-effort extraction is
        // isolated in a try/catch around a snapshot taken beforehand rather than around the removal.
        var quizNode = component["quiz"];
        component.Remove("quiz");

        try
        {
            if (quizNode is JsonObject quizObj
                && quizObj["enabled"] is JsonValue enabledVal && enabledVal.GetValue<bool>()
                && component["key"] is JsonValue keyVal && keyVal.GetValue<string>() is { Length: > 0 } key
                && quizObj["rule"] is JsonObject ruleObj)
            {
                var rule = ruleObj.Deserialize<ComponentScoringRule>(JsonOptions);
                if (rule is not null)
                {
                    scoringComponents[key] = rule;

                    // 2026-08-13 — "spellingDrill" renders one input box per letter
                    // (shared/formio/components/spelling-drill.component.ts) and needs to know how
                    // many to draw, but the correct spelling itself must never reach the student —
                    // so the box count is derived here (once, at save time) from the Quiz tab's
                    // authored CorrectAnswer and stamped onto the student-safe schema as
                    // "letterCount", a harmless count that reveals nothing about the actual letters.
                    if (component["type"] is JsonValue spellingTypeVal && spellingTypeVal.GetValue<string>() == "spellingDrill"
                        && !string.IsNullOrEmpty(rule.CorrectAnswer))
                    {
                        component["letterCount"] = rule.CorrectAnswer.Length;
                    }
                }
            }
        }
        catch (Exception)
        {
            // Malformed "quiz" annotation — ignored; "quiz" is already stripped above regardless.
        }

        SplitGapFillClozeBlanks(component, scoringComponents);
    }

    /// <summary>2026-08-13 — "gapFillCloze" doesn't fit the one-component-one-answer "quiz"
    /// annotation model every other scorable type uses: one component can have several blanks
    /// (<c>GapFillClozeComponent</c> in the frontend), each its own independently-scored
    /// top-level submission key (`submission.data[blank.key]`, same as a sibling top-level
    /// component — see that component's own doc comment). So each blank authors its own
    /// answer/feedback directly on itself (`blank.correctAnswer`/`correctFeedback`/
    /// `incorrectFeedback`, via the "Cloze" edit-form tab's Blanks datagrid) instead of a nested
    /// "quiz" object, and each becomes its own entry in the scoring document keyed by that blank's
    /// key — never the gapFillCloze component's own key. Always text_normalized (case/whitespace-
    /// insensitive) — matches every other free-text answer this app scores. Every authored field is
    /// stripped from each blank object below regardless of whether a correct answer was set, so the
    /// scored/unscored authoring-time distinction never leaks into the student-facing schema.</summary>
    private static void SplitGapFillClozeBlanks(JsonObject component, Dictionary<string, ComponentScoringRule> scoringComponents)
    {
        if (component["type"] is not JsonValue typeVal || typeVal.GetValue<string>() != "gapFillCloze")
            return;
        if (component["blanks"] is not JsonArray blanks)
            return;

        foreach (var node in blanks)
        {
            if (node is not JsonObject blank) continue;

            var key = blank["key"] is JsonValue keyVal && keyVal.GetValue<string>() is { Length: > 0 } k ? k : null;
            var correctAnswer = blank["correctAnswer"] is JsonValue caVal && caVal.TryGetValue<string>(out var ca) ? ca : null;
            var correctFeedback = blank["correctFeedback"] is JsonValue cfVal && cfVal.TryGetValue<string>(out var cf) ? cf : null;
            var incorrectFeedback = blank["incorrectFeedback"] is JsonValue ifVal && ifVal.TryGetValue<string>(out var iv) ? iv : null;

            blank.Remove("correctAnswer");
            blank.Remove("correctFeedback");
            blank.Remove("incorrectFeedback");

            if (key is not null && !string.IsNullOrWhiteSpace(correctAnswer))
            {
                scoringComponents[key] = new ComponentScoringRule(
                    ScoringRuleKinds.TextNormalized, CorrectAnswer: correctAnswer,
                    CorrectFeedback: correctFeedback, IncorrectFeedback: incorrectFeedback);
            }
        }
    }

    private static void WalkComponentEmbed(JsonObject component, Dictionary<string, ComponentScoringRule> rules)
    {
        if (component["key"] is JsonValue keyVal
            && keyVal.TryGetValue<string>(out var key)
            && rules.TryGetValue(key, out var rule))
        {
            component["quiz"] = JsonSerializer.SerializeToNode(new { enabled = true, rule }, JsonOptions);
        }

        EmbedGapFillClozeBlanks(component, rules);
    }

    /// <summary>Reverse of <see cref="SplitGapFillClozeBlanks"/> — re-embeds each blank's saved
    /// answer/feedback directly onto its matching blank object (by the blank's own key, not the
    /// gapFillCloze component's key), so the "Cloze" edit-form tab's Blanks datagrid shows the
    /// existing answer instead of blank fields.</summary>
    private static void EmbedGapFillClozeBlanks(JsonObject component, Dictionary<string, ComponentScoringRule> rules)
    {
        if (component["type"] is not JsonValue typeVal || typeVal.GetValue<string>() != "gapFillCloze")
            return;
        if (component["blanks"] is not JsonArray blanks)
            return;

        foreach (var node in blanks)
        {
            if (node is not JsonObject blank) continue;
            if (blank["key"] is not JsonValue keyVal || !keyVal.TryGetValue<string>(out var key)) continue;
            if (!rules.TryGetValue(key, out var rule)) continue;

            blank["correctAnswer"] = rule.CorrectAnswer;
            if (rule.CorrectFeedback is not null) blank["correctFeedback"] = rule.CorrectFeedback;
            if (rule.IncorrectFeedback is not null) blank["incorrectFeedback"] = rule.IncorrectFeedback;
        }
    }
}
