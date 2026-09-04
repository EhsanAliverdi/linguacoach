import { Component, ElementRef, OnInit, ViewChild, computed, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { DomSanitizer, SafeHtml } from '@angular/platform-browser';
import { forkJoin, of } from 'rxjs';
import { catchError } from 'rxjs/operators';
import { AdminLessonService } from '../../../core/services/admin-lesson.service';
import { LessonPdfExportService } from '../../../core/services/lesson-pdf-export.service';
import { AdminExerciseService } from '../../../core/services/admin-exercise.service';
import { AdminService } from '../../../core/services/admin.service';
import {
  LessonDto, LessonAiReviewResult, LessonAiReviewFinding, LessonAiFixProposal, LessonLinkedExerciseDto,
  LessonPronunciationVideoDto, LessonExportJson, ImportLessonRequestBody,
} from '../../../core/models/admin-lesson.models';
import { ExerciseDto, ExerciseExportJson, LessonExercisesExportJson, ImportExerciseBatchItem } from '../../../core/models/admin-exercise.models';
import { ExerciseTypeDefinition } from '../../../core/models/admin.models';
import { DiagnosticIssue } from '../../../core/models/admin-repair.models';
import { readFileAsText, downloadJsonFile, slugifyForFilename } from '../../../shared/utils/file-download.util';
import { SpLessonStudentPreviewComponent } from './lesson-student-preview/sp-lesson-student-preview.component';
import { SpAdminDropdownComponent } from '../../../design-system/admin/components/dropdown/sp-admin-dropdown.component';
import { SpAdminSkillGraphNodeDetailsModalComponent } from '../admin-skill-graph/node-details-modal/sp-admin-skill-graph-node-details-modal.component';
import { FormioRendererComponent } from '../../../shared/formio/formio-renderer.component';
import {
  SpAdminAlertComponent,
  SpAdminBadgeComponent,
  SpAdminButtonComponent,
  SpAdminCardComponent,
  SpAdminDistributionBreakdownComponent,
  SpAdminDistributionItem,
  SpAdminDistributionTone,
  SpAdminErrorStateComponent,
  SpAdminFormFieldComponent,
  SpAdminHelpIconComponent,
  SpAdminKpiCardComponent,
  SpAdminLoadingStateComponent,
  SpAdminModalComponent,
  SpAdminNumberInputComponent,
  SpAdminPageBodyComponent,
  SpAdminPageHeaderComponent,
  SpAdminRowAction,
  SpAdminSectionHeaderComponent,
  SpAdminTableActionsComponent,
  SpAdminTableColumn,
  SpAdminTableComponent,
  SpAdminTableFilter,
  SpAdminTaxonomyBadgeComponent,
  SpAdminTextareaComponent,
  SpAdminToggleComponent,
} from '../../../design-system/admin';

function parseJsonArray(json: string | null | undefined): string[] {
  if (!json) return [];
  try {
    const parsed = JSON.parse(json);
    return Array.isArray(parsed) ? parsed.filter(v => typeof v === 'string') : [];
  } catch {
    return [];
  }
}

/** Normalizes one AI Review finding parsed from `Lesson.aiReviewFindingsJson` to the canonical
 *  camelCase shape the template binds to. Defensive against a real bug (fixed 2026-08-10):
 *  findings saved before that fix were serialized PascalCase server-side (matching the C# record's
 *  property names, since that write path didn't go through ASP.NET Core's camelCase output
 *  formatter the way a fresh review's HTTP response does) — re-opening one of those "Last review"
 *  entries rendered every finding blank. Accepts either casing so already-stored reviews display
 *  correctly without needing to be re-run. */
function normalizeAiReviewFinding(raw: Record<string, unknown>): LessonAiReviewFinding {
  const get = (camel: string, pascal: string) => (raw[camel] ?? raw[pascal]) as string | undefined;
  return {
    category: (get('category', 'Category') ?? 'Content') as LessonAiReviewFinding['category'],
    severity: (get('severity', 'Severity') ?? 'Suggestion') as LessonAiReviewFinding['severity'],
    summary: get('summary', 'Summary') ?? '',
    detail: get('detail', 'Detail') ?? null,
  };
}

interface ExerciseTypeCount {
  activityType: string;
  displayName: string;
  count: number;
}

/** 2026-08-26 — one changed field in an "Import Exercises" preview row (see
 *  AdminLessonDetailComponent.buildImportPreviewItem). Only fields that actually differ are
 *  included — the modal shows nothing for a field the import leaves untouched. */
interface ImportPreviewField {
  label: string;
  before: string;
  after: string;
}

/** 2026-08-27 — one row of the "Import Exercises" confirmation modal. Each row is individually
 *  accepted/rejected via `selected` — only checked rows are sent to importExercisesBatch() on
 *  confirm (see confirmImportBatch()). */
interface ImportPreviewItem {
  key: string;
  action: 'create' | 'update';
  title: string;
  /** Whether this row is included when "Confirm Import" is clicked — defaults true, toggled per
   *  row (or via "Select all"/"Select none") before confirming. */
  selected: boolean;
  /** The exerciseId as given in the uploaded file, if any (informational only). */
  requestedExerciseId: string | null;
  /** The existing Exercise's id this will update, when action === 'update'. */
  matchedExerciseId: string | null;
  /** True when the file named an exerciseId that no longer resolves to a real Exercise — this
   *  item falls back to "create" and the modal calls that out explicitly. */
  requestedButMissing: boolean;
  fields: ImportPreviewField[];
  schemaChanged: boolean;
  /** The existing Exercise's own current Form.io schema (authoringSchemaJson, falling back to
   *  formSchemaJson), parsed — for rendering the actual "before" Exercise, not just its field
   *  values. Null for a "create" row (nothing exists yet). */
  beforeSchema: unknown | null;
  /** The uploaded file's Form.io schema, parsed — for rendering the actual "after" Exercise. */
  afterSchema: unknown | null;
  /** The exact payload sent to importExercisesBatch() on confirm — exerciseId is null unless a
   *  live match was found, so a stale/missing id never gets sent through as an update target. */
  item: ImportExerciseBatchItem;
}

/**
 * Phase K3 — Lesson detail as its own routed page (/admin/lesson-library/:id), replacing the old
 * in-place slide-in drawer.
 *
 * Phase K5 — product decision: "Generate Exercise" is now "Generate Exercises" — the admin picks
 * how many of each Exercise type to create in one go (e.g. 5 gap_fill + 5 multiple_choice_single
 * = 10 Exercises), pre-filled from each type's own DefaultItemsPerPractice in the Exercise Types
 * catalog. "Generate Module" is gone entirely — a Module is now created (or extended)
 * automatically every time Exercises are generated from this Lesson, see
 * AdminExerciseService.generateActivitiesFromLesson. Also adds admin Edit — AI-generated Lesson
 * content is not immutable.
 */
@Component({
  selector: 'app-admin-lesson-detail',
  standalone: true,
  imports: [
    CommonModule,
    FormsModule,
    RouterLink,
    SpAdminAlertComponent,
    SpAdminBadgeComponent,
    SpAdminButtonComponent,
    SpAdminCardComponent,
    SpAdminDistributionBreakdownComponent,
    SpAdminErrorStateComponent,
    SpAdminFormFieldComponent,
    SpAdminHelpIconComponent,
    SpAdminKpiCardComponent,
    SpAdminLoadingStateComponent,
    SpAdminModalComponent,
    SpAdminNumberInputComponent,
    SpAdminPageBodyComponent,
    SpAdminPageHeaderComponent,
    SpAdminSectionHeaderComponent,
    SpAdminTableActionsComponent,
    SpAdminTableComponent,
    SpAdminTaxonomyBadgeComponent,
    SpAdminTextareaComponent,
    SpAdminToggleComponent,
    SpLessonStudentPreviewComponent,
    SpAdminSkillGraphNodeDetailsModalComponent,
    FormioRendererComponent,
    SpAdminDropdownComponent,
  ],
  templateUrl: './admin-lesson-detail.component.html',
})
export class AdminLessonDetailComponent implements OnInit {
  itemId = '';
  item = signal<LessonDto | null>(null);
  loading = signal(true);
  error = signal('');
  actionError = signal('');
  actionSuccess = signal('');
  rejectReasonDraft = '';
  approving = signal(false);
  rejecting = signal(false);
  rejectModalOpen = signal(false);
  archiving = signal(false);
  exportingPdf = signal(false);

  // ── AI Review (2026-08-10) — on-demand audit of content/media/structure/style/pedagogy ──────
  aiReviewOpen = signal(false);
  aiReviewing = signal(false);
  aiReviewError = signal('');
  aiReviewResult = signal<LessonAiReviewResult | null>(null);

  // "Fix with AI" — proposes a targeted fix for one finding (preview-only), lets the admin review
  // it, and applies it via the existing Lesson update path on approval.
  aiFixTargetFinding = signal<LessonAiReviewFinding | null>(null);
  aiFixProposal = signal<LessonAiFixProposal | null>(null);
  proposingFix = signal(false);
  applyingFix = signal(false);
  aiFixError = signal('');

  moduleReviewRoute = signal<string | null>(null);

  // ── "View as Student" — renders this Lesson with the exact markup a student sees ───────────
  studentPreviewOpen = signal(false);
  openStudentPreview(): void { this.studentPreviewOpen.set(true); }
  closeStudentPreview(): void { this.studentPreviewOpen.set(false); }

  // ── Skill Graph node — "what is this Lesson linked to": what it unlocks and what it needs as a
  // prerequisite. Opens as a modal (not the Skill Graph page's own slide-over) and drops the
  // Lesson section — every caller here IS already on this Lesson's own page. ────────────────────
  skillGraphNodeDetailsOpen = signal(false);
  openSkillGraphNodeDetails(): void {
    if (!this.item()?.skillGraphNodeId) return;
    this.skillGraphNodeDetailsOpen.set(true);
  }
  closeSkillGraphNodeDetails(): void { this.skillGraphNodeDetailsOpen.set(false); }
  viewSkillGraphNode(id: string): void {
    this.skillGraphNodeDetailsOpen.set(false);
    this.router.navigateByUrl(`/admin/skill-graph/nodes/${id}`);
  }
  editSkillGraphNode(id: string): void {
    this.skillGraphNodeDetailsOpen.set(false);
    this.router.navigateByUrl(`/admin/skill-graph/nodes/${id}/edit`);
  }

  // ── Phase K8 — "Fix with AI" repair ──────────────────────────────────────
  issues = signal<DiagnosticIssue[]>([]);
  repairing = signal(false);
  repairSuccess = signal('');
  repairError = signal('');

  constructor(
    private lessonSvc: AdminLessonService,
    private exerciseSvc: AdminExerciseService,
    private adminSvc: AdminService,
    private route: ActivatedRoute,
    private router: Router,
    private sanitizer: DomSanitizer,
    private pdfExportSvc: LessonPdfExportService,
  ) {}

  ngOnInit(): void {
    this.itemId = this.route.snapshot.paramMap.get('id') ?? '';
    if (!this.itemId) return;
    this.load();
  }

  // Client-side export (pdf-lib) — no backend endpoint, since the browser already has everything
  // needed: the Lesson's own fields plus its embedded images/audio (fetched from their existing
  // /api/lesson-media URLs). See LessonPdfExportService for the audio-embedding approach (a real
  // PDF file attachment, since no viewer plays audio inline on a page).
  async exportPdf(lesson: LessonDto): Promise<void> {
    this.exportingPdf.set(true);
    this.actionError.set('');
    try {
      await this.pdfExportSvc.exportLesson(lesson, this.linkedExercises());
    } catch (err) {
      this.actionError.set('Failed to export this Lesson as a PDF. ' + (err instanceof Error ? err.message : ''));
    } finally {
      this.exportingPdf.set(false);
    }
  }

  // ── 2026-09-03 — "Export Lesson as JSON" (gear menu): every editable field of this Lesson, in
  // the same round-trippable shape (LessonExportJson) as the Lesson edit page's own client-only
  // Export/Import — a file downloaded from either page can be imported by either page. ──────────
  exportingLessonJson = signal(false);

  exportLessonJson(): void {
    const item = this.item();
    if (!item) return;
    this.exportingLessonJson.set(true);
    this.actionError.set('');
    this.lessonSvc.exportLesson(item.id).subscribe({
      next: result => {
        this.exportingLessonJson.set(false);
        const payload: LessonExportJson = {
          formatVersion: 1,
          lessonId: result.lessonId,
          exportedAtUtc: result.exportedAtUtc,
          title: result.title,
          body: result.body,
          examples: result.examples,
          commonMistakes: result.commonMistakes,
          remember: result.remember,
          usageNotes: result.usageNotes ?? '',
          cefrLevel: result.cefrLevel ?? '',
          skill: result.skill ?? '',
          subskill: result.subskill ?? '',
          contextTags: result.contextTags,
          focusTags: result.focusTags,
          difficultyBand: result.difficultyBand,
          estimatedMinutes: result.estimatedMinutes,
        };
        downloadJsonFile(`lesson-${slugifyForFilename(item.title || 'lesson')}.json`, payload);
      },
      error: err => {
        this.exportingLessonJson.set(false);
        this.actionError.set(err.error?.error ?? 'Could not export this Lesson as JSON.');
      },
    });
  }

  // ── 2026-09-03 — "Export All" (gear menu): this Lesson plus every non-archived Exercise linked
  // to it, in one combined JSON file. Round-trips back through "Import All" below. ────────────────
  exportingAll = signal(false);

  exportAll(): void {
    const item = this.item();
    if (!item) return;
    this.exportingAll.set(true);
    this.actionError.set('');
    this.lessonSvc.exportLessonAll(item.id).subscribe({
      next: result => {
        this.exportingAll.set(false);
        const nowIso = new Date().toISOString();
        const lessonPayload: LessonExportJson = {
          formatVersion: 1,
          lessonId: result.lesson.lessonId,
          exportedAtUtc: result.lesson.exportedAtUtc,
          title: result.lesson.title,
          body: result.lesson.body,
          examples: result.lesson.examples,
          commonMistakes: result.lesson.commonMistakes,
          remember: result.lesson.remember,
          usageNotes: result.lesson.usageNotes ?? '',
          cefrLevel: result.lesson.cefrLevel ?? '',
          skill: result.lesson.skill ?? '',
          subskill: result.lesson.subskill ?? '',
          contextTags: result.lesson.contextTags,
          focusTags: result.lesson.focusTags,
          difficultyBand: result.lesson.difficultyBand,
          estimatedMinutes: result.lesson.estimatedMinutes,
        };
        const payload = {
          formatVersion: 1 as const,
          lesson: lessonPayload,
          exercises: result.exercises.map(e => ({
            formatVersion: 1 as const,
            exerciseId: e.exerciseId,
            exportedAtUtc: nowIso,
            title: e.title,
            description: e.description ?? '',
            activityType: e.activityType,
            rendererType: e.rendererType,
            authoringSchemaJson: e.authoringSchemaJson,
            cefrLevel: e.cefrLevel ?? '',
            skill: e.skill ?? '',
            subskill: e.subskill ?? '',
            contextTags: e.contextTags ?? [],
            focusTags: e.focusTags ?? [],
            difficultyBand: e.difficultyBand ?? null,
            estimatedMinutes: e.estimatedMinutes ?? null,
          })),
        };
        downloadJsonFile(`lesson-${slugifyForFilename(item.title || 'lesson')}-all.json`, payload);
      },
      error: err => {
        this.exportingAll.set(false);
        this.actionError.set(err.error?.error ?? 'Could not export this Lesson and its Exercises.');
      },
    });
  }

  // Runs a fresh review. Shows the freshly-returned result immediately (no need to re-fetch the
  // Lesson), but also reloads the Lesson so its saved aiReview* fields (used by
  // openLastAiReview() below) reflect this run without a page refresh.
  runAiReview(lessonId: string): void {
    this.aiReviewing.set(true);
    this.aiReviewError.set('');
    this.lessonSvc.aiReview(lessonId).subscribe({
      next: result => {
        this.aiReviewResult.set(result);
        this.aiReviewOpen.set(true);
        this.aiReviewing.set(false);
        this.load();
      },
      error: err => {
        this.aiReviewing.set(false);
        this.aiReviewError.set(err?.error?.error ?? 'The AI review failed.');
      },
    });
  }

  // Shows the Lesson's already-saved latest review (no new AI call) — the same shape as a fresh
  // run, reconstructed from the Lesson's own aiReview* fields.
  openLastAiReview(lesson: LessonDto): void {
    if (!lesson.aiReviewVerdict || !lesson.aiReviewFindingsJson) return;
    let findings: LessonAiReviewResult['findings'] = [];
    try {
      findings = JSON.parse(lesson.aiReviewFindingsJson).map(normalizeAiReviewFinding);
    } catch {
      findings = [];
    }
    this.aiReviewResult.set({
      lessonId: lesson.id,
      verdict: lesson.aiReviewVerdict as LessonAiReviewResult['verdict'],
      findings,
      provider: lesson.aiReviewProvider ?? 'unknown',
      model: lesson.aiReviewModel,
      reviewedAtUtc: lesson.aiReviewedAtUtc ?? '',
    });
    this.aiReviewOpen.set(true);
  }

  closeAiReview(): void {
    this.aiReviewOpen.set(false);
    this.discardFix();
  }

  proposeFix(finding: LessonAiReviewFinding): void {
    const lessonId = this.item()?.id;
    if (!lessonId) return;
    this.proposingFix.set(true);
    this.aiFixError.set('');
    this.aiFixTargetFinding.set(finding);
    this.lessonSvc.proposeAiFix(lessonId, finding).subscribe({
      next: proposal => {
        this.aiFixProposal.set(proposal);
        this.proposingFix.set(false);
      },
      error: err => {
        this.proposingFix.set(false);
        this.aiFixTargetFinding.set(null);
        this.aiFixError.set(err?.error?.error ?? 'Could not propose a fix for this finding.');
      },
    });
  }

  discardFix(): void {
    this.aiFixTargetFinding.set(null);
    this.aiFixProposal.set(null);
    this.aiFixError.set('');
  }

  // Applies the proposal via the normal Lesson update path — every field the fix didn't touch
  // (CEFR/skill/tags/etc.) is carried over unchanged from the current Lesson.
  applyFix(): void {
    const current = this.item();
    const proposal = this.aiFixProposal();
    if (!current || !proposal) return;

    this.applyingFix.set(true);
    this.aiFixError.set('');
    this.lessonSvc.update(current.id, {
      title: proposal.title,
      body: proposal.body,
      examples: proposal.examples,
      commonMistakes: proposal.commonMistakes,
      remember: proposal.remember,
      usageNotes: proposal.usageNotes,
      cefrLevel: current.cefrLevel,
      skill: current.skill,
      subskill: current.subskill,
      contextTags: this.contextTagsFor(current),
      focusTags: this.focusTagsFor(current),
      difficultyBand: current.difficultyBand,
      estimatedMinutes: current.estimatedMinutes,
    }).subscribe({
      next: () => {
        this.applyingFix.set(false);
        this.discardFix();
        this.closeAiReview();
        this.actionSuccess.set('Fix applied. Consider re-running the AI review to confirm it resolved the issue.');
        this.load();
      },
      error: err => {
        this.applyingFix.set(false);
        this.aiFixError.set(err?.error?.error ?? 'Failed to apply this fix.');
      },
    });
  }

  aiReviewVerdictTone(verdict: string): 'success' | 'warning' | 'danger' {
    return verdict === 'Pass' ? 'success' : verdict === 'Fail' ? 'danger' : 'warning';
  }

  aiReviewSeverityTone(severity: string): 'danger' | 'warning' | 'neutral' {
    return severity === 'Critical' ? 'danger' : severity === 'Warning' ? 'warning' : 'neutral';
  }

  load(): void {
    this.loading.set(true);
    this.error.set('');
    this.lessonSvc.get(this.itemId).subscribe({
      next: item => {
        this.item.set(item);
        this.loading.set(false);
        this.rejectReasonDraft = '';
        if (item.skill === 'pronunciation') this.loadPronunciationSounds();
      },
      error: err => { this.loading.set(false); this.error.set(err.error?.error ?? 'Could not load this Lesson.'); },
    });
    this.lessonSvc.diagnose(this.itemId).subscribe({
      next: issues => this.issues.set(issues),
      error: () => this.issues.set([]),
    });
    this.lessonSvc.getLinkedExercises(this.itemId).subscribe({
      next: exercises => this.linkedExercises.set(exercises),
      error: () => this.linkedExercises.set([]),
    });
  }

  // ── Pronunciation sounds/videos — read-only display (2026-08-19: this whole section was
  // previously edit-page-only, so a pronunciation Lesson's sound list/videos were invisible here
  // entirely). Editing (extract/add/remove/replace/delete video) stays on the Edit page via
  // "Edit sounds/videos" — this page mirrors the rest of its own read-then-Edit-button pattern. */
  pronunciationVideoRows = signal<LessonPronunciationVideoDto[]>([]);
  pronunciationSoundsLoading = signal(false);

  loadPronunciationSounds(): void {
    this.pronunciationSoundsLoading.set(true);
    this.lessonSvc.getTargetSounds(this.itemId).subscribe({
      next: rows => { this.pronunciationVideoRows.set(rows); this.pronunciationSoundsLoading.set(false); },
      error: () => this.pronunciationSoundsLoading.set(false),
    });
  }

  // Exercises generated from (mandatorily linked via Exercise.LessonId) this Lesson.
  linkedExercises = signal<LessonLinkedExerciseDto[]>([]);

  // ── Linked Exercises table (2026-08-12) — same sp-admin-table shape (search/filter/row-actions)
  // every other admin list uses, instead of a hand-rolled <ul>. All-client-side: the full list is
  // already loaded via getLinkedExercises() above, so there's no separate paginated endpoint to
  // call — search/filter just narrow the in-memory array. ──────────────────────────────────────
  readonly exerciseColumns: SpAdminTableColumn[] = [
    { key: 'title', label: 'Title', titleColumn: true },
    { key: 'activityType', label: 'Type' },
    { key: 'reviewStatus', label: 'Status' },
    { key: 'manuallyReviewed', label: 'Manually reviewed' },
    { key: 'actions', label: 'Actions', align: 'right' },
  ];

  exerciseSearchQuery = signal('');
  exerciseTypeFilter = signal('all');
  exerciseStatusFilter = signal('all');

  onExerciseSearchChange(value: string): void {
    this.exerciseSearchQuery.set(value);
  }

  exerciseTypeOptions = computed(() => {
    const types = Array.from(new Set(this.linkedExercises().map(e => e.activityType))).sort();
    return [{ value: 'all', label: 'All types' }, ...types.map(t => ({ value: t, label: t }))];
  });

  exerciseStatusOptions = computed(() => {
    const statuses = Array.from(new Set(this.linkedExercises().map(e => e.reviewStatus))).sort();
    return [{ value: 'all', label: 'All statuses' }, ...statuses.map(s => ({ value: s, label: s }))];
  });

  exercisesFilters = computed<SpAdminTableFilter[]>(() => [
    { key: 'activityType', label: 'Type', options: this.exerciseTypeOptions(), value: this.exerciseTypeFilter() },
    { key: 'reviewStatus', label: 'Status', options: this.exerciseStatusOptions(), value: this.exerciseStatusFilter() },
  ]);

  onExercisesFilterChange(event: { key: string; value: string }): void {
    if (event.key === 'activityType') this.exerciseTypeFilter.set(event.value);
    else if (event.key === 'reviewStatus') this.exerciseStatusFilter.set(event.value);
  }

  filteredLinkedExercises = computed(() => {
    const query = this.exerciseSearchQuery().trim().toLowerCase();
    const type = this.exerciseTypeFilter();
    const status = this.exerciseStatusFilter();
    return this.linkedExercises().filter(e =>
      (type === 'all' || e.activityType === type) &&
      (status === 'all' || e.reviewStatus === status) &&
      (!query || e.title.toLowerCase().includes(query)));
  });

  // ── 2026-09-04 — KPI strip at the top of the page: quick "what's the state of this Lesson's
  // Exercises" summary, same sp-admin-kpi-row/sp-admin-kpi-card pattern as admin-exercise-types.
  // All-client-side over the already-loaded linkedExercises() — no extra endpoint. ────────────────
  lessonKpis = computed(() => {
    const all = this.linkedExercises();
    return {
      total: all.length,
      manuallyReviewed: all.filter(e => e.manuallyReviewed).length,
      approved: all.filter(e => e.reviewStatus === 'Approved').length,
      pendingReview: all.filter(e => e.reviewStatus === 'PendingReview').length,
      types: new Set(all.map(e => e.activityType)).size,
    };
  });

  // "How many of each type" — feeds sp-admin-distribution-breakdown, same component
  // admin-exercise-types uses for its skill breakdown.
  private static readonly BREAKDOWN_TONES: SpAdminDistributionTone[] =
    ['indigo', 'teal', 'violet', 'amber', 'green', 'orange', 'slate', 'red'];

  exerciseTypeBreakdownItems = computed<SpAdminDistributionItem[]>(() => {
    const all = this.linkedExercises();
    const counts = new Map<string, number>();
    for (const e of all) counts.set(e.activityType, (counts.get(e.activityType) ?? 0) + 1);
    return Array.from(counts.entries())
      .sort((a, b) => b[1] - a[1])
      .map(([activityType, count], i) => ({
        key: activityType,
        label: activityType,
        value: count,
        tone: AdminLessonDetailComponent.BREAKDOWN_TONES[i % AdminLessonDetailComponent.BREAKDOWN_TONES.length],
      }));
  });

  exerciseRowActions(_ex: LessonLinkedExerciseDto): SpAdminRowAction[] {
    return [
      { id: 'view', label: 'View', icon: 'view' },
      { id: 'viewAsStudent', label: 'View as Student', icon: 'eye' },
    ];
  }

  onExerciseRowAction(actionId: string, ex: LessonLinkedExerciseDto): void {
    switch (actionId) {
      case 'view': this.router.navigate(['/admin/exercises', ex.id]); break;
      case 'viewAsStudent': this.openExerciseStudentPreview(ex); break;
    }
  }

  onExerciseRowClick(row: unknown): void {
    this.router.navigate(['/admin/exercises', (row as LessonLinkedExerciseDto).id]);
  }

  // "View as Student" — same idea as the Lesson's own preview modal, but for one linked Exercise:
  // renders its student-safe FormSchemaJson read-only via the shared Form.io renderer, exactly
  // like admin-exercise-detail's own inline preview (no answer key/scoring data ever touches this).
  exerciseStudentPreviewOpen = signal(false);
  exerciseStudentPreviewTitle = signal('');
  exerciseStudentPreviewSchema = signal<unknown>(null);
  exerciseStudentPreviewError = signal('');

  openExerciseStudentPreview(ex: LessonLinkedExerciseDto): void {
    this.exerciseStudentPreviewTitle.set(ex.title);
    this.exerciseStudentPreviewError.set('');
    this.exerciseStudentPreviewSchema.set(null);
    if (ex.formSchemaJson) {
      try {
        this.exerciseStudentPreviewSchema.set(JSON.parse(ex.formSchemaJson));
      } catch {
        this.exerciseStudentPreviewError.set('This Exercise\'s form could not be parsed for preview.');
      }
    } else {
      this.exerciseStudentPreviewError.set('This Exercise has no form to preview yet.');
    }
    this.exerciseStudentPreviewOpen.set(true);
  }

  closeExerciseStudentPreview(): void {
    this.exerciseStudentPreviewOpen.set(false);
  }

  get autoFixableIssues(): DiagnosticIssue[] {
    return this.issues().filter(i => i.autoFixable);
  }

  fixWithAi(): void {
    this.repairing.set(true);
    this.repairError.set('');
    this.repairSuccess.set('');
    this.lessonSvc.repair(this.itemId).subscribe({
      next: result => {
        this.repairing.set(false);
        this.repairSuccess.set(`Fixed ${result.issuesFixed.length} issue(s)` + (result.providerName ? ` using ${result.providerName}/${result.modelName}.` : '.'));
        this.load();
      },
      error: err => { this.repairing.set(false); this.repairError.set(err.error?.error ?? 'Could not repair this Lesson.'); },
    });
  }

  backToList(): void {
    this.router.navigateByUrl('/admin/lesson-library');
  }

  examplesFor(item: LessonDto): string[] { return parseJsonArray(item.examplesJson); }
  commonMistakesFor(item: LessonDto): string[] { return parseJsonArray(item.commonMistakesJson); }
  rememberFor(item: LessonDto): string[] { return parseJsonArray(item.rememberJson); }
  contextTagsFor(item: LessonDto): string[] { return parseJsonArray(item.contextTagsJson); }
  focusTagsFor(item: LessonDto): string[] { return parseJsonArray(item.focusTagsJson); }

  /** Body/UsageNotes/Examples/CommonMistakes are rich-text HTML, sanitized server-side on every
   *  save (see LessonHtmlSanitizer) — safe to render as trusted HTML here. */
  private trustHtml(html: string | null | undefined): SafeHtml {
    return this.sanitizer.bypassSecurityTrustHtml(html ?? '');
  }

  // 2026-08-06 — same fix as SpLessonStudentPreviewComponent: binding [innerHTML]="trustHtml(...)"
  // directly in the template re-ran on every change-detection pass (not just when `item` actually
  // changed), and bypassSecurityTrustHtml() returns a new SafeHtml object each call, so Angular
  // treated the binding as "changed" and reset the DOM subtree — silently closing any <details>
  // disclosure (e.g. an audio embed's "Show transcript") a moment after it was opened. computed()
  // only re-runs when the `item` signal itself changes.
  bodyHtml = computed<SafeHtml>(() => this.trustHtml(this.item()?.body ?? ''));
  usageNotesHtml = computed<SafeHtml | null>(() => {
    const notes = this.item()?.usageNotes;
    return notes ? this.trustHtml(notes) : null;
  });
  exampleHtmls = computed<SafeHtml[]>(() => {
    const item = this.item();
    return item ? this.examplesFor(item).map(e => this.trustHtml(e)) : [];
  });
  commonMistakeHtmls = computed<SafeHtml[]>(() => {
    const item = this.item();
    return item ? this.commonMistakesFor(item).map(m => this.trustHtml(m)) : [];
  });
  rememberHtmls = computed<SafeHtml[]>(() => {
    const item = this.item();
    return item ? this.rememberFor(item).map(r => this.trustHtml(r)) : [];
  });

  statusTone(status: string): 'success' | 'neutral' | 'danger' | 'warning' {
    if (status === 'Approved') return 'success';
    if (status === 'Rejected') return 'danger';
    if (status === 'PendingReview') return 'warning';
    return 'neutral';
  }

  manuallyReviewedSaving = signal(false);

  setManuallyReviewed(value: boolean): void {
    const item = this.item();
    if (!item) return;
    this.manuallyReviewedSaving.set(true);
    this.actionError.set('');
    this.lessonSvc.setManuallyReviewed(item.id, value).subscribe({
      next: updated => {
        this.manuallyReviewedSaving.set(false);
        this.item.set(updated);
      },
      error: err => {
        this.manuallyReviewedSaving.set(false);
        this.actionError.set(err.error?.error ?? 'Could not update the manually-reviewed flag.');
      },
    });
  }

  approveSelected(): void {
    const item = this.item();
    if (!item) return;
    this.approving.set(true);
    this.actionError.set('');
    this.lessonSvc.approve(item.id).subscribe({
      next: updated => {
        this.approving.set(false);
        this.item.set(updated);
        this.actionSuccess.set('Lesson approved.');
      },
      error: err => { this.approving.set(false); this.actionError.set(err.error?.error ?? 'Could not approve.'); },
    });
  }

  openRejectModal(): void {
    this.rejectReasonDraft = '';
    this.actionError.set('');
    this.rejectModalOpen.set(true);
  }

  closeRejectModal(): void {
    this.rejectModalOpen.set(false);
  }

  rejectSelected(): void {
    const item = this.item();
    if (!item) return;
    if (!this.rejectReasonDraft.trim()) {
      this.actionError.set('A rejection reason is required.');
      return;
    }
    this.rejecting.set(true);
    this.actionError.set('');
    this.lessonSvc.reject(item.id, this.rejectReasonDraft.trim()).subscribe({
      next: updated => {
        this.rejecting.set(false);
        this.item.set(updated);
        this.actionSuccess.set('Lesson rejected.');
        this.rejectModalOpen.set(false);
      },
      error: err => { this.rejecting.set(false); this.actionError.set(err.error?.error ?? 'Could not reject.'); },
    });
  }

  goToExercises(): void { this.router.navigateByUrl('/admin/exercises'); }
  goToModule(): void {
    const route = this.moduleReviewRoute();
    if (route) this.router.navigateByUrl(route);
  }

  // ── Phase K5 — Generate Exercises (count + type per type, Module auto-created/extended) ───────

  generateModalOpen = signal(false);
  generateSubmitting = signal(false);
  generateError = signal('');
  typeCountsLoading = signal(false);
  typeCounts = signal<ExerciseTypeCount[]>([]);

  /** Phase K15 — the picker is now fully catalog-driven: an Exercise Type shows up here only if
   *  it is Enabled in /admin/exercise-types AND its primarySkill/secondarySkills match this
   *  Lesson's skill. No more hardcoded type lists in the frontend — flip a type on in the
   *  catalog (once its composer ships, see the K15-K19 build-out plan) and it appears here with
   *  zero further frontend changes. Unknown/blank Lesson skill falls back to showing every
   *  enabled+ready type, since the backend remains the real gate either way.
   *
   *  Phase K19 — lesson_reflection is a deliberate exception: it's sourced from the Lesson's own
   *  body, not skill-specific, so it's always offered regardless of skill match (see
   *  ActivityGenerationService.ActivityTypeLessonReflection's doc comment). */
  openGenerate(): void {
    this.generateError.set('');
    this.generateModalOpen.set(true);
    this.typeCountsLoading.set(true);
    const skill = (this.item()?.skill ?? '').trim().toLowerCase();
    this.adminSvc.listExerciseTypes().subscribe({
      next: (types: ExerciseTypeDefinition[]) => {
        this.typeCountsLoading.set(false);
        const eligible = types.filter(t => t.isAvailableForGeneration);
        const matching = skill
          ? eligible.filter(t => t.key === 'lesson_reflection'
              || t.primarySkill?.toLowerCase() === skill
              || (t.secondarySkills ?? []).some(s => s.toLowerCase() === skill))
          : eligible;
        this.typeCounts.set(matching.map(t => ({
          activityType: t.key,
          displayName: t.displayName,
          count: t.defaultItemsPerPractice,
        })));
      },
      error: () => {
        this.typeCountsLoading.set(false);
        this.generateError.set('Could not load Exercise Types.');
      },
    });
  }

  closeGenerate(): void {
    this.generateModalOpen.set(false);
  }

  setTypeCount(activityType: string, count: number): void {
    this.typeCounts.update(list => list.map(t => t.activityType === activityType ? { ...t, count } : t));
  }

  get totalRequested(): number {
    return this.typeCounts().reduce((sum, t) => sum + (t.count > 0 ? t.count : 0), 0);
  }

  submitGenerate(): void {
    const item = this.item();
    if (!item) return;
    const specs = this.typeCounts()
      .filter(t => t.count > 0)
      .map(t => ({ activityType: t.activityType, count: t.count }));
    if (specs.length === 0) {
      this.generateError.set('Pick a count greater than 0 for at least one Exercise type.');
      return;
    }
    this.generateSubmitting.set(true);
    this.generateError.set('');
    this.exerciseSvc.generateActivitiesFromLesson({ lessonId: item.id, specs }).subscribe({
      next: result => {
        this.generateSubmitting.set(false);
        this.generateModalOpen.set(false);
        this.moduleReviewRoute.set(result.moduleReviewRoute);
        this.actionSuccess.set(
          `${result.activities.length} Exercise(s) generated — pending review. A Module linking this Lesson to its Exercises was created/updated automatically.`);
      },
      error: err => {
        this.generateSubmitting.set(false);
        this.generateError.set(err.error?.error ?? 'Could not generate Exercises.');
      },
    });
  }

  // ── 2026-08-26 — "Export Exercises" (Linked Exercises level): downloads every non-archived
  // Exercise linked to this Lesson as one batch JSON file, in the same round-trippable shape as
  // the single-Exercise export (see admin-exercise-edit's own Export/Import). Round-trips back
  // through "Import Exercises" below. ─────────────────────────────────────────────────────────
  exportingExercises = signal(false);

  exportExercises(): void {
    const item = this.item();
    if (!item) return;
    this.exportingExercises.set(true);
    this.actionError.set('');
    this.exerciseSvc.exportLessonExercises(item.id).subscribe({
      next: result => {
        this.exportingExercises.set(false);
        const nowIso = new Date().toISOString();
        const payload: LessonExercisesExportJson = {
          formatVersion: 1,
          lessonId: result.lessonId,
          exportedAtUtc: nowIso,
          exercises: result.exercises.map(e => ({
            formatVersion: 1,
            exerciseId: e.exerciseId,
            exportedAtUtc: nowIso,
            title: e.title,
            description: e.description ?? '',
            activityType: e.activityType,
            rendererType: e.rendererType,
            authoringSchemaJson: e.authoringSchemaJson,
            cefrLevel: e.cefrLevel ?? '',
            skill: e.skill ?? '',
            subskill: e.subskill ?? '',
            contextTags: e.contextTags ?? [],
            focusTags: e.focusTags ?? [],
            difficultyBand: e.difficultyBand ?? null,
            estimatedMinutes: e.estimatedMinutes ?? null,
          })),
        };
        const slug = slugifyForFilename(item.title || 'lesson');
        downloadJsonFile(`lesson-${slug}-exercises.json`, payload);
      },
      error: err => {
        this.exportingExercises.set(false);
        this.actionError.set(err.error?.error ?? 'Could not export this Lesson\'s Exercises.');
      },
    });
  }

  // ── 2026-08-26 — "Import Exercises" (Linked Exercises level, batch-capable): accepts either a
  // single-Exercise export (admin-exercise-edit's own "Export JSON") or the batch shape from
  // exportExercises() above. Never writes anything on file-select — first fetches each item's
  // "before" state (when its exerciseId still resolves to a real Exercise) and shows a before/
  // after confirmation modal; the actual create/update call only fires once the admin clicks
  // "Confirm Import" in that modal. ───────────────────────────────────────────────────────────
  @ViewChild('importExerciseFileInput') private importExerciseFileInput?: ElementRef<HTMLInputElement>;
  importExerciseError = signal('');
  importPreviewOpen = signal(false);
  importPreviewLoading = signal(false);
  importPreviewItems = signal<ImportPreviewItem[]>([]);
  importBatchSubmitting = signal(false);

  triggerImportExercise(): void {
    this.importExerciseError.set('');
    this.importExerciseFileInput?.nativeElement.click();
  }

  async onImportExerciseFileSelected(event: Event): Promise<void> {
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0] ?? null;
    input.value = '';
    if (!file) return;

    const lesson = this.item();
    if (!lesson) return;

    this.importExerciseError.set('');
    let text: string;
    try {
      text = await readFileAsText(file);
    } catch {
      this.importExerciseError.set('Could not read this file.');
      return;
    }

    let raw: unknown;
    try {
      raw = JSON.parse(text);
    } catch {
      this.importExerciseError.set('Could not parse this file as JSON.');
      return;
    }

    // Accepts a batch export ({ exercises: [...] }) or a single Exercise export (the raw object
    // itself) — the same file produced by either "Export Exercises" here or "Export JSON" on the
    // Exercise edit page.
    const rawList: unknown[] = Array.isArray((raw as { exercises?: unknown[] })?.exercises)
      ? (raw as { exercises: unknown[] }).exercises
      : [raw];

    const parsed = this.parseExerciseExportEntries(rawList);
    if ('error' in parsed) {
      this.importExerciseError.set(parsed.error);
      return;
    }
    const parsedItems = parsed.items;
    if (parsedItems.length === 0) {
      this.importExerciseError.set('This file has no Exercises to import.');
      return;
    }

    this.importPreviewOpen.set(true);
    this.importPreviewLoading.set(true);
    this.importPreviewItems.set([]);

    const lookups = parsedItems.map(pi =>
      pi.exerciseId
        ? this.exerciseSvc.get(pi.exerciseId).pipe(catchError(() => of(null)))
        : of(null));

    forkJoin(lookups).subscribe(existingList => {
      this.importPreviewLoading.set(false);
      this.importPreviewItems.set(parsedItems.map((pi, i) => this.buildImportPreviewItem(pi, existingList[i])));
    });
  }

  // ── 2026-09-03 — factored out of onImportExerciseFileSelected so "Import All" (below) can parse
  // the Exercise entries of a combined Lesson+Exercises file the same way, without duplicating the
  // per-entry validation. Behavior unchanged from before this was extracted. ─────────────────────
  private parseExerciseExportEntries(rawList: unknown[]): { items: ImportExerciseBatchItem[] } | { error: string } {
    const asStringArray = (v: unknown): string[] => Array.isArray(v) ? v.filter(x => typeof x === 'string') : [];
    const parsedItems: ImportExerciseBatchItem[] = [];
    for (const entry of rawList) {
      const parsed = entry as Partial<ExerciseExportJson>;
      if (typeof parsed.title !== 'string' || typeof parsed.authoringSchemaJson !== 'string'
        || typeof parsed.activityType !== 'string' || typeof parsed.rendererType !== 'string') {
        return {
          error: 'This file has an entry missing "title", "activityType", "rendererType", or "authoringSchemaJson" — is it an Exercise export?',
        };
      }
      parsedItems.push({
        exerciseId: typeof parsed.exerciseId === 'string' ? parsed.exerciseId : null,
        title: parsed.title,
        activityType: parsed.activityType,
        rendererType: parsed.rendererType,
        authoringSchemaJson: parsed.authoringSchemaJson,
        description: typeof parsed.description === 'string' ? parsed.description : null,
        cefrLevel: typeof parsed.cefrLevel === 'string' ? parsed.cefrLevel : null,
        skill: typeof parsed.skill === 'string' ? parsed.skill : null,
        subskill: typeof parsed.subskill === 'string' ? parsed.subskill : null,
        contextTags: asStringArray(parsed.contextTags),
        focusTags: asStringArray(parsed.focusTags),
        difficultyBand: typeof parsed.difficultyBand === 'number' ? parsed.difficultyBand : null,
        estimatedMinutes: typeof parsed.estimatedMinutes === 'number' ? parsed.estimatedMinutes : null,
      });
    }
    return { items: parsedItems };
  }

  private buildImportPreviewItem(item: ImportExerciseBatchItem, existing: ExerciseDto | null): ImportPreviewItem {
    const requestedFoundButMissing = !!item.exerciseId && !existing;
    const tagsStr = (t?: string[] | null) => (t && t.length ? t.join(', ') : '—');
    const fields: ImportPreviewField[] = [];
    const push = (label: string, before: string, after: string) => {
      if (before !== after) fields.push({ label, before, after });
    };
    push('Title', existing?.title ?? '—', item.title);
    push('Description', existing?.description ?? '—', item.description ?? '—');
    push('CEFR level', existing?.cefrLevel ?? '—', item.cefrLevel ?? '—');
    push('Skill', existing?.skill ?? '—', item.skill ?? '—');
    push('Subskill', existing?.subskill ?? '—', item.subskill ?? '—');
    push('Context tags', tagsStr(existing ? parseJsonArray(existing.contextTagsJson) : null), tagsStr(item.contextTags));
    push('Focus tags', tagsStr(existing ? parseJsonArray(existing.focusTagsJson) : null), tagsStr(item.focusTags));
    push('Difficulty band', existing?.difficultyBand != null ? String(existing.difficultyBand) : '—',
      item.difficultyBand != null ? String(item.difficultyBand) : '—');
    push('Estimated minutes', existing?.estimatedMinutes != null ? String(existing.estimatedMinutes) : '—',
      item.estimatedMinutes != null ? String(item.estimatedMinutes) : '—');

    const normalizeSchema = (json: string | null | undefined): string => {
      if (!json) return '';
      try { return JSON.stringify(JSON.parse(json)); } catch { return json; }
    };
    const schemaChanged = !existing
      || normalizeSchema(existing.authoringSchemaJson ?? existing.formSchemaJson) !== normalizeSchema(item.authoringSchemaJson);

    const parseSchema = (json: string | null | undefined): unknown | null => {
      if (!json) return null;
      try { return JSON.parse(json); } catch { return null; }
    };

    return {
      key: item.exerciseId ?? `new-${Math.random().toString(36).slice(2)}`,
      action: existing ? 'update' : 'create',
      title: item.title,
      selected: true,
      requestedExerciseId: item.exerciseId ?? null,
      matchedExerciseId: existing?.id ?? null,
      requestedButMissing: requestedFoundButMissing,
      fields,
      schemaChanged,
      beforeSchema: existing ? parseSchema(existing.authoringSchemaJson ?? existing.formSchemaJson) : null,
      afterSchema: parseSchema(item.authoringSchemaJson),
      item: { ...item, exerciseId: existing?.id ?? null },
    };
  }

  closeImportPreview(): void {
    this.importPreviewOpen.set(false);
    this.importPreviewItems.set([]);
    this.importPreviewLoading.set(false);
    this.importPreviewExpandedKeys.set(new Set());
  }

  get importPreviewCreateCount(): number {
    return this.importPreviewItems().filter(i => i.action === 'create').length;
  }
  get importPreviewUpdateCount(): number {
    return this.importPreviewItems().filter(i => i.action === 'update').length;
  }
  get importPreviewSelectedCount(): number {
    return this.importPreviewItems().filter(i => i.selected).length;
  }

  // ── 2026-08-27 — per-row accept/reject: the admin picks exactly which Exercises get imported,
  // not an all-or-nothing batch. Immutable updates (new array/objects) so the @for track picks up
  // the change. ────────────────────────────────────────────────────────────────────────────────
  toggleImportItemSelected(key: string): void {
    this.importPreviewItems.update(list => list.map(i => i.key === key ? { ...i, selected: !i.selected } : i));
  }

  selectAllImportItems(): void {
    this.importPreviewItems.update(list => list.map(i => ({ ...i, selected: true })));
  }

  selectNoneImportItems(): void {
    this.importPreviewItems.update(list => list.map(i => ({ ...i, selected: false })));
  }

  // ── 2026-08-27 — "show the actual Exercise" toggle: renders the real before/after Form.io
  // content per row (not just its metadata fields) via the same read-only renderer the Exercise
  // edit page's own preview and "View as Student" use. Collapsed by default since most imports
  // don't need this — the field diff above already covers the common case. ───────────────────────
  importPreviewExpandedKeys = signal<Set<string>>(new Set());

  isImportPreviewExpanded(key: string): boolean {
    return this.importPreviewExpandedKeys().has(key);
  }

  toggleImportFormPreview(key: string): void {
    this.importPreviewExpandedKeys.update(set => {
      const next = new Set(set);
      if (next.has(key)) next.delete(key); else next.add(key);
      return next;
    });
  }

  confirmImportBatch(): void {
    const lesson = this.item();
    const selected = this.importPreviewItems().filter(i => i.selected);
    if (!lesson || selected.length === 0) return;

    this.importBatchSubmitting.set(true);
    this.importExerciseError.set('');
    this.exerciseSvc.importExercisesBatch({
      lessonId: lesson.id,
      items: selected.map(i => i.item),
    }).subscribe({
      next: result => {
        this.importBatchSubmitting.set(false);
        this.closeImportPreview();
        this.moduleReviewRoute.set(result.moduleReviewRoute);
        const created = result.items.filter(i => i.action === 'Created').length;
        const updated = result.items.filter(i => i.action === 'Updated').length;
        this.actionSuccess.set(
          `Import complete — ${created} Exercise(s) created, ${updated} updated. A Module linking this Lesson to its Exercises was created/updated automatically.`);
        this.load();
      },
      error: err => {
        this.importBatchSubmitting.set(false);
        this.importExerciseError.set(err.error?.error ?? 'Could not import these Exercises.');
      },
    });
  }

  // ── 2026-09-03 — shared helpers for the Lesson-fields diff shown by "Import Lesson" and the
  // Lesson half of "Import All" below. Rich-text fields are shown as a stripped-tag plain-text
  // snippet (not a full HTML render) — enough for an admin to see what changed without adding a
  // second HTML-preview surface for content that's already sanitized/trusted server-side. ────────
  private htmlToSnippet(html: string | null | undefined, maxLen = 140): string {
    if (!html) return '—';
    const text = html.replace(/<[^>]*>/g, ' ').replace(/\s+/g, ' ').trim();
    if (!text) return '—';
    return text.length > maxLen ? text.slice(0, maxLen) + '…' : text;
  }

  private arraySnippet(items: string[] | null | undefined, maxLen = 140): string {
    if (!items || items.length === 0) return '—';
    const joined = items.map(i => this.htmlToSnippet(i, 60)).join(' | ');
    return `${items.length} item(s): ${joined.length > maxLen ? joined.slice(0, maxLen) + '…' : joined}`;
  }

  private buildLessonImportFields(parsed: Partial<LessonExportJson>, current: LessonDto | null): ImportPreviewField[] {
    const fields: ImportPreviewField[] = [];
    const push = (label: string, before: string, after: string) => {
      if (before !== after) fields.push({ label, before, after });
    };
    const asStringArray = (v: unknown): string[] => Array.isArray(v) ? v.filter(x => typeof x === 'string') : [];
    const tagsStr = (t: string[]) => (t.length ? t.join(', ') : '—');

    push('Title', current?.title ?? '—', parsed.title ?? '—');
    push('CEFR level', current?.cefrLevel ?? '—', parsed.cefrLevel || '—');
    push('Skill', current?.skill ?? '—', parsed.skill || '—');
    push('Subskill', current?.subskill ?? '—', parsed.subskill || '—');
    push('Context tags', current ? tagsStr(this.contextTagsFor(current)) : '—', tagsStr(asStringArray(parsed.contextTags)));
    push('Focus tags', current ? tagsStr(this.focusTagsFor(current)) : '—', tagsStr(asStringArray(parsed.focusTags)));
    push('Difficulty band', current?.difficultyBand != null ? String(current.difficultyBand) : '—',
      parsed.difficultyBand != null ? String(parsed.difficultyBand) : '—');
    push('Estimated minutes', current?.estimatedMinutes != null ? String(current.estimatedMinutes) : '—',
      parsed.estimatedMinutes != null ? String(parsed.estimatedMinutes) : '—');
    push('Body', current ? this.htmlToSnippet(current.body) : '—', this.htmlToSnippet(parsed.body));
    push('Usage notes', current ? this.htmlToSnippet(current.usageNotes) : '—', this.htmlToSnippet(parsed.usageNotes));
    push('Examples', current ? this.arraySnippet(this.examplesFor(current)) : '—', this.arraySnippet(asStringArray(parsed.examples)));
    push('Common mistakes', current ? this.arraySnippet(this.commonMistakesFor(current)) : '—',
      this.arraySnippet(asStringArray(parsed.commonMistakes)));
    push('Remember', current ? this.arraySnippet(this.rememberFor(current)) : '—', this.arraySnippet(asStringArray(parsed.remember)));

    return fields;
  }

  private toImportLessonRequestBody(parsed: Partial<LessonExportJson>, lessonId: string): ImportLessonRequestBody {
    const asStringArray = (v: unknown): string[] => Array.isArray(v) ? v.filter(x => typeof x === 'string') : [];
    return {
      lessonId,
      title: parsed.title ?? '',
      body: parsed.body ?? '',
      examples: asStringArray(parsed.examples),
      commonMistakes: asStringArray(parsed.commonMistakes),
      remember: asStringArray(parsed.remember),
      usageNotes: typeof parsed.usageNotes === 'string' && parsed.usageNotes ? parsed.usageNotes : null,
      cefrLevel: typeof parsed.cefrLevel === 'string' && parsed.cefrLevel ? parsed.cefrLevel : null,
      skill: typeof parsed.skill === 'string' && parsed.skill ? parsed.skill : null,
      subskill: typeof parsed.subskill === 'string' && parsed.subskill ? parsed.subskill : null,
      contextTags: asStringArray(parsed.contextTags),
      focusTags: asStringArray(parsed.focusTags),
      difficultyBand: typeof parsed.difficultyBand === 'number' ? parsed.difficultyBand : null,
      estimatedMinutes: typeof parsed.estimatedMinutes === 'number' ? parsed.estimatedMinutes : null,
    };
  }

  // ── 2026-09-03 — "Import Lesson" (gear menu): always targets the Lesson currently open on this
  // page (the file's own `lessonId` is informational only, same convention as the Edit page's
  // Import JSON) — this is "replace this Lesson's content from a file", not "create a new Lesson".
  // Same admin-confirmed preview-before-persist pattern as "Import Exercises". ────────────────────
  @ViewChild('importLessonFileInput') private importLessonFileInput?: ElementRef<HTMLInputElement>;
  importLessonError = signal('');
  lessonImportPreviewOpen = signal(false);
  lessonImportPreviewFields = signal<ImportPreviewField[]>([]);
  lessonImportSubmitting = signal(false);
  private pendingLessonImport: ImportLessonRequestBody | null = null;

  triggerImportLesson(): void {
    this.importLessonError.set('');
    this.importLessonFileInput?.nativeElement.click();
  }

  async onImportLessonFileSelected(event: Event): Promise<void> {
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0] ?? null;
    input.value = '';
    if (!file) return;

    const lesson = this.item();
    if (!lesson) return;

    this.importLessonError.set('');
    let text: string;
    try {
      text = await readFileAsText(file);
    } catch {
      this.importLessonError.set('Could not read this file.');
      return;
    }

    let raw: unknown;
    try {
      raw = JSON.parse(text);
    } catch {
      this.importLessonError.set('Could not parse this file as JSON.');
      return;
    }

    const parsed = raw as Partial<LessonExportJson>;
    if (typeof parsed.title !== 'string' || typeof parsed.body !== 'string') {
      this.importLessonError.set('This file is missing "title" or "body" — is it a Lesson export?');
      return;
    }

    this.pendingLessonImport = this.toImportLessonRequestBody(parsed, lesson.id);
    this.lessonImportPreviewFields.set(this.buildLessonImportFields(parsed, lesson));
    this.lessonImportPreviewOpen.set(true);
  }

  closeLessonImportPreview(): void {
    this.lessonImportPreviewOpen.set(false);
    this.lessonImportPreviewFields.set([]);
    this.pendingLessonImport = null;
  }

  confirmImportLesson(): void {
    const body = this.pendingLessonImport;
    if (!body) return;
    this.lessonImportSubmitting.set(true);
    this.importLessonError.set('');
    this.lessonSvc.importLesson(body).subscribe({
      next: () => {
        this.lessonImportSubmitting.set(false);
        this.closeLessonImportPreview();
        this.actionSuccess.set('Lesson imported — its content was replaced from the uploaded file.');
        this.load();
      },
      error: err => {
        this.lessonImportSubmitting.set(false);
        this.importLessonError.set(err.error?.error ?? 'Could not import this Lesson.');
      },
    });
  }

  // ── 2026-09-03 — "Import All" (gear menu): accepts the combined file "Export All" produces
  // ({ lesson: {...}, exercises: [...] }), previews the Lesson-fields diff (same as "Import
  // Lesson" above) plus each Exercise row (same as "Import Exercises", reusing
  // buildImportPreviewItem), and persists both in one confirm — Lesson first, then the Exercises
  // batch against the resulting Lesson id. ─────────────────────────────────────────────────────
  @ViewChild('importAllFileInput') private importAllFileInput?: ElementRef<HTMLInputElement>;
  importAllError = signal('');
  allImportPreviewOpen = signal(false);
  allImportPreviewLoading = signal(false);
  allImportLessonFields = signal<ImportPreviewField[]>([]);
  allImportExerciseItems = signal<ImportPreviewItem[]>([]);
  allImportSubmitting = signal(false);
  private pendingAllLessonImport: ImportLessonRequestBody | null = null;

  triggerImportAll(): void {
    this.importAllError.set('');
    this.importAllFileInput?.nativeElement.click();
  }

  async onImportAllFileSelected(event: Event): Promise<void> {
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0] ?? null;
    input.value = '';
    if (!file) return;

    const lesson = this.item();
    if (!lesson) return;

    this.importAllError.set('');
    let text: string;
    try {
      text = await readFileAsText(file);
    } catch {
      this.importAllError.set('Could not read this file.');
      return;
    }

    let raw: unknown;
    try {
      raw = JSON.parse(text);
    } catch {
      this.importAllError.set('Could not parse this file as JSON.');
      return;
    }

    const rawLesson = (raw as { lesson?: unknown })?.lesson as Partial<LessonExportJson> | undefined;
    if (!rawLesson || typeof rawLesson.title !== 'string' || typeof rawLesson.body !== 'string') {
      this.importAllError.set('This file is missing a "lesson" object with "title"/"body" — is it an "Export All" file?');
      return;
    }

    const rawExercises = Array.isArray((raw as { exercises?: unknown[] })?.exercises)
      ? (raw as { exercises: unknown[] }).exercises
      : [];
    const parsedExercises = this.parseExerciseExportEntries(rawExercises);
    if ('error' in parsedExercises) {
      this.importAllError.set(parsedExercises.error);
      return;
    }

    this.pendingAllLessonImport = this.toImportLessonRequestBody(rawLesson, lesson.id);
    this.allImportLessonFields.set(this.buildLessonImportFields(rawLesson, lesson));
    this.allImportPreviewOpen.set(true);

    if (parsedExercises.items.length === 0) {
      this.allImportExerciseItems.set([]);
      return;
    }

    this.allImportPreviewLoading.set(true);
    this.allImportExerciseItems.set([]);
    const lookups = parsedExercises.items.map(pi =>
      pi.exerciseId
        ? this.exerciseSvc.get(pi.exerciseId).pipe(catchError(() => of(null)))
        : of(null));
    forkJoin(lookups).subscribe(existingList => {
      this.allImportPreviewLoading.set(false);
      this.allImportExerciseItems.set(parsedExercises.items.map((pi, i) => this.buildImportPreviewItem(pi, existingList[i])));
    });
  }

  closeAllImportPreview(): void {
    this.allImportPreviewOpen.set(false);
    this.allImportPreviewLoading.set(false);
    this.allImportLessonFields.set([]);
    this.allImportExerciseItems.set([]);
    this.pendingAllLessonImport = null;
  }

  get allImportSelectedCount(): number {
    return this.allImportExerciseItems().filter(i => i.selected).length;
  }

  toggleAllImportItemSelected(key: string): void {
    this.allImportExerciseItems.update(list => list.map(i => i.key === key ? { ...i, selected: !i.selected } : i));
  }

  selectAllAllImportItems(): void {
    this.allImportExerciseItems.update(list => list.map(i => ({ ...i, selected: true })));
  }

  selectNoneAllImportItems(): void {
    this.allImportExerciseItems.update(list => list.map(i => ({ ...i, selected: false })));
  }

  confirmImportAll(): void {
    const lessonBody = this.pendingAllLessonImport;
    if (!lessonBody) return;
    const selectedExercises = this.allImportExerciseItems().filter(i => i.selected).map(i => i.item);

    this.allImportSubmitting.set(true);
    this.importAllError.set('');
    this.lessonSvc.importLessonAll({ lesson: lessonBody, exercises: selectedExercises }).subscribe({
      next: result => {
        this.allImportSubmitting.set(false);
        this.closeAllImportPreview();
        if (result.exercisesResult?.moduleReviewRoute) this.moduleReviewRoute.set(result.exercisesResult.moduleReviewRoute);
        const created = result.exercisesResult?.items.filter(i => i.action === 'Created').length ?? 0;
        const updated = result.exercisesResult?.items.filter(i => i.action === 'Updated').length ?? 0;
        this.actionSuccess.set(
          `Import complete — Lesson ${result.lessonResult.action.toLowerCase()}` +
          (selectedExercises.length > 0 ? `, ${created} Exercise(s) created, ${updated} updated.` : '.'));
        this.load();
      },
      error: err => {
        this.allImportSubmitting.set(false);
        this.importAllError.set(err.error?.error ?? 'Could not import this Lesson and its Exercises.');
      },
    });
  }

  goToEdit(): void {
    this.router.navigateByUrl(`/admin/lesson-library/${this.itemId}/edit`);
  }

  deleteItem(): void {
    this.archiving.set(true);
    this.actionError.set('');
    this.lessonSvc.archive([this.itemId]).subscribe({
      next: () => { this.archiving.set(false); this.backToList(); },
      error: err => { this.archiving.set(false); this.actionError.set(err.error?.error ?? 'Could not delete this Lesson.'); },
    });
  }

  restoreItem(): void {
    this.archiving.set(true);
    this.actionError.set('');
    this.lessonSvc.unarchive([this.itemId]).subscribe({
      next: () => { this.archiving.set(false); this.load(); },
      error: err => { this.archiving.set(false); this.actionError.set(err.error?.error ?? 'Could not restore this Lesson.'); },
    });
  }
}
