using System.Text.Json;
using LinguaCoach.Application.Placement;
using LinguaCoach.Infrastructure.FormIo;

namespace LinguaCoach.UnitTests.FormIo;

public sealed class FormIoQuizSchemaSplitterTests
{
    private readonly FormIoQuizSchemaSplitter _splitter = new();

    [Fact]
    public void Split_ExtractsEnabledQuizIntoScoringRules_AndStripsQuizFromStudentSchema()
    {
        var authoring = """
        {
          "components": [
            {
              "type": "radio",
              "key": "answer",
              "label": "Pick one",
              "quiz": { "enabled": true, "rule": { "kind": "single_choice", "correctAnswer": "B", "points": 2.0 } }
            }
          ]
        }
        """;

        var result = _splitter.Split(authoring);

        using var studentDoc = JsonDocument.Parse(result.StudentSchemaJson);
        var component = studentDoc.RootElement.GetProperty("components")[0];
        Assert.False(component.TryGetProperty("quiz", out _));
        Assert.Equal("answer", component.GetProperty("key").GetString());

        var scoringDoc = JsonSerializer.Deserialize<ScoringRulesDocument>(result.ScoringRulesJson, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        var rule = scoringDoc.Components["answer"];
        Assert.Equal("single_choice", rule.Kind);
        Assert.Equal("B", rule.CorrectAnswer);
        Assert.Equal(2.0, rule.Points);
    }

    [Fact]
    public void Split_DisabledQuiz_StripsFromSchemaButDoesNotEmitScoringRule()
    {
        var authoring = """
        {
          "components": [
            { "type": "textfield", "key": "answer", "quiz": { "enabled": false, "rule": { "kind": "text_exact", "correctAnswer": "x" } } }
          ]
        }
        """;

        var result = _splitter.Split(authoring);

        using var studentDoc = JsonDocument.Parse(result.StudentSchemaJson);
        Assert.False(studentDoc.RootElement.GetProperty("components")[0].TryGetProperty("quiz", out _));

        var scoringDoc = JsonSerializer.Deserialize<ScoringRulesDocument>(result.ScoringRulesJson, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        Assert.Empty(scoringDoc.Components);
    }

    [Theory]
    [InlineData("""{ "type": "textfield", "key": "answer", "quiz": "not-an-object" }""")]
    [InlineData("""{ "type": "textfield", "key": "answer", "quiz": { "enabled": "yes-please" } }""")]
    [InlineData("""{ "type": "textfield", "key": "answer", "quiz": { "enabled": true } }""")]
    [InlineData("""{ "type": "textfield", "key": "answer", "quiz": { "enabled": true, "rule": "garbage" } }""")]
    [InlineData("""{ "type": "textfield", "key": "answer", "quiz": { "enabled": true, "rule": { "kind": 12345 } } }""")]
    [InlineData("""{ "type": "textfield", "key": "answer", "quiz": null }""")]
    [InlineData("""{ "type": "textfield", "quiz": { "enabled": true, "rule": { "kind": "text_exact", "correctAnswer": "x" } } }""")]
    public void Split_MalformedQuizAnnotation_NeverThrows_AndStillStripsQuizKey(string componentJson)
    {
        var authoring = $$"""{ "components": [ {{componentJson}} ] }""";

        var result = _splitter.Split(authoring);

        using var studentDoc = JsonDocument.Parse(result.StudentSchemaJson);
        Assert.False(studentDoc.RootElement.GetProperty("components")[0].TryGetProperty("quiz", out _));
    }

    [Fact]
    public void Split_NeverLeavesQuizKeyAnywhereInOutputSchema_ForArbitrarilyNestedInput()
    {
        // "quiz" nested at every legal container depth: panel -> columns -> table cell -> wizard page.
        var authoring = """
        {
          "display": "wizard",
          "components": [
            {
              "type": "panel", "key": "page1", "components": [
                { "type": "radio", "key": "q1", "quiz": { "enabled": true, "rule": { "kind": "single_choice", "correctAnswer": "A" } } },
                {
                  "type": "columns", "key": "cols1", "columns": [
                    { "components": [
                      { "type": "textfield", "key": "q2", "quiz": { "enabled": true, "rule": { "kind": "text_normalized", "correctAnswer": "hi" } } }
                    ] },
                    { "components": [
                      { "type": "textarea", "key": "q3", "quiz": { "enabled": false } }
                    ] }
                  ]
                },
                {
                  "type": "table", "key": "table1", "rows": [
                    { "components": [
                      { "type": "selectboxes", "key": "q4", "quiz": { "enabled": true, "rule": { "kind": "multiple_choice", "correctAnswers": ["a", "b"] } } }
                    ] }
                  ]
                }
              ]
            }
          ]
        }
        """;

        var result = _splitter.Split(authoring);

        // Walk the entire output JSON tree — not just known keys — asserting no node is named
        // "quiz" (case-insensitive) anywhere, and the raw string never contains the answer keys.
        using var doc = JsonDocument.Parse(result.StudentSchemaJson);
        AssertNoPropertyNamed(doc.RootElement, "quiz");

        Assert.DoesNotContain("\"quiz\"", result.StudentSchemaJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("correctAnswer", result.StudentSchemaJson, StringComparison.OrdinalIgnoreCase);

        var scoringDoc = JsonSerializer.Deserialize<ScoringRulesDocument>(result.ScoringRulesJson, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        Assert.Equal(3, scoringDoc.Components.Count);
        Assert.Equal("A", scoringDoc.Components["q1"].CorrectAnswer);
        Assert.Equal("hi", scoringDoc.Components["q2"].CorrectAnswer);
        Assert.Equal(new[] { "a", "b" }, scoringDoc.Components["q4"].CorrectAnswers);
        Assert.False(scoringDoc.Components.ContainsKey("q3")); // disabled — never emitted
    }

    [Fact]
    public void Split_SpellingDrill_DerivesLetterCountFromCorrectAnswer_AndStripsAnswerFromStudentSchema()
    {
        var authoring = """
        {"components":[{"type":"spellingDrill","key":"q1","label":"Spell it","letterCount":5,"quiz":{"enabled":true,"rule":{"kind":"text_normalized","correctAnswer":"Kim","points":1}}}]}
        """;

        var result = _splitter.Split(authoring);

        using var studentDoc = JsonDocument.Parse(result.StudentSchemaJson);
        var component = studentDoc.RootElement.GetProperty("components")[0];
        Assert.False(component.TryGetProperty("quiz", out _));
        Assert.Equal(3, component.GetProperty("letterCount").GetInt32());

        var scoringDoc = JsonSerializer.Deserialize<ScoringRulesDocument>(result.ScoringRulesJson, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        Assert.Equal("Kim", scoringDoc.Components["q1"].CorrectAnswer);
    }

    // ── gapFillCloze — per-blank answers/feedback, not the single-component "quiz" annotation
    // every other scorable type uses (see FormIoQuizAnnotationCodec.SplitGapFillClozeBlanks). ────

    [Fact]
    public void Split_GapFillCloze_EmitsOneScoringRulePerBlank_AndStripsAnswersFromStudentSchema()
    {
        var authoring = """
        {
          "components": [
            {
              "type": "gapFillCloze", "key": "cloze",
              "template": "Hi {{answer_0}}, see you {{answer_1}}?",
              "blanks": [
                { "key": "answer_0", "widthCh": 8, "correctAnswer": "Maria", "correctFeedback": "Yes!" },
                { "key": "answer_1", "widthCh": 10, "correctAnswer": "Friday", "incorrectFeedback": "Check the day again." }
              ]
            }
          ]
        }
        """;

        var result = _splitter.Split(authoring);

        using var studentDoc = JsonDocument.Parse(result.StudentSchemaJson);
        var blanks = studentDoc.RootElement.GetProperty("components")[0].GetProperty("blanks");
        foreach (var blank in blanks.EnumerateArray())
        {
            Assert.False(blank.TryGetProperty("correctAnswer", out _));
            Assert.False(blank.TryGetProperty("correctFeedback", out _));
            Assert.False(blank.TryGetProperty("incorrectFeedback", out _));
        }
        Assert.Equal("answer_0", blanks[0].GetProperty("key").GetString());
        Assert.Equal(8, blanks[0].GetProperty("widthCh").GetInt32());

        var scoringDoc = JsonSerializer.Deserialize<ScoringRulesDocument>(result.ScoringRulesJson, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        Assert.Equal(2, scoringDoc.Components.Count);
        Assert.Equal("Maria", scoringDoc.Components["answer_0"].CorrectAnswer);
        Assert.Equal("text_normalized", scoringDoc.Components["answer_0"].Kind);
        Assert.Equal("Yes!", scoringDoc.Components["answer_0"].CorrectFeedback);
        Assert.Equal("Friday", scoringDoc.Components["answer_1"].CorrectAnswer);
        Assert.Equal("Check the day again.", scoringDoc.Components["answer_1"].IncorrectFeedback);
    }

    [Fact]
    public void Split_GapFillCloze_BlankWithNoCorrectAnswer_IsNotScored()
    {
        var authoring = """
        {
          "components": [
            { "type": "gapFillCloze", "key": "cloze", "template": "{{a}}",
              "blanks": [ { "key": "a", "widthCh": 5 } ] }
          ]
        }
        """;

        var result = _splitter.Split(authoring);

        var scoringDoc = JsonSerializer.Deserialize<ScoringRulesDocument>(result.ScoringRulesJson, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        Assert.Empty(scoringDoc.Components);
    }

    [Fact]
    public void SplitThenEmbed_GapFillCloze_RoundTripsBlankAnswersBackOntoTheirOwnBlank()
    {
        var authoring = """
        {
          "components": [
            { "type": "gapFillCloze", "key": "cloze", "template": "{{a}}",
              "blanks": [ { "key": "a", "widthCh": 5, "correctAnswer": "resilient" } ] }
          ]
        }
        """;

        var splitter = new LinguaCoach.Infrastructure.FormIo.FormIoQuizSchemaSplitter();
        var split = splitter.Split(authoring);
        var reEmbedded = LinguaCoach.Application.FormIo.FormIoQuizAnnotationCodec.Embed(split.StudentSchemaJson, split.ScoringRulesJson);

        using var doc = JsonDocument.Parse(reEmbedded);
        var blank = doc.RootElement.GetProperty("components")[0].GetProperty("blanks")[0];
        Assert.Equal("resilient", blank.GetProperty("correctAnswer").GetString());
    }

    private static void AssertNoPropertyNamed(JsonElement element, string forbiddenName)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var prop in element.EnumerateObject())
                {
                    Assert.False(string.Equals(prop.Name, forbiddenName, StringComparison.OrdinalIgnoreCase),
                        $"Found forbidden property '{prop.Name}' in output schema.");
                    AssertNoPropertyNamed(prop.Value, forbiddenName);
                }
                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                    AssertNoPropertyNamed(item, forbiddenName);
                break;
        }
    }
}
