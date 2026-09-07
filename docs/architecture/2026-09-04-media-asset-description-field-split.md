# Media asset: split Description from Content/Transcript and Prompt

Date: 2026-09-04
Related: [2026-08-05 Content field addition](2026-08-06-media-editor-and-single-image-lessons-plan.md), [2026-08-17 video media support](2026-08-17-video-media-support.md)

## Problem

`GeneratedMediaAsset` had two text fields: `SourceText` (the AI generation
prompt) and `Content` (the verbatim transcript/exact contents, added
2026-08-05). Manual uploads have no AI prompt, so every upload path
(`RegisterUploadedAssetRequest`, the Lesson media upload endpoint, the
rich-text "Insert media" prompt, the register-existing backward-compat flow)
reused `SourceText` to hold a human description instead. This meant:

- The same field meant different things depending on provenance (prompt for
  AI-generated assets, description for uploads).
- There was no dedicated place for "what is this asset" independent of both
  the prompt and the verbatim transcript.
- The "Generate with AI" modal had no way to record a description or a
  Content/transcript value at generation time — those could only be added
  later via the full Media Editor page.

## Decision

Added a third field, `Description`, to `GeneratedMediaAsset`, distinct from:

- `SourceText` — the AI generation prompt. Now nullable; manual uploads leave
  it null since there's no prompt to record.
- `Content` — the verbatim transcript/exact contents (audio's full script,
  image's ordered caption list). Unchanged in meaning.
- `Description` (new) — human-authored description of what the asset
  is/depicts. The one field every asset can have regardless of provenance.

`RegisterUploadedAssetRequest.SourceText` was renamed to `Description` and is
now the required field for uploads (previously `SourceText` was required).
`GenerateMediaRequest` gained an optional `Description`.

## AskUserQuestion decisions

- **SourceText for uploads**: made nullable; uploads no longer populate a
  fake prompt. (Alternative considered: keep SourceText required and
  duplicate Description into it — rejected as needless duplication.)
- **Backfill**: existing rows backfilled `Description = SourceText` only
  where `Provider = 'Manual Upload'` (their SourceText was already being
  used as a description). AI-generated rows are untouched — their SourceText
  is a real prompt, backfilling it into Description would be wrong.
- **UI scope**: all admin surfaces updated — Generate-with-AI modal (added
  Description + Content fields, previously missing), full Media Editor page,
  rich-text "Insert media" modal, and the Lesson editor's register-existing
  backward-compat modal.

## Files changed

**Domain/Persistence**: `GeneratedMediaAsset.cs` (new `Description` property,
`SourceText` made nullable), `GeneratedMediaAssetConfiguration.cs`, migration
`20260904024451_AddDescriptionToGeneratedMediaAsset` (adds `description`
column, makes `source_text` nullable, backfills Description from SourceText
for `Provider = 'Manual Upload'` rows).

**Application**: `GeneratedMediaContracts.cs` — `GenerateMediaRequest`,
`UpdateMediaAssetRequest`, `RegisterUploadedAssetRequest` (SourceText renamed
to Description, now required), `RegenerateConfirmRequest`,
`GeneratedMediaAssetDto`, `RegisterExistingByUrlAsync` all gained/renamed a
`Description`/`description` parameter.

**Infrastructure**: `GeneratedMediaAssetService.cs` — generation methods pass
through `Description`; `RegisterUploadedAssetAsync` validates `Description`
instead of `SourceText` and passes `sourceText: null`; `UpdateMetadataAsync`/
`RegenerateConfirmAsync` thread `Description` the same way as `Content`.
`ResourceCandidateAudioService.cs` now populates both `Content` and
`Description` from the candidate's transcript (previously only SourceText).

**Api**: `AdminGeneratedMediaController.cs` (all request bodies gained
`Description`; `RegisterExistingRequestBody.SourceText` renamed to
`Description`), `AdminLessonController.cs` (`UploadMedia`'s `sourceText` form
field renamed to `description`).

**Frontend**: `generated-media.models.ts` (SourceText nullable, new
`description` field throughout, `SpAdminRichTextMediaMeta.sourceText`
renamed to `description`), `admin-generated-media.service.ts`,
`admin-lesson.service.ts` (`uploadMedia` sends `description` form field),
`sp-admin-generate-media-modal.component.ts` (added Description + Content
fields), `admin-media-editor.component.ts/html` (added Description field,
Prompt no longer required), `sp-admin-rich-text.component.ts` (Insert-media
modal field renamed), `admin-lesson-edit.component.ts/html`
(register-existing modal field renamed), `admin-media-library.component.ts/
html` and `sp-admin-media-library-picker-modal.component.ts` (display/search
now prefer Description, fall back to Content, then SourceText).

## Verification

- `dotnet build` — 0 errors across all projects.
- `dotnet test tests/LinguaCoach.UnitTests` (Media/ResourceImport/Lessons
  filters) — 85/85 passed.
- `dotnet test tests/LinguaCoach.IntegrationTests` (AdminGeneratedMedia/
  AdminLessonMedia filters) — 31/31 passed.
- `npx tsc -p tsconfig.app.json --noEmit` — clean.
- `ng test` for the touched components (generate-media-modal, rich-text,
  admin-lesson-edit) — 48/48 passed. (One pre-existing, unrelated karma
  compile error in `lesson-pdf-export.service.spec.ts` — confirmed via
  `git stash` to predate this change — blocks a full-suite `ng test` run but
  was not touched or caused by this work.)

## Risks / unresolved

- The pre-existing `lesson-pdf-export.service.spec.ts` type error
  (`manuallyReviewed` optional vs required on `LessonLinkedExerciseDto`)
  still blocks a full `ng test` run and should be fixed separately.
- Existing manual-upload rows keep their old `SourceText` value after the
  backfill (not nulled out) — harmless duplication, avoided touching it to
  minimize migration risk.

## Verdict

Done. Description is now a distinct, independently-editable field from
Content/transcript and from the AI generation prompt, across every media
type (image/audio/video) and every entry point (Generate-with-AI, manual
upload, rich-text insert, register-existing backfill).

## Next recommended action

Fix the unrelated `lesson-pdf-export.service.spec.ts` compile error so the
full Angular test suite can run again.
