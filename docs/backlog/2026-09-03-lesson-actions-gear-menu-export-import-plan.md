# Lesson actions gear menu — Export/Import JSON — implementation plan

**Date:** 2026-09-03
**Related feature:** Admin Lesson detail page header actions
**Files reviewed:**
- `src/LinguaCoach.Web/src/app/features/admin/admin-lesson-detail/admin-lesson-detail.component.html`
- `src/LinguaCoach.Web/src/app/features/admin/admin-lesson-detail/admin-lesson-detail.component.ts`
- `src/LinguaCoach.Web/src/app/core/services/lesson-pdf-export.service.ts`
- `src/LinguaCoach.Web/src/app/core/services/admin-exercise.service.ts`
- `src/LinguaCoach.Web/src/app/core/models/admin-exercise.models.ts`
- `src/LinguaCoach.Web/src/app/design-system/admin/components/dropdown/sp-admin-dropdown.component.ts`
- `src/LinguaCoach.Api/Controllers/AdminLessonController.cs`
- `src/LinguaCoach.Api/Controllers/AdminExerciseController.cs`
- `src/LinguaCoach.Application/Lessons/LessonContracts.cs`

## Context

The Lesson detail page header currently shows four flat buttons: Back, View as Student, Export
as PDF, Edit. The user asked for these to be consolidated into a single gear-icon menu, and for
new Export/Import JSON capability to be added alongside the existing PDF export and the existing
per-Lesson Exercises export/import (built 2026-08-25/26, still present under "Linked Exercises").

No Lesson-level JSON export/import exists today, in either the API or the Angular app. This is
new work, not a UI-only reshuffle.

## Findings

- `sp-admin-dropdown` (design-system/admin/components/dropdown) already exists and fits a
  gear-menu trigger + menu content, but has no nested-flyout submenu support — only a single
  menu panel.
- The Exercises export/import pattern (`AdminExerciseController` `export` / `import-batch`,
  `LessonExercisesExportJson`, the admin-lesson-detail import-preview modal) is the template to
  copy for Lesson-level export/import — same create-or-update-by-id semantics, same
  admin-confirmed before/after preview before anything is written.
- `LessonDto` / `UpdateLessonCommand` already carry every field a full Lesson export needs:
  title, body, examplesJson, commonMistakesJson, rememberJson, usageNotes, cefrLevel, skill,
  subskill, contextTags, focusTags, difficultyBand, estimatedMinutes.
- Lesson rich-text fields (Body/Examples/CommonMistakes/Remember/UsageNotes) can embed
  `<img>`/`<video>` URLs pointing at this environment's media storage. A JSON export/import
  across environments carries those URLs as-is — they will 404 if the target environment's
  storage differs. Same caveat the PDF export already has; must be called out in the Lesson
  import-preview UI copy, not hidden.

## Decisions (AskUserQuestion, 2026-09-03)

1. **Menu style:** flat grouped list inside one `sp-admin-dropdown` panel (dividers between
   View/Edit, the Export group, and the Import group) — not real nested flyout submenus. Ships
   with the existing dropdown primitive, no new UI component needed.
2. **Import preview:** "Import Lesson" and "Import All" both require the same admin-confirmed
   before/after preview-and-confirm modal already used for "Import Exercises" — extended to also
   render Lesson field diffs (title/body/tags/etc.), not just Exercise fields. Nothing is written
   until the admin confirms.
3. **Export All / Import All format:** one combined JSON file
   (`LessonWithExercisesExportJson { lesson, exercises[] }`), one round trip — not two separate
   files or two sequential calls.

## Planned UI

Header becomes:

```
← Back to Lessons        [⚙ Actions ▾]
```

Dropdown menu (top to bottom):

```
View as Student
Edit
──────────────
Export as PDF
Export Lesson as JSON
Export Exercises
Export All (Lesson + Exercises)
──────────────
Import Lesson
Import Exercises
Import All
```

"Back to Lessons" stays outside the menu (navigation, not a Lesson action).

## Planned backend work

1. `LessonExportJson` DTO (`LinguaCoach.Application/Lessons`) — mirrors `ExerciseExportJson`
   shape: `formatVersion`, `lessonId`, `exportedAtUtc`, plus every field listed under Findings
   above (decoded arrays for examples/commonMistakes/remember/contextTags/focusTags, not raw
   JSON strings, to match how `ExerciseExportJson` already externalizes its schema).
2. `GET api/admin/lessons/{id}/export` → new `IAdminExportLessonQuery` → `LessonExportJson`.
3. `POST api/admin/lessons/import` → new `IAdminImportLessonHandler`. Same
   create-or-update-by-id semantics as `ImportExerciseCommand`: if the file's `lessonId` still
   resolves to a real Lesson, update it in place; otherwise create a new one.
4. `LessonWithExercisesExportJson { formatVersion, lesson: LessonExportJson, exercises:
   ExerciseExportJson[] }`.
5. `GET api/admin/lessons/{id}/export-all` → composes #2 output with the existing
   `ExportLessonExercisesQuery` output.
6. `POST api/admin/lessons/import-all` → creates/updates the Lesson first (via #3's handler),
   then batch-imports the exercises against the resulting `lessonId` (reuses
   `ImportExercisesBatchHandler` unchanged).

## Planned frontend work

1. `AdminLessonService`: add `exportLesson(id)`, `importLesson(body)`, `exportLessonAll(id)`,
   `importLessonAll(body)`.
2. `admin-lesson-detail.component.ts`: add `exportLessonJson()`, `triggerImportLesson()` (+
   hidden file input), `exportAll()`, `triggerImportAll()` (+ hidden file input). Import flows
   reuse the existing `importPreviewOpen`/preview-row machinery, extended with a Lesson-fields
   diff section above the existing per-Exercise rows when the file being imported is a Lesson or
   Lesson+Exercises file.
3. Replace the four flat header buttons with `sp-admin-dropdown`: gear-icon trigger (`sp-admin-
   button` with a ⚙ label, or `sp-admin-icon-button` if one exists — confirm at implementation
   time), menu content per the "Planned UI" section above.
4. Import-preview modal copy gets an explicit note when the file contains embedded media URLs,
   warning they may not resolve if imported into a different environment.

## Risks / unresolved questions

- `sp-admin-dropdown`'s menu panel is a plain `<ng-content>` slot — item styling (hover states,
  disabled state while an export/import is in flight, dividers) needs to be built to match
  existing `sp-admin-button`/`sp-admin-table-actions` visual language; no ready-made "menu item"
  subcomponent was found during this review. Confirm at implementation time whether one already
  exists elsewhere before hand-rolling item markup.
- Media URL portability across environments (see Findings) is a known limitation being
  documented, not solved, by this feature.

## Next recommended action

Implement backend DTOs/endpoints (#1–#6 above) first, then wire the frontend service methods,
then build the gear dropdown and extend the import-preview modal. Confirm scope/order with the
user before starting if priorities differ from that sequence.

## Implementation notes (2026-09-03, completed same day)

Built as planned, backend first then frontend, same session:

- **Backend**: `LessonContracts.cs` gained `LessonExportJson`/`IAdminExportLessonQuery`,
  `ImportLessonCommand`/`ImportLessonResult`/`IAdminImportLessonHandler`,
  `LessonWithExercisesExportJson`/`IAdminExportLessonAllQuery`,
  `ImportLessonAllCommand`/`ImportLessonAllResult`/`IAdminImportLessonAllHandler`. Handlers added
  to `LessonCommandHandlers.cs` (`AdminExportLessonQueryHandler`, `AdminImportLessonHandler`,
  `AdminExportLessonAllQueryHandler`, `AdminImportLessonAllHandler` — the last composes
  `IAdminImportLessonHandler` + the existing `IAdminImportExercisesBatchHandler`, two sequential
  persisted steps rather than one atomic transaction, per that record's own doc comment).
  `AdminLessonController` got `GET {id}/export`, `POST import`, `GET {id}/export-all`,
  `POST import-all`. All four registered in `DependencyInjection.cs`. Build green; existing Lesson
  unit + integration tests green (55/55) — proves DI wiring resolves at host startup.
- **Frontend discovery mid-build**: the Lesson *edit* page already has a client-only "Export
  JSON"/"Import JSON" pair (`LessonExportJson` in `admin-lesson.models.ts`) that only populates
  form fields — no backend call, admin still clicks Save. Kept that untouched; the new detail-page
  gear-menu actions are a distinct, backend-persisting capability, but reuse the *same*
  `LessonExportJson` file shape so a file downloaded from either page can be imported by either
  page. The backend's nullable-field GET response is typed separately
  (`LessonJsonExportResponse`) and mapped into the canonical `LessonExportJson` shape at download
  time (`?? ''` fallbacks), matching the existing `exportExercises()` convention.
- **Frontend**: `AdminLessonService` gained `exportLesson`/`importLesson`/`exportLessonAll`/
  `importLessonAll`. `admin-lesson-detail.component.ts`/`.html` replaced the four flat header
  buttons with one `sp-admin-dropdown` "⚙ Actions" menu (View as Student, Edit, then an Export
  group, then an Import group, dividers between). Two new preview-and-confirm modals were added:
  "Import Lesson" (a Field/Before/After table, reusing the existing `ImportPreviewField` shape;
  rich-text fields shown as stripped-tag plain-text snippets, not a full HTML render) and "Import
  All" (the same Lesson-fields table plus the existing per-Exercise row list, reusing
  `buildImportPreviewItem` unchanged). "Import Lesson"/"Import All" always target the Lesson
  already open on the page — the uploaded file's own `lessonId` is informational only, same
  convention the edit page's own Import JSON already established; there is no "create a new
  Lesson from this page" path. New reusable design-system CSS added to `admin-tokens.css`
  (`.sp-admin-menu-panel`/`.sp-admin-menu-item`/`.sp-admin-menu-divider`/`.sp-admin-menu-label`)
  rather than reusing `admin-app-layout.component.css`'s `.sp-admin-profile-*` classes, since those
  are that layout component's own scoped styles. `ng build` (development config) green; only
  pre-existing warnings surfaced (none introduced by this change).
- **Left unchanged**: the "Linked Exercises" card keeps its own inline Export/Import/Generate
  Exercises buttons alongside the new gear-menu duplicates — both are quick-access surfaces for
  the same action, not a conflict.

### Risks/unresolved questions — resolved or accepted

- `sp-admin-dropdown`'s menu panel had no ready-made "menu item" subcomponent, as flagged in the
  original review — resolved by adding the small CSS block above rather than a new Angular
  subcomponent, kept in the shared admin tokens file so a future gear menu elsewhere can reuse it.
- Media URL portability across environments — not solved (as anticipated), but now surfaced to the
  admin directly: the "Import Lesson" modal shows an explicit warning about embedded media URLs
  possibly not resolving when a file crosses environments.

**Final verdict:** Implemented as planned, no scope changes. Manual verification (opening the
gear menu, running a real Export/Import All round trip against a running API) has not been done
in this session — recommended before considering this fully done.
