# Rich-text editor: pasted/toolbar formatting silently lost on save, image/video resize broken

**Date:** 2026-08-19
**Related feature:** Admin Lesson/Exercise rich-text editor (`sp-admin-rich-text`, TipTap-backed)
**Type:** Major debugging analysis + fix

## Reported symptoms

- Pasting styled content (e.g. an `<h3>`) into the editor: the style/heading "vanishes" after save.
- "Many of the styling and buttons doesn't work" — e.g. pasting an ordered list shows no numbers.
- Resizing an image or video in the editor doesn't stick — the size isn't preserved on save/reload,
  and doesn't render at the resized size wherever the lesson body is shown.

## Files reviewed

- `src/LinguaCoach.Web/src/app/design-system/admin/components/rich-text/sp-admin-rich-text.component.ts`
- `src/LinguaCoach.Web/src/app/design-system/admin/components/rich-text/rich-text-media-nodes.ts`
- `src/LinguaCoach.Infrastructure/Lessons/LessonHtmlSanitizer.cs`
- `src/LinguaCoach.Web/src/app/features/admin/admin-lesson-detail/lesson-student-preview/sp-lesson-student-preview.component.ts`
- `tests/LinguaCoach.UnitTests/Lessons/LessonHtmlSanitizerTests.cs`
- `src/LinguaCoach.Web/node_modules/@tiptap/{starter-kit,extension-list,extension-text-style,extension-highlight,extension-text-align,extension-table}` (to enumerate exactly which tags/attributes/inline-styles the editor's extensions can actually emit)
- Tailwind v4 `preflight.css` (list-marker reset)

## Root causes (three independent bugs, all inside the same feature)

### 1. Backend sanitizer allow-list far narrower than the editor's toolbar (data loss, most severe)

`LessonHtmlSanitizer` (`Ganss.Xss.HtmlSanitizer`) is applied to every Lesson Body/UsageNotes/
Examples/CommonMistakes field on every create/update. Its allow-lists only ever covered a
bold/italic/underline/strike + lists + links + media subset:

- **`AllowedTags`** was missing `h1`–`h6`, `blockquote`, `code`, `pre`, `sub`, `sup`, `mark`, `hr`,
  the full `table`/`thead`/`tbody`/`tr`/`th`/`td` set, and `span`/`div`/`label`/`input` (needed by
  TipTap's TextStyle mark and TaskItem node). `Ganss.Xss` with `KeepChildNodes = false` deletes a
  disallowed tag **and its text content** — so an admin's `<h3>Grammar tip</h3>` wasn't just
  losing its heading semantics, the whole sentence was deleted on save.
- **`AllowedAttributes`** never included `style` at all. TipTap's Color/Highlight/TextAlign
  extensions, and the image/video resize width, all round-trip exclusively as inline
  `style="…"` — none of that has a non-style representation, so all of it was stripped
  unconditionally, even on tags that *were* otherwise allowed (a resized `<img>` kept its `src`
  but lost its `style="width:…"`).
- **`AllowedCssProperties`** was cleared with nothing added back, so even after adding `style` to
  `AllowedAttributes`, every individual CSS property inside it would still be stripped.

This explains all three reported symptoms in one place: headings vanish (tag not allowed →
content deleted), "many buttons don't work" (color/highlight/alignment/sub/sup/code/blockquote/
task-list/table all silently no-op on save), and resize doesn't stick (style attribute always
stripped).

### 2. Tailwind v4 preflight strips list markers globally (bullets/numbers invisible)

Tailwind v4's `preflight.css` resets `list-style: none` on every `<ul>`/`<ol>` project-wide. The
editor's own scoped CSS for `.sp-adm-richtext-content ul, ol` only ever set `margin`/`padding` —
it never restored `list-style-type`. Both the toolbar's List/Numbered-List buttons and pasted
lists rendered with correct indentation but literally no bullet/number glyph, which reads as "the
button doesn't work." Same gap existed in the admin Lesson student-preview panel
(`sp-lesson-student-preview.component.ts`, `[innerHTML]`-bound HTML with no matching CSS at all).

### 3. Video had no resize capability at all, independent of bug #1

`AtomImage` (the image node) already had a `width` attribute plus a NodeView with a drag handle.
`VideoEmbed` had neither — no `width` attribute defined on the schema, no resize NodeView, no
drag handle. Resizing a video wasn't just broken by the sanitizer, it didn't exist client-side.

## Decisions made

- Fix the sanitizer allow-lists to match exactly what the editor's configured TipTap extensions
  can produce (enumerated from each extension's `renderHTML`/`addAttributes`, not guessed) —
  headings, blockquote, code/pre, sub/sup, mark (highlight), the task-list `li/label/input/div`
  shape, the full table cell set, and `span`/`div` for TextStyle's color mark and the collapsible
  content wrapper. `style` is now allowed, but `AllowedCssProperties` is an explicit allow-list of
  only the properties those extensions ever write (`width`, `height`, `display`, `text-align`,
  `margin-left`, `margin-right`, `color`, `background-color`) — deliberately still excludes
  `position`, `behavior`, `expression(...)`, and anything else with known CSS-based XSS history.
- Restore `list-style` in both the editor's own content pane and the student-preview panel that
  renders the same saved HTML, rather than only patching the editor (the same authored HTML is
  read in both places).
- Give `VideoEmbed` the same `width` attribute + resize-handle NodeView as `AtomImage`, wrapped in
  a `<figure class="lesson-media">` (not a bare `<div>`) so the live-editing DOM keeps the same
  shape the exported HTML already has — `LessonBodyParser`'s figure-only media detection, and the
  existing regression test guarding it, both key off `figure.lesson-media > video`.

No `AskUserQuestion` was used — root cause and fix were unambiguous once the sanitizer allow-list
was compared against the actual extension configuration.

## Implementation

- `src/LinguaCoach.Infrastructure/Lessons/LessonHtmlSanitizer.cs` — expanded `AllowedTags`,
  `AllowedAttributes`, and `AllowedCssProperties` to the full set above.
- `src/LinguaCoach.Web/.../rich-text/sp-admin-rich-text.component.ts` — `ul`/`ol` CSS now sets
  `list-style: disc`/`decimal` explicitly (task-list's own `list-style: none` rule still wins via
  higher specificity); added `.sp-rt-video-node` styling mirroring the image equivalent.
- `src/LinguaCoach.Web/.../rich-text/rich-text-media-nodes.ts` — `VideoEmbed` gained a `width`
  attribute (same convention as `AtomImage.width`: plain inline `style="width:…"`) and an
  `addNodeView()` resize handle identical in mechanics to `AtomImage`'s.
- `src/LinguaCoach.Web/.../lesson-student-preview/sp-lesson-student-preview.component.ts` — added
  a `styles` block restoring list markers/heading sizes for the `[innerHTML]`-bound content;
  had to add an `.sp-lsp-html` class to each bound element first, since an Angular property
  binding (`[innerHTML]="x"`) leaves no matching DOM attribute for a `[innerHTML]` CSS selector.

## Tests

- `tests/LinguaCoach.UnitTests/Lessons/LessonHtmlSanitizerTests.cs` — 7 new cases: headings
  survive with their text, image/video resize width survives, text color/highlight survive,
  blockquote/code/pre/sub/sup survive, ordered-list items and task-list checkboxes survive, and a
  dedicated case confirming `behavior:`/`expression(...)` CSS is still stripped (guards against
  the fix over-widening the allow-list into a new XSS vector).
- `src/LinguaCoach.Web/.../rich-text/sp-admin-rich-text.component.spec.ts` — 1 new case: resizing
  an embedded video (via the same `setNodeMarkup` transaction the drag handle dispatches) persists
  `width` into `editor.getHTML()`.
- All 13 (backend) / 17 (frontend) tests in the touched spec files pass; `dotnet test
  tests/LinguaCoach.UnitTests --filter "FullyQualifiedName~Lessons|FullyQualifiedName~ExerciseAiFix"`
  (128 tests, includes the shared `LessonHtmlSanitizer.Sanitize` call site inside
  `ExerciseAiFixService`) passes unchanged.

## Risks / unresolved questions

- Arbitrary inline styles pasted from Word/Google Docs that aren't one of the six properties
  above (e.g. a random `font-size` on a paragraph) still won't round-trip — this is intentional:
  a schema-constrained editor normalizing pasted formatting to its own toolbar's capabilities is
  standard behavior for TipTap/ProseMirror-based editors, not a bug. Only formatting the toolbar
  itself can produce should survive.
- `ExerciseAiFixService` reuses `LessonHtmlSanitizer.Sanitize` for exercise HTML fields — verified
  via the passing `ExerciseAiFix*` test suite, but no dedicated exercise-side sanitizer test exists
  for the newly-allowed tags; if exercise content later needs a narrower allow-list than lessons,
  the two will need to split.
- Did not audit `LessonBodyFormatter`/`LessonAiFixService`'s own server-generated HTML for use of
  any tag/attribute *outside* the new allow-list (would have been silently stripped before too,
  so no regression risk, but worth a follow-up sweep if AI-authored content starts using richer
  markup).

## Follow-up (same day): video center/right alignment still didn't work

After the fix above shipped, resize worked but **center/right-aligning a video did not** — the
align toolbar buttons only ever checked/wrote the image-only `selectedImage` field (also backs
the alt/width/caption edit bar, which video has no equivalent of), so they silently no-op'd
whenever a video, not an image, was the current selection. `VideoEmbed` also had no `align`
attribute on its schema at all — there was nowhere for it to write to even if the toolbar had
tried.

Fix:
- `rich-text-media-nodes.ts` — gave `VideoEmbed` the same `align` attribute as `AtomImage`
  (`display:block; margin-left/right:auto`, mergeAttributes-concatenated with `width`'s own style
  fragment), and updated its NodeView's box-sizing logic to apply the same margin/display to the
  live wrapper.
- `sp-admin-rich-text.component.ts` — replaced the `selectedImage`-only align check with
  `selectedMediaAlignNode()`, computed directly from the live `NodeSelection` for either an
  `image` or `videoEmbed` node, so `setTextAlign()`/`isAlignActive()` work for both media types.
- New spec: center-aligning a selected video writes `margin-left/right: auto` into `editor.getHTML()`
  and `isAlignActive('center')` reflects it — 18/18 specs pass.

## Follow-up 2 (same day): backfilling pre-Media-Library embeds ("no editor entry" dead end)

Distinct feature request, same feature surface: clicking "Edit image" on a Lesson-embedded image
uploaded *before* 2026-08-19 (when manual uploads started auto-registering into the Media Library
— see `AdminLessonController.UploadMedia`'s doc comment) hit `GetByUrlAsync` returning 404 and
showed a dead-end message: "This image was not generated through the Media Library, so it has no
editor entry." The user asked for this to be backward-compatible: register the existing file into
the Media Library on the spot instead of being stuck.

The file already exists in storage (it renders in every Lesson that embeds it) and already has a
stable URL — the only thing missing is the `GeneratedMediaAsset` DB row `GetByUrlAsync` looks up.
No re-upload is needed, just a way to register the *existing* storage key.

Implementation:
- `IGeneratedMediaAssetService.RegisterExistingByUrlAsync(url, sourceText, tags, content,
  createdByUserId)` (new) — resolves the storage key from the URL (same parsing `GetByUrlAsync`
  already had, extracted into a shared `TryExtractStorageKey` helper), verifies the file still
  exists via `IFileStorageService.ExistsAsync` (no download — content type is derived from the
  storage key's extension via `LessonMediaService.ExtensionToMimeType`, made `internal` so
  `GeneratedMediaAssetService` can reuse it instead of guessing MIME type a second way), then
  delegates to the existing `RegisterUploadedAssetAsync`. Idempotent — a second call for the same
  URL returns the already-registered asset instead of creating a duplicate row.
- `POST /api/admin/generated-media/register-existing` (new endpoint on
  `AdminGeneratedMediaController`, the same controller `GetByUrl` lives on).
- Frontend: `AdminGeneratedMediaService.registerExisting(url, meta)`; `AdminLessonEditComponent`'s
  `onEditImage` now opens a small "Register this file in the Media Library" prompt (same
  description/tags/content fields as the rich-text editor's own "Insert media" prompt) on a 404,
  instead of just displaying the dead-end message. Submitting registers the file and opens the
  media editor immediately, exactly as if `GetByUrl` had resolved on the first try. A genuine
  non-404 failure (e.g. a 500) still shows the plain error message as before.

Tests: 1 new unit test (guard clause, mirrors the `GenerateAsync` empty-source-text pattern) +
4 new integration tests (`AdminGeneratedMediaEndpointTests` — register a pre-seeded unregistered
file, idempotency, missing-file 400, empty-sourceText 400; unregistered state simulated by writing
straight to `IFileStorageService`, since `UploadMedia` itself can no longer produce that state) +
4 new component tests (`AdminLessonEditComponent`, via `HttpTestingController` — opens the prompt
on 404, shows the plain error on non-404, successful registration opens the media editor, a
backend error re-opens/keeps the prompt). All pass; full backend suite (509 tests) unaffected.

## Final verdict

Fixed. Three independent bugs, one shared root cause class (the editor's toolbar surface grew
over time; the sanitizer allow-list and CSS reset never grew with it). All three now match the
editor's actual capability set, verified with focused regression tests on both sides.

## Next recommended action

None required immediately. If exercise-authored HTML diverges from lesson HTML in the future,
split `LessonHtmlSanitizer` into lesson- and exercise-specific allow-lists rather than continuing
to widen a single shared one.
