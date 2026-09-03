---
status: current
lastUpdated: 2026-09-04 15:30
owner: architecture
supersedes:
supersededBy:
---

# Exercise Pattern Library

## Two systems in this document — read this first

This file covers **two distinct, largely independent systems** that both produce practice
content. If you're an AI reviewing an exported Lesson to generate or fix its Exercises, you want
**§A below** — that's the system Lesson-level Exercises (Import Exercise, Export/Import batch,
Lesson "Generate Exercises") actually use.

- **§A — Exercise / Form.io catalog** (this section): the bank-first `Exercise` entity, its 42
  `ExerciseTypeDefinition` catalog keys, `AuthoringSchemaJson`, and launch eligibility. This is
  what a Lesson's Linked Exercises are made of today — what Export/Import, Import Exercise, and
  Lesson "Generate Exercises" all operate on.
- **§B — ExercisePattern engine** (the original content of this file, below): the older
  `ExercisePattern`/`LearningActivity` model that powers Today's Lesson session generation and
  Practice Gym's pattern-keyed activities. Still live and still the runtime for those two surfaces,
  but **not** what a Lesson's Exercises are authored as — do not use §B's pattern keys
  (`teams_chat_simulation`, `listen_and_gap_fill`, …) when generating/fixing a Lesson's Exercises.

---

# §A — Exercise / Form.io Catalog (Lesson-level Exercises)

Reference for an AI reviewing an exported Lesson to generate new Exercises or fix existing ones.
Every Exercise attached to a Lesson is one of the 42 `ExerciseTypeDefinition` catalog keys, and its
actual content lives in `AuthoringSchemaJson` — a Form.io schema with inline `quiz` scoring
annotations. Source of truth: `ExerciseTypeDefinitionSeeder.cs`, `ExerciseLaunchEligibility.cs`,
`ExerciseGenerationService.cs`, `AiExerciseGenerationService.cs`, `FormIoAiGradedEvaluator.cs`,
`FormIoQuizAnnotationCodec.cs`, `admin-exercise.models.ts`, as of 2026-09-04.

## A.0 The import envelope (every type uses this)

Single import (`ImportExerciseRequestBody` / `ImportExerciseCommand`):

```json
{
  "lessonId": "<guid>",
  "title": "string, required",
  "activityType": "one of the 42 keys below — case-insensitive match, no validation against the catalog at import time",
  "rendererType": "Formio",
  "authoringSchemaJson": "<see per-type sections below>",
  "description": "string | null",
  "cefrLevel": "A1 | A2 | B1 | B2 | C1 | C2 | null",
  "skill": "string | null",
  "subskill": "string | null",
  "contextTags": ["string", "..."],
  "focusTags": ["string", "..."],
  "difficultyBand": "1-5 | null",
  "estimatedMinutes": "int >= 0 | null"
}
```

Batch import (`ImportExercisesBatchRequestBody`) is the same per-item shape plus an optional
`exerciseId` (present + still resolves to a real row → update in place; absent/stale → create +
auto-link into the Lesson's Module).

**`rendererType` must be `"Formio"`.** `Custom`/`Legacy` exist as enum values but nothing in this
codebase produces or consumes them — never emit them.

**`activityType` is NOT validated against the catalog at import time.** Any string is accepted and
creates a Pending-Review Exercise. Whether it can ever reach a student depends entirely on
`ExerciseLaunchEligibility.SupportedActivityTypes` — see §A.1.

## A.1 Launch status legend — read this before generating anything

**25 of the 42 catalog keys can launch to a real student attempt today** — up from 5 as of
2026-09-04, when AI-graded scoring was wired into this pipeline (see §A.3). This is a hardcoded
allowlist (`ExerciseLaunchEligibility.SupportedActivityTypes`), gated on:

1. `activityType` is in the allowlist, AND
2. `rendererType` is `Formio`, AND
3. every scored component either has a deterministic rule, or is explicitly `ScoringRuleKinds.AiGraded`
   (a genuinely-unscored component — no rule at all, or `RequiresManualOrAiEvaluation:true` with any
   other kind — still blocks launch; missing scoring rules fail closed).

Every type below is tagged with one of:

- **🟢 LAUNCHABLE** — on the allowlist, real scoring path (deterministic or AI-graded). Generate
  these for anything that must actually be completable by a student.
- **🟠 OPEN-ENDED, UNSCORED (speaking)** — real composer exists, but the response is spoken and
  there is no audio→transcript (STT) wiring into this pipeline yet, so it can't be AI-graded here
  either. Blocked at gate #3.
- **⚫ NO GENERATION PATH** — a catalog/pattern key with no composer in either generation service.
  Requesting it via the bank-first generators throws. Only reachable (if at all) through the dead
  Legacy `ActivityType` enum routing, not through Import Exercise's `AuthoringSchemaJson` model.
- **⚪ DEAD / PERMANENTLY DISABLED** — pre-bank-first Legacy entries, never re-enabled, do not
  build new content for these.
- **⏸ PLANNED / INERT** — seeded `ImplementationStatus="planned"`, inert until an admin flips it.

## A.2 The "quiz" annotation model (how scoring gets authored inside `AuthoringSchemaJson`)

`AuthoringSchemaJson` is a stock Form.io schema (`{ "components": [...] }`) with an extra `"quiz"`
property inline on each scorable component. The server (`IFormIoQuizSchemaSplitter` /
`FormIoQuizAnnotationCodec.Split`) strips every `"quiz"` node before anything reaches a student and
turns it into the backend-only `ScoringRulesJson`.

General shape:

```json
{
  "type": "radio", "key": "answer",
  "quiz": { "enabled": true, "rule": { "kind": "single_choice", "correctAnswer": "opt_0", "points": 1,
    "correctFeedback": "Correct!", "incorrectFeedback": "Not quite — ..." } }
}
```

`kind` per component type:

| Component type | `quiz.rule.kind` | Answer field |
|---|---|---|
| `radio`, `select` | `single_choice` | `correctAnswer: "<option value>"` |
| `selectboxes` | `multiple_choice` | `correctAnswers: ["<option value>", ...]` |
| `checkbox` | `multiple_choice` | `correctAnswers: ["true"]` or `["false"]` |
| `textfield`, `textarea`, `spellingDrill` | `text_normalized` (default, case/whitespace-insensitive) or `text_exact` | `correctAnswer: "<expected text>"` |
| `textfield`, `textarea`, `spellingDrill` | `ai_graded` (2026-09-04) | no `correctAnswer` — see A.3 |
| `datagrid` with `"reorder": true` | `ordered_sequence` | `correctOrder: ["<itemId>", ...]` (never `correctAnswer`) |
| `gapFillCloze` | **not via `quiz` at all** — see below | — |

**`gapFillCloze` exception**: each blank in the `blanks` array carries its own answer directly —
`{ "key": "answer_0", "widthCh": 10, "correctAnswer": "submit", "correctFeedback": "...", "incorrectFeedback": "..." }`
— never a `component.quiz` wrapper. Each blank becomes its own scored key
(`ScoringRuleKinds.TextNormalized`), independent of the cloze component's own key.

**`datagrid`/`ordered_sequence` exception**: the interactive Quiz-tab builder UI does not expose
this (datagrid isn't in the builder's scorable-type set), but the backend splitter reads `"quiz"`
generically off any component regardless of type — a hand-authored/imported schema with
`quiz.rule.kind: "ordered_sequence"` on a reorder `datagrid` **is honored on import**, it's just
not producible by clicking through the builder UI. This is the only way `reorder_words` gets
scored.

**Never set `letterCount` on `spellingDrill` yourself** — it's derived server-side from
`correctAnswer.Length` at save time and stripped along with the answer. Omit it (or leave any
placeholder — it will be recomputed).

**Embed instructions text as a `content` component**, not a separate field — `ImportExerciseCommand`
has no `instructions` parameter; if the schema's first component isn't `key: "instructions"`, the
backend silently falls back to repeating the Exercise `Title` as instructions. Always lead with:

```json
{ "type": "content", "key": "instructions", "html": "<p>Read the definition below and type the missing word.</p>" }
```

## A.3 AI-graded scoring (`ai_graded`) — 2026-09-04

A `textarea`/`textfield`/`spellingDrill` component authored with `quiz.matchMode: "ai_graded"` (via
the Quiz tab's third match-mode option, "AI-graded (open-ended, no fixed answer)") has no fixed
correct answer — it's graded holistically by AI at submission time instead of exact/normalized text
comparison. Emitted shape:

```json
{
  "type": "textarea", "key": "answer", "label": "Your email reply", "input": true,
  "quiz": { "enabled": true, "rule": {
    "kind": "ai_graded", "points": 1, "requiresManualOrAiEvaluation": true,
    "evaluationCriteria": "Optional rubric/goal — e.g. \"Must ask a clarifying question.\""
  } }
}
```

- `requiresManualOrAiEvaluation` **must be `true`** for `ai_graded` — that's what excludes it from
  deterministic scoring (`ComponentAnswerScorer`); `ExerciseLaunchEligibility` separately treats
  `ai_graded` as launch-eligible despite that flag (real scoring path exists), so the combination is
  intentional, not contradictory.
- `evaluationCriteria` is optional. When set, it's fed to the AI grader alongside the exercise's own
  instructions/prompt text (every `content`-type component's `html`, stripped of tags). When
  omitted, the AI infers grading purely from that instructions/prompt text.
- At runtime: `FormIoAiGradedEvaluator` extracts the instructions text + student's submitted text
  and delegates to the same `AiStructuredEvaluator`/`activity_evaluate_writing` prompt the legacy
  ExercisePattern runtime already uses for `email_reply`/`write_essay`/etc. (see §B) — no separate
  AI prompt exists for this path. `FormIoCompositeEvaluator` merges this result with any
  deterministic components in the same Exercise (most `ai_graded` Exercises have none — one
  `textarea` is the whole exercise).
- If AI grading fails for any reason (provider down, not configured), the submission still
  completes gracefully with a "temporarily unavailable" result — it never blocks or 500s.

## A.4 🟢 Launchable — deterministic core (5 types, original)

### `gap_fill`
- **Resource-type analogue**: Vocabulary/Grammar term + definition.
- **Component**: single `gapFillCloze`, one blank.
```json
{
  "components": [
    { "type": "content", "key": "instructions", "html": "<p>Read the definition below and type the missing word or phrase.</p>" },
    {
      "type": "gapFillCloze", "key": "cloze", "input": false, "label": "Fill in the blank",
      "template": "A person responsible for leading a team and its projects.\nYour answer: {{answer_0}}",
      "blanks": [
        { "key": "answer_0", "widthCh": 10, "correctAnswer": "manager",
          "correctFeedback": "Correct!", "incorrectFeedback": "Not quite — the answer was \"manager\"." }
      ]
    }
  ]
}
```
- Multiple blanks in one passage are allowed (each its own `blanks[]` entry, own key) — this is
  also the shape used for `reading_fill_in_blanks`/`listening_fill_in_blanks` (§A.5), just with more
  blanks and (for listening) a leading `audioPlayer` component.
- `template` must NOT contain the answer term outside its `{{answer_N}}` token.

### `multiple_choice_single`
- **Resource-type analogue**: Vocabulary/Grammar term + definition + 3 plausible-wrong definitions.
```json
{
  "components": [
    { "type": "content", "key": "instructions", "html": "<p>Choose the correct meaning of \"submit\".</p>" },
    {
      "type": "radio", "key": "answer", "label": "Choose the correct meaning of \"submit\".", "input": true,
      "values": [
        { "label": "To send or hand in something for consideration or approval", "value": "opt_0" },
        { "label": "To reject an offer completely", "value": "opt_1" },
        { "label": "To postpone a task indefinitely", "value": "opt_2" },
        { "label": "To celebrate finishing a project", "value": "opt_3" }
      ],
      "quiz": { "enabled": true, "rule": { "kind": "single_choice", "correctAnswer": "opt_0", "points": 1,
        "correctFeedback": "Correct!", "incorrectFeedback": "Not quite — the correct meaning was: \"To send or hand in something for consideration or approval\"." } }
    }
  ]
}
```
- Exactly 1 correct option (`opt_0` by convention) + exactly 3 distractors. Distractors must be
  genuinely different meanings, never synonyms/paraphrases of the correct option.

### `short_answer`
- Despite the catalog description ("requires manual or AI evaluation"), the launch allowlist treats
  this as **deterministically scored** — author it as a single short, exact/normalized-text expected
  answer, not an open-ended graded response. (If you actually want AI grading of an open-ended
  answer, use `ai_graded` per §A.3 instead — do not conflate the two.)
```json
{
  "components": [
    { "type": "content", "key": "instructions", "html": "<p>Read the excerpt and answer the question below.</p>" },
    { "type": "content", "key": "passage", "html": "<p>The quarterly report was submitted to the finance director on Tuesday, one day ahead of the deadline.</p>" },
    {
      "type": "textfield", "key": "answer", "label": "Who received the quarterly report?", "input": true,
      "quiz": { "enabled": true, "rule": { "kind": "text_normalized", "correctAnswer": "the finance director", "points": 1 } }
    }
  ]
}
```
- Keep the expected answer to a short fact/phrase — a full sentence answer will almost never
  `text_normalized`-match a real student's phrasing.

### `reorder_words`
- No automatic Lesson-generation composer exists — **Import Exercise is the only way to create
  this type.** Modeled on the deterministic `reorder_paragraphs` composer, one word/short phrase
  per row instead of one paragraph.
```json
{
  "components": [
    { "type": "content", "key": "instructions", "html": "<p>Put the words in the correct order to form a sentence.</p>" },
    {
      "type": "datagrid", "key": "words", "reorder": true, "disableAddingRemovingRows": true,
      "defaultValue": [
        { "itemId": "w2", "text": "you" }, { "itemId": "w0", "text": "Could" },
        { "itemId": "w4", "text": "the" }, { "itemId": "w1", "text": "please" },
        { "itemId": "w3", "text": "send" }, { "itemId": "w5", "text": "report?" }
      ],
      "components": [
        { "type": "hidden", "key": "itemId" },
        { "type": "textfield", "key": "text", "disabled": true }
      ],
      "quiz": { "enabled": true, "rule": { "kind": "ordered_sequence",
        "correctOrder": ["w0", "w1", "w2", "w3", "w4", "w5"], "points": 1 } }
    }
  ]
}
```
- `defaultValue` rows MUST be pre-shuffled (not already in correct order). `correctOrder` lists
  `itemId`s in the actually-correct sentence order. 5–8 words/tokens is a reasonable range.

### `spelling_drill`
- Also no automatic composer — **Import Exercise only.**
```json
{
  "components": [
    { "type": "content", "key": "instructions", "html": "<p>Spell the word letter by letter.</p>" },
    {
      "type": "spellingDrill", "key": "spelling", "input": true,
      "label": "Spell the word: \"a person who manages a team\"",
      "quiz": { "enabled": true, "rule": { "kind": "text_normalized", "correctAnswer": "manager", "points": 1 } }
    }
  ]
}
```

## A.5 🟢 Launchable — deterministic, widened 2026-09-04 (13 types)

### `phrase_match`
- **Needs**: ≥2 Vocabulary/Grammar terms, each with its own definition (primary + siblings).
- One `radio` per term; every pulled term's definition is pooled as the shared option set, so each
  term's own definition is correct for its own question and a distractor for the others.
```json
{
  "components": [
    { "type": "content", "key": "instructions", "html": "<p>Match each term below to its correct meaning.</p>" },
    { "type": "radio", "key": "answer_0", "label": "What does \"deadline\" mean?", "input": true,
      "values": [
        { "label": "A time or date by which something must be completed", "value": "opt_0" },
        { "label": "A formal written agreement between two parties", "value": "opt_1" },
        { "label": "A short break during a working day", "value": "opt_2" }
      ],
      "quiz": { "enabled": true, "rule": { "kind": "single_choice", "correctAnswer": "opt_0", "points": 1 } } },
    { "type": "radio", "key": "answer_1", "label": "What does \"contract\" mean?", "input": true,
      "values": [
        { "label": "A time or date by which something must be completed", "value": "opt_0" },
        { "label": "A formal written agreement between two parties", "value": "opt_1" },
        { "label": "A short break during a working day", "value": "opt_2" }
      ],
      "quiz": { "enabled": true, "rule": { "kind": "single_choice", "correctAnswer": "opt_1", "points": 1 } } }
  ]
}
```
- Fallback if you have &lt;2 usable terms: use `gap_fill` instead.

### `reading_fill_in_blanks` / `listening_fill_in_blanks`
- Same `gapFillCloze` shape as `gap_fill` but multiple blanks (3–6) over a full passage/transcript,
  blanking real content words (length ≥5, alphabetic) from the source text.
- `listening_fill_in_blanks` adds a leading `{ "type": "audioPlayer", "key": "listening_audio" }`
  component before the cloze.
- Fallback if source text is too short/has &lt;2 usable content words: use `short_answer` (reading)
  or note "publish a transcript, or use a different Exercise type" (listening).

### `reading_writing_fill_in_blanks`
- **Needs**: ReadingReference/ReadingPassage text with ≥3 distinct content words.
- One `content` block showing the passage with numbered blanks `"(1) _____"` inline, plus one
  `radio` per blank (correct word + 2 distractor words pulled from the same text).
```json
{
  "components": [
    { "type": "content", "key": "instructions", "html": "<p>Read the passage below and choose the correct word for each numbered blank.</p>" },
    { "type": "content", "key": "passage", "html": "<p>The team must (1) _____ the report before Friday. Everyone should (2) _____ their sections by Wednesday.</p>" },
    { "type": "radio", "key": "answer_0", "label": "Blank 1", "input": true,
      "values": [ { "label": "submit", "value": "opt_0" }, { "label": "review", "value": "opt_1" }, { "label": "archive", "value": "opt_2" } ],
      "quiz": { "enabled": true, "rule": { "kind": "single_choice", "correctAnswer": "opt_0", "points": 1 } } },
    { "type": "radio", "key": "answer_1", "label": "Blank 2", "input": true,
      "values": [ { "label": "finish", "value": "opt_0" }, { "label": "submit", "value": "opt_1" }, { "label": "review", "value": "opt_2" } ],
      "quiz": { "enabled": true, "rule": { "kind": "single_choice", "correctAnswer": "opt_0", "points": 1 } } }
  ]
}
```

### `reorder_paragraphs`
- **Needs**: ReadingPassage with ≥3 distinct paragraphs (split on blank lines), take up to 6.
- Identical shape to `reorder_words` but rows are whole paragraphs in a disabled `textarea`, not
  single words in a `textfield`.
```json
{
  "components": [
    { "type": "content", "key": "instructions", "html": "<p>Drag the paragraphs below into the correct logical order.</p>" },
    { "type": "datagrid", "key": "paragraphs", "reorder": true, "disableAddingRemovingRows": true,
      "defaultValue": [
        { "itemId": "p2", "text": "Finally, submit the completed form to HR." },
        { "itemId": "p0", "text": "First, download the onboarding form from the portal." },
        { "itemId": "p1", "text": "Next, fill in your personal and banking details." }
      ],
      "components": [ { "type": "hidden", "key": "itemId" }, { "type": "textarea", "key": "text", "disabled": true } ],
      "quiz": { "enabled": true, "rule": { "kind": "ordered_sequence", "correctOrder": ["p0", "p1", "p2"], "points": 1 } } }
  ]
}
```

### `highlight_incorrect_words`
- **Needs**: Listening transcript with ≥2 distinct content words (length ≥5, alphabetic), up to 3.
- `audioPlayer` + a custom `highlightWords` component; altered words are real words from the same
  transcript rotated into wrong positions (never invented text), student selects the wrong ones.
```json
{
  "components": [
    { "type": "content", "key": "instructions", "html": "<p>Listen to the audio, then select every displayed word that does not match what you heard.</p>" },
    { "type": "audioPlayer", "key": "listening_audio" },
    { "type": "highlightWords", "key": "answer", "input": true, "label": "Select every word that doesn't match the audio.",
      "tokens": [
        { "id": "t0", "text": "Please" }, { "id": "t1", "text": "submit" }, { "id": "t2", "text": "the" },
        { "id": "t3", "text": "budget" }, { "id": "t4", "text": "report" }, { "id": "t5", "text": "by" }, { "id": "t6", "text": "Friday" }
      ],
      "quiz": { "enabled": true, "rule": { "kind": "multiple_choice", "correctAnswers": ["t1", "t4"], "points": 1,
        "incorrectFeedback": "The audio actually said: submit, report." } } }
  ]
}
```
- `correctAnswers` are the token `id`s whose displayed `text` was altered from the real audio.

### `write_from_dictation`
- **Needs**: Listening transcript, ≥2 sentences (split on `. ! ?`, discard &lt;10 chars), up to 3.
- `audioPlayer` + one `textfield` per sentence, exact transcript text as the answer.
```json
{
  "components": [
    { "type": "content", "key": "instructions", "html": "<p>Listen to the audio, then type exactly what you hear for each sentence below.</p>" },
    { "type": "audioPlayer", "key": "listening_audio" },
    { "type": "textfield", "key": "answer_0", "label": "Sentence 1", "input": true,
      "quiz": { "enabled": true, "rule": { "kind": "text_normalized", "correctAnswer": "Please submit the budget report by Friday.", "points": 1 } } },
    { "type": "textfield", "key": "answer_1", "label": "Sentence 2", "input": true,
      "quiz": { "enabled": true, "rule": { "kind": "text_normalized", "correctAnswer": "Let me know if you have any questions.", "points": 1 } } }
  ]
}
```

### `reading_multiple_choice_single`, `listening_multiple_choice_single`, `highlight_correct_summary`
- Same `radio` shape as `multiple_choice_single` (§A.4), but the question and correct answer come
  from AI reading a real excerpt/transcript, not a resource's own definition. Deliberate exception
  to "AI never supplies the correct answer" — see the AI prompt rules below.
- `reading_multiple_choice_single` question is over a ReadingReference/ReadingPassage excerpt.
  `listening_multiple_choice_single`/`highlight_correct_summary` are over a Listening transcript —
  `highlight_correct_summary`'s question is fixed ("Which summary best matches what you heard?")
  and its 4 options are one-sentence summaries, not direct-answer options.
- **AI generation rules** (verbatim from `AiExerciseGenerationService`'s system prompt):
  - promptText: one specific comprehension question about the excerpt/transcript, answerable by
    picking a single option — never a generic question that could apply to any passage.
  - correctAnswerText: the single unambiguous correct answer, based only on what the text actually
    says — never invent details not present in it.
  - distractors: exactly 3 short, plausible-but-clearly-INCORRECT answers, similar length/style to
    the correct answer, that a careless reader/listener might mistakenly pick — but definitively
    wrong based on the text. Never synonyms/paraphrases/partial restatements of the correct answer.
- Fallback if no excerpt/transcript available: use `short_answer`.

### `reading_multiple_choice_multi`, `listening_multiple_choice_multi`
- Same idea as above but `selectboxes` (multi-select), ≥2 correct answers.
```json
{
  "components": [
    { "type": "content", "key": "instructions", "html": "<p>Select all that apply.</p>" },
    { "type": "content", "key": "passage", "html": "<p>The proposal covers budget, timeline, and staffing for Q3.</p>" },
    { "type": "selectboxes", "key": "answer", "label": "Which topics does the proposal cover? Select all that apply.", "input": true,
      "values": [
        { "label": "Budget", "value": "opt_0" }, { "label": "Timeline", "value": "opt_1" },
        { "label": "Staffing", "value": "opt_2" }, { "label": "Marketing", "value": "opt_3" }, { "label": "Legal review", "value": "opt_4" }
      ],
      "quiz": { "enabled": true, "rule": { "kind": "multiple_choice", "correctAnswers": ["opt_0", "opt_1", "opt_2"], "points": 1 } } }
  ]
}
```
- AI rules: ≥2 distinct correct answers based only on the text; 2–3 distractors, none a paraphrase
  of a correct answer.

### `select_missing_word`
- **Needs**: Listening transcript with ≥1 eligible content word (length ≥5, alphabetic). The
  blanked word is picked **deterministically** (first eligible word) — AI supplies only distractors.
```json
{
  "components": [
    { "type": "content", "key": "instructions", "html": "<p>Read the transcript below and select the word that completes the blank.</p>" },
    { "type": "content", "key": "passage", "html": "<p>Please _____ the budget report by Friday afternoon.</p>" },
    { "type": "radio", "key": "answer", "label": "Select the missing word", "input": true,
      "values": [
        { "label": "submit", "value": "opt_0" }, { "label": "delete", "value": "opt_1" },
        { "label": "postpone", "value": "opt_2" }, { "label": "forget", "value": "opt_3" }
      ],
      "quiz": { "enabled": true, "rule": { "kind": "single_choice", "correctAnswer": "opt_0", "points": 1 } } }
  ]
}
```
- Distractors: same part of speech/similar length, plausible in the blank grammatically, but wrong
  in context — never a synonym of the real word.

## A.6 🟢 Launchable — text-based AI-graded, widened 2026-09-04 (7 types)

Share one shape: a `content` block for the prompt/scenario + one `textarea` component with
`quiz.rule.kind: "ai_graded"` (see §A.3). Always leave `correctAnswer` unset for these.

```json
{
  "components": [
    { "type": "content", "key": "instructions", "html": "<p>&lt;fixed instruction — see table&gt;</p>" },
    { "type": "content", "key": "prompt", "html": "<p>&lt;the scenario/passage/transcript text&gt;</p>" },
    { "type": "textarea", "key": "answer", "label": "&lt;response label — see table&gt;", "input": true,
      "quiz": { "enabled": true, "rule": { "kind": "ai_graded", "points": 1, "requiresManualOrAiEvaluation": true } } }
  ]
}
```

| Key | Fixed instruction | Response label |
|---|---|---|
| `email_reply` | "Read the scenario below and write your email reply." | "Your email reply" |
| `open_writing_task` | "Complete the writing task below." | "Your response" |
| `write_essay` | "Read the essay prompt below and write a structured response." | "Your essay" |
| `teams_chat_simulation` | "Read the chat message below and write a concise, professional reply." | "Your reply" |
| `summarize_spoken_text` | "Read the transcript below and write a concise summary in your own words." | "Your summary" |
| `summarize_written_text` | "Read the passage below and write a concise summary in your own words." | "Your summary" |
| `lesson_reflection` | "Reflect on what you just learned in this Lesson." | "What was the key takeaway for you, and how will you use it?" |

`lesson_reflection` is the one exception sourced from the Lesson's own body text, not a Resource
Bank excerpt — its `prompt` block should be the Lesson's own teaching content, not an external
passage.

## A.7 🟠 OPEN-ENDED, UNSCORED (speaking — 9 types, still out of scope)

Real composer exists (creatable via Lesson "Generate Exercises"), but the response is spoken audio
with no STT wiring into this pipeline yet — cannot be AI-graded here (unlike the text types in
A.6). Do not mark `ai_graded` on a `speakingResponse` component; it will not be scored.

**Speaking shape** (`spoken_response_from_prompt`, `respond_to_situation`, `answer_short_question`,
`speaking_roleplay_turn`, `read_aloud`, `retell_lecture`, `summarize_group_discussion`,
`describe_image`, `repeat_sentence`):
```json
{
  "components": [
    { "type": "content", "key": "instructions", "html": "<p>&lt;fixed instruction — see table&gt;</p>" },
    { "type": "content", "key": "prompt", "html": "<p>&lt;the scenario/situation/question text&gt;</p>" },
    { "type": "speakingResponse", "key": "answer", "label": "Your spoken response" }
  ]
}
```
`describe_image` swaps the `prompt` content block for `<img src="..." alt="Describe this image" style="max-width:100%;" />`.
`repeat_sentence`/multi-item variants can repeat the speaking block per sentence/item (`answer_0`,
`answer_1`, ...).

| Key | Fixed instruction |
|---|---|
| `spoken_response_from_prompt` | "Respond aloud to the prompt below." |
| `respond_to_situation` | "Read the situation below and speak an appropriate response." |
| `answer_short_question` | "Read the question below and speak your answer clearly." |
| `speaking_roleplay_turn` | "Read the roleplay scenario below and record your spoken turn." |
| `read_aloud` | "Read the text below aloud, as clearly and naturally as possible." |
| `retell_lecture` | "Read the lecture transcript below and retell the main ideas in your own words." |
| `summarize_group_discussion` | "Read the discussion transcript below and summarize the main points, speaker views, and outcomes." |
| `describe_image` | "Look at the image below and describe what you see, as clearly and naturally as possible." |
| `repeat_sentence` | "Read each sentence below, then repeat it aloud as accurately as you can." |

## A.8 ⚫ NO GENERATION PATH (3 types)

`gap_fill_workplace_phrase`, `listen_and_answer`, `listen_and_gap_fill` exist only as
`ExercisePatternKey` constants and disabled catalog rows routed through the dead Legacy
`ActivityType` enum, not through either generation service. There is no `AuthoringSchemaJson`
convention to imitate for these — **do not generate content for these keys.** Use `gap_fill` /
`reading_fill_in_blanks` / `listening_fill_in_blanks` / `short_answer` instead — same effective
student experience, with a real, working import path.

## A.9 ⚪ DEAD / PERMANENTLY DISABLED (4 types)

`listening_comprehension`, `writing_scenario`, `speaking_roleplay`, `vocabulary_practice`. Pre-bank-
first Legacy model. Never enabled, never getting a composer. Use the equivalent 🟢/🟠 type above
instead.

## A.10 ⏸ PLANNED / INERT (1 type)

`formio_practice_gym_pilot`. Seeded `ImplementationStatus="planned"`; inert until an admin
explicitly flips it to `"ready"`. Do not generate content for this key.

## A.11 Universal rules for the AI, regardless of type

- Keep vocabulary/sentence complexity appropriate for the requested CEFR level.
- Never include real company names, real person names, phone numbers, or other sensitive content —
  use plausible generic workplace scenarios.
- Return only the JSON object/schema — no markdown fences, no prose outside the JSON.
- Never leak the correct answer in visible text (a `radio`/`selectboxes` label, a `content` block,
  or a `gapFillCloze template`) outside its designated answer field/blank.
- One `activityType` per Exercise — don't mix shapes from two different sections in one schema.

---

# §B — Legacy: ExercisePattern Engine (Today's Lesson / Practice Gym runtime)

The content below predates §A and describes a separate system: `ExercisePattern`-keyed
`LearningActivity` rows, generated by Today's Lesson session generation and (for the
`formio_practice_gym_pilot` bridge only) Practice Gym. Still live for those two surfaces. Do not
use this section's pattern keys when authoring a Lesson's Exercises — use §A.

## Purpose

An `ExercisePattern` defines the teaching structure of one step within a lesson session.

It is not a content template. It defines: what skill is practised, what input the student receives, what output is expected, how it is scored, and how long it takes.

Content (the actual text, audio, questions, prompts) is generated by AI or deterministically for each individual exercise instance.

SpeakPath treats a lesson as a classroom sequence:

```
Teach -> Practice -> Feedback
```

The skill focus answers what the student is learning, such as listening,
reading, speaking, writing, vocabulary, or grammar. The exercise pattern answers
how the student practises it, such as matching, gap fill, email reply, workplace
chat, or spoken response. Do not use `ActivityType` as the product experience.
It is an implementation routing detail.

The same active exercise patterns can be used by Today's Lesson and Practice
Gym. Today's Lesson should prefer ready buffered `LearningSession` exercises.
Practice Gym should prefer ready `PracticeActivityCache` rows before any
on-demand generation.

---

## ExercisePattern Model

```json
{
  "key": "listen_and_gap_fill",
  "name": "Listen and Gap Fill",
  "primarySkill": "Listening",
  "secondarySkills": ["Vocabulary", "Grammar"],
  "inputMode": "Audio",
  "outputMode": "Text",
  "interactionMode": "Individual",
  "estimatedMinutes": 4,
  "difficulty": "B1",
  "teachingPurpose": "notice useful workplace phrases from audio",
  "workplaceContext": true,
  "scoringDimensions": ["listening comprehension", "vocabulary accuracy"]
}
```

### Fields

| Field | Type | Notes |
|---|---|---|
| key | string | Unique identifier used in code and DB |
| name | string | Human-readable display name |
| primarySkill | string | Main skill being practised |
| secondarySkills | string[] | Additional skills involved |
| inputMode | InputMode | Text, Audio, Image, None |
| outputMode | OutputMode | Text, Audio, Selection, None |
| interactionMode | string | Individual, Simulation |
| estimatedMinutes | int | Default time estimate |
| teachingPurpose | string | Why this exercise is used in a lesson |
| workplaceContext | bool | Whether it uses a workplace scenario |
| scoringDimensions | string[] | What is evaluated |

---

## Pattern Library

### INPUT / COMPREHENSION

#### `listen_and_answer`
- **Primary:** Listening
- **Secondary:** Vocabulary
- **Input:** Audio
- **Output:** Text (short answers)
- **Purpose:** check understanding of a workplace audio message
- **Minutes:** 4

#### `listen_and_gap_fill`
- **Primary:** Listening
- **Secondary:** Vocabulary, Grammar
- **Input:** Audio
- **Output:** Text (fill in blanks)
- **Purpose:** notice useful phrases from audio; train active listening
- **Minutes:** 4

#### `listen_and_take_notes`
- **Primary:** Listening
- **Secondary:** Writing, Summarising
- **Input:** Audio
- **Output:** Text (notes)
- **Purpose:** train active note-taking from workplace messages
- **Minutes:** 5

#### `read_and_answer`
- **Primary:** Reading
- **Secondary:** Vocabulary
- **Input:** Text (workplace message, email, report excerpt)
- **Output:** Text (short answers)
- **Purpose:** comprehension of written workplace communication
- **Minutes:** 4

#### `read_and_summarise`
- **Primary:** Reading
- **Secondary:** Writing, Summarising
- **Input:** Text
- **Output:** Text (summary)
- **Purpose:** extract key information and express it concisely
- **Minutes:** 5

#### `read_teams_thread_and_identify_tone`
- **Primary:** Reading
- **Secondary:** Vocabulary, Workplace Tone
- **Input:** Text (Teams-style chat thread)
- **Output:** Selection + Text (identify tone, explain choice)
- **Purpose:** develop awareness of professional digital communication tone
- **Minutes:** 4

---

### VOCABULARY / COLLOCATION

#### `phrase_match`
- **Primary:** Vocabulary
- **Secondary:** None
- **Input:** Text (phrase list + meanings)
- **Output:** Selection (match pairs)
- **Purpose:** introduce or review key workplace phrases before deeper use
- **Classroom structure:** word or phrase cards with meaning and context first; matching practice second; feedback after submit
- **Minutes:** 2

#### `collocation_match`
- **Primary:** Vocabulary
- **Secondary:** Grammar
- **Input:** Text (word pairs to match)
- **Output:** Selection
- **Purpose:** build natural English word combinations (make a decision, raise a concern)
- **Minutes:** 3

#### `sentence_completion`
- **Primary:** Vocabulary
- **Secondary:** Grammar
- **Input:** Text (incomplete sentences)
- **Output:** Text
- **Purpose:** practise using target vocabulary in context
- **Minutes:** 3

#### `choose_best_phrase`
- **Primary:** Vocabulary
- **Secondary:** Workplace Tone
- **Input:** Text (scenario + 3–4 phrase options)
- **Output:** Selection
- **Purpose:** choose the most appropriate workplace phrasing
- **Minutes:** 3

#### `gap_fill_with_workplace_phrase`
- **Primary:** Vocabulary
- **Secondary:** Grammar
- **Input:** Text (paragraph with gaps, word bank provided)
- **Output:** Text
- **Purpose:** practise target phrases in a realistic workplace context
- **Classroom structure:** one focused vocabulary or grammar explanation first; fill-in-the-blank practice second; feedback after submit
- **Minutes:** 4

#### `direct_to_professional_phrase`
- **Primary:** Vocabulary
- **Secondary:** Workplace Tone
- **Input:** Text (casual/direct phrase to rewrite)
- **Output:** Text
- **Purpose:** convert informal or blunt phrasing to professional English
- **Minutes:** 3

---

### GRAMMAR / LANGUAGE FOCUS

#### `error_correction`
- **Primary:** Grammar
- **Secondary:** Vocabulary
- **Input:** Text (sentences with errors)
- **Output:** Text (corrected sentences)
- **Purpose:** notice and fix common grammar mistakes
- **Minutes:** 4

#### `sentence_reordering`
- **Primary:** Grammar
- **Secondary:** Vocabulary
- **Input:** Text (scrambled words or clauses)
- **Output:** Text (correct order)
- **Purpose:** practise sentence structure and word order
- **Minutes:** 3

#### `guided_sentence_building`
- **Primary:** Grammar
- **Secondary:** Vocabulary
- **Input:** Text (prompts: topic + required phrase)
- **Output:** Text (student composes sentence)
- **Purpose:** guided production of grammatically correct workplace sentences
- **Minutes:** 4

#### `rewrite_for_tense`
- **Primary:** Grammar
- **Input:** Text (present-tense paragraph)
- **Output:** Text (rewritten in target tense)
- **Purpose:** practise tense accuracy in workplace narratives
- **Minutes:** 4

#### `rewrite_for_polite_tone`
- **Primary:** Grammar
- **Secondary:** Workplace Tone
- **Input:** Text (direct or blunt message)
- **Output:** Text (polite rewrite)
- **Purpose:** practise formal request structures, modal verbs, softening language
- **Minutes:** 4

---

### WORKPLACE COMMUNICATION

#### `teams_chat_simulation`
- **Primary:** Writing
- **Secondary:** Workplace Tone, Vocabulary
- **Input:** Text (Teams-style message from colleague/manager)
- **Output:** Text (student reply)
- **Purpose:** practise concise, professional digital communication
- **Minutes:** 5
- **Evaluation rubric (`activity_evaluate_teams_chat_simulation`):** in addition to grammar/vocabulary/tone, the AI evaluates whether the reply addresses the exercise's `learningGoal` (e.g. asking for clarification, giving a status update), whether the tone is appropriate (not over-apologising, not too casual/formal), whether the message is clear, and — if relevant to the goal — whether the student asked a useful clarifying question. The `learningGoal` is shown to the student as a small "Goal" label above the chat thread.
- **See:** [TeamsChatSimulation design](#teams-chat-simulation)

#### `email_reply`
- **Primary:** Writing
- **Secondary:** Grammar, Vocabulary, Tone
- **Input:** Text (workplace email)
- **Output:** Structured email reply — separate `subject` and `body` fields (`EmailReplyComponent`)
- **Purpose:** structured workplace writing with correct format and tone
- **Minutes:** 7
- **Submission shape:** `{ "subject": "...", "body": "..." }`, evaluated by `activity_evaluate_email_reply` (subject clarity/relevance + body grammar/vocabulary/tone/structure)

#### `meeting_followup`
- **Primary:** Writing
- **Secondary:** Summarising
- **Input:** Text (brief meeting notes or scenario description)
- **Output:** Text (follow-up message or action list)
- **Purpose:** professional summary and follow-up communication
- **Minutes:** 6

#### `incident_update`
- **Primary:** Writing
- **Secondary:** Grammar, Vocabulary
- **Input:** Text (situation description)
- **Output:** Text (professional incident update message)
- **Purpose:** concise professional reporting under pressure
- **Minutes:** 5

#### `clarification_request`
- **Primary:** Writing
- **Secondary:** Vocabulary, Tone
- **Input:** Text (ambiguous instruction or message)
- **Output:** Text (polite clarification request)
- **Purpose:** practise asking for clarification without appearing incompetent
- **Minutes:** 5

#### `escalation_message`
- **Primary:** Writing
- **Secondary:** Tone, Vocabulary
- **Input:** Text (unresolved issue scenario)
- **Output:** Text (escalation message to manager)
- **Purpose:** professional escalation language and tone calibration
- **Minutes:** 6

---

### SPEAKING

#### `spoken_response_from_prompt`
- **Primary:** Speaking
- **Secondary:** Vocabulary, Grammar
- **Input:** Text (workplace scenario prompt)
- **Output:** Audio
- **Purpose:** practise clear, organised spoken workplace response
- **Minutes:** 5

#### `roleplay_speaking_turn`
- **Primary:** Speaking
- **Secondary:** Vocabulary, Tone
- **Input:** Audio or Text (manager/colleague prompt)
- **Output:** Audio
- **Purpose:** workplace roleplay in turn-based format
- **Minutes:** 5

#### `listen_then_speak`
- **Primary:** Speaking
- **Secondary:** Listening, Vocabulary
- **Input:** Audio (short instruction or question)
- **Output:** Audio (spoken response)
- **Purpose:** integrated listening + speaking for realistic interaction
- **Minutes:** 6

#### `explain_using_target_phrases`
- **Primary:** Speaking
- **Secondary:** Vocabulary
- **Input:** Text (scenario + required phrases to use)
- **Output:** Audio
- **Purpose:** guided speaking that forces use of target vocabulary
- **Minutes:** 5

---

### MICRO LESSON / INPUT TEACHING

#### `micro_lesson_phrases`
- **Primary:** Vocabulary
- **Secondary:** Grammar
- **Input:** Text (AI teacher explanation: target phrases, usage rules, examples)
- **Output:** None (read-only / listen-only step)
- **Purpose:** teach before practise — introduce phrases the student will use in subsequent exercises
- **Minutes:** 2

#### `micro_lesson_mistake`
- **Primary:** Reflection
- **Secondary:** Grammar
- **Input:** Text (AI explanation of a common mistake pulled from student memory)
- **Output:** None (read-only)
- **Purpose:** short targeted correction of a recurring error before the student practises again
- **Minutes:** 2

#### `micro_lesson_dialogue`
- **Primary:** Listening
- **Secondary:** Vocabulary
- **Input:** Text or Audio (short example workplace dialogue)
- **Output:** None (read-only / listen-only)
- **Purpose:** model natural workplace English before the student attempts a similar task
- **Minutes:** 2

---

### CALL MODE / OPEN SPEAKING (future P2)

These patterns are designed now but not implemented until the Call Mode sprint.

#### `call_mode_single_turn`
- **Primary:** Speaking
- **Secondary:** Listening, Vocabulary
- **Input:** Audio (AI speaks first — question or instruction)
- **Output:** Audio (student replies)
- **Purpose:** realistic phone/meeting turn: student must respond to an AI-generated spoken prompt
- **Interaction:** Simulation (AI-first)
- **Minutes:** 3

#### `call_mode_multi_turn`
- **Primary:** Speaking
- **Secondary:** Listening, Vocabulary, Tone
- **Input:** Audio (AI-driven multi-turn conversation)
- **Output:** Audio (multiple student turns)
- **Purpose:** full workplace AI call simulation: manager update request, complaint, or meeting follow-up; AI leads; student responds across 3–5 turns; post-call transcript and feedback
- **Interaction:** Simulation (AI-first, multi-turn)
- **Minutes:** 8

Workplace call scenarios:
- Manager asks for project update
- Customer complaint call
- Interview practice (mock interview)
- Meeting follow-up confirmation
- Explaining a delay by phone

Post-call evaluation dimensions:
- Clarity and structure of responses
- Vocabulary range and appropriateness
- Professional tone throughout the call
- Response completeness (addressed all questions)
- Grammar accuracy in spoken output

---

### REFLECTION / REVIEW

#### `mistake_review`
- **Primary:** Reflection
- **Secondary:** Grammar, Vocabulary
- **Input:** Text (student's previous mistakes from learning memory)
- **Output:** Text (student rewrites or explains corrections)
- **Purpose:** targeted review of recurring errors
- **Minutes:** 4

#### `vocabulary_queue_review`
- **Primary:** Vocabulary
- **Input:** Text (vocabulary items from student's queue)
- **Output:** Selection or Text
- **Purpose:** spaced repetition of saved vocabulary
- **Minutes:** 3

#### `lesson_reflection`
- **Primary:** Reflection
- **Input:** Text (session summary generated by AI)
- **Output:** Text (optional student note or self-rating)
- **Purpose:** consolidation, metacognitive awareness, session closing
- **Minutes:** 2

#### `retry_best_attempt`
- **Primary:** varies
- **Input:** Text (student's previous best attempt)
- **Output:** Text or Audio
- **Purpose:** revisit a previous activity with new understanding to improve score
- **Minutes:** 5

---

## Teams Chat Simulation

`teams_chat_simulation` is a high-priority pattern for workplace English.

### Content JSON Shape

```json
{
  "patternKey": "teams_chat_simulation",
  "scenario": "Your manager asks about the status of a document submission.",
  "chatThread": [
    {
      "sender": "Manager",
      "message": "Hi, can you give me an update on the IFC submittal? We were expecting it yesterday.",
      "timestamp": "09:14"
    }
  ],
  "studentRole": "Document Controller",
  "targetPhrases": ["I apologise for the delay", "I'll have it ready by", "Could you please confirm"],
  "toneGuidance": "Professional and solution-focused. Avoid blaming others.",
  "wordLimit": 60,
  "difficulty": "B1"
}
```

### Expected UI

- Teams-style chat bubble layout (sender above, student reply below)
- Character/word counter visible while typing
- Target phrases shown as hints (collapsible)
- Submit → AI evaluates reply
- Feedback: tone score, phrase usage, conciseness rating, improved version

### Evaluation Dimensions

- Professionalism of tone
- Use of target phrases
- Conciseness (within word limit)
- Response completeness (answers the manager's question)
- Grammar accuracy

### How it differs from WritingScenario / email_reply

- Short, conversational format (not a formal email)
- Turn-based context (a real message to reply to)
- Word limit enforced (60–100 words)
- Tone specifically evaluated for digital workplace chat norms
- Can be embedded inside a lesson session or used in Practice Gym

---

## Frontend Renderer Contract

Pattern-generated activities are rendered by `ActivityDto.interactionMode`, not by `ActivityType`.

`ActivityLessonComponent` passes the full activity DTO into `ExerciseRendererComponent`. The renderer shell parses the pattern `contentJson`, normalises minor schema differences between legacy DTO fields and pattern payloads, and dispatches to one small interaction component:

| InteractionMode | Renderer | MVP pattern support |
|---|---|---|
| `ReadOnly` | `ReadOnlyStepComponent` | `lesson_reflection` |
| `FreeTextEntry` | `FreeTextEntryComponent` | `spoken_response_from_prompt`, free-text fallback |
| `MatchingPairs` | `MatchingPairsComponent` | `phrase_match` |
| `GapFill` | `GapFillComponent` | `gap_fill_workplace_phrase` |
| `AudioAndFreeText` | `AudioAndFreeTextComponent` | `listen_and_answer` |
| `AudioAndGapFill` | `AudioAndGapFillComponent` | `listen_and_gap_fill` |
| `ChatReply` | `ChatReplyComponent` | `teams_chat_simulation` |
| `EmailReply` | `EmailReplyComponent` | `email_reply` |
| `FreeTextEntry` | `FreeTextEntryComponent` | `open_writing_task` |
| `AudioResponse` | speaking recording UI (`speakingScenario`/`speakingRecord` blocks, activity-type-keyed, not via `ExerciseRendererComponent`) | `speaking_roleplay_turn` |

Each renderer emits one structured answer payload to the parent. The parent submits via the existing activity attempt endpoints. The backend routes by `MarkingMode` through `IPatternEvaluationRouter`. The `ActivityFeedbackDto` returns `patternEvaluation: PatternEvaluationDto | null` — non-null for pattern-keyed activities. The frontend renders `PatternEvaluationResultComponent` when present; legacy feedback sections gate on `!patternEvaluation`.

`contentJson` is returned to the frontend only for pattern-keyed activities. Legacy listening activities do not expose raw content JSON before submission because it can contain transcripts or expected answers.

## Pattern Evaluation — MarkingMode × Pattern matrix

| Pattern key | InteractionMode | MarkingMode | Evaluator | Result UI branch |
|---|---|---|---|---|
| `phrase_match` | `MatchingPairs` | `KeyedSelection` | `KeyedSelectionEvaluator` | MatchingPairs |
| `gap_fill_workplace_phrase` | `GapFill` | `ExactMatch` | `ExactMatchEvaluator` | GapFill |
| `listen_and_gap_fill` | `AudioAndGapFill` | `ExactMatch` | `ExactMatchEvaluator` | GapFill |
| `listen_and_answer` | `AudioAndFreeText` | `AiStructured` | `AiStructuredEvaluator` | ListenAndAnswer |
| `email_reply` | `EmailReply` | `AiStructured` | `AiStructuredEvaluator` | Chat/Email |
| `teams_chat_simulation` | `ChatReply` | `AiStructured` | `AiStructuredEvaluator` | Chat/Email |
| `spoken_response_from_prompt` | `FreeTextEntry` | `AiOpenEnded` | `AiOpenEndedEvaluator` | SpokenResponse |
| `open_writing_task` | `FreeTextEntry` | `AiOpenEnded` | `AiOpenEndedEvaluator` | SpokenResponse (open-ended writing feedback) |
| `speaking_roleplay_turn` | `AudioResponse` | `AiOpenEnded` | `AiOpenEndedEvaluator` (via `/speaking-attempt`) | SpokenResponse (speaking feedback) |
| `lesson_reflection` | `ReadOnly` | `NoMarking` | `NoMarkingEvaluator` | ReadOnly (complete state) |

---

## Usage in Session Generator

When the session generator selects exercise patterns, it applies these rules:

1. Sessions begin with a low-anxiety exercise (phrase_match, read_and_answer, listen_and_answer) or a micro lesson.
2. Micro lesson patterns (`micro_lesson_*`) always precede the first practice exercise of the same type.
3. Productive tasks (email_reply, teams_chat_simulation, spoken_response_from_prompt) always follow input and vocabulary exercises.
4. Reflection/review patterns always appear last in the session.
5. The same pattern key must not appear twice in one session.
6. Vocabulary/review patterns may appear early if the student has items due in their vocabulary queue.
7. Pattern difficulty must match student CEFR level (±0.5 levels allowed).
8. `call_mode_*` patterns are only valid in Practice Gym Call Mode or a dedicated Call Mode session type — they do not appear in standard guided lesson sessions.

---

## Pattern Implementation Priority

| Priority | Pattern Keys |
|---|---|
| P0 (session model) | `lesson_reflection`, `phrase_match`, `listen_and_answer`, `listen_and_gap_fill`, `gap_fill_with_workplace_phrase`, `email_reply`, `spoken_response_from_prompt`, `open_writing_task`, `speaking_roleplay_turn` |
| P1 | `teams_chat_simulation`, `read_and_answer`, `read_and_summarise`, `collocation_match`, `sentence_completion`, `vocabulary_queue_review`, `mistake_review`, `micro_lesson_phrases`, `micro_lesson_dialogue` |
| P2 | `listen_then_speak`, `listen_and_take_notes`, `read_teams_thread_and_identify_tone`, `direct_to_professional_phrase`, `rewrite_for_polite_tone`, `clarification_request`, `escalation_message`, `micro_lesson_mistake` |
| P2 (Call Mode sprint) | `call_mode_single_turn`, `call_mode_multi_turn` |
| P3 | `retry_best_attempt`, `meeting_followup`, `incident_update`, `rewrite_for_tense`, `sentence_reordering`, `guided_sentence_building`, `error_correction`, `choose_best_phrase` |
