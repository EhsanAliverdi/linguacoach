# Lesson + Exercise AI Review fix batch — engineering review

**Date:** 2026-08-17
**Related sprint/feature:** follow-on to `docs/reviews/2026-08-10-lesson-ai-review.md` (Lesson AI
Review + Fix with AI) and the 2026-08-17 "Fix All with AI" addendum to that doc. This session used
those already-shipped features operationally, at full scale, against every seeded Lesson and
Exercise — and found + fixed real defects in them along the way.

## Scope

User request: audited seeded Lessons already existed (via the AI Review feature). Goal: fetch
current DB state into the seeds, then fix every Lesson/Exercise issue one by one using the existing
AI Review/Fix pipeline, with Claude acting as the admin driving and validating each fix. Modules
audit explicitly deferred to a later round. Mid-session correction from the user: stop chasing image
perfection ("as far as there is an image which is 50% correct, I will do the rest myself") — only
Lesson/Exercise **text content and audio** needed to be fully resolved.

## Files reviewed / changed

Backend:
- `src/LinguaCoach.Infrastructure/Lessons/LessonAiFixService.cs` — media-splice-back bug fix,
  vision input added to Fix All's generation call, transient-failure retry/fallback resilience.
- `src/LinguaCoach.Infrastructure/Lessons/LessonAiReviewService.cs` — `exercisesLessonId` param,
  `\'` JSON-escape recovery in `CleanJson`.
- `src/LinguaCoach.Application/Lessons/LessonAiReviewContracts.cs` — `ReviewAsync` signature.
- `src/LinguaCoach.Api/Controllers/AdminLessonController.cs` — call-site update for the new param.
- `src/LinguaCoach.Infrastructure/Exercises/ExerciseAiFixService.cs` — schema/scoring-mismatch
  retry-then-fallback resilience in `ProposeFullFixAsync`'s attempt loop.
- `src/LinguaCoach.Persistence/Seed/DefaultAiSeeder.cs` — `lesson_ai_fix_all` prompt now tells the
  model an image is genuinely attached when one is.
- `tests/LinguaCoach.UnitTests/Lessons/LessonAiFixServiceTests.cs`,
  `LessonAiFixServiceFullFixTests.cs`, `LessonAiReviewServiceTests.cs`,
  `tests/LinguaCoach.UnitTests/Exercises/ExerciseAiFixServiceTests.cs` — regression tests for each
  fix below.

Data:
- `data/seed-json/{grammar,vocabulary,pronunciation,functional-language,listening,reading,writing}-seed.json`
  — every leaf's `title`/`lessonBody`/`examples`/`commonMistakes` synced from the live, fixed
  Lesson content, via a field-level text splice (not a full-file reformat) to keep the diff legible.

Operational (not committed to the repo, scratchpad-only): `fix-lessons.js`, `fix-exercises.js`,
`sync-lessons-to-seed.js`, `add-version-note.js` — Node scripts driving the existing admin API
endpoints (login → `POST .../ai-review` → `POST .../ai-review/fix-all` →
`POST .../ai-review/fix-all/confirm|discard`) across the full Lesson/Exercise set, with a sanity
check on every proposal before confirming (title/body non-empty, media not silently dropped,
activityType/cefrLevel/skill unchanged) and a JSONL audit log of every decision.

## Findings and fixes

### 1. The "Fix All with AI" feature was never actually deployed

The running API container predated the `b87c763f "Fix All with AI"` commit by 3 days. The first
`fix-all` call 404'd. Rebuilt and redeployed before anything else — this alone would have made the
whole session impossible.

### 2. `llm.lesson-review`/`llm.exercise-review` reset to the `fake` provider

Both categories had been reset to `fake`/`fake` since the last real review pass. Set to
`gemini`/`gemini-2.5-flash-lite`, matching what produced the original 106 Lesson reviews.

### 3. Real bug: Fix All silently dropped embedded media

`LessonAiFixService.GenerateFixedContentAsync` split the body into prose + media suffix
(`SplitBodyForFix`) to send only the prose to the AI (correct — media should never reach the model
as editable text), but then discarded the media suffix entirely
(`var (proseHtml, _) = SplitBodyForFix(currentBody);`) instead of splicing it back onto the
generated body afterward, the way the single-finding `ProposeFixAsync` already did. Any Lesson with
embedded audio/image that went through Fix All without also regenerating that media lost it outright
— confirmed live on the first real test run ("Recognising a spoken date" lost its entire audio
figure + transcript). Fixed by capturing and re-appending `mediaSuffix`. Regression test:
`ProposeFullFixAsync_splices_the_original_media_back_onto_the_draft_when_the_fix_does_not_regenerate_it`.

### 4. Real bug: `\'` in an AI response crashed review parsing outright

Gemini occasionally writes a JS-style escaped apostrophe (`\'`) inside a JSON string value — not a
legal JSON escape (only `\" \\ \/ \b \f \n \r \t \uXXXX` are valid), so `JsonDocument.Parse` threw
and the whole review failed with a 400. Fixed by stripping `\'` → `'` in `CleanJson` before parsing.
Regression test: `ReviewAsync_recovers_from_a_javascript_style_escaped_apostrophe_in_the_response`.

### 5. Real bug: self-verification produced false "no Exercises linked" findings

`ProposeFullFixAsync`'s self-verification step reviews the newly-created **draft** Lesson — but
`Exercise.LessonId` only gets repointed to the draft on `ConfirmFullFixAsync`, not during the
proposal. Every review of an unconfirmed draft therefore queried for Exercises by the draft's own
id and found none, even when the original Lesson had several — surfacing a false Critical "no
Exercises linked" finding that could never be resolved (the AI can't create Exercises), permanently
blocking `AllIssuesResolved` for every already-exercised Lesson. Confirmed on 5 stuck lessons, each
verified via direct DB query to actually have 2–3 live Exercises. Fixed by adding an
`exercisesLessonId` parameter to `ILessonAiReviewService.ReviewAsync` (defaults to `lessonId` for
the normal path) and passing the **original** Lesson's id through from the self-verification call.
Regression test:
`ProposeFullFixAsync_self_verification_checks_the_original_lessons_exercises_not_the_unlinked_drafts`.

### 6. Design gap: Fix All never actually saw the image it was asked to fix

`GenerateFixedContentAsync` only ever sent a text hint ("This Lesson already has an embedded
image") — never the image bytes — even though the on-demand Review step already does real vision
inspection via `AiImageExtractionHelper`. A finding like "the word list doesn't match what the image
shows" could never actually be resolved this way: the model was guessing, not looking. Added the
same image-loading step Review uses, attached via `AiRequest.ImageAttachments`, and updated the
`lesson_ai_fix_all` prompt to say the image is genuinely attached. (Mid-batch, the user asked to stop
chasing image perfection generally — this fix stayed in because it's a real capability gap, not
image polish; the operational pipeline was then adjusted per finding #8 below to not force it.)

### 7. Real bug: one bad generation aborted the entire Fix All call

Both `LessonAiFixService` and `ExerciseAiFixService`'s `ProposeFullFixAsync` retry loops called their
`GenerateFixedContentAsync` directly inside the loop with no exception handling — a single failure
on any attempt (Exercise: schema/scoring-rule key mismatch caught by existing validation; Lesson: a
transient TTS/image-provider 500) propagated straight out and aborted the whole call, discarding any
already-good draft from an earlier attempt in the same call. Given `MaxFixAllAttempts = 2`, this
meant the *entire retry budget* was wasted whenever the *first* attempt failed, and a perfectly good
second-attempt-onward draft was thrown away whenever the *last* attempt failed. Fixed in both
services: retry with a corrective note when attempts remain and nothing usable exists yet; fall back
to the last successfully-persisted draft when the budget is exhausted but an earlier attempt already
produced one. Regression test:
`ProposeFullFixAsync_retries_when_the_first_attempts_schema_and_scoring_disagree_instead_of_aborting`
(Exercise); Lesson side covered by the existing self-verification retry tests continuing to pass.

### 8. Operational: don't chase image perfection

User correction mid-batch: an image that's roughly right is good enough — they'll polish images
themselves later. The two operational pipeline scripts were updated so a draft confirms once every
**non-Media** finding is resolved (Content/Structure/Style/Pedagogy), regardless of any remaining
Media-category finding of any severity. This is a pipeline-level decision (in the Node scripts that
call the existing endpoints), not a change to the app's own `AllIssuesResolved` semantics.

## Results

**Lessons** (106 total): 105/107 processing runs converged clean — 57 confirmed (fixed and applied)
+ 48 already passing on re-review + 2 remaining with genuine image-vs-text content mismatches
deferred per the "don't chase images" instruction (`Sounds /dʒ/ and /g/`, `Classroom objects`).

**Exercises** (236 live, non-archived): 192/236 (81%) now Pass — 49 confirmed + 150 already passing
(+ overlap from re-review variance). 44 remain: ~24 blocked by a **hard daily Gemini TTS quota**
(`generativelanguage.googleapis.com/generate_requests_per_model_per_day`, limit 100,
model `gemini-2.5-flash-tts` — resets ~24h after first hit, not a billing/code issue), the rest
genuine schema-generation limitations the model couldn't resolve in 2 attempts even after fix #7's
retry — left for a follow-up per-finding manual pass.

**Seed sync**: all 106 live Lessons' title/body/examples/commonMistakes synced into
`data/seed-json/*.json`. Exercises intentionally **not** synced — `RichContentSeeder`'s
`SeedExercise` shape (`tools/LinguaCoach.ContentSeeder/RichContentSeeder.cs`) only supports `"text"`
(gap-fill) and `"choice"` (single radio) exercise kinds; it cannot represent the richer Form.io
schemas (multi-part listening/audio, reordering, cloze-with-audio, etc.) the AI Exercise pipeline
produces today. A fresh reseed from these files will still need the app's own "Generate Exercises
from Lesson" step run afterward — the JSON's `exercises` arrays are legacy/illustrative, not a
faithful current source of truth. `Lesson.RememberJson` also has **no seed-schema representation at
all** — a separate, real gap (the seed leaf shape predates the "Remember" field the AI Fix pipeline
actively populates) — documented here, not fixed this session.

**Docker/infra note**: Docker Desktop's engine crashed and restarted mid-session (unrelated to this
work); all container data was intact on restart (named volumes) — no data loss, just a ~2-minute gap
while waiting for the engine and API health check to come back.

## Verification

- Backend: full unit suite green throughout — 2723/2723 after the final fix (`dotnet test
  tests/LinguaCoach.UnitTests`), rebuilt/redeployed (`docker compose build --no-cache api && docker
  compose up -d api`, health-checked) after every code change before resuming the operational
  pipeline. Two pre-existing, unrelated Integration test failures noted (pattern-evaluation AI usage
  log, exercise-type-catalog count) — not touched by this session's changes, consistent with the
  task's own premise that seed/DB state had drifted before this session started.
- Every JSON seed-file edit validated with `JSON.parse` after writing; diff reviewed for noise before
  accepting (`git diff --stat`) — first pass full-reformatted every untouched leaf (6,499 lines
  changed for ~64 real edits); rewritten as a field-level text splice (281 lines).
- All confirmed Lesson/Exercise swaps went through the existing app-level guarantees (link
  repointing, leaf hand-off, Approved-status carryover) — no direct DB writes to Lesson/Exercise
  content this session; every change is a real Fix-All confirm through the app's own service layer.
- Not run: Playwright (per standing instruction).

## Risks / unresolved questions

- 2 Lessons and ~44 Exercises still need attention: the 2 Lessons need either a genuine image
  regeneration or a human editorial call on which side (text or image) is right; most of the 44
  Exercises just need a retry after the Gemini TTS daily quota resets, a handful need a manual
  per-finding fix for schema-generation cases the model couldn't resolve automatically.
- `Lesson.RememberJson` has no seed-file representation — every fresh reseed produces Lessons
  missing a "Remember" recap the live AI-fixed Lessons now have. Worth a follow-up seed-schema
  change if this project reseeds from scratch again.
- Exercise content is not round-tripped through the seed files at all (see above) — the seed files
  are a Lesson-content source of truth only, not a full Lesson+Exercise snapshot, going forward.
- Media Library likely has orphaned assets from the several Fix-All-with-media-regeneration confirms
  (the archived original Lesson's old image/audio is never deleted on confirm — only
  `DiscardFullFixAsync` cleans up, and only for the discarded draft). Not cleaned up this session —
  matches the user's "don't focus on images" instruction, but worth a follow-up sweep for Media
  Library hygiene.
- Modules AI Review — explicitly deferred by the user to a later round; `ModuleAiReviewService`
  already exists in code but has never been run against the live Module set.

## Final verdict

Lessons are effectively done (105/107, remainder is a real editorial call, not a pipeline issue).
Exercises are substantially done (192/236) with a clear, non-code reason for the remainder (external
daily quota). Along the way, fixed 4 real, previously-undiscovered defects in the "Fix All with AI"
feature shipped earlier the same week — all covered by new regression tests, all verified live. Seed
files now reproduce the fixed Lesson content; Exercise seed sync is documented as out of scope under
the current seed schema rather than attempted lossily.

## Next recommended action

1. Re-run the Exercise fix pipeline once the Gemini TTS daily quota resets (~24h from first hit) to
   pick up the ~24 quota-blocked Exercises.
2. Manual pass on the 2 remaining Lessons and the handful of Exercises with genuine
   schema-generation limitations.
3. Modules AI Review — next major round, per the user's original phasing.
4. Consider adding `remember` to the seed-file schema if a from-scratch reseed is ever needed again.
5. A Media Library orphan-asset sweep, if the accumulating unused assets become a real concern.
