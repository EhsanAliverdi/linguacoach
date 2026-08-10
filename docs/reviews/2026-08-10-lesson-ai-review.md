# Lesson AI Review — content, media, structure, style, and pedagogy audit

**Date:** 2026-08-10
**Related sprint/feature:** follow-on to the same day's
`docs/reviews/2026-08-10-lesson-editing-media-editor-pdf-export.md` (Approved-lesson editing,
in-Lesson media editor, PDF export) — this doc covers the fourth item added mid-session: an
on-demand AI audit of a Lesson.

## Files reviewed / changed

Backend:
- `src/LinguaCoach.Application/Ai/IAiProvider.cs` — `AiRequest.ImageAttachments` (new),
  `AiImageAttachment` record (new).
- `src/LinguaCoach.Infrastructure/Ai/GeminiProvider.cs`, `OpenAiProvider.cs`, `AnthropicProvider.cs`
  — each now sends attached images using its own native multimodal message format.
- `src/LinguaCoach.Domain/Entities/Lesson.cs` — 5 new AI-review fields + `RecordAiReview()`.
- `src/LinguaCoach.Persistence/Configurations/LessonConfiguration.cs` + new migration
  `20260809212740_AddLessonAiReview`.
- `src/LinguaCoach.Application/Lessons/LessonAiReviewContracts.cs` (new) — `ILessonAiReviewService`,
  `LessonAiReviewFinding`, `LessonAiReviewResult`, `LessonAiReviewException`.
- `src/LinguaCoach.Infrastructure/Lessons/LessonAiReviewService.cs` (new) — the implementation.
- `src/LinguaCoach.Persistence/Seed/DefaultAiSeeder.cs` — new prompt (`lesson_ai_review`) and new
  AI Config category (`llm.lesson-review`).
- `src/LinguaCoach.Infrastructure/Ai/AiExecutionService.cs` — category routing for the new feature.
- `src/LinguaCoach.Infrastructure/DependencyInjection.cs` — DI registration.
- `src/LinguaCoach.Application/Lessons/LessonContracts.cs`, `LinguaCoach.Infrastructure/Lessons/LessonMappers.cs`
  — `LessonDto` carries the latest saved review.
- `src/LinguaCoach.Api/Controllers/AdminLessonController.cs` — `POST {id}/ai-review`.
- `src/LinguaCoach.Infrastructure/LinguaCoach.Infrastructure.csproj` — added `AngleSharp` (was
  already a transitive dependency via `HtmlSanitizer`; pinned explicitly since it's now used
  directly for HTML parsing).
- `tests/LinguaCoach.UnitTests/Lessons/LessonAiReviewServiceTests.cs` (new, 5 tests).

Frontend:
- `src/LinguaCoach.Web/src/app/core/models/admin-lesson.models.ts` — `LessonDto` AI-review fields,
  `LessonAiReviewFinding`/`LessonAiReviewResult`.
- `.../core/services/admin-lesson.service.ts` — `aiReview()`.
- `.../admin-lesson-detail/admin-lesson-detail.component.ts`/`.html` — "🤖 Review with AI" button,
  a "Last review: …" shortcut when one exists, and a results modal (verdict badge, findings list
  grouped with severity/category badges).

## Findings and decisions

User asked for a "Review with AI" button that audits "everything: content, media, structure,
style" and makes sure the Lesson "is actually teaching something." Two scoping decisions via
AskUserQuestion:

1. **Media review depth**: offered full visual review (vision model sees the actual images) vs.
   text/structure-only. User chose **both — full visual, structural, content, and media review,
   "making sure it is actually teaching something"** (an explicit pedagogy dimension, not just
   correctness).
2. **Persistence**: offered save-the-latest vs. ephemeral. User chose **save the latest** — the
   Lesson keeps its most recent review's verdict/findings/provider/model/timestamp, visible again
   without re-running.

### Technical approach

The existing `IAiProvider`/`AiRequest` abstraction (`GeminiProvider`/`OpenAiProvider`/
`AnthropicProvider`, resolved via `IAiProviderResolver` from a DB-driven `AiConfigCategory`, routed
by `AiExecutionService` with fallback + usage logging) was **text-only** — no way to send an image
alongside a prompt. Rather than build a parallel vision-only pipeline, extended the one abstraction
all three providers already implement: `AiRequest` gained an optional `ImageAttachments` list, and
each of the three providers was extended to include those images in its own native multimodal
message shape (Gemini `inlineData` parts, OpenAI `ChatMessageContentPart.CreateImagePart`,
Anthropic `ImageContent`/`ImageSource`). A provider/category not configured for vision (or the fake
test provider) simply ignores the field — the review still runs, just text-only. This means every
existing text-generation feature in the app also silently gained the *capability* to send images
(none currently do), at zero cost to them.

New DB-driven category `llm.lesson-review` (seeded `fake`/`fake` like every other category — an
admin must explicitly configure a real vision-capable provider) keeps this consistent with the
existing "admin picks the model per feature" pattern rather than hardcoding a provider choice.

`LessonAiReviewService` parses the Lesson body's rendered HTML via AngleSharp (already a transitive
dependency through `HtmlSanitizer`, now referenced directly) into the same block shapes
`lesson-pdf-export.service.ts`'s TypeScript parser recognizes (heading/paragraph/list/image/audio)
— the two independently need to agree on what a Lesson body actually contains, since one runs
client-side and one server-side. Image bytes are read directly from storage by the embed's storage
key (the same identity `GeneratedMediaAssetService.GetByUrlAsync` and `GetUsagesAsync` already
match against), not via an HTTP round-trip to the app's own `/api/lesson-media` endpoint.

The prompt (seeded via `DefaultAiSeeder`, editable later through the existing admin Prompts page
like every other feature's prompt) explicitly instructs the reviewer to audit Content, Media,
Structure, Style, and Pedagogy in one pass and return strict JSON
(`{ verdict, findings: [{ category, severity, summary, detail }] }`). A malformed/unparseable
response surfaces as a clear `LessonAiReviewException` (400) rather than silently corrupting the
Lesson's saved review.

`Lesson.RecordAiReview()` mirrors `AttachGeneratedMedia`/`ReformatBody`'s "metadata about the
Lesson, not a content edit" shape — allowed at any `ReviewStatus` including Approved, never reopens
review, only overwrites the previous review (no history table, matching `ReviewNotes`'s own
"latest value only" shape).

## AskUserQuestion answers (verbatim decisions)

1. Media review depth: **"both visual and structure and content and media review, making sure it
   is actually teaching something"**.
2. Persistence: **"Save the latest review (Recommended)"**.

## Verification

- Backend: full suite green — `dotnet test` 30 Architecture / 1440 Integration / 2644 Unit,
  0 failures (5 new unit tests covering the full ReviewAsync pipeline against a stub
  `IAiProvider`/`IAiProviderResolver`, per CLAUDE.md's "tests use fake/mock providers, never real
  AI" rule).
- `dotnet build` (solution-wide) clean, including the 3 provider files' new SDK calls — verified
  the exact `ChatMessageContentPart`/`ImageContent`/`GeminiPart` API shapes against the installed
  NuGet packages' XML docs before writing the calls, then confirmed with a real build rather than
  guessing.
- Frontend: `npx tsc --noEmit` and `ng build --configuration production` clean (one real error
  caught and fixed along the way: `sp-admin-badge`'s `size` input only accepts `'sm' | 'md'`, not
  `'lg'`).
- Migration `AddLessonAiReview` generated via `dotnet ef migrations add`, applied to the running
  dev database (verified via `\d lessons` — all 5 columns present), and confirmed the new prompt +
  AI Config category seeded correctly on the rebuilt API container's startup.
- API container rebuilt and redeployed — the feature is live, not just committed.
- Not run: Playwright (per standing instruction).

## Risks / unresolved questions

- The `llm.lesson-review` category defaults to the `fake` provider like every other category — an
  admin must go to AI Config and pick Gemini/OpenAI/Anthropic before this produces a real review.
- Cost: each review call includes however many images the Lesson embeds as multimodal input tokens
  — meaningfully more expensive per call than a text-only feature. No cost ceiling/rate limit is
  applied beyond the existing per-call usage logging (this is an admin-triggered, on-demand action,
  not a per-student automated one, so `IUsageQuotaService`'s student-quota checks don't apply here
  — deliberately, since there is no student in this flow).
- The HTML→block parser (AngleSharp, server-side) and the PDF export's parser (DOMParser,
  client-side) are two independent implementations that must agree on what a Lesson body can
  contain. They're kept in sync by design intent and cross-referenced in each file's comments, but
  there's no shared test asserting they parse the same body identically — worth a follow-up if a
  new body shape is ever introduced.

## Final verdict

Implemented, tested, and verified live. Admin can now run `POST /api/admin/lessons/{id}/ai-review`
(or click "🤖 Review with AI" on the Lesson detail page) to get a holistic, vision-capable audit of
a Lesson's content/media/structure/style/pedagogy, with the result persisted and re-viewable.

## Next recommended action

Configure a real provider (Gemini recommended, matching this session's established image-generation
provider choice) for the `llm.lesson-review` category in AI Config before relying on this in
production. No other follow-up required for this feature as scoped.

## Addendum (same day): "Fix with AI" per finding

User follow-up: "there should be a way to select review and fix that issue if the admin wants.
after review it will show the adjusted lesson, and if admin approves it will be applied."

### Design

Added `ILessonAiFixService.ProposeFixAsync(lessonId, finding)` — a **preview-only** call. It never
writes to the Lesson. An admin clicks "✨ Fix with AI" on any non-Media finding in the AI Review
results modal, and the proposal (revised title/body/examples/commonMistakes/usageNotes plus an
explanation of what changed) renders inline under that finding. "Apply this fix" then calls the
**existing** `PUT /api/admin/lessons/{id}` update endpoint with the proposed fields merged onto the
Lesson's current CEFR/skill/tags/etc. — no new "apply" endpoint was needed, since the 2026-08-10
"allow direct edits on Approved Lessons" change earlier the same day already made that endpoint
usable at any review status. "Discard" just clears the preview.

Media findings don't get a "Fix with AI" button — the underlying issue is pixels in an image, not
text, so a text-rewrite prompt can't address it; those still route to the existing "✏️ Edit image"
modal from earlier in the day.

**Media never reaches the AI for this call**: `LessonAiFixService.SplitBodyForFix` finds the first
`<!-- lesson-media-gap` marker or `<figure` tag in the Lesson body (every media embed in this app —
`LessonMediaGapFillService`, the rich-text editor's insert — always appends to the end of Body, so
this is reliably "everything from here to the end is media") and only sends the prose before it to
the AI. The media suffix is spliced back onto the proposal's body byte-for-byte afterward — the AI
never sees or has a chance to corrupt an image/audio embed. Verified by a dedicated test
(`ProposeFixAsync_strips_embedded_media_before_the_ai_call_and_splices_it_back_unchanged`) asserting
the captured prompt contains neither `lesson-media-gap` nor `<figure`, while the returned proposal
still has the original media block intact.

Routed through the existing `llm.generation` category (Content Generation) rather than a new
category — this is a text-rewrite task like Lesson generation, not a vision task like the review
itself, so it reuses whatever provider is already configured there.

### Files changed (delta from the base AI Review feature above)

- `src/LinguaCoach.Application/Lessons/LessonAiReviewContracts.cs` — `ILessonAiFixService`,
  `LessonAiFixProposal`, `LessonAiFixException`.
- `src/LinguaCoach.Infrastructure/Lessons/LessonAiFixService.cs` (new).
- `src/LinguaCoach.Persistence/Seed/DefaultAiSeeder.cs` — new prompt (`lesson_ai_fix`), routed to
  `llm.generation` in `AiExecutionService`.
- `src/LinguaCoach.Infrastructure/DependencyInjection.cs` — DI registration.
- `src/LinguaCoach.Api/Controllers/AdminLessonController.cs` — `POST {id}/ai-review/fix`.
- `src/LinguaCoach.Web/src/app/core/models/admin-lesson.models.ts`,
  `core/services/admin-lesson.service.ts` — `LessonAiFixProposal`, `proposeAiFix()`.
- `.../admin-lesson-detail/admin-lesson-detail.component.ts`/`.html` — per-finding "Fix with AI",
  inline proposal preview (title/body/examples/commonMistakes diff-ish view), Apply/Discard.
- `tests/LinguaCoach.UnitTests/Lessons/LessonAiFixServiceTests.cs` (new, 4 tests).

### Verification

- Backend: full suite green — 30 Architecture / 1440 Integration / 2648 Unit, 0 failures (4 new
  unit tests, including the media-stripping/splice-back regression test above).
- Frontend: `tsc --noEmit` and production build clean.
- API container rebuilt and redeployed; confirmed the new `lesson_ai_fix` prompt seeded correctly
  on the running dev database.
- Not run: Playwright (per standing instruction).

### Final verdict

Implemented, tested, and live. An admin can now: run an AI Review → pick a finding → get an AI-
proposed fix previewed in place → apply it via the normal Lesson update path, or discard it.

## Addendum 2 (same day): hide duplicate image captions, surface linked Exercises, fold Exercises into AI Review + PDF export

Three follow-ups from the user in one message:

### 1. Image captions no longer visibly rendered

Every vocabulary image generated since the "bake labels into images" rework (2026-08-07 batches,
see that day's review docs) already has its labels drawn directly into the pixels — the
app-rendered `<figcaption><ol>…</ol></figcaption>` list below each image had become a duplicate of
what the image itself already shows. Hid it via CSS (`src/styles.css`):
`.lesson-media figcaption:has(> ol) { display: none; }` — scoped specifically to figcaptions
containing an `<ol>` (the image-caption shape) so the *audio* transcript figcaption (a `<details>`
disclosure, a completely different shape) is untouched and still works. The underlying
`<figcaption>` markup is left in `Lesson.Body` untouched — the AI Review, PDF export, and the
content-quality validator all still read it; only normal rendering changed.

### 2. Exercises linked to a Lesson (via Module) are now visible on the Lesson detail page

`Exercise.LessonId` is already a mandatory direct link — every Exercise is generated from exactly
one Lesson (a Module bundling them for delivery is a separate, later concept) — so no
Module/ModuleLessonLink/ModuleExerciseLink traversal was needed. New
`ILessonLinkedExercisesQuery` → `GET /api/admin/lessons/{id}/linked-exercises` returns every
Exercise with that `LessonId` (title, activity type, review status, archived flag, plus
description/instructions text so the same response also feeds the PDF export below without a
second round-trip). New "Linked Exercises" card on the Lesson detail page lists them with a link to
each Exercise's own detail page.

### 3. AI Review and PDF export now both include the linked Exercises

- **AI Review**: `LessonAiReviewService` now loads the Lesson's linked, non-archived Exercises and
  adds them to the prompt (`{{exercises}}`) as "the practice a student does immediately after
  learning this content." The Pedagogy dimension's instructions were extended to explicitly check
  **practice alignment** — do the Exercises actually practice what the Lesson teaches, at a
  matching difficulty, or do they drift onto unrelated content? Bumped `maxInputTokens` from 3000
  to 3600 for the added context. Covered by a new test
  (`ReviewAsync_includes_linked_exercises_in_the_prompt_for_practice_alignment_review`).
- **PDF export**: `LessonPdfExportService.exportLesson()` gained an optional `exercises` parameter;
  the Lesson detail page passes its already-loaded `linkedExercises()` signal (no extra fetch).
  Each non-archived Exercise renders its own section (title, activity type, description/
  instructions) after the Lesson's own content. Archived Exercises are excluded. Covered by 2 new
  tests.

### Files changed (delta from the base feature + Fix-with-AI addendum above)

- `src/LinguaCoach.Web/src/styles.css` — figcaption hide rule.
- `src/LinguaCoach.Application/Lessons/LessonContracts.cs` — `LessonLinkedExerciseDto`,
  `ILessonLinkedExercisesQuery`.
- `src/LinguaCoach.Infrastructure/Lessons/LessonQueryHandlers.cs` — `LessonLinkedExercisesQueryHandler`.
- `src/LinguaCoach.Infrastructure/DependencyInjection.cs` — DI registration.
- `src/LinguaCoach.Api/Controllers/AdminLessonController.cs` — `GET {id}/linked-exercises`.
- `src/LinguaCoach.Infrastructure/Lessons/LessonAiReviewService.cs` — exercises folded into the
  review prompt.
- `src/LinguaCoach.Persistence/Seed/DefaultAiSeeder.cs` — review prompt updated with `{{exercises}}`
  and practice-alignment instruction; `maxInputTokens` 3000 → 3600.
- `src/LinguaCoach.Web/src/app/core/models/admin-lesson.models.ts`,
  `core/services/admin-lesson.service.ts` — `LessonLinkedExerciseDto`, `getLinkedExercises()`.
- `.../admin-lesson-detail/admin-lesson-detail.component.ts`/`.html` — Linked Exercises card,
  `exportPdf` passes `linkedExercises()` through.
- `.../core/services/lesson-pdf-export.service.ts` — `exercises` parameter, Exercises PDF section.
- `tests/LinguaCoach.UnitTests/Lessons/LessonAiReviewServiceTests.cs` — 1 new test.
- `tests/LinguaCoach.IntegrationTests/Api/AdminLessonEndpointTests.cs` — 1 new test.
- `src/LinguaCoach.Web/src/app/core/services/lesson-pdf-export.service.spec.ts` — 2 new tests.
- Fixed 2 pre-existing spec fixtures (`admin-lesson-edit.component.spec.ts`,
  `sp-lesson-student-preview.component.spec.ts`) that built a fully-typed `LessonDto` object
  literal and were missing the AI-review fields added earlier the same day — a real gap `tsc
  --noEmit` didn't catch (it doesn't type-check spec files under this project's tsconfig) but
  Karma's own compilation did.

### Verification

- Backend: full suite green — 30 Architecture / 1441 Integration / 2649 Unit, 0 failures.
- Frontend: `tsc --noEmit` clean, production build clean, and the full Karma run for the touched
  spec files (`lesson-pdf-export.service.spec.ts`, 6/6) green after fixing the 2 pre-existing
  fixtures above.
- API container rebuilt and redeployed — live.
- Not run: Playwright (per standing instruction).

### Final verdict

All three follow-ups implemented, tested, and live: no more duplicate image captions, Exercises
are visible from their source Lesson, and both the AI Review and the PDF export now treat the
Lesson and its Exercises as one unit.

## Addendum 3 (same day): PDF export renders the full Exercise, not just its summary text

User follow-up: the PDF's Exercise section only showed title/description/instructions — not the
actual practice content (passages, questions, answer choices) a student would see.

### Approach

Every Exercise's real content lives in `Exercise.FormSchemaJson` — the same raw Form.io schema
`FormioRendererComponent` renders live for a student/admin preview
(`{ components: [{ type, label, html, values, ... }] }`, confirmed against
`ExerciseGenerationService.cs`'s actual generation code, not guessed). Added `FormSchemaJson` to
`LessonLinkedExerciseDto` (already returned by `GET .../linked-exercises`, so no extra fetch) and
wrote a generic Form.io-schema walker in `lesson-pdf-export.service.ts` (`parseFormioSchema`/
`walkFormioComponent`) — not a per-exercise-pattern renderer, since this app's pattern engine emits
many distinct activity types (gap-fill, multiple choice, reading comprehension, etc.) all through
the same small set of Form.io component types:
- `content`/`htmlelement` → a reading/listening passage, printed as prose.
- `radio`/`select`/`selectboxes` → a question with its answer options listed underneath (`( )` for
  single-choice, `[ ]` for multi-select — plain ASCII, not Unicode ○/☐, learned from this file's
  earlier emoji-encoding bug: pdf-lib's standard font can't render characters outside WinAnsi).
- `textfield`/`textarea`/`email`/`number` → a free-response prompt with a blank line.
- Any container type (`panel`/`well`/`fieldset`/`columns`/`table`/`datagrid`) → recurses into its
  nested components rather than dropping them; an unrecognized leaf type still prints its label
  rather than vanishing silently.

### Files changed

- `src/LinguaCoach.Application/Lessons/LessonContracts.cs` — `LessonLinkedExerciseDto.FormSchemaJson`.
- `src/LinguaCoach.Infrastructure/Lessons/LessonQueryHandlers.cs` — included in the query projection.
- `src/LinguaCoach.Web/src/app/core/models/admin-lesson.models.ts` — `formSchemaJson` field.
- `src/LinguaCoach.Web/src/app/core/services/lesson-pdf-export.service.ts` — `FormioBlock` type,
  `parseFormioSchema`/`walkFormioComponent(s)`, `PdfWriter.renderFormioBlock`.
- `src/LinguaCoach.Web/src/app/core/services/lesson-pdf-export.service.spec.ts` — 3 new tests
  (full schema with passage/choice/prompt renders; malformed JSON and null both degrade gracefully
  rather than throwing).

### Verification

- Backend: full suite green — 30 Architecture / 1441 Integration / 2649 Unit, 0 failures.
- Frontend: `tsc --noEmit` and production build clean; `lesson-pdf-export.service.spec.ts` 9/9 green.
- API container rebuilt and redeployed; confirmed healthy.
- Not run: Playwright (per standing instruction).

### Final verdict

The exported PDF's Exercise section now shows the actual practice content (passages, questions,
answer choices, free-response prompts) reconstructed from each Exercise's real Form.io schema —
not just its title and summary text.

## Addendum 4 (same day): "Last review" showed nothing for the findings — real bug, fixed

User report: "the last review doesn't show the actual review points." Confirmed a real casing bug,
not a UI display choice.

### Root cause

`LessonAiReviewService.ReviewAsync` persisted findings via a bare `JsonSerializer.Serialize(findings)`
call — no options — which emits **PascalCase** property names (`Category`, `Severity`, `Summary`,
`Detail`), matching the C# record's property names exactly. But the frontend's `openLastAiReview()`
`JSON.parse()`s that same stored string directly into the `LessonAiReviewFinding` TypeScript shape,
which expects **camelCase** (`category`, `severity`, `summary`, `detail`) — the same casing a
*fresh* review's HTTP response already has, because that path goes through ASP.NET Core's
controller JSON serialization, which defaults to camelCase. Net effect: running a review and
viewing it immediately worked (the in-memory `LessonAiReviewResult` from the HTTP response was
already correctly cased); closing and reopening "Last review" — reconstructed from the stored,
wrongly-cased JSON — rendered the verdict/timestamp badges fine (separate DB columns) but every
finding's category/severity/summary/detail bound to `undefined` and the finding cards rendered
blank.

Confirmed on the one Lesson in the running dev DB that had already been reviewed ("Countries") —
its stored JSON was indeed PascalCase. Its findings turned out to be a genuine, useful catch once
visible: a Media finding that the countries image's caption text reads as a jumbled
run-on concatenation ("BrazilChinaMexicothe United StatesTurkeyJapanItalySpain") with no separators,
even though the image itself is correct — a real pre-existing figcaption-generation defect worth a
follow-up, not something this session fixed (out of scope for a serialization bug fix).

### Fix

- `LessonAiReviewService.ReviewAsync` now serializes with an explicit
  `JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }` — matches what a
  fresh review's HTTP response already returns, so both paths agree going forward.
- Defense in depth on the read side: `admin-lesson-detail.component.ts`'s `openLastAiReview()` now
  runs parsed findings through a new `normalizeAiReviewFinding()` that accepts either casing
  (`raw.category ?? raw.Category`, etc.) — so a Lesson reviewed *before* this fix still displays
  correctly without needing to be re-reviewed.
- Fixed the one already-broken row in the running dev database directly via SQL (`replace()` on the
  4 known key names) so the fix is visible immediately, not just for future reviews.

### Verification

- New assertions on the existing `ReviewAsync_persists_the_verdict_and_findings_on_the_lesson` unit
  test lock in camelCase output going forward (would have failed against the pre-fix code).
- Backend: full suite green — 30 Architecture / 1441 Integration / 2649 Unit, 0 failures.
- Frontend: `tsc --noEmit` and production build clean.
- API container rebuilt, redeployed, confirmed healthy; the dev DB's one existing affected row
  fixed directly and re-verified as camelCase.
- Not run: Playwright (per standing instruction).

### Final verdict

Fixed at the source (write path) and made resilient on the read path for anything already stored
before the fix. "Last review" now shows the actual findings, not blank cards.

## Addendum 5 (2026-08-11): AI Review + Fix with AI on the Lesson edit page too

User: "Edit Lesson should also have review with AI, same as view."

### What changed

Added the same "🤖 Review with AI" button, "Last review: …" shortcut, results modal, and per-
finding "✨ Fix with AI" flow to `AdminLessonEditComponent` — previously only on
`AdminLessonDetailComponent`. Logic is duplicated (not shared via import) between the two sibling
page components, matching this codebase's existing convention for these two files (e.g.
`parseJsonArray` is already independently duplicated between them).

### One deliberate behavioral difference from the view page

The edit page is an in-progress draft form (`title`/`body`/`examples`/`commonMistakes`/`usageNotes`
are local component fields, not saved until the admin clicks Save). Two adjustments follow from
that:

- **`runAiReview()`** patches `item`'s own `aiReview*` fields directly with the fresh result instead
  of calling `load()` (which would overwrite every form field with the last-*saved* values and
  silently discard any unsaved edits the admin is mid-way through).
- **`applyFixToForm()`** (the edit-page equivalent of the view page's `applyFix()`) writes the
  proposal into the form's own fields — it does *not* call the update endpoint. The admin reviews/
  tweaks the applied fix in the form like any other edit, then clicks the page's own Save when
  ready, rather than a fix silently persisting underneath unsaved work.

Both Review and Fix-proposal calls still run against the Lesson's last *saved* content server-side
(the backend endpoints take a Lesson id, not draft text) — documented as a known limitation in the
new code's own comment, not silently glossed over. An admin with significant unsaved edits should
save first for a review to reflect them.

### Files changed

- `src/LinguaCoach.Web/src/app/features/admin/admin-lesson-edit/admin-lesson-edit.component.ts` —
  `normalizeAiReviewFinding`, AI Review + Fix state/methods (`runAiReview`, `openLastAiReview`,
  `closeAiReview`, `proposeFix`, `discardFix`, `applyFixToForm`, tone helpers).
- `.../admin-lesson-edit.component.html` — header buttons, results modal (mirrors the detail
  page's, with "Apply to form" instead of "Apply this fix").
- `.../admin-lesson-edit.component.spec.ts` — 3 new tests (review patches `item` without touching
  unsaved form fields; "Last review" accepts legacy PascalCase JSON; applying a fix writes the form
  fields without calling `update`).

### Verification

- Frontend: `tsc --noEmit` and production build clean; `admin-lesson-edit.component.spec.ts` 9/9
  green (6 pre-existing + 3 new).
- No backend changes this addendum — the existing `POST .../ai-review` and
  `POST .../ai-review/fix` endpoints are reused as-is.
- Not run: Playwright (per standing instruction).

### Final verdict

Review with AI and Fix with AI are now available from both the Lesson view and edit pages, with the
edit page's "Apply" adapted to the draft-form context instead of saving directly.

## Addendum 6 (2026-08-11): bulk AI Review + an issue indicator on the Lesson Library list

User: bulk AI review for selected Lessons on `/admin/lesson-library`, and an icon (hover to see the
issues) per row when a Lesson's latest review found something.

### Bulk AI Review

`AdminLessonsComponent` already had a `runBulk()` helper (sequential, continue-on-error, used by
bulk approve/reject/generate/delete) — `bulkAiReview()` just reuses it:
`this.runBulk('AI reviews', item => this.lessonSvc.aiReview(item.id))`. New "🤖 Review with AI
(selected)" button in the selection bar. `runBulk` already reloads the list afterward, so every
reviewed row's `aiReviewVerdict`/`aiReviewFindingsJson` (and therefore the new indicator below)
refreshes automatically — no extra plumbing needed.

### Issue indicator (hover icon) in the table

New "AI Review" column. Deliberately silent unless there's something to flag — a never-reviewed or
clean-Pass Lesson shows nothing, matching the literal ask ("if any issue found"), not a status
badge for every row. When the latest review is `NeedsWork`/`Fail` with at least one finding, the
cell shows `⚠️ N` (N = finding count) with a native `title` tooltip listing every finding's
`[severity · category] summary`, so an admin sees the actual issues on hover without opening the
Lesson. Reuses the same `normalizeAiReviewFinding()` casing-tolerant parser as the Lesson detail/
edit pages (duplicated per this codebase's existing convention for these list/detail/edit siblings)
so a Lesson reviewed before the 2026-08-10 PascalCase/camelCase fix still displays correctly here
too.

### Files changed

- `src/LinguaCoach.Web/src/app/features/admin/admin-lessons/admin-lessons.component.ts` —
  `normalizeAiReviewFinding`, `aiReviewFindings`/`aiReviewHasIssues`/`aiReviewTooltip`,
  `bulkAiReview()`, new `aiReview` table column.
- `.../admin-lessons.component.html` — bulk button, `@case ('aiReview')` cell.
- `.../admin-lessons.component.spec.ts` (new, 4 tests) — no issues shown for never-reviewed/Pass;
  issues shown and tooltip populated for NeedsWork (including legacy PascalCase JSON); bulk action
  calls `aiReview` for every selected Lesson.

### Verification

- Frontend: `tsc --noEmit` and production build clean; new spec 4/4 green.
- No backend changes — reuses the existing `POST .../ai-review` endpoint per selected Lesson.
- Not run: Playwright (per standing instruction).

### Final verdict

Admins can now run AI Review across a whole selection at once from the Lesson Library, and spot
which Lessons have open issues (and what they are) directly from the list without opening each one.

## Addendum 7 (2026-08-11): "Review All with AI" — every Lesson, with a skip-already-reviewed option

User follow-up: a "Review All with AI" action distinct from the selection-based bulk review just
added — goes through every Lesson one by one, with the option to skip Lessons that already have a
review (so a re-run after fixing a handful of Lessons doesn't re-spend AI calls reviewing
everything else again).

### Design

- New "🤖 Review All with AI" button in the page header (no selection required — distinct from
  `bulkAiReview()`, which only covers the checked rows). Opens a confirmation modal explaining scope
  ("ignores the current search/filters — always covers every non-archived Lesson") with a "Skip
  Lessons that already have a review" checkbox, checked by default.
- `fetchAllLessons()` pages through the existing `GET /api/admin/lessons` list endpoint
  (server-clamped to 200/page) until every non-archived Lesson is collected — deliberately ignores
  the table's current search/status/level filters, since "Review All" is a distinct, broader action
  from reviewing a filtered/selected subset.
- `startReviewAll()` filters to unreviewed Lessons when the checkbox is on, then runs the same
  sequential continue-on-error pattern as every other bulk action here, with a live
  "Reviewing X / Y…" label on the button itself (no separate progress bar component needed) and a
  final summary alert. Reloads the list afterward so the new "AI Review" column (added in the
  previous addendum) reflects every result immediately.

### Files changed

- `src/LinguaCoach.Web/src/app/features/admin/admin-lessons/admin-lessons.component.ts` —
  `fetchAllLessons()`, `openReviewAllModal`/`closeReviewAllModal`/`startReviewAll`, progress/result
  signals.
- `.../admin-lessons.component.html` — header button with live progress label, confirmation modal
  with the skip-reviewed checkbox, result summary alert.
- `.../admin-lessons.component.spec.ts` — 4 new tests (skip already-reviewed; review everything
  when unchecked; friendly "nothing to review" message when all are already reviewed and skip is
  on; pages through more than one page of results rather than only reviewing page 1).

### Verification

- Frontend: `tsc --noEmit` and production build clean; `admin-lessons.component.spec.ts` 8/8 green
  (4 from the previous addendum + 4 new).
- No backend changes — reuses the existing `GET /api/admin/lessons` (list) and
  `POST .../ai-review` endpoints.
- Not run: Playwright (per standing instruction).

### Final verdict

Admins can now audit the entire Lesson library in one action, with a built-in way to avoid
re-reviewing (and re-spending AI calls on) Lessons that already have a recent review.

## Addendum 8 (2026-08-11): dedicated Lesson Audit page — user correction

User feedback, verbatim points addressed:
1. "the modal for review all with ai is messy"
2. "now there are so [many] Lessons" — the list page had accumulated a repair-issue banner, a
   content-quality-issue banner with an expandable bullet list, an AI Review hover-icon column, and
   a "Review All with AI" button+modal, all stacked above an already-long table.
3. "the review should have an audit page and show the issues in one page, same as the nodes" — a
   direct reference to `admin-skill-graph-audit.component.ts`, which already went through this exact
   same correction on 2026-07-24 (per that file's own doc comment: "moved to a dedicated page
   instead... so the main list isn't cluttered with audit findings and actions").
4. "all the audit and batch fix and batch review should be there."
5. (mid-turn) "if any issue it should be well explained and how it will be fixed if there is fix
   button for it."

### What changed

New `AdminLessonAuditComponent` at `/admin/lesson-library/audit`, structured identically to the
Skill Graph Audit page (searchable/paginated table per finding type, count badges, per-card
refresh, everything runs automatically on load). Three sections, each with a `description` line
under its header explaining what the issue type means and — where a fix exists — what the fix
action actually does (point 5 above):

1. **AI Review findings** — every Lesson whose latest review found something. Rows expand in place
   (same convention as the Skill Graph audit's near-duplicate rows) to show every finding in full
   (category, severity, summary, detail — the finding's own text already is "well explained"), each
   with an inline "✨ Fix with AI" (Media findings route to "Edit image →" instead — pixels aren't
   text-fixable). "🤖 Review All with AI" moved here in full, including the skip-already-reviewed
   checkbox — its confirmation modal is no longer "messy" because it's the only thing on an
   otherwise-empty page, not squeezed above a 100+-row table.
2. **Missing core fields** — the pre-existing repair-issue system, moved here verbatim (Fix All +
   per-row Fix with AI), now with a section description explaining what "Fix with AI" actually does
   here (writes a concise, grounded replacement for the one empty field).
3. **Content-quality mismatches** — the pre-existing advisory-only validator, moved here as a proper
   searchable table instead of a raw bullet list. Section description explicitly explains *why*
   there's no fix button: a mismatch needs a human to judge which side is wrong.

New `AdminBulkAiReviewService` (root-provided, toast-based) mirrors the existing
`AdminBulkRepairService` exactly — the progress toast (rendered once in `AdminAppLayoutComponent`)
survives navigating away mid-run, and `running` blocks a second concurrent sweep. Both the
selection-based "Review with AI (selected)" action on the list page and "Review All with AI" on the
new Audit page now go through this one service, replacing the earlier ad-hoc component-local
signals/inline-progress-label implementation (part of what made the old modal feel messy — the
"Reviewing X/Y…" label baked into the button text itself, competing with the same button for
attention).

The Lesson Library list page is back to just: Refresh, a single "🔍 Lesson Audit (N)" link (N =
combined repair + content-quality issue count — cheap counts only, not the expensive full-Lesson
fetch AI Review issues would need), the table with its existing per-row AI Review hover icon
(kept — compact, doesn't clutter), and the selection-based bulk actions bar (unchanged).

### Files changed

- `src/LinguaCoach.Web/src/app/core/services/admin-bulk-ai-review.service.ts` (new).
- `src/LinguaCoach.Web/src/app/features/admin/admin-lesson-audit/admin-lesson-audit.component.ts`
  + `.html` + `.spec.ts` (new, 7 tests).
- `src/LinguaCoach.Web/src/app/app.routes.ts` — `lesson-library/audit` route (declared before the
  `lesson-library/:id` param route, so it isn't swallowed as `id: 'audit'`).
- `src/LinguaCoach.Web/src/app/features/admin/admin-lessons/admin-lessons.component.ts`/`.html`/
  `.spec.ts` — removed the repair banner, content-quality banner+details, "Review All with AI"
  button/modal/state; added `totalAuditIssueCount`/`openAudit()`; replaced the 4 obsolete
  "startReviewAll" tests with 2 new ones for the simplified header link.

### Verification

- Frontend: `tsc --noEmit` and production build clean. Full lesson-related spec run: 35/35 green
  (`admin-lesson-audit.component.spec.ts` 7, `admin-lessons.component.spec.ts` 6,
  `admin-lesson-edit.component.spec.ts` 9, `lesson-pdf-export.service.spec.ts` 9,
  `sp-lesson-student-preview.component.spec.ts` 4).
- No backend changes — every endpoint this page calls already existed.
- Not run: Playwright (per standing instruction).

### Final verdict

The Lesson Library list page is clean again. Every audit finding (AI Review, missing fields,
content-quality mismatches) plus every batch fix/batch review action now lives on one dedicated
Lesson Audit page, mirroring the Skill Graph's own audit page exactly — the same correction the
user had already asked for there previously.

## Addendum 9 (2026-08-11): AI Review/Fix modal — text wasn't wrapping, forced a horizontal scrollbar

User feedback, verbatim: "the modal for Ai review is messy, the text is not wrapp and there is
horizontal scroller, this is wrong."

### Root cause

The "Body (proposed)" preview box inside the Fix-with-AI proposal card — the div that renders
`proposal.body` (the AI-revised Lesson body HTML) via `[innerHTML]` — used `overflow:auto` (both
axes) with no `word-break`/`overflow-wrap` set. `overflow:auto` on both axes lets the browser open
a horizontal scrollbar instead of wrapping whenever the injected HTML contains an unbroken run of
text (a long URL, a run-on word, or inline content without natural break points), which is exactly
what "text is not wrapp[ed] and there is horizontal scroller" describes.

The identical div (byte-for-byte except for one `max-height` value) existed independently in three
files — this codebase's established per-page duplication convention (same pattern noted in earlier
addenda for `parseJsonArray`/`normalizeAiReviewFinding`) — so the bug was present in all three:

- `admin-lesson-detail.component.html:343` (Lesson detail page)
- `admin-lesson-edit.component.html:199` (Lesson edit page)
- `admin-lesson-audit.component.html:100` (Lesson Audit page, Addendum 8)

### Fix

All three changed from:

```html
overflow:auto;
```

to:

```html
overflow-y:auto; overflow-x:hidden; word-break:break-word; overflow-wrap:anywhere;
```

`overflow-x:hidden` removes the horizontal scrollbar outright; `word-break`/`overflow-wrap` are
inherited CSS properties, so they reach the injected `[innerHTML]` content even though it isn't
part of the component's own template. Checked for a second source of the same symptom: the shared
`sp-admin-modal` component itself only ever sets `overflow-y:auto` on its content pane (no
horizontal overflow there), and the modal's `max-width` is already bounded — so this one div was
the sole cause on all three pages.

### Verification

- Frontend: `tsc --noEmit` clean. Production build clean (same pre-existing SCSS `&` warnings only,
  unrelated). Affected specs green: `admin-lesson-audit.component.spec.ts` (7),
  `admin-lesson-edit.component.spec.ts` (9), `admin-lessons.component.spec.ts` (6) — 22/22.
- No backend changes — CSS-only fix, no API rebuild/redeploy needed.
- Not run: Playwright (per standing instruction).

### Final verdict

Horizontal scroll in the AI Review/Fix "Body (proposed)" preview is gone; long content wraps inside
the fixed-height box on all three pages that render it.
