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
