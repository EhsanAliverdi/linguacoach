# Media editor (Filerobot) + single-image-per-Lesson policy — implementation plan

**Date:** 2026-08-06
**Related:** `docs/reviews/2026-08-05-aef-starter-media-gap-audit-plan.md` (the media-generation session this
continues from)
**Status:** Phases 1, 2, and 3 implemented and verified. Phase 4 (background removal) not started.

## Decisions made this session (via AskUserQuestion)

1. **Model:** `gpt-image-1` (OpenAI), not Gemini or Imagen 4 — confirmed working, real key stored via the
   app's existing `AiProviderCredential` mechanism (`PUT /api/admin/ai-providers/openai/api-key`), not a
   new schema. Imagen 4 confirmed genuinely inaccessible (tested live with two different keys, identical
   account-level "no longer available to new users" 404 — not a stale finding, not a bad-key issue).
2. **Layout fix:** grid layouts with an explicit "keep everything inside the canvas with margin, nothing
   cut off" instruction fixed a real edge-cropping bug found this session (5-items-in-a-row prompts were
   overflowing the canvas, clipping first/last labels).
3. **Going forward: one image per Lesson**, not split into multiple part-images. If a single generation
   isn't good enough, the admin fixes it by hand in the new editor rather than the pipeline auto-splitting
   or auto-retrying. `LessonMediaGapItem.Part` (built this session) stays in the codebase — it's a generic,
   harmless capability — but new gap-fill data files should default to one image per node.
4. **Editor:** target **Filerobot Image Editor** (Scaleflex, MIT license, actively maintained) — see
   comparison below. Confirmed CE.SDK (IMG.LY) is commercial (paid license key required for production;
   free trial watermarks every export) and was ruled out on cost.
   **Superseded at Phase 3 implementation time** — see "Phase 3 implementation notes" below. Filerobot's
   published npm package turned out to be a React component (`react-filerobot-image-editor`, built on
   `react-konva`), not the framework-agnostic web-component build this plan assumed. Pintura was also
   evaluated on the user's request and confirmed commercial-only (€169-749/yr, no revenue-tiered free
   option). **TOAST UI Image Editor** (MIT, vanilla JS on `fabric.js`, genuinely framework-agnostic) was
   used instead — see below.
5. **Full-page edit surface, not a slide-over** — a dedicated route, not a panel, so the editor has real
   screen space.
6. **AI regenerate-in-place** — admin can ask AI to produce a replacement image for an existing asset
   (new prompt or refined prompt), which replaces the file without breaking existing Lesson embeds.

## Editor comparison

| | CE.SDK (IMG.LY) | Filerobot Image Editor | TOAST UI Image Editor |
|---|---|---|---|
| License | Commercial, paid key required for production | MIT, free forever | MIT, free forever |
| Maintenance | Actively developed, commercial-grade | Actively maintained (Scaleflex) | Mature, slower-moving |
| Crop/rotate/flip/resize | Yes | Yes | Yes |
| Filters/adjustments | Yes (LUTs, duotone, etc.) | Yes (adjust: brightness/contrast/HSV, filters) | Yes (brightness/contrast/grayscale/sepia/blur/sharpen/emboss/invert) |
| Text/annotate/shapes | Yes | Yes | Yes |
| AI background removal | Built in (`@imgly/background-removal` — itself a **separate, free, Apache-2.0** package usable independently) | Not built in | Not built in |
| Multi-page/template design suite | Yes | No | No |
| Video editing | Partial ("video collage" only) | No | No |
| Angular integration | Official Angular starter kit | Web-component build (works in any framework incl. Angular) | Angular wrapper available (`ngx-tui-image-editor` community package) or wrap directly |
| Bundle size impact | Large (3-5MB+, docs call out raising Angular's default bundle limits) | Moderate | Moderate |

**Recommendation: Filerobot Image Editor**, for our actual use case (touch up / crop / replace a single
generated illustration — not multi-page design, not video). We can independently add
`@imgly/background-removal` (free, Apache-2.0, IMG.LY's own package, no CE.SDK license needed) later if
background removal turns out to matter for vocab images (e.g. isolating an object from its generated
background) — not in this phase's scope, flagged as a fast-follow.

**Honest gap:** neither free option matches CE.SDK's full breadth (template marketplace, multi-page
layouts, richer typography/vector engine, collaboration). Given our scope is single admin-authored
illustration images, that gap doesn't cost us real capability — but naming it plainly here so the
tradeoff is explicit, not glossed over.

## Architecture

### New route: full-page media editor
```
/admin/media-library/:id/edit
```
Not a slide-over — a dedicated `AdminMediaEditorComponent` page, matching the pattern of
`admin-lesson-edit` (full page, not modal) already used elsewhere in the admin app.

**Page sections:**
1. **Editor canvas** — Filerobot web component, loaded with the asset's current image.
2. **Properties panel** — reuses the existing edit-metadata fields (Content, Prompt, Tags) already built
   this session, moved from the old slide-over into this page.
3. **Replace panel** — three ways to replace the underlying file, all producing a **new byte payload for
   the same asset row and same storage key** (so every Lesson embed pointing at this asset's URL keeps
   working with zero Lesson-side changes):
   - **Save edits from the Filerobot canvas** (crop/filter/annotate applied, exported as PNG)
   - **Upload a replacement file** (admin's own image)
   - **AI regenerate** — re-run `IGeneratedMediaAssetService`'s image path with a new/edited prompt,
     replace the file
4. **Used in Lessons** — the list already built this session, kept on this page.

### Backend changes needed

1. **`IGeneratedMediaAssetService.ReplaceFileAsync(id, byte[] newBytes, string contentType, string
   sourceOfChange)`** — new method. Overwrites the storage object at the **existing** `StorageKey`
   (`IFileStorageService.SaveAsync` with the same key), keeps the same `GeneratedMediaAsset.Id` and
   `StorageKey`, updates `UpdatedAtUtc`. This is the key design point: **replacing must never mint a new
   storage key**, or every Lesson `<img src>` pointing at the old key would 404.
   - Needs a domain method on `GeneratedMediaAsset`, e.g. `MarkReplaced()` (bump `UpdatedAtUtc`, maybe a
     `ReplacementCount` for audit) — no destructive change to existing fields.
2. **`IGeneratedMediaAssetService.RegenerateAsync(id, string newSourceText, ...)`** — calls the existing
   image-generation path (`ImageProviderResolver` → `gpt-image-1`) with a new prompt, then calls
   `ReplaceFileAsync` internally. Cost-logged exactly like `GenerateAsync` already is (same
   `AiUsageLog`/pricing path) — this is not a new cost mechanism, it's the existing one applied to an
   existing row instead of a new one.
3. **`POST /api/admin/generated-media/{id}/replace-file`** (multipart upload) — admin's own file.
4. **`POST /api/admin/generated-media/{id}/regenerate`** (body: new prompt) — AI regenerate-in-place.
5. Existing `PUT /api/admin/generated-media/{id}` (metadata: content/prompt/tags) and
   `GET /api/admin/generated-media/{id}/usages` (built this session) are reused as-is on the new page.

### Frontend changes needed

1. `npm install @cesdk-free-alt` → actually: `npm install filerobot-image-editor` (or the scoped
   `@scaleflex/*` packages per their current npm listing — confirm exact package name/version at
   implementation time, their npm naming has changed across major versions).
2. New route + `AdminMediaEditorComponent` (full page, standalone component, follows existing
   `admin-lesson-edit` structural pattern).
3. Filerobot wrapper: since Filerobot's primary distribution is a React component, use their published
   **web component build** (framework-agnostic custom element) inside the Angular template with
   `CUSTOM_ELEMENTS_SCHEMA` — confirm this build target still exists and its exact tag/API at
   implementation time (their docs should be re-checked then, not assumed from this session's research).
4. Wire the editor's "save" export (a Blob/base64 PNG) to the new `replace-file` endpoint.
5. Update `admin-media-library` grid: "View full size / usages" stays as the quick slide-over preview
   (already built); add a distinct "Edit" action that **navigates to the new full page** instead of
   opening the metadata-only slide-over (the old edit slide-over's Content/Prompt/Tags fields move into
   the new page's Properties panel, slide-over is removed once the page exists).

### Data model — what does NOT change

- `GeneratedMediaAsset.StorageKey` is never reassigned on replace/regenerate — this is the invariant that
  keeps every existing Lesson embed working without a Lesson-side update.
- No new join table for "used in Lessons" — stays the on-demand storage-key-substring search built this
  session.
- `LessonMediaGapFillService`/`LessonMediaGapItem.Part` stay in the codebase unchanged — still valid for
  the (now-secondary) case where a Lesson genuinely needs more than one image.

## Implementation phases (proposed order)

1. **Backend: replace-file + regenerate-in-place** (`ReplaceFileAsync`, `RegenerateAsync`, 2 new
   endpoints) + unit/integration tests. No frontend yet — provable via `curl`/integration tests alone,
   same verification style used all session.
2. **Frontend: full-page editor route, properties panel, Used-in-Lessons** — without Filerobot yet
   (upload-replace and AI-regenerate-in-place both work standalone; this alone is a real, shippable
   improvement over the current slide-over).
3. **Filerobot integration** — the actual canvas editor, wired to the replace-file endpoint. Isolated to
   its own phase since it's the highest-uncertainty piece (bundle size, web-component API, license-key
   free-tier terms need re-verification against their current docs at build time, not this session's
   snapshot).
4. **(Fast-follow, not this phase)** `@imgly/background-removal` if background isolation turns out to be
   worth adding.

## Risks / open questions

- **Filerobot's exact current npm package name/version and web-component API** need re-confirming at
  implementation time — this plan's research is a point-in-time snapshot (2026-08-06); their packaging
  has changed across versions before.
- **Filerobot's own license terms for a commercial product** (LinguaCoach/SpeakPath) should get one more
  explicit human check of their LICENSE file before shipping, even though MIT is normally unambiguous —
  cheap insurance given we just found CE.SDK's licensing wasn't what it first appeared to be.
- **Bundle size** — CE.SDK's docs warn about this; Filerobot is smaller but should still be verified
  against the Angular app's production bundle budget before merging.
- **One-image-per-Lesson quality bar** — accepted this session that images may need manual admin
  touch-up via the new editor rather than automated re-splitting; this plan is what makes that
  touch-up possible, but until Phase 3 ships, an imperfect single image has no in-app fix path except
  regenerating with a better prompt (Phase 1 covers that) or the admin manually replacing the file
  (also Phase 1/2, works before Filerobot exists).

## Phase 3 implementation notes (2026-08-06)

- **Editor swapped: TOAST UI Image Editor, not Filerobot.** At implementation time, Filerobot's actual npm
  package (`filerobot-image-editor`) declares a peer dependency on `react-filerobot-image-editor` and pulls
  in `react`, `react-dom`, `react-konva`, `styled-components` — it is a React component, not a web
  component/vanilla build as this plan's research assumed. Embedding it in Angular would have meant
  mounting a nested React root inside the Angular component tree. Flagged to the user, who also asked to
  re-check Pintura (PQINA) as a possible freemium option — confirmed via its pricing page to be
  proprietary/paid-only (€169-749/yr per seat, no free or revenue-tiered plan). Landed on **TOAST UI Image
  Editor** (`tui-image-editor`, MIT, built on `fabric.js`, genuinely vanilla JS) instead — mounted
  imperatively into a `<div>` via a `ViewChild` in `AdminMediaEditorComponent`, dynamically `import()`-ed
  (own lazy chunk, ~168KB gzipped, only loaded when an admin clicks "Open image editor" on an Image asset —
  never loaded for Audio assets or by any other page).
- No official `@types/tui-image-editor` package exists; added a minimal hand-written ambient module
  declaration (`src/app/core/types/tui-image-editor.d.ts`) covering only the constructor/`toDataURL`/
  `destroy` surface this app actually calls.
- `tui-image-editor`'s CSS is registered as a global stylesheet in `angular.json` (`styles` array, both
  build configs) alongside the project's other third-party CSS (choices.js, FontAwesome, PrimeIcons) — same
  established pattern, not a new mechanism.
- "Save edits" in the canvas exports a PNG data URL, converts it to a `File`, and calls the same
  `replace-file` endpoint Phase 1 built — same storage-key-preserving invariant, no new backend surface
  needed for Phase 3.
- `fabric@4` (TOAST UI's canvas dependency) pulls in `jsdom` → `request` (deprecated, several known CVEs).
  Confirmed this only lands in a **lazy** chunk that isn't part of the initial bundle, and `request`/`jsdom`
  are `fabric`'s Node-side server-rendering code path — not exercised by the browser bundle at runtime.
  Documented here rather than silently accepted; not treated as blocking given the browser-only usage.
- **Also folded into this phase (user request):** the Media Library's "View" was a slide-over; changed to
  navigate to the same full-page `/admin/media-library/:id/edit` route as "Edit" — that page already shows
  the full-size file, Content/Prompt, and Used in Lessons, so there was no longer a distinct read-only view
  to maintain. `admin-media-library`'s preview slide-over and its `openPreview`/`closePreview` state were
  removed; the grid's image thumbnail and row action both now route to the edit page.
- Verified via `npm run build -- --configuration production`: exit 0, zero `[ERROR]` entries.
  `chunk(tui-image-editor)` confirmed in the **Lazy chunk files** table, not **Initial chunk files**. The
  build's pre-existing initial-bundle budget warning (already present on `main` before this session, and
  already an `[ERROR]` there under `main`'s stricter 2.5MB/3.5MB budget) is unrelated to this change and
  was not touched.
- **Follow-up fixes (same day):** the editor first shipped inline inside a constrained card and looked
  visually broken — root cause turned out to be a stale `ng serve` process that predated the `angular.json`
  CSS registration (Angular's dev server doesn't hot-reload the global `styles` array; a restart was
  required). Once diagnosed, also converted the editor to a full-viewport modal (not embedded in the small
  card) that does not close on outside click, and added a light theme (`tui-white-theme.ts`) since TOAST
  UI ships dark by default — two of its bars (`.tui-image-editor-header`, `.tui-image-editor-controls`)
  turned out to be hardcoded dark in the library's own CSS outside its `theme` option system, overridden
  directly via component CSS.

## Editor swapped again: Photopea, not TOAST UI (2026-08-06, same day)

After the fixes above, the user still found TOAST UI too limited — no move tool, no selection-based
editing, no background/color removal — asking directly for "something like IMG.LY, free." Researched and
**live-tested** (not assumed from docs) the real options:

- **`@imgly/background-removal`** — genuinely free/open-source (Apache-2.0), the one IMG.LY package not
  behind their paid CE.SDK license. Solves "remove color"/background isolation specifically. Not yet
  integrated — still a valid, small, standalone fast-follow if background removal becomes a concrete need
  (unrelated to the editor swap below; could be added on top of either editor).
- **Photopea** — the option chosen. A genuine Photoshop-class editor (move tool, marquee/lasso/magic-wand
  selection, layers, masks, clone stamp, healing, one-click AI background removal, 40+ format support),
  free to embed via iframe, confirmed live end-to-end against the real `www.photopea.com` (not from
  documentation alone, since Photopea's own embed docs are thin/incomplete):
  - Real embed URL: `https://www.photopea.com#<url-encoded JSON config>` works directly as an iframe `src`
    (the marketing homepage at the bare URL is a newer addition; the config-hash URL still loads the actual
    editor app).
  - Protocol confirmed by direct postMessage round-trip: iframe posts back the string `"done"` once booted;
    posting an `ArrayBuffer` opens it as the active document (another `"done"` follows); posting the script
    string `app.activeDocument.saveToOE("png")` triggers Photopea to post back an `ArrayBuffer` of the
    exported PNG, followed by a trailing `"done"`.
  - Light theme confirmed via `environment: { theme: 0 }` in the config hash (values 0-3+ exist; 0 is the
    light one) — holds after a document is open, not just on the home screen. The one exception is a fixed
    "Support Photopea" ad panel on the right edge, which stays dark — that's Photopea's own ad unit,
    not overridable from the embed side.
  - **No image ever leaves the browser to Photopea's servers on our path**: `AdminMediaEditorComponent`
    fetches the current asset's bytes itself (`fetch()`, same-origin call our page already makes for the
    `<img src>`) and ships them into the iframe via `postMessage(arrayBuffer)` — Photopea never fetches our
    URL itself, so there's no CORS exposure and no third-party server round-trip of the image.
  - Licensing: closed-source (not MIT/open-source), but the base editor is free to embed indefinitely; a
    paid "white-label distributor" tier exists to remove the ad panel/branding — not purchased, not needed
    for this use case.
- **Removed**: `tui-image-editor` npm package, its ambient `.d.ts`, `tui-white-theme.ts`, and its
  `angular.json` global-CSS entry — fully superseded, no longer used anywhere.
- New surface in `AdminMediaEditorComponent`: `openPhotopeaEditor()` / `closePhotopeaEditor()` /
  `saveAndReplaceFromPhotopea()` / `onPhotopeaMessage()` (origin-checked: only messages from
  `https://www.photopea.com` and matching the mounted iframe's `contentWindow` are trusted). "Save edits"
  still lands on the same `replace-file` endpoint from Phase 1 — same storage-key-preserving invariant, no
  backend change needed.
- Verified end-to-end live (Playwright against the real running app + the real photopea.com): opened an
  actual seeded asset (a weekday-briefcase vocabulary image) inside Photopea, confirmed the real toolset
  renders (Move, Marquee, Lasso, Magic Wand, Crop, Clone Stamp, Layers panel, etc.) in light theme, clicked
  Save, confirmed the modal closes and the round-trip completes.
- Production build verified clean after the swap (`npm run build -- --configuration production`: exit 0,
  zero `[ERROR]`).

## Final verdict

Plan implemented through Phase 3, with the editor itself swapped mid-flight from TOAST UI to Photopea per
direct user request for IMG.LY-class power. Phase 4 (`@imgly/background-removal`) remains unstarted and
optional — revisit only if background isolation on vocab images becomes a concrete ask (Photopea's own
built-in one-click background removal may already cover this without it).

## Next recommended action

None blocking. Optional follow-ups: (1) `@imgly/background-removal` if a code-owned (non-Photopea)
background-removal path is wanted, (2) rewrite the AEF Starter gap-fill seed-data JSON files under the
one-image-per-Lesson policy (still using the Part-based multi-image split from earlier in the session),
(3) address the project's pre-existing initial-bundle budget overage if it becomes a priority — unrelated
to this plan's scope, (4) if Photopea's ad panel becomes a real annoyance for admins, a paid white-label
distributor account would remove it — not needed today.
