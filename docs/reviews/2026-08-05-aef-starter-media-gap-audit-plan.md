# AEF Starter content/media gap audit — investigation, Phase 1 pilot, and findings

**Date:** 2026-08-05
**Related:** AEF Starter Student's Book 3rd Edition import (user-provided resource,
`Desktop/Resources/AEF Starter Student's Book - 3rd Edition/Starter/`)
**Files reviewed:** `src/LinguaCoach.Domain/Entities/{Lesson,SkillGraphNode,GeneratedMediaAsset}.cs`,
`src/LinguaCoach.Infrastructure/Media/GeneratedMediaAssetService.cs`,
`src/LinguaCoach.Infrastructure/Images/GeminiImageGenerationService.cs`,
`src/LinguaCoach.Infrastructure/Ai/AiProviderResolver.cs`, `tools/LinguaCoach.ContentSeeder/Program.cs`,
`data/seed-json/*.json`, the `linguacoach_dev` database (`skill_graph_nodes`, `lessons`, `exercises`,
`modules`, `ai_config_categories`, `generated_media_assets`), and the AEF Starter Student's Book PDF
(134 pages, image-only scan, no text layer).

## User's request

The AEF Starter book teaches vocabulary/listening with visuals and audio (e.g. a numbered classroom
picture, a flags grid for countries, digit flashcards for numbers, dialogue audio for every
listening task). The imported curriculum in this app carries none of that — find every real gap and
close it with AI-generated (not book-copied — copyright) media, wired so it's reproducible from the
seed pipeline.

## Decisions made (via AskUserQuestion, this session)

1. **Duplicate-GUID concern:** investigated, found no literal duplicate GUIDs in the dev DB or in
   `data/seed-json/*.json` — proceed treating it as resolved for now (not re-investigated in another
   environment).
2. **Generation mode:** automated batch, cost-ceilinged, no per-item admin review gate.
3. **Scope order:** whole book, unit by unit — this session delivered a **pilot on File 1** to prove
   the pipeline before committing to the rest.
4. **Cost ceiling:** $20 for the File 1 pilot.
5. **Audio source:** the user is building **original content inspired by the book's structure, not a
   copy of it** (copyright) — AI-generate both images and audio from originally-written
   prompts/scripts, never extract the book's own images or the purchased AEF SB/WB audio tracks.

## Investigation findings

- **No duplicate-GUID corruption found.** `linguacoach_dev` has 145 `SkillGraphNode` rows / 230
  `Lesson` rows (all `ReviewStatus = Approved`) / 103 `Exercise` rows / 103 `Module` rows. A query for
  duplicate node titles found only 5, all expected container/leaf title reuse (e.g. a "Present
  continuous" container above its single "Present continuous" leaf — an intentional, documented
  pattern, not corruption). No literal GUID appears twice in any `data/seed-json/*.json` file.
- **The curriculum already comprehensively covers the book's vocabulary/grammar topics** —
  `vocabulary.classroom.objects`, `vocabulary.numbers.zero_to_ten`,
  `vocabulary.countries_and_nationalities.countries`, `vocabulary.clothes`, `vocabulary.food_and_drink`,
  `vocabulary.people_and_family`, etc. all already exist with real Lesson/Exercise content. This
  reflects prior sessions' curated content-seeding work (see `docs/architecture/unit-content-seeding-rules.md`).
  **The real gap is purely the media layer**, confirmed by the 2026-08-04 Lesson-editor rebuild commit
  noting `Lesson.ImageUrl` was removed as dead — "no real seed data ever set it."
- **The book itself is a 134-page scanned/image PDF with no text layer** — auditing it means
  rendering pages to images and reading them visually (confirmed via `pymupdf`). Spot-read pages
  confirm the user's examples exactly: `p.8` (Vocabulary Bank, back of book) shows a numbered classroom
  illustration matching "Classroom objects"; File 1B references `p.117 Vocabulary Bank Countries and
  nationalities`.
- **AI media generation infra already exists** (built just before this session, uncommitted at repo
  root): `GeneratedMediaAsset` entity, `IGeneratedMediaAssetService`/`GeneratedMediaAssetService`
  (image via `ImageProviderResolver`, audio via `TtsProviderResolver`, both cost-logged to
  `AiUsageLog`), and a rich-text Lesson editor (TipTap) that can embed `<img>`/`<audio>`/`<video>`
  served anonymously via `GET /api/lesson-media/{key}`. This session reused it rather than building a
  parallel path.
- **All 103 Lessons are `ReviewStatus = Approved`.** `Lesson.UpdateDraft` (the normal content-edit
  path) is blocked once approved by design. Media-only enrichment needed its own method — see below.
- **`image.media-generation` category is already configured** (`gemini` /
  `gemini-2.5-flash-image`) in `ai_config_categories`; **`tts.media-generation` defaults to `fake`**
  (no admin has pointed it at a real TTS provider yet).
- **No `PerImage` pricing is configured for `gemini-2.5-flash-image`** in
  `ai_model_pricing_overrides`/appsettings — see "Real-run findings" below for why this matters.

## What was built (Phase 1 pilot — reusable for every future unit)

- `Lesson.AttachGeneratedMedia(mediaHtml, marker)` (domain) — appends an illustrative media block to
  `Body`, deliberately **not blocked by `ReviewStatus`** (unlike `UpdateDraft`): it never changes the
  pedagogical content an admin already reviewed, only adds supporting illustration/audio. Idempotent
  via a marker HTML comment the caller checks first.
- `ILessonMediaGapFillService`/`LessonMediaGapFillService` (`Application`/`Infrastructure.Media`) —
  takes a list of `{ SkillGraphNodeKey, MediaType, SourceText, Tags }` gap items and a per-run cost
  ceiling. For each item: resolves the Lesson via its `SkillGraphNodeId`, skips if already attached
  (marker check) or unresolvable, estimates cost via `IAiPricingResolver` before calling, stops
  (doesn't throw) once the next item would exceed the ceiling, then calls the existing
  `IGeneratedMediaAssetService.GenerateAsync` (same path the admin Media Library UI uses), embeds the
  result, and marks it attached.
- Wired into `tools/LinguaCoach.ContentSeeder` as a new `lesson-media` command:
  `dotnet run --project tools/LinguaCoach.ContentSeeder -- lesson-media <gap-file.json> [costCeilingUsd]`.
- `data/seed-json/lesson-media-gaps-unit1.json` — File 1 pilot: 3 image gaps (classroom objects,
  numbers 0–10, countries/flags) and 2 audio gaps (introducing yourself, saying goodbye), every
  `sourceText` an original prompt/script written for this app, never the book's own text.
- Tests: `tests/LinguaCoach.UnitTests/Media/LessonMediaGapFillServiceTests.cs` (4 tests — attach,
  idempotent re-run, unresolvable node, cost-ceiling stop), all passing against SQLite in-memory with
  fake AI collaborators. `dotnet build` clean on `Infrastructure` and the `ContentSeeder` tool.

## Real-run findings (ran the pilot against `linguacoach_dev`, unaudited-key surprise)

Running the command produced:

```
vocabulary.classroom.objects (Image): attached ($0.0000)
vocabulary.numbers.zero_to_ten (Image): attached ($0.0000)
vocabulary.countries_and_nationalities.countries (Image): attached ($0.0000)
functional_language.meeting_people.introducing_yourself (Audio): skipped — TTS provider is fake
functional_language.meeting_people.saying_goodbye (Audio): skipped — TTS provider is fake
```

Three **real** Gemini `gemini-2.5-flash-image` calls succeeded (verified: real ~300–800KB PNGs saved
to disk, genuinely on-topic, original illustrations — not placeholders). Two important problems
surfaced, both **must be fixed before any further unit runs**:

1. **The cost ceiling did not actually enforce a dollar limit.** No `PerImage` pricing row exists for
   `gemini-2.5-flash-image`, so `EstimateCostAsync`/`LogUsageAsync` both computed $0.00 — the ceiling
   check (`totalCost + estimate > ceiling`) never had a real number to compare against. The 3 images
   likely cost a small real amount on Google's side (Gemini 2.5 Flash Image is publicly priced per
   output image, typically a few cents each) but **this app has no record of what it actually cost.**
   **Action needed before scaling up:** add a `PerImage` pricing override for
   `gemini/gemini-2.5-flash-image` (Admin → AI Config → Pricing, or a `DefaultAiSeeder` default) so
   the ceiling and cost logs are real.
2. **Where the API key came from is unconfirmed.** `GEMINI_API_KEY` is empty in every scope checked
   (this Bash session, this PowerShell session, Windows User and Machine environment variables) and
   no `appsettings.Development.json`/user-secrets exists for the `ContentSeeder` tool — yet the calls
   succeeded, which requires a valid key. **Flagging this rather than guessing**, since it means a
   real Gemini credential is reachable from this dev machine's `dotnet run` process by some path this
   session did not identify — worth confirming with the user directly.
3. **Storage-backend mismatch:** the `ContentSeeder` ran on the host (outside Docker), so
   `IFileStorageService` wrote the 3 images to local disk
   (`tools/LinguaCoach.ContentSeeder/bin/Debug/net10.0/app-data/...`), **not** the Docker/MinIO volume
   the running `api` container serves from. The 3 Lessons now have `<img>` tags pointing at storage
   keys the live app **cannot currently resolve**. The seeder needs to be run with the same storage
   configuration as the API (i.e., inside the `api` container, or pointed at the same MinIO endpoint)
   for attached media to actually render for a real user.

**Nothing further was generated after finding this** — the 2 audio items skipped harmlessly (fake
provider, $0, no real call), and no more image items were queued. Total real spend from this session:
unconfirmed dollar amount, almost certainly under $1 (3 images), but not verifiably $0.

## Decisions NOT yet made / open for the user

- Confirm where the working Gemini key is coming from (not resolved this session).
- Add real `PerImage` pricing for `gemini-2.5-flash-image` before running more units.
- Decide how the seeder should run in practice going forward — inside the `api` Docker container
  (recommended, matches production storage) vs. reconfiguring local `IFileStorageService` to point at
  the same MinIO instance.
- Confirm whether to keep the 3 already-generated File 1 images (they look correct and on-topic — see
  the classroom illustration) or regenerate them once run from the correct storage context.
- Decide whether to point `tts.media-generation` at a real provider (currently `fake`) before
  generating any real audio.

## Next recommended action

1. User confirms the API-key source and either accepts it or points the seeder at an explicit key.
2. Add `gemini-2.5-flash-image` `PerImage` pricing so the ceiling is real.
3. Re-run (or verify) the File 1 pilot from inside the `api` container so storage matches production,
   confirm the 3 Lessons render correctly in the actual app (View as Student).
4. Point `tts.media-generation` at a real TTS provider, re-run File 1's 2 audio gaps.
5. Once File 1 is fully verified end-to-end, extend `data/seed-json/lesson-media-gaps-*.json` unit by
   unit through the rest of AEF Starter (Files 2–7 plus the Vocabulary Bank appendix pages), reading
   each unit's pages the same way this session read File 1's.

## Final verdict

Pipeline design is sound and the pilot proved it end-to-end (real, good-quality, original images
generated and attached to real Lessons) — but two real safety gaps (unverified cost, wrong storage
target) mean the pilot is **not yet a clean, repeatable success** and further units should wait on the
open items above.
