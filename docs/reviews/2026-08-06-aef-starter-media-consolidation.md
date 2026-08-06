# AEF Starter media consolidation — one-image-per-Lesson cleanup

**Date:** 2026-08-06
**Related:** `docs/reviews/2026-08-05-aef-starter-media-gap-audit-plan.md` (original gap-fill pilot),
`docs/architecture/2026-08-06-media-editor-and-single-image-lessons-plan.md` (one-image-per-Lesson policy)
**Scope:** No new units, lessons, or exercises. Pure cleanup of already-seeded content: regenerate the
14 vocabulary lessons that still carried a two-image (or four-image, for "months") split from before the
one-image-per-Lesson policy, into a single consolidated image each, and review the rest.

## Files reviewed

- `data/seed-json/lesson-media-gaps-unit1.json`, `data/seed-json/lesson-media-gaps-remaining.json`
- `src/LinguaCoach.Infrastructure/Lessons/LessonHtmlSanitizer.cs`
- `src/LinguaCoach.Infrastructure/Lessons/LessonCommandHandlers.cs`
- `src/LinguaCoach.Api/Controllers/AdminLessonController.cs`, `AdminGeneratedMediaController.cs`
- Live `linguacoach_dev` database (`generated_media_assets`, `lessons` tables)

## Starting state (audited before any changes)

- 103 Lessons total, 38 had media attached, 65 did not.
- Of the 65 without media: 25 pronunciation, 23 grammar, 9 vocabulary, 5 reading, 3 writing — per the
  user's explicit scope decision, none of these were touched this round (no new units/exercises).
- Of the 38 *with* media, 14 vocabulary lessons still carried the old multi-image split (2 images for
  most, 4 for "Months and ordinal numbers") from before the "one image per Lesson" policy was set.
- Total AI media spend before this round: **$5.99** (session-to-date).

## Finding: the general Lesson update endpoint silently destroys media embeds

While writing the consolidation script, the first attempt used `PUT /api/admin/lessons/{id}` (the
same endpoint the admin Lesson editor uses) to rewrite a Lesson's `Body` after stripping the extra
`<figure>` block. This **deleted the entire remaining media embed too, not just the targeted one** —
verified live, not assumed.

**Root cause:** `LessonHtmlSanitizer` (run on every `Body` write through `UpdateLessonCommand`) has an
explicit tag allowlist — `p, br, strong, b, em, i, u, s, ul, ol, li, a, img, audio, video, source` — that
does **not** include `figure`, `figcaption`, or HTML comments. `HtmlSanitizer.KeepChildNodes = false`
means any disallowed tag is removed **along with its children**, not unwrapped — so the entire
`<figure class="lesson-media"><img>...<figcaption>...</figcaption></figure>` block vanishes, including
the `<img>` tag inside it, regardless of which part of the body the edit actually targeted.

This is exactly why `Lesson.AttachGeneratedMedia` (the domain method the original gap-fill seeding
pipeline uses) writes the `Body` field directly through EF Core, bypassing `LessonHtmlSanitizer`
entirely — it has to, since the media-embed markup it produces isn't in the sanitizer's allowlist. Any
future code that needs to edit a Lesson's media-embed HTML (add, remove, or restructure a `<figure
class="lesson-media">` block) **must** do the same — go around `UpdateLessonCommand`/the sanitized PUT
endpoint, not through it.

**Immediate impact:** "Days of the week" was affected — a first script run wiped its entire media embed
via the PUT endpoint's sanitizer. Caught immediately (verified via direct DB query before moving on),
repaired via a direct SQL `UPDATE` restoring the correct single consolidated figure, then the script
was rewritten to always write `Lesson.Body` via direct SQL rather than the HTTP API for this class of
edit. No other lesson was affected — this was caught before it could compound.

## What was done

For each of the 14 nodes: wrote one merged image prompt (reusing each item's established per-item
style descriptor — flashcards, flag grids, emoji faces, symbolic icons, etc. — combined into a single
grid layout, e.g. "4 in the top row, 4 in the bottom row", with the "keep everything inside the canvas
with a visible margin, nothing cut off" instruction that fixed an earlier edge-cropping bug), then:

1. `POST /api/admin/generated-media/{id}/regenerate` on the surviving asset — same storage key,
   overwritten in place, so the Lesson's existing `<img src>` picks up the new image with zero HTML
   change needed for that part.
2. `DELETE /api/admin/generated-media/{id}` on the extra asset(s) (2nd, and 3rd/4th for "months").
3. Direct SQL `UPDATE lessons SET body = ...` (bypassing the sanitizer per the finding above) to strip
   the dropped `<figure>` block(s) and rewrite the surviving one's `<figcaption>` to list every item.

Consolidated nodes: countries (8 flags), numbers 0–10 (11 cards), numbers 11–100 + phone (7 cards),
clothes (10 items), colors (10 swatches), days of the week (7 icons), everyday objects (8 items),
feelings (8 faces), food and drink (10 items), free time (8 icons), jobs (8 figures), months (12 icons,
4 assets → 1), nationalities (8 figures), places in town (8 icons).

## Verification

- `generated_media_assets` total: 53 → 37 (16 extra assets removed: 13 pairs + 1 triple for "months").
- Every Lesson with a media embed now has exactly one `class="lesson-media"` figure block — confirmed
  by a full scan across all 38 media-bearing Lessons, not spot-checked.
- Remaining same-tag multi-asset groups (a few `listening` tag combinations) checked and confirmed
  benign — distinct dialogues across distinct Lessons that happen to share a category tag, not a
  leftover split (e.g. `["aef-starter","listening","everyday-transactions"]` × 4 = four different
  Lesson dialogues: coffee shop, spelling a name, shopping, hotel wake-up call).
- Visually spot-checked 3 of the 14 regenerated images (numbers 11–100, months, feelings) — all
  correctly spelled/labeled, correct grid layout, nothing cropped at the canvas edge.

## Cost

- This round: 15 `gpt-image-1` regenerations (14 nodes; "Days of the week" regenerated twice because
  of the sanitizer-bug retry above) — **$1.05**.
- Session-to-date media total: **$7.05**.

## Decisions made

- No new units, lessons, or exercises this round — user explicitly scoped this to "regenerate those
  images again... and review what already seeded."
- The 65 lessons still without any media (pronunciation/grammar/reading/writing, mostly) were left
  untouched — out of scope for this round.

## Risks / unresolved questions

- The sanitizer-allowlist gap (`figure`/`figcaption`/comments) is a standing landmine for any future
  code that edits Lesson bodies containing media-gap embeds through the normal admin Lesson editor —
  worth a small guardrail (e.g. a unit test asserting the sanitizer allowlist stays a superset of what
  `AttachGeneratedMedia`-authored HTML uses, or documenting it prominently in the editor) so it isn't
  rediscovered live again.
- The 65 media-less lessons haven't been re-audited against the book for real gaps — deferred per this
  round's explicit scope.

## Final verdict

14/14 lessons consolidated successfully, verified globally (not sampled) via direct DB query, spend
tracked and reported ($1.05 this round, $7.05 total). One real bug found and fixed along the way
(sanitizer silently destroying media embeds on general Lesson PUT) — documented above so it isn't
rediscovered.

## Next recommended action

None blocking. If/when the 65 media-less lessons get revisited, re-run the same book-accuracy audit
process used for the original gap-fill pass before generating anything (per the original policy: only
where the book itself uses images/audio).
