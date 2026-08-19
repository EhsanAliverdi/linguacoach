# Pronunciation sounds: missing from Lesson detail, no video management on a line

**Date:** 2026-08-19 / 2026-08-20
**Related feature:** Admin Lesson pronunciation sounds/videos (Phase 3/4 of video support,
`docs/architecture/2026-08-17-video-media-support.md`)
**Type:** Major debugging analysis + feature fix

## Reported symptoms (two follow-up reports, same session)

1. "In the lesson the Pronunciation sounds ... is not visible in details. Also user cannot edit
   or modify or delete the attached video to the line."
2. Follow-up, after the first fix shipped: "in edit [...] when click on add sound I cannot add
   video, it has two field and remove button and the video is not editable."

## Files reviewed

- `src/LinguaCoach.Web/src/app/features/admin/admin-lesson-edit/admin-lesson-edit.component.{ts,html}`
- `src/LinguaCoach.Web/src/app/features/admin/admin-lesson-detail/admin-lesson-detail.component.{ts,html}`
- `src/LinguaCoach.Domain/Entities/LessonPronunciationVideo.cs`
- `src/LinguaCoach.Application/Lessons/LessonPronunciationSoundContracts.cs`
- `src/LinguaCoach.Infrastructure/Lessons/LessonPronunciationSoundService.cs`
- `src/LinguaCoach.Api/Controllers/AdminLessonController.cs`
- `tests/LinguaCoach.UnitTests/Lessons/LessonPronunciationSoundServiceTests.cs`

## Root causes

### 1. Lesson detail (view) page never rendered this section at all

`admin-lesson-detail.component.html` had zero references to pronunciation sounds/videos — the
whole feature only ever existed on the Edit page. An admin viewing a pronunciation Lesson (not
editing it) had no way to see its sound list or teaching videos.

### 2. No way to manage a line's video once it existed, independent of the sound row

`removePronunciationSound()` + Save only actually deletes the underlying
`LessonPronunciationVideo` row while it's still `Pending` — by design
(`SaveTargetSoundsAsync`'s doc comment: "a completed or in-flight generation is never silently
discarded by an edit here; an admin manages those through the Phase 4 UI instead"). That "Phase 4
UI" for actually deleting/replacing a `Generated`/`Failed` row's video was never built — clicking
Remove on such a line silently no-ops server-side while the local UI array looks like it worked,
so the row reappears on next load. There was also no way to swap in a manually-uploaded video at
all; the toolbar only ever exposed "Retry" (re-queue for AI regeneration).

### 3. (Follow-up) A freshly-added sound has no server row to attach a video to

The first fix gated "Replace video"/"Delete video" on `row.generatedMediaAssetId` (i.e., only once
a video already existed from AI generation). That left the actual reported gap unaddressed:
clicking "+ Add sound" only appends `{ipa, exampleWord}` to the client-side draft array — no
`LessonPronunciationVideo` row exists server-side (and so no video can be attached to it) until
"Save sounds" is clicked. Once saved, an admin still had no way to attach a video manually at
all — only AI generation (via the Phase 4 batch job) or nothing.

## Decisions made

- Detail page gets a **read-only** pronunciation sounds/videos section (sound list, status badge,
  video playback, failure reason) — editing stays on the Edit page via an "Edit sounds/videos"
  button, matching every other section's read-here/edit-there pattern already used throughout this
  page.
- Add an explicit **"Delete video"** action, independent of removing the sound from the list: it
  clears the row's video link and underlying `GeneratedMediaAsset`/file, resets the row to
  `Pending` (so the batch job generates a fresh one), but the sound itself (ipa/exampleWord) is
  never touched. This is additive to — not a replacement for — the existing safety-net design in
  `SaveTargetSoundsAsync`.
- Add a **"Upload video"/"Replace video"** action, usable on any row regardless of status
  (`Pending`/`Failed` included, not just `Generated`) — bypasses AI generation entirely, reusing
  the same underlying storage/`GeneratedMediaAsset` machinery a manual Lesson-body image upload
  already uses. Unifies what were originally two separate ideas (reuse `replaceFile` for an
  existing asset vs. nothing at all for a first-time attach) into one `UploadVideoAsync` service
  method and one endpoint, since the UI can't always know in advance which case applies.
- A sound not yet saved (still local-only) genuinely has no id to attach a video to — added an
  explicit hint ("Save sounds to attach a video.") instead of silently rendering nothing, so this
  isn't mistaken for a second bug.

No `AskUserQuestion` was used — the two reports were concrete enough to act on directly, and the
second report (mid-session) directly falsified the first fix's assumption that gating on
`generatedMediaAssetId` was sufficient, which reshaped the design without needing to ask.

## Implementation

**Backend**
- `LessonPronunciationVideo` (domain): new `ClearVideo()` — resets to `Pending` and clears
  `GeneratedMediaAssetId`, distinct from `Requeue()` (which keeps the stale link/video visible
  until a retry succeeds — a deliberate, different UX for "retry" vs "delete").
- `LessonPronunciationVideoDto`: new `GeneratedMediaAssetId` field, so the admin UI can act on the
  underlying Media Library asset directly.
- `ILessonPronunciationSoundService`: two new methods —
  - `DeleteVideoAsync(videoId)` — `ClearVideo()` + best-effort delete of the orphaned
    `GeneratedMediaAsset` (failure to clean up the asset doesn't fail the whole operation; the
    row's own state is already correct and saved).
  - `UploadVideoAsync(videoId, fileStream, contentType)` — if the row already has an asset,
    replaces its file in place (`IGeneratedMediaAssetService.ReplaceFileAsync`, same storage
    key/URL); otherwise uploads via `ILessonMediaService.UploadAsync` + registers a new asset via
    `RegisterUploadedAssetAsync`, then `MarkGenerated`. Both paths converge on the same
    `Generated` end state.
- `AdminLessonController`: `DELETE /api/admin/lessons/pronunciation-sounds/{videoId}/video`,
  `POST /api/admin/lessons/pronunciation-sounds/{videoId}/video` (multipart, MP4/WebM only,
  150 MB ceiling matching `LessonMediaService`'s existing video limit).

**Frontend**
- `admin-lesson-detail.component.{ts,html}`: new read-only "Pronunciation sounds" card, loaded via
  the existing `getTargetSounds()` call when `skill === 'pronunciation'`, gated behind an
  "Edit sounds/videos" button.
- `admin-lesson-edit.component.{ts,html}`: unified "Upload video"/"Replace video" control (a
  label-wrapped file input, styled like the rich-text toolbar's own buttons) shown on every
  server-saved row regardless of status; "Delete video" shown once a video exists
  (`generatedMediaAssetId` set); a hint for not-yet-saved rows.
- `AdminLessonService`: `deletePronunciationVideo()`, `uploadPronunciationVideo()`.

## Tests

- Backend unit (`LessonPronunciationSoundServiceTests`, +7): `DeleteVideoAsync` clears link/resets/
  deletes asset/keeps the sound/no-op-when-no-video/throws-for-unknown-row;
  `UploadVideoAsync` first-attach/replace-in-place/clears-a-failure/throws-for-unknown-row. New
  `FakeGeneratedMediaAssetService`/`FakeLessonMediaService` persist real rows into the shared test
  `DbContext` (not just in-memory bookkeeping) since `UploadVideoAsync` re-queries the DB directly
  for the storage key afterward.
- Backend integration (`AdminLessonPronunciationVideoEndpointTests`, new file, 7 tests): full
  create-Lesson → save-sounds → upload/replace/delete-video round trip against the real DI
  container — this is also the coverage that would have caught a constructor-injection mistake in
  `LessonPronunciationSoundService` (no unit test exercises the real
  `IGeneratedMediaAssetService`/`ILessonMediaService` together; the unit tests use fakes for both).
- Frontend (`admin-lesson-edit.component.spec.ts`, +6): loads pronunciation rows for a
  pronunciation Lesson on init; upload calls through and reloads; upload no-ops with no file
  selected; upload/delete surface backend errors; delete calls through and reloads.
- All new + existing tests pass: 18/18 (unit), 7/7 (new integration file),
  19/19 (`admin-lesson-edit` spec), 13/13 (`admin-lesson-detail`/`admin-lesson-edit` combined
  pre-existing run). Full backend suite: 2762/2762 unit tests pass; full integration suite has 2
  pre-existing failures (`PatternEvaluationSubmitTests.PhraseMatch_Submit_DoesNotCreateAiUsageLog`,
  `ExerciseTypeCatalogTests.Seeder_Seeds_AllRequiredExerciseTypes`) verified to reproduce
  identically on the base branch before this work (`git stash` + rerun) — pre-existing test
  pollution/flakiness, not a regression from this change.

## Risks / unresolved questions

- `admin-lesson-detail.component.ts` (679 lines) has no existing `.spec.ts` file at all — this
  change adds to it without adding first-time test coverage for the whole component, since
  building a full spec harness from scratch was out of proportion for this fix. Verified via
  `tsc --noEmit` and a full production `ng build` instead. A future pass through this page for any
  reason should consider adding one.
- `DeleteVideoAsync`'s asset cleanup is best-effort (logged, swallowed) — if it fails, an orphaned
  `GeneratedMediaAsset` row/file survives with nothing pointing at it. Acceptable: the row's own
  state (what actually matters — no stale video shown, ready to regenerate) is guaranteed correct
  either way, and orphaned assets are already a pre-existing possibility elsewhere in this system
  (nothing here makes it worse), not a new class of bug.

## Final verdict

Fixed, in two passes. First pass added detail-page visibility and gated replace/delete on an
already-Generated video; the user's live follow-up ("add sound ... video is not editable")
correctly identified that gating as too narrow, so the second pass unified upload/replace into one
action usable on any saved row.

## Next recommended action

None required immediately. If `admin-lesson-detail.component.ts` gets touched again for an
unrelated reason, consider adding its first `.spec.ts` file at that point.
