// Phase H4 — Exercise foundation. Reviewable, editable practice task designs generated from (or
// authored about) an existing Lesson — the "Practice" half of a future Module. Distinct from the
// existing runtime LearningActivity (per-student delivery record) and the legacy ActivityTemplate
// Form.io pilot (removed in I2A). Every create/generate action stages a pending-review row.
//
// Phase 2 (2026-07-15 exercise pipeline boundary consolidation) — direct "generate from Resource
// Bank rows with no Lesson" is no longer supported; every Exercise requires a Lesson.

import { DiagnosticIssue } from './admin-repair.models';
import { AiReviewFinding } from './ai-review.models';

export interface ExerciseResourceLinkDto {
  linkId: string;
  resourceType: string;
  resourceId: string;
  role: string;
  snapshotTitle: string | null;
  contentFingerprint: string | null;
}

export interface ExerciseDto {
  id: string;
  title: string;
  description: string | null;
  /** 2026-08-13 — read-only, derived server-side from formSchemaJson's own "instructions" content
   *  component (Exercise no longer stores this separately — see that entity's own doc comments).
   *  Not an editable field anymore and not meant for display either: the rendered form already
   *  shows this text inline as part of the schema. Kept only for callers that still want the plain
   *  text (e.g. the PDF export). */
  instructions: string;
  activityType: string;
  patternKey: string | null;
  rendererType: string;
  formSchemaJson: string | null;
  answerKeyJson: string | null;
  scoringRulesJson: string | null;
  feedbackPlanJson: string | null;
  cefrLevel: string | null;
  skill: string | null;
  subskill: string | null;
  contextTagsJson: string;
  focusTagsJson: string;
  difficultyBand: number | null;
  estimatedMinutes: number | null;
  lessonId: string;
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
  links: ExerciseResourceLinkDto[];
  /** Phase J4 — whether this activity type/content would be launchable to a student once
   *  approved, independent of this Exercise's own current review status. A draft can be
   *  canLaunchOnceApproved=false (e.g. "short_answer" has no auto-scoring path yet) while still
   *  being a legitimate, reviewable, approvable draft — this only tells the admin honestly
   *  whether it will ever reach a student. */
  canLaunchOnceApproved: boolean;
  launchUnsupportedReason: string | null;
  isArchived: boolean;
  /** Admin-facing "manually reviewed" flag — independent of reviewStatus/aiReviewVerdict.
   *  Defaults false; only an explicit admin toggle sets it. */
  manuallyReviewed: boolean;
  /** 2026-08-12 — the admin-authored Form.io schema with inline per-component "quiz" annotations
   *  (correct answers set via the shared builder's Quiz tab), mirroring
   *  AdminPlacementItemDto.authoringSchemaJson. Seeds the edit page's builder when present; null
   *  for Exercises authored before this field existed (their formSchemaJson/scoringRulesJson stay
   *  independently correct — this is only the round-trippable "how the admin set them" record). */
  authoringSchemaJson: string | null;
  /** 2026-08-13 — the latest on-demand AI Review's outcome. Null until the first review runs. */
  aiReviewVerdict: string | null;
  aiReviewFindingsJson: string | null;
  aiReviewedAtUtc: string | null;
  aiReviewProvider: string | null;
  aiReviewModel: string | null;
}

export interface ExerciseAiFixProposal {
  exerciseId: string;
  /** The AI's plan — what it changed/why, or (when requiresManualWork is true) what a human
   *  needs to do instead. */
  explanation: string;
  title: string;
  description: string | null;
  /** Unchanged from the Exercise's current schema when requiresManualWork is true. */
  formSchemaJson: string;
  /** 2026-08-13 — guaranteed by the backend to have a scoring rule for every scorable component
   *  in formSchemaJson (never stale/mismatched) — apply this alongside formSchemaJson, never the
   *  Exercise's old scoringRulesJson. Unchanged from the Exercise's current scoring when
   *  requiresManualWork is true. */
  scoringRulesJson: string;
  /** 2026-08-13 — true when this finding can't be fixed by rewriting text/schema alone (most
   *  commonly: a listening Exercise is too short, but adding questions would need new audio the
   *  AI can't actually produce). formSchemaJson/scoringRulesJson are unchanged in this case —
   *  show the plan in "explanation" but don't offer Apply. */
  requiresManualWork: boolean;
  /** 2026-08-13 — only set when requiresManualWork is true for an audio-dependent reason: an
   *  AI-drafted, unverified starting point for what the replacement/extended recording should
   *  say — review and correct before recording anything. */
  suggestedAudioScript: string | null;
  provider: string;
  model: string | null;
  /** 2026-08-13 — set alongside suggestedAudioScript only when the AI's own discarded schema/
   *  scoring were themselves internally consistent — i.e. the audio guardrail was the ONLY thing
   *  blocking auto-apply. When set, accepting suggestedAudioScript (as-is or edited) lets the admin
   *  regenerate the Exercise's existing audio to match and apply this schema/scoring in one action
   *  via ExerciseAiFixAudioConfirmRequest. Null otherwise — only the manual script draft is offered. */
  pendingFormSchemaJson: string | null;
  pendingScoringRulesJson: string | null;
}

/** 2026-08-13 — preview of what the Exercise's existing audio would sound like with a new script.
 *  Nothing is persisted until ExerciseAiFixAudioConfirmRequest is sent. */
export interface ExerciseAiFixAudioPreview {
  assetId: string;
  dataUrl: string;
  contentType: string;
}

/** 2026-08-13 — confirms a previously-previewed audio regeneration (same DataUrl, never
 *  re-generated) and applies the paired pending schema/scoring in the same action. */
export interface ExerciseAiFixAudioConfirmRequest {
  assetId: string;
  dataUrl: string;
  script: string;
  formSchemaJson: string;
  scoringRulesJson: string;
}

/** 2026-08-14 — "Fix All with AI" result: a complete, already-persisted (but archived/hidden)
 *  replacement Exercise ready for the admin to review before confirming the swap. Never edits the
 *  original Exercise. */
export interface ExerciseFullFixProposal {
  originalExerciseId: string;
  draftExercise: ExerciseDto;
  /** The AI's plan, in its own words — what it changed across every finding and why. */
  explanation: string;
  /** True when the fix required regenerating this Exercise's audio from scratch. */
  audioRegenerated: boolean;
  provider: string;
  model: string | null;
  /** 2026-08-14 — self-verification: true only when the draft was re-reviewed with the same AI
   *  Review every Exercise gets and came back with no findings. False if the re-review still found
   *  something (see remainingFindings) or the re-review itself couldn't be run. */
  allIssuesResolved: boolean;
  /** Findings the draft's own re-review still found after generation (and one automatic corrective
   *  retry). Empty when allIssuesResolved is true or the re-review couldn't be run. */
  remainingFindings: AiReviewFinding[];
}

export interface ExerciseListResult {
  items: ExerciseDto[];
  totalCount: number;
}

export interface ExerciseResourceLinkInput {
  resourceType: string;
  resourceId: string;
  role: string;
}

export interface GenerateActivityFromLessonRequestBody {
  lessonId: string;
  requestedActivityType?: string | null;
  title?: string | null;
  notes?: string | null;
}

export interface GenerateExerciseResult {
  activity: ExerciseDto;
  reviewRoute: string;
}

/** Round-trippable JSON shape for the Exercise edit page's Export/Import buttons — mirrors
 *  exactly the fields that page's form exposes (title/description/classification/tags, plus the
 *  live Form.io builder schema as authoringSchemaJson — never a raw formSchemaJson/
 *  scoringRulesJson pair, so a re-import always goes through the same Quiz-tab-aware split the
 *  builder itself uses). activityType/rendererType aren't editable on that page (so importing
 *  there ignores them) but are still exported/required so the same file can also be used to
 *  create a brand-new Exercise via the Lesson detail page's "Import Exercise" (see
 *  ImportExerciseRequestBody below). exerciseId/exportedAtUtc are informational only. */
export interface ExerciseExportJson {
  formatVersion: 1;
  exerciseId: string;
  exportedAtUtc: string;
  title: string;
  description: string;
  activityType: string;
  rendererType: string;
  authoringSchemaJson: string;
  cefrLevel: string;
  skill: string;
  subskill: string;
  contextTags: string[];
  focusTags: string[];
  difficultyBand: number | null;
  estimatedMinutes: number | null;
}

// ── 2026-08-25 — "Import Exercise from JSON" (Linked Exercises level) ──────────────────────────
// Creates a brand-new Exercise from a previously-exported ExerciseExportJson and auto-links it
// into the target Lesson's Module in one call — same end state as "Generate Exercises".

export interface ImportExerciseRequestBody {
  lessonId: string;
  title: string;
  activityType: string;
  rendererType: string;
  authoringSchemaJson: string;
  description?: string | null;
  cefrLevel?: string | null;
  skill?: string | null;
  subskill?: string | null;
  contextTags?: string[] | null;
  focusTags?: string[] | null;
  difficultyBand?: number | null;
  estimatedMinutes?: number | null;
}

export interface ImportExerciseResult {
  exercise: ExerciseDto;
  moduleId: string;
  moduleReviewRoute: string;
}

// ── 2026-08-26 — "Export/Import Exercises" batch (Linked Exercises level) ──────────────────────
// Export returns every non-archived Exercise linked to a Lesson; import takes that same shape
// back and, per item, updates the matching Exercise (by exerciseId) if it still exists, or creates
// a brand-new one (auto-linked into the target Lesson's Module) otherwise. The admin always sees a
// before/after confirmation modal before the import call is made — see admin-lesson-detail's
// buildImportPreview()/onImportExercisesFileSelected().

export interface LessonExercisesExportJson {
  formatVersion: 1;
  lessonId: string;
  exportedAtUtc: string;
  exercises: ExerciseExportJson[];
}

export interface ImportExerciseBatchItem {
  exerciseId?: string | null;
  title: string;
  activityType: string;
  rendererType: string;
  authoringSchemaJson: string;
  description?: string | null;
  cefrLevel?: string | null;
  skill?: string | null;
  subskill?: string | null;
  contextTags?: string[] | null;
  focusTags?: string[] | null;
  difficultyBand?: number | null;
  estimatedMinutes?: number | null;
}

export interface ImportExercisesBatchRequestBody {
  lessonId: string;
  items: ImportExerciseBatchItem[];
}

export interface ImportExerciseBatchItemResult {
  exerciseId: string;
  title: string;
  action: 'Created' | 'Updated';
  exercise: ExerciseDto;
}

export interface ImportExercisesBatchResult {
  moduleId: string;
  moduleReviewRoute: string;
  items: ImportExerciseBatchItemResult[];
}

// ── Phase K5 — admin edit ────────────────────────────────────────────────────

export interface UpdateExerciseRequestBody {
  title: string;
  description?: string | null;
  formSchemaJson?: string | null;
  answerKeyJson?: string | null;
  scoringRulesJson?: string | null;
  feedbackPlanJson?: string | null;
  cefrLevel?: string | null;
  skill?: string | null;
  subskill?: string | null;
  contextTags?: string[] | null;
  focusTags?: string[] | null;
  difficultyBand?: number | null;
  estimatedMinutes?: number | null;
  /** 2026-08-12 — when set (the edit page's live builder schema, with inline "quiz" annotations),
   *  the backend derives formSchemaJson/scoringRulesJson from this via IFormIoQuizSchemaSplitter
   *  instead of using those two fields directly. */
  authoringSchemaJson?: string | null;
}

// ── Phase K5 — "Generate Exercises from Lesson" with an admin-picked count/type per Exercise.
// Module creation is automatic afterward — see AdminModuleService docs. ───────────────────────

export interface ActivityGenerationSpec {
  /** Null/omitted means "auto-pick" — same per-resource-type default the single-item endpoint uses. */
  activityType?: string | null;
  count: number;
}

export interface GenerateActivitiesFromLessonRequestBody {
  lessonId: string;
  specs: ActivityGenerationSpec[];
  titlePrefix?: string | null;
  notes?: string | null;
}

export interface GenerateActivitiesFromLessonResult {
  activities: ExerciseDto[];
  moduleId: string;
  moduleReviewRoute: string;
}

export const ACTIVITY_REVIEW_STATUSES = ['NotRequired', 'PendingReview', 'Approved', 'Rejected'] as const;
export const ACTIVITY_SOURCE_MODES = ['Manual', 'GeneratedFromLesson', 'Imported'] as const;
export const ACTIVITY_RENDERER_TYPES = ['Formio', 'Custom', 'Legacy'] as const;

// ── Phase K7 — admin "preview as a learner" for a standalone Exercise ────────────────
export interface ExercisePreviewComponentResult {
  componentKey: string;
  isCorrect: boolean;
  pointsEarned: number;
  maxPoints: number;
  /** 2026-08-13 — resolved from the component's own CorrectFeedback/IncorrectFeedback/
   *  OptionFeedback (ComponentFeedbackResolver). Null only when correct with no CorrectFeedback set. */
  feedback: string | null;
}
export interface ExercisePreviewSubmitRequestBody {
  answers: Record<string, unknown>;
}
export interface ExercisePreviewSubmitResult {
  scored: boolean;
  unscorableReason: string | null;
  scorePercent: number | null;
  allCorrect: boolean | null;
  components: ExercisePreviewComponentResult[];
  feedbackMessage: string | null;
}

// ── Phase K8 — "Fix with AI" repair ──────────────────────────────────────────
export interface ExerciseRepairResult {
  item: ExerciseDto;
  issuesFixed: DiagnosticIssue[];
  issuesRemaining: DiagnosticIssue[];
  providerName: string | null;
  modelName: string | null;
}

// ── Phase K6 — admin archive/unarchive (soft-delete) ────────────────────────────────
export interface ExerciseArchiveItemResult {
  id: string;
  success: boolean;
  error: string | null;
}
export interface ExerciseArchiveResult {
  requestedCount: number;
  succeededCount: number;
  failedCount: number;
  items: ExerciseArchiveItemResult[];
}
