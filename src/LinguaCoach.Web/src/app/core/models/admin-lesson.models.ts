// Phase H3 — Lesson foundation. Reviewable teaching/explanation blocks generated from (or
// manually authored about) selected published Resource Bank rows — the "Learn" half of a future
// Module. Every create/generate action stages a pending-review row; nothing here creates an
// Exercise/Module row or assigns anything to a student.

import { DiagnosticIssue } from './admin-repair.models';
import { ExerciseExportJson, ImportExerciseBatchItem, ImportExercisesBatchResult } from './admin-exercise.models';

export interface LessonResourceLinkDto {
  linkId: string;
  resourceType: string;
  resourceId: string;
  role: string;
  snapshotTitle: string | null;
  contentFingerprint: string | null;
}

export interface LessonDto {
  id: string;
  title: string;
  body: string;
  examplesJson: string;
  commonMistakesJson: string;
  rememberJson: string;
  usageNotes: string | null;
  cefrLevel: string | null;
  skill: string | null;
  subskill: string | null;
  contextTagsJson: string;
  focusTagsJson: string;
  difficultyBand: number | null;
  estimatedMinutes: number | null;
  sourceMode: string;
  generationProvider: string | null;
  generationModel: string | null;
  reviewStatus: string;
  createdByUserId: string | null;
  reviewedByUserId: string | null;
  approvedAtUtc: string | null;
  rejectedAtUtc: string | null;
  rejectionReason: string | null;
  reviewNotes: string | null;
  createdAt: string;
  updatedAtUtc: string;
  links: LessonResourceLinkDto[];
  isArchived: boolean;
  aiReviewVerdict: string | null;
  aiReviewFindingsJson: string | null;
  aiReviewedAtUtc: string | null;
  aiReviewProvider: string | null;
  aiReviewModel: string | null;
  /** The Skill Graph leaf node this Lesson is assigned to (Lesson.AssignToLeaf), if any — see
   *  sp-admin-skill-graph-node-details for what "linked to" means (prerequisites/unlocks). */
  skillGraphNodeId: string | null;
  /** Admin-facing "manually reviewed" flag — independent of reviewStatus/aiReviewVerdict.
   *  Defaults false; only an explicit admin toggle sets it. */
  manuallyReviewed: boolean;
}

/** Round-trippable JSON shape for the Lesson edit page's Export/Import buttons — mirrors exactly
 *  the fields the edit form exposes (not the full LessonDto: review/generation/audit metadata is
 *  intentionally excluded, it isn't something an admin or ChatGPT should be editing). `lessonId`
 *  and `exportedAtUtc` are informational only; import ignores them (the form is always saved
 *  against the currently-open Lesson's id, never used to retarget a different row). */
export interface LessonExportJson {
  formatVersion: 1;
  lessonId: string;
  exportedAtUtc: string;
  title: string;
  body: string;
  examples: string[];
  commonMistakes: string[];
  remember: string[];
  usageNotes: string;
  cefrLevel: string;
  skill: string;
  subskill: string;
  contextTags: string[];
  focusTags: string[];
  difficultyBand: number | null;
  estimatedMinutes: number | null;
}

// ── 2026-09-03 — Lesson detail page gear menu: "Export Lesson as JSON" / "Import Lesson" /
// "Export All" / "Import All". Distinct from LessonExportJson above (the Lesson *edit* page's
// client-only, form-populating Export/Import) — these round-trip through real backend endpoints
// and persist immediately on confirm, same "admin-confirmed preview before anything is written"
// pattern as the existing Import Exercises flow below. The downloaded file shape is still
// LessonExportJson (so a file this produces can be opened by either page's Import), but the raw
// GET response has nullable fields (matches LessonDto), hence this separate response type. ──────

export interface LessonJsonExportResponse {
  formatVersion: 1;
  lessonId: string;
  exportedAtUtc: string;
  title: string;
  body: string;
  examples: string[];
  commonMistakes: string[];
  remember: string[];
  usageNotes: string | null;
  cefrLevel: string | null;
  skill: string | null;
  subskill: string | null;
  contextTags: string[];
  focusTags: string[];
  difficultyBand: number | null;
  estimatedMinutes: number | null;
}

export interface ImportLessonRequestBody {
  title: string;
  body: string;
  lessonId?: string | null;
  examples?: string[] | null;
  commonMistakes?: string[] | null;
  remember?: string[] | null;
  usageNotes?: string | null;
  cefrLevel?: string | null;
  skill?: string | null;
  subskill?: string | null;
  contextTags?: string[] | null;
  focusTags?: string[] | null;
  difficultyBand?: number | null;
  estimatedMinutes?: number | null;
}

export interface ImportLessonResult {
  lesson: LessonDto;
  action: 'Created' | 'Updated';
}

/** "Export All" response — this Lesson plus every non-archived Exercise linked to it, in one
 *  file. `exercises` is typed as the full ExerciseExportJson shape for consistency with
 *  LessonExercisesExportJson below, even though the raw response items don't carry their own
 *  formatVersion/exportedAtUtc (see exportAll()'s mapping when building the downloadable file). */
export interface LessonWithExercisesExportResponse {
  formatVersion: 1;
  lesson: LessonJsonExportResponse;
  exercises: ExerciseExportJson[];
}

export interface ImportLessonAllRequestBody {
  lesson: ImportLessonRequestBody;
  exercises: ImportExerciseBatchItem[];
}

export interface ImportLessonAllResult {
  lessonResult: ImportLessonResult;
  exercisesResult: ImportExercisesBatchResult | null;
}

export interface LessonAiReviewFinding {
  category: 'Content' | 'Media' | 'Structure' | 'Style' | 'Pedagogy';
  severity: 'Critical' | 'Warning' | 'Suggestion';
  summary: string;
  detail: string | null;
}

export interface LessonAiReviewResult {
  lessonId: string;
  verdict: 'Pass' | 'NeedsWork' | 'Fail';
  findings: LessonAiReviewFinding[];
  provider: string;
  model: string | null;
  reviewedAtUtc: string;
}

export interface LessonLinkedExerciseDto {
  id: string;
  title: string;
  activityType: string;
  reviewStatus: string;
  isArchived: boolean;
  description: string | null;
  instructions: string | null;
  formSchemaJson: string | null;
  manuallyReviewed: boolean;
}

/** Phase 3 of video support — the distinct pronunciation sound(s) a Lesson teaches, driving
 *  "one video per sound" in Phase 4. See docs/architecture/2026-08-17-video-media-support.md. */
export interface TargetSoundDto {
  ipa: string;
  exampleWord: string;
}

export interface LessonPronunciationVideoDto {
  id: string;
  lessonId: string;
  ipa: string;
  exampleWord: string;
  status: 'Pending' | 'Generating' | 'Generated' | 'Failed';
  videoUrl: string | null;
  failureReason: string | null;
  updatedAtUtc: string;
  /** Only populated by listPronunciationVideosNeedingAttention() (a cross-Lesson list) — null
   *  from the per-Lesson calls, which already know which Lesson they're for. */
  lessonTitle: string | null;
  /** Null unless status is 'Generated'. The Media Library asset id backing videoUrl — lets the
   *  admin UI reuse AdminGeneratedMediaService.replaceFile() directly to swap in a manually-
   *  uploaded video for this line. */
  generatedMediaAssetId: string | null;
}

export interface LessonAiFixProposal {
  lessonId: string;
  explanation: string;
  title: string;
  body: string;
  examples: string[];
  commonMistakes: string[];
  remember: string[];
  usageNotes: string | null;
  provider: string;
  model: string | null;
}

/** 2026-08-17 — "Fix All with AI": resolves every current AI Review finding in one call and
 *  returns a complete, archived draft Lesson to compare side by side against the original. */
export interface LessonFullFixProposal {
  originalLessonId: string;
  draftLesson: LessonDto;
  /** The AI's plan, in its own words — what it changed across every finding and why. */
  explanation: string;
  /** True when the fix generated/replaced audio and/or image media. */
  mediaRegenerated: boolean;
  provider: string;
  model: string | null;
  /** Self-verification: true only when the draft was re-reviewed and came back clean (or left
   *  only Suggestion-severity and/or video-skip findings). False if the re-review still found
   *  something actionable (see remainingFindings) or the re-review itself couldn't be run. */
  allIssuesResolved: boolean;
  /** Findings still open after the fix — non-empty when a retry limit was hit or a finding
   *  needed new video (no video generation provider exists, so it's never attempted). */
  remainingFindings: LessonAiReviewFinding[];
}

export interface LessonMediaUploadResult {
  storageKey: string;
  url: string;
  mimeType: string;
}

export interface LessonListResult {
  items: LessonDto[];
  totalCount: number;
}

// ── 2026-09-04 — Lessons list page KPI strip: counts across every non-archived Lesson, independent
// of the list's own current page/filters. `bySourceMode` answers "how many of each type" using
// SourceMode (Manual/GeneratedFromResources/Imported) — the closest thing a Lesson has to an
// Exercise's activityType. ──────────────────────────────────────────────────────────────────────
export interface LessonSourceModeCountDto {
  sourceMode: string;
  count: number;
}

export interface LessonKpiSummaryDto {
  total: number;
  approved: number;
  pendingReview: number;
  rejected: number;
  manuallyReviewed: number;
  bySourceMode: LessonSourceModeCountDto[];
}

export interface LessonResourceLinkInput {
  resourceType: string;
  resourceId: string;
  role: string;
}

export interface CreateLessonRequestBody {
  title: string;
  body: string;
  cefrLevel?: string | null;
  skill?: string | null;
  subskill?: string | null;
  contextTags?: string[] | null;
  focusTags?: string[] | null;
  examples?: string[] | null;
  commonMistakes?: string[] | null;
  remember?: string[] | null;
  usageNotes?: string | null;
  difficultyBand?: number | null;
  estimatedMinutes?: number | null;
  links?: LessonResourceLinkInput[] | null;
}

export interface UpdateLessonRequestBody {
  title: string;
  body: string;
  examples?: string[] | null;
  commonMistakes?: string[] | null;
  remember?: string[] | null;
  usageNotes?: string | null;
  cefrLevel?: string | null;
  skill?: string | null;
  subskill?: string | null;
  contextTags?: string[] | null;
  focusTags?: string[] | null;
  difficultyBand?: number | null;
  estimatedMinutes?: number | null;
}

export interface GenerateLessonFromResourcesRequestBody {
  resources: LessonResourceLinkInput[];
  title?: string | null;
  defaultCefrLevel?: string | null;
  defaultSkill?: string | null;
  defaultSubskill?: string | null;
  defaultContextTags?: string[] | null;
  defaultFocusTags?: string[] | null;
  defaultDifficultyBand?: number | null;
  notes?: string | null;
}

export interface GenerateLessonFromResourcesResult {
  lesson: LessonDto;
  reviewRoute: string;
}

// Phase J2a — AI-assisted "Generate Learn". Same request/result shape as the deterministic
// action above; a separate action, not a replacement (see backend
// IGenerateLessonFromResourcesWithAiHandler doc comment). On AI unavailability the backend
// returns a 400 with a clear error message rather than silently degrading to a deterministic
// draft — the deterministic action stays available regardless.

export const LESSON_REVIEW_STATUSES = ['NotRequired', 'PendingReview', 'Approved', 'Rejected'] as const;
export const LESSON_SOURCE_MODES = ['Manual', 'GeneratedFromResources', 'Imported'] as const;
export const LESSON_RESOURCE_ROLES = ['Primary', 'Supporting'] as const;

// ── Phase K6 — admin archive/unarchive (soft-delete) ────────────────────────────────
export interface LessonArchiveItemResult {
  id: string;
  success: boolean;
  error: string | null;
}
export interface LessonArchiveResult {
  requestedCount: number;
  succeededCount: number;
  failedCount: number;
  items: LessonArchiveItemResult[];
}

// ── Phase K8 — "Fix with AI" repair ──────────────────────────────────────────
export interface LessonRepairResult {
  item: LessonDto;
  issuesFixed: DiagnosticIssue[];
  issuesRemaining: DiagnosticIssue[];
  providerName: string | null;
  modelName: string | null;
}

// ── 2026-08-07 Starter/A1 audit — deterministic Lesson/media/exercise consistency issues ────────
export interface LessonContentQualityIssue {
  lessonId: string;
  lessonTitle: string;
  code: string;
  message: string;
}

export interface LessonContentQualityIssuesResult {
  totalCount: number;
  issues: LessonContentQualityIssue[];
}
