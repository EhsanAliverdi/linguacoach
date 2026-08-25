import { Component, ElementRef, OnInit, ViewChild, computed, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { DomSanitizer, SafeHtml } from '@angular/platform-browser';
import { AdminLessonService } from '../../../core/services/admin-lesson.service';
import { LessonPdfExportService } from '../../../core/services/lesson-pdf-export.service';
import { AdminExerciseService } from '../../../core/services/admin-exercise.service';
import { AdminService } from '../../../core/services/admin.service';
import { LessonDto, LessonAiReviewResult, LessonAiReviewFinding, LessonAiFixProposal, LessonLinkedExerciseDto, LessonPronunciationVideoDto } from '../../../core/models/admin-lesson.models';
import { ExerciseDto, ExerciseExportJson } from '../../../core/models/admin-exercise.models';
import { ExerciseTypeDefinition } from '../../../core/models/admin.models';
import { DiagnosticIssue } from '../../../core/models/admin-repair.models';
import { readFileAsText } from '../../../shared/utils/file-download.util';
import { SpLessonStudentPreviewComponent } from './lesson-student-preview/sp-lesson-student-preview.component';
import { SpAdminSkillGraphNodeDetailsModalComponent } from '../admin-skill-graph/node-details-modal/sp-admin-skill-graph-node-details-modal.component';
import { FormioRendererComponent } from '../../../shared/formio/formio-renderer.component';
import {
  SpAdminAlertComponent,
  SpAdminBadgeComponent,
  SpAdminButtonComponent,
  SpAdminCardComponent,
  SpAdminErrorStateComponent,
  SpAdminFormFieldComponent,
  SpAdminHelpIconComponent,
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
    SpAdminErrorStateComponent,
    SpAdminFormFieldComponent,
    SpAdminHelpIconComponent,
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

  // ── 2026-08-25 — "Import Exercise" (Linked Exercises level): creates a brand-new Exercise from
  // a previously-exported ExerciseExportJson file (see admin-exercise-edit's own Export/Import)
  // and auto-links it into this Lesson's Module in one call — same end state as "Generate
  // Exercises" above, just with admin-supplied content instead of generated content. ────────────
  @ViewChild('importExerciseFileInput') private importExerciseFileInput?: ElementRef<HTMLInputElement>;
  importingExercise = signal(false);
  importExerciseError = signal('');

  triggerImportExercise(): void {
    this.importExerciseError.set('');
    this.importExerciseFileInput?.nativeElement.click();
  }

  async onImportExerciseFileSelected(event: Event): Promise<void> {
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0] ?? null;
    input.value = '';
    if (!file) return;

    const item = this.item();
    if (!item) return;

    this.importExerciseError.set('');
    let parsed: Partial<ExerciseExportJson>;
    try {
      const text = await readFileAsText(file);
      parsed = JSON.parse(text) as Partial<ExerciseExportJson>;
    } catch {
      this.importExerciseError.set('Could not parse this file as JSON.');
      return;
    }
    if (typeof parsed.title !== 'string' || typeof parsed.authoringSchemaJson !== 'string'
      || typeof parsed.activityType !== 'string' || typeof parsed.rendererType !== 'string') {
      this.importExerciseError.set(
        'This file is missing "title", "activityType", "rendererType", or "authoringSchemaJson" — is it an Exercise export?');
      return;
    }
    const asStringArray = (v: unknown): string[] => Array.isArray(v) ? v.filter(x => typeof x === 'string') : [];

    this.importingExercise.set(true);
    this.exerciseSvc.importExercise({
      lessonId: item.id,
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
    }).subscribe({
      next: result => {
        this.importingExercise.set(false);
        this.linkedExercises.update(list => [...list, this.toLinkedExerciseDto(result.exercise)]);
        this.moduleReviewRoute.set(result.moduleReviewRoute);
        this.actionSuccess.set(
          `"${result.exercise.title}" imported — pending review. A Module linking this Lesson to its Exercises was created/updated automatically.`);
      },
      error: err => {
        this.importingExercise.set(false);
        this.importExerciseError.set(err.error?.error ?? 'Could not import this Exercise.');
      },
    });
  }

  private toLinkedExerciseDto(ex: ExerciseDto): LessonLinkedExerciseDto {
    return {
      id: ex.id, title: ex.title, activityType: ex.activityType, reviewStatus: ex.reviewStatus,
      isArchived: ex.isArchived, description: ex.description, instructions: ex.instructions,
      formSchemaJson: ex.formSchemaJson, manuallyReviewed: ex.manuallyReviewed,
    };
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
