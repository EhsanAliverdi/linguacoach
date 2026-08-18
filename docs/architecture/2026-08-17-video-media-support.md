# Video media support — architecture

**Date:** 2026-08-17
**Related plan:** approved via plan mode this session (see conversation), goal: enable a real
`Video` media type end-to-end (generation, storage, Media Library, Lesson embedding), then a batch
pipeline that generates a short teaching video for every distinct pronunciation sound taught
across the Lesson catalog. This doc covers Phases 1-2 (core plumbing + Lesson embedding); Phases
3-4 (`targetSounds` schema, batch pronunciation-video generation) are tracked separately and this
doc will be updated when they land.

## Decisions (via AskUserQuestion)

1. **Direct text-to-video** — one Veo prompt per sound describing the whole clip, not a
   keyframe-image-then-animate approach.
2. **Veo 3.1 Fast** tier.
3. A **new structured `targetSounds` field** (not yet built — Phase 3) will drive "one video per
   sound," AI-populated once per pronunciation Lesson, admin-reviewable/editable afterward.
4. **Lessons embed video like image/audio today.** Exercises get no schema change this round.
5. Mid-session correction: **don't chase image/video pixel-perfection** — 50%-correct media is
   acceptable; only Lesson/Exercise text content and audio need to be fully resolved. (This shaped
   the *content-fixing* work earlier the same day, not this video feature directly, but is the same
   standing instruction.)

## Why this was mostly already half-built

Discovered mid-implementation: `GeneratedMediaType.Video` already existed as a reserved enum case,
`VideoEmbed`/`AudioEmbed` TipTap nodes already existed in the rich-text editor with working
`setVideo`/upload-video wiring, and `LessonHtmlSanitizer` already allowed `<video>`/`<source>`
tags. Only the AI-generation path (provider, resolver, Media Library "Generate with AI" trigger)
and the AI-review body-parsing path were actually missing/broken. This explains why Phase 1 was a
mix of "build new" (Veo provider) and "wire up dormant code" (rich-text video button).

## Phase 1 — core plumbing

### Generation is asynchronous — Veo is a long-running-operation API

Every other media type (`GeminiImageGenerationService`, TTS) is a single synchronous HTTP call.
Veo's `generateVideos` is a submit → poll → download flow:

```
POST /v1beta/models/{model}:predictLongRunning
  { instances: [{ prompt }], parameters: { aspectRatio, durationSeconds } }
  → { name: "models/.../operations/abc123" }   (not done yet)

GET /v1beta/{operationName}                     (poll every 10s)
  → { done: true, response: { generateVideoResponse: { generatedSamples: [{ video: { uri } }] } } }

GET {uri}  with x-goog-api-key header, follow redirects
  → raw video bytes
```

`GeminiVideoGenerationService` (`src/LinguaCoach.Infrastructure/Videos/`) hides this behind the
same synchronous-looking contract every other provider has
(`IVideoGenerationService.GenerateVideoAsync`) — it polls internally, bounded by an 8-minute
`MaxPollDuration` (Google's own documented latency: 11s-6min at peak), and simply takes longer to
return. Callers (`GeneratedMediaAssetService`) don't need to know the difference.

**Verified against `https://ai.google.dev/gemini-api/docs/veo` at implementation time** — re-check
before relying on this if the code goes stale; the legacy `veo-3.0-generate-001` endpoint was
already retired once (2026-06-30) in favor of 3.1.

**Real constraint found**: Veo only accepts `durationSeconds` of `"4"`, `"6"`, or `"8"` — no `"10"`.
`NearestSupportedDuration` rounds to the nearest supported value (8s for a 10s request) and the
actual clip length is reported back via `VideoGenerationResult.ClipDurationMs` rather than silently
claiming the requested duration was honored. This matters for Phase 3/4's pronunciation videos —
they'll be 8s clips, not 10s.

### New pieces (mirror the existing image/audio pattern exactly)

- `IVideoGenerationService` / `VideoGenerationOptions` / `VideoGenerationResult` — `src/LinguaCoach.Application/Ai/IVideoGenerationService.cs`
- `GeminiVideoGenerationService`, `FakeVideoGenerationService`, `VideoProviderResolver` — `src/LinguaCoach.Infrastructure/Videos/`
- `IAiProviderResolver.ResolveVideo` / `AiVideoProviderSelection` — only ever resolves to `gemini`
  (Veo is Google-only; no OpenAI/Anthropic equivalent to fall back to, unlike `ResolveImage`'s
  OpenAI-or-Gemini choice)
- AI Config category `video.media-generation`, seeded `fake`/`fake` like every other category — an
  admin must explicitly pick Gemini before real videos generate
- `GeneratedMediaAssetService.GenerateAsync` — `Video` case unblocked (was a hard 400 before);
  `GenerateVideoAsync`/`GenerateVideoBytesAsync` mirror the audio/image private methods; `ReplaceFileAsync`/
  `RegenerateConfirmAsync`'s content-type gate (`ExpectedContentTypePrefix`) and
  `RegeneratePreviewAsync` extended to a third branch each
- Cost tracking: `ResolvedModelPricing.PerVideoSecond` (appsettings-config-only for now — no DB
  override column yet, unlike `PerImage`/`InputPer1KCharacters`; add one if a process without
  `appsettings.json`, e.g. `tools/LinguaCoach.ContentSeeder`, ever needs to see video pricing too)

### Deployment fix

nginx's default `proxy_read_timeout` (60s) and the dev `proxy.conf.json`'s default would both cut
off a multi-minute Veo call mid-flight. Both bumped to 540s (`src/LinguaCoach.Web/nginx.conf`,
`src/LinguaCoach.Web/proxy.conf.json`).

### Frontend

- `sp-admin-generate-media-modal` — `Video` mediaType support (title/hint text, `<video>` preview,
  a latency notice since generation can take minutes)
- `admin-media-library.component` — Video filter/thumbnail, and a standalone "🎬 Generate video
  with AI" header button (deliberately not scoped to a Lesson — pronunciation videos get
  pre-generated into the library ahead of being attached to any specific Lesson in Phase 4)
- `admin-media-editor.component` — video metadata edit/replace/regenerate; no crop/filter canvas
  (image-only, correctly skipped, not stubbed)

## Phase 2 — Lesson embedding

### `LessonBodyParser` gets a `video` block kind

Mirrors the existing `audio`/`image` figure detection in
`src/LinguaCoach.Infrastructure/Lessons/LessonBodyParser.cs`. A `<figure class="lesson-media">`
containing a `<video>` is described to the AI Review/Fix pipeline by its `<figcaption>` text only
(`[Video caption: ...]` in the body text sent to the model) — there is no vision-over-video
pipeline, so the model never sees actual frames, only what the caption says. `VideoSrcs()` exposes
the raw `src` list for any future caller that does want to sample frames.

### Real bug found and fixed: rich-text-inserted audio/video was invisible to AI Review

`AudioEmbed`/`VideoEmbed` (the TipTap nodes backing the rich-text editor's insert/upload/generate
flows) rendered **bare** `<audio>`/`<video>` tags with no `<figure class="lesson-media">` wrapper —
unlike every server-generated embed (`LessonAiFixService`, the seed pipeline,
`LessonMediaGapFillService`), which always wraps in that figure. Consequence:

- `LessonBodyParser` only recognizes media inside a `<figure>` — a bare tag matched neither the
  audio/video/image branches nor the generic-text fallback (media elements have no `textContent`),
  so it was silently invisible to AI Review.
- `LessonAiFixService.SplitBodyForFix`'s prose/media split looks for the first `<!-- lesson-media-gap`
  marker or `<figure` tag — a bare `<audio>`/`<video>` matches neither, so it would have been sent
  to the AI as part of the **editable prose**, and the `lesson_ai_fix_all` prompt explicitly forbids
  `<img>`/`<audio>`/`<figure>` in its returned body — meaning any Fix-All pass would have **silently
  deleted** audio/video an admin inserted by hand through the rich-text editor (as opposed to
  server-side generation).

Fixed by wrapping both `renderHTML` outputs in the same `<figure class="lesson-media">` server-side
generation already uses (`rich-text-media-nodes.ts`). `parseHTML`'s tag selectors
(`audio[src]`/`video[src]`) still match a pre-fix bare tag from already-saved content, so nothing
existing breaks — this only changes what gets written going forward. `AtomImage` (the image node)
was deliberately left alone: a bare, caption-less `<img>` is an intentional supported shape there
(inline images within a paragraph), unlike audio/video which are always block-level.

### PDF export (`lesson-pdf-export.service.ts`)

Same `video` block kind added to the independent client-side parser (its own doc comment already
flags that this and `LessonBodyParser.cs` "independently need to agree on what a Lesson body
actually contains"). A video can't render inline in a PDF page, so it's embedded as a PDF
attachment (paperclip icon) exactly like audio already is — `renderVideoAttachment` mirrors
`renderAudioAttachment` byte-for-byte. The "Attached audio files" summary section was renamed
"Attached media files" since it now covers both.

## Live verification (2026-08-17, against the running dev API)

- Created a real Lesson with a `<figure class="lesson-media"><video>...</video><figcaption>...
  </figcaption></figure>` body via `POST /api/admin/lessons` — confirmed the sanitizer preserves it
  byte-for-byte on the round trip (`GET` returned the same `<video>` tag and figcaption).
- Ran `POST /api/admin/lessons/{id}/ai-review` against that Lesson (real Gemini call) — confirmed
  it correctly described the video by its caption in its findings ("the presence of a video with
  the caption 'Test caption'"), proving `BuildBodyText`'s new video line reaches the model, without
  crashing the parser. Test Lesson archived and hard-deleted afterward.

## Test coverage

- `FakeVideoGenerationServiceTests` — deterministic bytes, correct content type, reports the
  requested duration back
- `AiProviderResolverTests.ResolveVideo_*` — Gemini-only allow-list, not-configured error, real
  selection resolution
- `AdminGeneratedMediaEndpointTests.Generate_video_persists_an_asset_with_mp4_content_type` — full
  HTTP round trip via the fake provider
- `LessonAiReviewServiceTests.ReviewAsync_describes_an_embedded_video_by_its_caption_without_crashing`
  — regression for the "video was silently invisible" gap this same session found and fixed
- `sp-admin-rich-text.component.spec.ts` — both the new "Generate video with AI" trigger and the
  figure-wrapping fix (`figure.lesson-media > video`/`> audio` assertions)
- `lesson-pdf-export.service.spec.ts` — video-as-PDF-attachment, graceful failure when the file
  can't be downloaded

Full backend suite: 2729/2729 unit, relevant integration tests green, zero DB migrations needed
(`GeneratedMediaAsset.MediaType` was already stored as a string column, `Video` fits without a
schema change). Frontend: `tsc --noEmit` clean (excluding pre-existing, unrelated e2e spec errors),
production build clean, Karma green on every touched spec.

## Phase 3 — `targetSounds` schema + AI enrichment

### New schema (migration `AddPronunciationVideoTargetSounds`, applied live — no data loss)

- `Lesson.TargetSoundsJson` (nullable `text` column): `[{"ipa":"/dʒ/","exampleWord":"job"}]`.
  `Lesson.SetTargetSounds(json)` mirrors `RecordAiReview`/`AttachGeneratedMedia`'s "metadata about
  the Lesson, not a content edit" shape — allowed at any `ReviewStatus`, never reopens review.
- `LessonPronunciationVideo` (new table, `src/LinguaCoach.Domain/Entities/LessonPronunciationVideo.cs`)
  — one row per `(LessonId, Ipa)` pair (unique index), the actual work queue Phase 4's batch job
  drains. `PronunciationVideoStatus`: `Pending → Generating → Generated`/`Failed`, with a
  `Requeue()` mutator for retry.

### `ILessonPronunciationSoundService` (`src/LinguaCoach.Infrastructure/Lessons/LessonPronunciationSoundService.cs`)

Preview-then-save, mirroring every other AI-proposal flow in this app (Lesson/Exercise AI Fix):

- `ProposeTargetSoundsAsync` — AI call (new `lesson_pronunciation_target_sounds` prompt, routed to
  `llm.generation` like `lesson_ai_fix`), text-only (title/body/examples via
  `LessonBodyParser.BuildBodyText` — no vision needed, this is a classification task), never
  writes anything. Small input/output budget (1500/600 tokens) — this is a short extraction, not a
  rewrite.
- `SaveTargetSoundsAsync` — persists `TargetSoundsJson` and reconciles `LessonPronunciationVideo`
  rows: creates a `Pending` row for any new sound (by IPA), deletes a removed sound's row **only if
  still `Pending`** — a `Generating`/`Generated`/`Failed` row is never silently discarded by an
  edit here (an admin manages those explicitly through Phase 4's UI instead). Rejects a duplicate
  IPA symbol in the submitted list outright.
- `ListForLessonAsync` — joins each row to its `GeneratedMediaAsset` (once `Generated`) for a
  ready-to-render video URL.

### Admin UI

`admin-lesson-edit.component` gets a "Pronunciation sounds" card (visible only when
`skill === 'pronunciation'`): "✨ Extract with AI" populates a draft list the admin can hand-edit
(add/remove/correct IPA or example word) before "Save sounds" persists it. Each row shows its
current work-queue status (blank until Phase 4 exists to populate it) as a badge.

### Live verification (2026-08-17, real Gemini call)

Ran `ProposeTargetSoundsAsync` against a real, live pronunciation Lesson — returned 3 plausible
`(ipa, exampleWord)` pairs pulled from the Lesson's own text. Saved them, confirmed 3 `Pending`
`LessonPronunciationVideo` rows were created. Re-saved with a corrected sound list (one IPA symbol
fixed) — confirmed the stale row was deleted (still `Pending`) and a fresh row created, proving the
reconciliation logic works end to end, not just in the SQLite unit tests.

### Test coverage

`LessonPronunciationSoundServiceTests` (8 tests): parses AI response, never persists on
propose-only, skips malformed entries rather than failing the whole extraction, rejects an unknown
Lesson, sets `TargetSoundsJson`/creates rows on save, rejects a duplicate IPA, re-saving the same
list doesn't duplicate rows, and the key reconciliation guarantee — dropping a sound removes its
still-`Pending` row but a `Generated` row (with a real `GeneratedMediaAsset` FK, not a bare Guid)
survives untouched.

Full backend suite: 2737/2737 unit, 30/30 architecture. Frontend: `tsc --noEmit` clean, production
build clean, Karma 9/9 on the touched edit-page spec.

## Phase 4 — batch generation

### `PronunciationVideoGenerationJob` (Quartz, `src/LinguaCoach.Api/Quartz/QuartzConfiguration.cs`)

Mirrors `ImportPackageProcessingJob` exactly: `[DisallowConcurrentExecution]`, every 5 minutes,
processes a small bounded batch (2 rows) per tick — deliberately small because a single Veo call
can itself take up to 8 minutes (`GeminiVideoGenerationService.MaxPollDuration`), so a large batch
risks one job execution running long enough to collide with (and get skipped by) the next scheduled
tick. `DisallowConcurrentExecution` means a still-running tick is simply skipped, not queued —
actual throughput is however long real generations take, not the 5-minute schedule.

### `ILessonPronunciationVideoGenerationService` (`src/LinguaCoach.Infrastructure/Lessons/LessonPronunciationVideoGenerationService.cs`)

`ProcessPendingAsync(maxVideos)`:
1. Takes up to `maxVideos` oldest `Pending` rows.
2. Per row: marks `Generating`, builds a direct text-to-video prompt (per the approved plan's
   decision — no keyframe-image step) describing a close-up of a mouth/face pronouncing the sound
   twice, clearly, plain background, no text overlays.
3. Calls the **same** `IGeneratedMediaAssetService.GenerateAsync` every other media type goes
   through — a pronunciation video is a first-class Media Library asset, not a second storage path.
4. On success: `row.MarkGenerated(assetId)` **and** embeds the video into the Lesson's body via
   `Lesson.AttachGeneratedMedia` (idempotent — a `<!-- lesson-pronunciation-video:{ipa} -->` marker
   comment prevents a re-run from double-embedding the same sound).
5. On failure (unconfigured provider, blocked prompt, timeout, anything): `row.MarkFailed(reason)`
   and moves on — **one bad row never aborts the rest of the batch**, mirroring the resilience fix
   made earlier the same week in `LessonAiFixService`/`ExerciseAiFixService`'s own retry loops.

### Admin UI

- `admin-lesson-edit.component`'s "Pronunciation sounds" card (from Phase 3) now shows: a status
  badge per row (`Pending`/`Generating`/`Generated`/`Failed`), an inline `<video>` player once
  `Generated`, the failure reason text once `Failed`, and a "Retry" button that requeues a Failed
  row (`Lesson.SetTargetSounds` is untouched by a retry — only the work-queue row resets).
- New `admin-lesson-audit.component` "Pronunciation videos" section (4th section on that page,
  matching the established "one dedicated audit page" pattern from the 2026-08-11 Lesson AI Review
  addendum): lists every `Pending`/`Failed` row across **all** Lessons with a link to its Lesson and
  a Retry action. Deliberately no bulk-fix button here (unlike the other 3 sections) — `Pending`
  rows already drain automatically via the background job; there's nothing for an admin to
  manually trigger except retrying an already-Failed row.
- New endpoints: `POST .../pronunciation-sounds/{videoId}/retry`,
  `GET .../lessons/pronunciation-sounds/needing-attention`.

### Live verification (2026-08-17)

Seeded a real `Pending` row against a live pronunciation Lesson, confirmed
`GET .../needing-attention` returns it. `video.media-generation` is deliberately still seeded
`fake`/`fake` in the dev DB (no real Veo spend has happened yet) — this also verified the failure
path: the background job picks up a `Pending` row, attempts generation, gets the same
"not configured" `GeneratedMediaGenerationException` every other unconfigured category produces,
and correctly marks the row `Failed` with that reason rather than crashing or leaving it stuck in
`Generating` — confirming the "one bad row never blocks the batch" resilience actually holds for
the one failure mode guaranteed to occur before a real key is configured.

### Test coverage

`LessonPronunciationVideoGenerationServiceTests` (4 tests): generates and embeds correctly (row →
`Generated`, Lesson body gets the `<video>` figure with the right marker), respects `maxVideos`,
marks one row `Failed` without aborting the rest of the batch, and never double-embeds if the
marker already exists (idempotent re-run). `LessonPronunciationSoundServiceTests` gained 3 more
(11 total): `RetryAsync` resets `Failed` → `Pending`, throws for an unknown row, and
`ListNeedingAttentionAsync` returns only `Pending`/`Failed` rows (never `Generated`) with each
row's Lesson title populated.

Full backend suite: 2744/2744 unit, 30/30 architecture. Frontend: `tsc --noEmit` clean, production
build clean, Karma 16/16 across the touched edit/audit specs (also fixed a real gap along the way:
the audit page's spec mock for `AdminLessonService` was missing the two new methods entirely,
which would have broken that spec's compile the moment anyone next touched it).

## Live verification against a real Veo key (2026-08-18)

The user's existing Gemini API key (already stored in `ai_provider_credentials`, the same key
used by `image.media-generation`/`tts.media-generation`) was pointed at
`video.media-generation` via `PATCH /api/admin/ai/categories/video.media-generation`
(`providerName: gemini`, `modelName: veo-3.1-fast-generate-preview`). No env var change was
needed — `VideoProviderResolver`/`AiProviderResolver.ResolveVideo` already reads the DB-stored
credential the same way the image/TTS resolvers do.

Two real bugs were found and fixed against the live API, not caught by unit tests (Veo has no
fake/sandbox mode, so nothing exercises the real request/response shape until a real call is made):

1. **`durationSeconds` sent as a JSON string, not a number.** The class doc comment (written
   2026-08-17 from reading Veo's docs, before any live call) asserted the opposite — that Veo
   wants `"8"` not `8`. A live call returned `400 INVALID_ARGUMENT: "The value type for
   durationSeconds needs to be a number."` Fixed by serializing it as a bare int; doc comment
   corrected to note it was verified against a live call, not just docs.
2. **No visibility into Veo's safety-filter ("RAI") rejections.** When Veo silently drops a clip
   instead of erroring, the original code only ever returned a generic "may have been blocked"
   guess with no way to confirm it. Added parsing of `raiMediaFilteredReasons` (with the raw
   response body logged at `Warning` when even that's absent) so a blocked prompt surfaces Veo's
   actual message instead of a guess.

With both fixes in place: a manual `POST /api/admin/generated-media` call with a pronunciation
prompt (`/h/` as in "hat") succeeded end-to-end — real 2.2MB, 8-second MP4 downloaded and
confirmed playable, `provider: gemini`, `model: veo-3.1-fast-generate-preview`. That test asset
was deleted afterward (`DELETE /api/admin/generated-media/{id}`).

The **batch pipeline** (`LessonPronunciationVideoGenerationService` via the Quartz job), tested
against the same fixed code with the same sound, failed twice in a row with Veo's own message:
*"We encountered an issue with the audio for your prompt... often due to our safety filters...
You have not been charged for this attempt."* This is a genuine Veo-side content-safety signal,
not a code defect — the manual call succeeding once and the batch's near-identical prompt failing
twice shows the filter behaves probabilistically here, not deterministically. Working theory: Veo's
audio-safety filtering is more sensitive to prompts asking a face to audibly speak a specific word
than to prompts about mouth-shape/visual demonstration alone. **Not yet acted on** — narrowing the
prompt wording to avoid tripping this is a product decision for the user to make, not something
fixed unilaterally this session. The existing per-row `Retry` action already lets an admin retry a
`Failed` row after a prompt-wording change, so no schema/plumbing change is needed to try a
different prompt shape later.

Test data from all of the above was cleaned up (`DELETE FROM lesson_pronunciation_videos`,
`target_sounds_json` cleared) after each check. Full unit suite re-run after the code fixes:
2744/2744 passing.

### Root cause confirmed and fixed (2026-08-18, same day)

A third manual call with an explicitly **silent, no-speech** prompt (mouth-shape demonstration
only, no "says the word aloud" framing) succeeded reliably where the speech-framed prompt had
failed on Veo's audio safety filter. This confirmed the working theory: Veo's audio-safety
filtering triggers on prompts asking a generated person to audibly speak, not on the visual
mouth/face content itself.

`LessonPronunciationVideoGenerationService.BuildPrompt` was updated to match the proven working
shape — "silent instructional video, no audio, no dialogue, no spoken words," describing only
mouth shape/motion, with the example word kept for context but never framed as spoken aloud. No
test asserted the old prompt's exact wording, so no test changes were needed.

Re-verified against the **real batch pipeline** end to end (not just the manual endpoint): seeded
a `Pending` row, the Quartz job picked it up on its next tick, generated successfully
(`Succeeded=1 Failed=0`), and the video was embedded into the Lesson body automatically via
`Lesson.AttachGeneratedMedia`. This row was left in place (not cleaned up) as the first genuine
production pronunciation video — Lesson `ea2660e2-fbbf-4a0e-9af3-801568c9da49` ("Pronouncing
Sounds /h/, /aɪ/, and /iː/"), sound `/h/`. Full unit suite re-run again after this fix: 2744/2744
passing.

## AI Configuration admin page (2026-08-18)

`video.media-generation` had a real backend row since Phase 1, but the **admin AI Config UI**
(`admin-ai-config.component`) never surfaced it — its category filters, KPI strip, and tab bar were
hardcoded to `llm.`/`tts.`/`image.` prefixes only, so the category was invisible and unmanageable
from the UI (only reachable via direct API calls, which is how this session configured it). Also
found while fixing this: `AdminHandler.TestCategoryAsync` had no `video.` branch, so clicking
"Test" on a video category would have silently fallen through to the LLM-shaped test path
(`generateContent`) — wrong request shape for Veo, guaranteed to 404.

Both fixed:
- New **Video Generation** tab (mirrors Image Generation exactly): KPI card, category card,
  configure drawer (unchanged — it was already provider/category-agnostic), Test button.
- New `AdminHandler.TestVideoCategoryAsync` — unlike the cheap synchronous image test, this is a
  real, paid Veo generation (Veo has no lightweight ping endpoint), so it can take up to
  `GeminiVideoGenerationService.MaxPollDuration`. UI copy and the category description call this
  out explicitly so an admin isn't surprised by the wait or the cost.
- Fixed a genuinely pre-existing gap while in this spec file: `admin-ai-config.component.spec.ts`
  was 100% broken (all 55 tests failing with `NullInjectorError: No provider for ActivatedRoute`)
  — the component started injecting `ActivatedRoute` in an earlier commit
  (`835e2da1`, tab-restoring via `?tab=` query param) but the spec was never updated with a stub
  provider. Confirmed pre-existing (not caused by this session's edits) by reproducing the same
  55/55 failure with this session's changes stashed. Fixed with a shared `ACTIVATED_ROUTE_STUB`
  across all 5 `TestBed.configureTestingModule` call sites in the file, plus 3 new tests for the
  Video tab. Now 57/58 passing — the 1 remaining failure (`overrides with active entry renders
  Edit and Deactivate buttons`) is unrelated to both this fix and to video (a pre-existing
  `sp-admin-table-actions` label-rendering assertion in the pricing-override section, untouched by
  this session) and was left as-is, out of scope for this change.

## Narrated-teacher prompt + full-catalog batch run, and a real batch-job concurrency incident (2026-08-18)

### Narration: AI-scripted, animated teacher (per approved decisions)

Per the user's explicit decision ("Google can generate full video with full narration... let's use
this to generate everything"), `LessonPronunciationVideoGenerationService` now:
1. Calls a new AI prompt (`lesson_pronunciation_narration_script`, `llm.generation` category) to
   write a short (12-20 word) spoken teaching script per sound, mirroring
   `LessonPronunciationSoundService`'s AI-call shape. Falls back to a deterministic template on
   any AI failure — a narration hiccup must never block the video.
2. Embeds that narration as quoted dialogue in a Veo prompt describing an **animated cartoon
   teacher character** in a classroom, narrating and demonstrating the sound — the exact framing
   confirmed working live earlier the same day (see previous section). A photorealistic-human
   framing that asks the person to "say the word" reliably trips Veo's audio-safety filter; an
   animated teacher naturally narrating does not.

### Extraction prompt hardened after a real quality miss

Running `ProposeTargetSoundsAsync` across all 24 pronunciation Lessons still missing `targetSounds`
surfaced 2 genuine extraction failures, caught by manual review *before* any video spend on bad
data (exactly the safeguard the prompt's own "a human reviews this list" rule exists for):
- **"Pronouncing Numbers: 13 vs. 30"** — this Lesson teaches *stress pattern*, not phonemes; the AI
  over-decomposed "thirteen" into 9 separate letter-sounds (`/θ/`, `/t/`, `/r/`, `/iː/`, `/n/`...).
  Corrected to an empty sound list, matching how sentence-rhythm Lessons are already handled.
- **"Pronouncing Irregular Past Tense Vowel Sounds"** — the Lesson body writes each example word's
  *full* IPA transcription in brackets (e.g. "wrote /rəʊt/"); the AI copied these whole-word
  transcriptions as if each were a single target sound (`/sɔː/` for "saw", `/rəʊt/` for "wrote").
  The body's own prose already names the real shared vowel sounds ("'bought' and 'saw' share...
  `/ɔː/`") — corrected to `/ɒ/, /ɛ/, /æ/, /ɪ/, /ɔː/, /əʊ/` accordingly.

The seeded prompt (`LessonPronunciationTargetSoundsContent`) was hardened with two new explicit
rules to prevent recurrence: never copy a whole word's full phonetic transcription as one "sound",
and never decompose a word into every phoneme it contains.

### Batch job concurrency incident — two compounding bugs, not one

To drain the ~50-video initial backlog in a practical time, the trigger interval was shortened from
5min to 30s (`QuartzConfiguration.cs`) and `maxVideos` bumped 2→3. This exposed a real,
active-money incident, live-diagnosed via `docker logs`:

**Symptom:** "PronunciationVideoGenerationJob started." fired every ~30s with **zero** "completed"
lines in between — looked exactly like `[DisallowConcurrentExecution]` failing to prevent
overlapping executions, each spawning real paid Veo calls concurrently (up to 8 simultaneous rows
observed in `Generating` status at once).

**Actual root cause — two bugs, not one:**
1. `AiUsageLog.FailureReason` is `varchar(200)`. The same-day improvement that started surfacing
   Veo's full safety-filter message (`raiMediaFilteredReasons`, often 250-300+ chars) meant
   `GeneratedMediaAssetService.LogUsageAsync` started throwing a `DbUpdateException` on nearly
   every failed generation. Its own `catch` swallowed that exception (per its stated intent, "usage
   logging must never block generation") — but left the failed `AiUsageLog` entity still **tracked**
   in the DbContext. The *next*, entirely unrelated `SaveChangesAsync` call later in the same
   request (`row.MarkFailed(...)`) re-attempted the same broken insert and threw again — this time
   uncaught.
2. `PronunciationVideoGenerationJob.Execute` had no `catch` around that, so the crash was silent:
   no "completed" log, no exception log, just a return. Because the crash happened in milliseconds
   (long before any real Veo work), it looked identical in the logs to "the next scheduled tick
   fired while the previous one was still running."

**Fix (both bugs):**
- `GeneratedMediaAssetService.TruncateFailureReason` — truncate to 200 chars *before* the insert,
  so it never fails in the first place. The `catch` block was also hardened to explicitly detach
  any still-tracked, still-`Added` `AiUsageLog` entities, so even an unrelated future failure here
  can't poison the DbContext for later calls in the same scope.
- `PronunciationVideoGenerationJob` — added an explicit `try/catch` that logs
  `"PronunciationVideoGenerationJob crashed unexpectedly."` on any exception outside the per-row
  handling `ProcessPendingAsync` already does, so a future different bug fails loud, not silent.
- Kept (as defense-in-depth, not the primary fix): a static `SemaphoreSlim(1,1)` non-blocking
  lock in the job, so a genuine overlap from *any* cause (this bug, a future bug, or
  `[DisallowConcurrentExecution]` itself having an environment-specific gap that was never fully
  ruled out) skips the tick outright rather than running two concurrent paid batches.

**Financial impact assessed, not assumed:** cross-checked `Generated` row count against distinct
`generated_media_asset_id` values — **no evidence of the same row being billed twice**; each
overlapping/crashing tick happened to claim different `Pending` rows before crashing. The concurrent
burst did, however, generate enough simultaneous real Veo requests to trip Google's own rate
limiter (`429 RESOURCE_EXHAUSTED: exceeded your current quota`) on 12 rows. Retried once after the
fix deployed; still 429 three minutes later — this reads as a **daily** quota (not per-minute),
consistent with the Gemini TTS daily-cap constraint hit earlier in this project's history (Part A),
not a code bug. Batch job trigger left **paused** pending either quota reset or the user checking/
raising Veo-specific limits at ai.dev/rate-limit; the 6 rows that succeeded before the incident are
real, live, embedded videos.

**Test coverage added:** `FakeVideoGenerationService.SimulateLongFailureMarker` (a prompt-marker
test hook returning a >200-char failure reason without a real Veo call) +
`AdminGeneratedMediaEndpointTests.Generate_video_with_a_long_failure_reason_returns_a_clean_400_not_a_500`
— regression-covers the exact crash. `LessonPronunciationVideoGenerationServiceTests` gained 2 more
(narration embedded in the Veo prompt; AI-narration failure falls back to the template without
blocking the video) — 8 tests total for that service. Full suite re-run clean: 2746/2746 unit,
19/19 for the touched integration test class.

## Media Library orphan audit (2026-08-18)

Requested alongside the full-catalog video run: "all [media] should be attached to a lesson or
exercise." Surveyed all 148 `generated_media_assets` rows against Lesson bodies and Exercise
`form_schema_json` (a storage-key substring match — anything embedded shows up literally in one or
the other). **38 orphans found** (67 Image / 78 Audio / 3 Video total in the library): 3 were this
session's own test/junk assets (2 demo videos, 1 "red apple" test image) — deleted immediately,
unambiguous. The remaining **35 are real leftovers from the earlier content-fix session
(2026-08-14 → 17)** — media that was generated (often via "Generate with AI" or an AI-Fix proposal)
but never got attached, most plausibly because the admin reviewed and didn't apply it, or a
regeneration superseded it.

Built a fuzzy content-similarity matcher (longest-common-substring scoring of each orphan's
`source_text` against every Lesson body / Exercise schema) to find each orphan's probable origin.
**Deliberately did not auto-attach or auto-delete anything** — match confidence varied too widely
to trust blindly (e.g. one Audio orphan about the `/ʊr/` sound scored a plausible-looking "match"
against an unrelated `/ɑ/` exercise), and misattaching media to the wrong Lesson/Exercise would be
exactly the kind of content-quality regression the earlier content-fix session (Part A of this
project's history) worked hard to eliminate. A few observations worth acting on with review:
- Several strong matches (score 60+) point at Lessons/Exercises that **already have** a different
  attached asset of the same media type — these read as superseded duplicates from a regeneration,
  safe to delete outright rather than attach.
- Two Exercise matches (`Plural -s Endings: Sound Match`, `Find the odd one out`) scored strongly
  (68, 69) against Audio orphans and currently have **no** audio field populated at all — these are
  the most plausible "should genuinely be attached" candidates, though attaching to an Exercise
  means patching a specific `form_schema_json` component field (not a body-embed like a Lesson),
  a different and more delicate operation than anything built so far.
- The remaining ~20 orphans had no confident match at all — likely a discarded/never-applied AI
  content-fix proposal for that Lesson, or a genuine one-off "Generate with AI" experiment.

Not resolved this session — needs the user's direction on which matches to trust before any bulk
attach/delete action is taken.

## Known gaps / next steps

- Video generation is now genuinely live and confirmed working end to end through the real batch
  pipeline (not just the manual single-generation path) — see "Root cause confirmed and fixed"
  above. One real pronunciation video exists in production data as of 2026-08-18.
- The AI Configuration admin page now has a full Video Generation tab (config + test), matching
  Image/TTS. The 1 pre-existing, unrelated Karma failure noted above is still open.
- Media Library orphan-asset cleanup (noted in the earlier content-fix session's own review doc)
  now also applies to any discarded/failed video generations — not addressed here.
- No cost ceiling exists on the batch job the way `LessonMediaGapFillService` has one for its own
  image/audio gap-fill runs — at ~$1.50/clip (Veo 3.1 Fast) and ~60-100 pronunciation sounds across
  the catalog, an admin should watch spend manually via the existing `AiUsageLog`/pricing pages
  rather than assume an automatic stop exists. Worth adding a ceiling before running this
  unattended for the full catalog.
- No batch-scoped "generate targetSounds for every pronunciation Lesson" action exists yet — Phase
  3's AI extraction is still one Lesson at a time from the edit page. A Lesson Audit "Extract sounds
  for all pronunciation Lessons" bulk action (mirroring `AdminBulkAiReviewService`'s pattern) would
  be a natural fast-follow before running Phase 4 across the whole catalog.
