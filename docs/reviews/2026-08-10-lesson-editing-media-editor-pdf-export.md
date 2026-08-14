# Lesson editing unblock, in-Lesson media editor, and PDF export

**Date:** 2026-08-10
**Related sprint/feature:** Starter/A1 image annotation follow-up (see
`docs/reviews/2026-08-07-starter-a1-full-audit-and-batch-plan.md`); this doc covers three
Lesson-admin product changes surfaced by the user while verifying that work.

## Files reviewed / changed

Backend:
- `src/LinguaCoach.Domain/Entities/Lesson.cs` — `UpdateDraft` guard removed.
- `src/LinguaCoach.Application/Media/GeneratedMediaContracts.cs` — new `GetByUrlAsync` contract.
- `src/LinguaCoach.Infrastructure/Media/GeneratedMediaAssetService.cs` — `GetByUrlAsync` impl.
- `src/LinguaCoach.Api/Controllers/AdminGeneratedMediaController.cs` — `GET .../by-url` endpoint.
- `tests/LinguaCoach.UnitTests/Lessons/LessonCommandHandlerTests.cs`,
  `LessonReformatBodyTests.cs`, `tests/LinguaCoach.UnitTests/Media/LessonMediaGapFillServiceTests.cs`,
  `tests/LinguaCoach.IntegrationTests/Api/AdminGeneratedMediaEndpointTests.cs`.

Frontend:
- `src/LinguaCoach.Web/src/app/design-system/admin/components/rich-text/rich-text-media-nodes.ts` —
  `AtomImage` gains an `onEditRequest` option and an Edit button in its hover toolbar.
- `.../rich-text/sp-admin-rich-text.component.ts` — new `(editImage)` output.
- `.../admin-media-editor/admin-media-editor.component.ts`/`.html` — embeddable mode
  (`@Input embeddedAssetId`, `@Output closeRequested`).
- `.../admin-lesson-edit/admin-lesson-edit.component.ts`/`.html` — wires the image-edit modal.
- `.../admin-lesson-detail/admin-lesson-detail.component.ts`/`.html` — "Export as PDF" action.
- `.../core/services/admin-generated-media.service.ts` — `getByUrl()`.
- `.../core/services/lesson-pdf-export.service.ts` (+ `.spec.ts`, new) — client-side PDF export.
- `package.json` — new dependency `pdf-lib`.

## Findings and decisions, grouped by priority

### 1. Approved Lessons could not be edited directly (P1 — reported as a bug)

User hit `Cannot edit Lesson 'Giving directions': it is already approved. Reject it first to
reopen editing.` while trying to fix an unrelated Lesson. This was `Lesson.UpdateDraft`'s
deliberate original design (an approved Lesson treated as a reviewed, stable artifact), documented
in its own doc comment.

**AskUserQuestion decision**: offered (1) just reject this one Lesson now, no code change,
(2) add an "Edit anyway" one-click shortcut that still reject-then-reopens, or (3) remove the
guard entirely. User chose **(3) — allow direct edits on Approved Lessons**, no reject step.

**Implementation**: removed the `ReviewStatus == Approved` throw from `Lesson.UpdateDraft`.
Approval status (and `ApprovedAtUtc`/`ReviewedByUserId`) is left untouched by a direct edit —
editing a rejected draft still resubmits it to `PendingReview` as before; only the
already-approved case changed. No controller/frontend guard existed elsewhere for Lessons (the
`SkillGraphNode`/`Module`/`Exercise` entities have their own, separate copies of this same guard —
explicitly out of scope; the user's report and decision were about Lessons specifically).

**Test**: replaced `Editing_an_approved_lesson_is_blocked` (asserted the old throw) with
`Editing_an_approved_lesson_succeeds_and_stays_approved` in `LessonCommandHandlerTests.cs`.

### 2. No way to edit an embedded Lesson image without leaving the Lesson (P2 — feature request)

The Media Library already has a full editor (`AdminMediaEditorComponent`: upload-replace, AI
regenerate-in-place, embedded Photopea canvas) at `/admin/media-library/:id/edit`, but an image
embedded in a Lesson's rich-text body had no path into it — only a remove ("✕") button in its
hover toolbar.

**AskUserQuestion decision**: offered navigate-to-the-existing-page vs. in-place modal. User chose
**in-place modal** — the admin never leaves the Lesson draft.

**Implementation**:
- `AtomImage` (the TipTap image node extension) gained an `onEditRequest` option; its NodeView's
  existing hover toolbar (which already had the "✕ Remove" button) now also shows an "✏️ Edit"
  button when the option is set, calling it with the image's `src`.
- `SpAdminRichTextComponent` exposes this as a new `(editImage)` Angular output, configuring
  `AtomImage` with a callback that just re-emits.
- The Lesson editor has only the image's rendered `src` (`/api/lesson-media/{storageKey}`), not
  the `GeneratedMediaAsset` id the editor route needs — added `GET
  /api/admin/generated-media/by-url?url=…` (`IGeneratedMediaAssetService.GetByUrlAsync`), matching
  by storage key (the same identity `GetUsagesAsync` already matches Lesson bodies against).
- `AdminMediaEditorComponent` gained an embeddable mode (`@Input embeddedAssetId` overrides the
  route param; `@Output closeRequested` replaces the router navigation `cancel()` used to do) so
  the exact same component instance backs both the routed page and the new modal — zero
  duplicated editor logic.
- `AdminLessonEditComponent` resolves the clicked image's asset id via `getByUrl()` and opens
  `<app-admin-media-editor>` inside a `size="full"` `sp-admin-modal`. Since replace/regenerate keep
  the asset's URL stable (already true before this change), the embedded `<img>` in the Lesson
  body picks up the edited image automatically — no Lesson-body write-back needed at all.
- An image with no `GeneratedMediaAsset` row (e.g. a plain manual upload never created through the
  media pipeline) surfaces a plain inline error instead of the modal opening on nothing.

### 3. No way to export a Lesson (with its media) as a PDF (P2 — feature request)

**AskUserQuestion decision**: offered body+images-only vs. skip audio-only Lessons entirely. User
overrode both options with a third requirement: **audio must be embedded in the PDF too**, not
just skipped or represented as a note.

**Technical constraint surfaced and resolved**: no PDF viewer (Acrobat, browser built-ins, Preview)
plays audio inline on a page — the PDF spec's Rich Media/Screen annotation mechanism for that is
Adobe-proprietary and unsupported almost everywhere else. The portable, broadly-supported
"embedding" mechanism is a **PDF file attachment** (the paperclip/attachments-panel mechanism every
mainstream viewer supports) — chosen over silently dropping audio or over a proprietary annotation
that would only work in one application.

**Implementation** — `LessonPdfExportService`, fully client-side via `pdf-lib` (no new backend
endpoint; the browser already has the Lesson's fields and can fetch its `/api/lesson-media/…`
image/audio URLs directly):
- Parses the Lesson body's rendered HTML (`DOMParser`) into an ordered block list — heading,
  paragraph, list item, image (with figcaption), audio (with its already-stored transcript) —
  matching the actual shapes `LessonMediaGapFillService`/the rich-text editor ever produce, not a
  general HTML-to-PDF engine.
- Lays out title, metadata, body blocks, examples, common mistakes, and usage notes on A4 pages
  with manual word-wrapping (`PdfWriter`), paginating when a page fills up.
- Images: fetched and drawn as real page content (`embedPng`/`embedJpg`), scaled to fit the page
  width; a failed fetch degrades to a text placeholder rather than aborting the export.
- Audio: fetched and attached via `pdfDoc.attach()` (real embedded file, not a link); the
  transcript already present in the Lesson body's `<details>` block prints as ordinary page text at
  the audio's position, so the content is readable even in a viewer with no attachments UI. A
  closing "Attached audio files" section lists what's inside.
- **Real bug caught by the test suite, not just written around**: pdf-lib's standard fonts only
  encode WinAnsi (Windows-1252) — the Lesson body's own "🎧 Listen:" framing paragraph (baked in by
  `LessonMediaGapFillService.BuildEmbedHtml`) and this file's own "🎧 Audio:" label both threw
  `WinAnsi cannot encode "🎧"` and would have aborted every audio Lesson's export in production.
  Fixed with a `sanitizeForPdf()` filter applied wherever text is measured/drawn — strips
  characters outside WinAnsi's range (keeping the handful of typographic marks WinAnsi does map:
  smart quotes, em/en dash, ellipsis) rather than letting one bad character fail the whole export.
- "Export as PDF" button added to the Lesson detail page's Actions card, reusing the page's
  existing `actionError` alert for failures.

## AskUserQuestion answers (verbatim decisions)

1. Approved-lesson editing: **"Allow direct edits on Approved lessons"** (guard removed entirely).
2. Image-editor UX: **"Open as an in-place modal"**.
3. PDF scope: user rejected both offered options — **"everything even the audio should be embedded
   in pdf"** — implemented as a genuine PDF file attachment (see constraint note above).

## Verification

- Backend: full suite green after each change — `dotnet test` 30 Architecture / 1440 Integration /
  2639 Unit, 0 failures (2 new integration tests for `by-url`; 1 unit test rewritten for the
  approved-edit case; 1 stub interface member added).
- Frontend: `npx tsc --noEmit` clean; `ng build --configuration production` clean (pre-existing,
  unrelated template warnings only — none in files this change touched). New
  `lesson-pdf-export.service.spec.ts` (4 tests, including the emoji-encoding regression) green.
- API container rebuilt and redeployed (`docker compose build api && docker compose up -d api`) so
  the Lesson-editing fix and the new `by-url` endpoint are live, not just committed.
- Not run: Playwright (per standing instruction).

## Risks / unresolved questions

- `SkillGraphNode`, `Module`, and `Exercise` still have their own copies of the "reject first to
  reopen editing" guard — explicitly out of scope here (the report and decision were Lesson-only).
  Flagging in case the same friction is raised for those entities later.
- The PDF export's HTML→block parser only recognizes the shapes Lesson bodies actually contain
  today (paragraphs, lists, figures, the audio-transcript pattern). A future rich-text feature
  (tables, code blocks, task lists) would fall back to plain `textContent` rather than a dedicated
  layout — acceptable degradation, not silent data loss, but worth knowing before assuming full
  fidelity.
- `npm install pdf-lib` needed `--legacy-peer-deps` — a pre-existing `@angular/animations` /
  `primeng` peer-dependency conflict in this repo, not something this change introduced or fixed.

## Final verdict

All three changes implemented, tested, and verified with zero regressions in the existing suites.
Approved-Lesson editing and the by-url lookup are live in the running API container.

## Next recommended action

None required for these three items. If the same "reject first" friction is raised for
SkillGraphNode/Module/Exercise editing, revisit with the same AskUserQuestion pattern used here.
