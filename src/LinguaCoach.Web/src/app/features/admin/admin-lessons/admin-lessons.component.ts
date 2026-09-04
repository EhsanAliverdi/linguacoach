import { Component, OnDestroy, OnInit, signal, computed, ViewChild } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import {
  EMPTY, Observable, Subject, catchError, concatMap, debounceTime, distinctUntilChanged,
  from, map, of, switchMap, toArray,
} from 'rxjs';
import { AdminLessonService } from '../../../core/services/admin-lesson.service';
import { AdminExerciseService } from '../../../core/services/admin-exercise.service';
import {
  LessonDto,
  LESSON_REVIEW_STATUSES,
  LessonAiReviewFinding,
  LessonKpiSummaryDto,
} from '../../../core/models/admin-lesson.models';
import { RESOURCE_BANK_CEFR_LEVELS, CURRICULUM_SKILLS } from '../../../core/models/admin-resource-import.models';
import { IssuesSummary } from '../../../core/models/admin-repair.models';
import {
  SpAdminAlertComponent,
  SpAdminBadgeComponent,
  SpAdminButtonComponent,
  SpAdminCardComponent,
  SpAdminDistributionBreakdownComponent,
  SpAdminDistributionItem,
  SpAdminDistributionTone,
  SpAdminEmptyStateComponent,
  SpAdminErrorStateComponent,
  SpAdminFormFieldComponent,
  SpAdminKpiCardComponent,
  SpAdminLoadingStateComponent,
  SpAdminModalComponent,
  SpAdminPageBodyComponent,
  SpAdminPageHeaderComponent,
  SpAdminRowAction,
  SpAdminTableActionsComponent,
  SpAdminTableColumn,
  SpAdminTableComponent,
  SpAdminTableFilter,
  SpAdminTaxonomyBadgeComponent,
  SpAdminTextareaComponent,
} from '../../../design-system/admin';
import { SpAdminSkillGraphNodeDetailsModalComponent } from '../admin-skill-graph/node-details-modal/sp-admin-skill-graph-node-details-modal.component';

const PAGE_SIZE = 20;

interface BulkItemResult { success: boolean; title: string; error: string | null; }

/** Mirrors admin-lesson-detail.component.ts's own copy — see that file's doc comment for why
 *  either casing must be accepted (a real bug, fixed 2026-08-10: findings saved before that fix
 *  were PascalCase). */
function normalizeAiReviewFinding(raw: Record<string, unknown>): LessonAiReviewFinding {
  const get = (camel: string, pascal: string) => (raw[camel] ?? raw[pascal]) as string | undefined;
  return {
    category: (get('category', 'Category') ?? 'Content') as LessonAiReviewFinding['category'],
    severity: (get('severity', 'Severity') ?? 'Suggestion') as LessonAiReviewFinding['severity'],
    summary: get('summary', 'Summary') ?? '',
    detail: get('detail', 'Detail') ?? null,
  };
}

/**
 * Phase H3 — Lesson foundation admin page. Reviewable teaching/explanation blocks generated
 * from (or manually authored about) published Resource Bank rows — the "Learn" half of a future
 * Module. Nothing here creates an Exercise/Module row or assigns anything to a student.
 */
@Component({
  selector: 'app-admin-lessons',
  standalone: true,
  imports: [
    CommonModule,
    FormsModule,
    SpAdminAlertComponent,
    SpAdminBadgeComponent,
    SpAdminButtonComponent,
    SpAdminCardComponent,
    SpAdminDistributionBreakdownComponent,
    SpAdminEmptyStateComponent,
    SpAdminErrorStateComponent,
    SpAdminFormFieldComponent,
    SpAdminKpiCardComponent,
    SpAdminLoadingStateComponent,
    SpAdminModalComponent,
    SpAdminPageBodyComponent,
    SpAdminPageHeaderComponent,
    SpAdminTableActionsComponent,
    SpAdminTableComponent,
    SpAdminTaxonomyBadgeComponent,
    SpAdminTextareaComponent,
    SpAdminSkillGraphNodeDetailsModalComponent,
  ],
  templateUrl: './admin-lessons.component.html',
})
export class AdminLessonsComponent implements OnInit, OnDestroy {
  @ViewChild('lessonsTableRef') lessonsTableRef?: SpAdminTableComponent;

  readonly lessonColumns: SpAdminTableColumn[] = [
    { key: 'title', label: 'Title', titleColumn: true },
    { key: 'cefrLevel', label: 'Level' },
    { key: 'skill', label: 'Skill / Subskill' },
    { key: 'skillGraphNode', label: 'Skill Graph node' },
    { key: 'sourceMode', label: 'Source' },
    { key: 'reviewStatus', label: 'Status' },
    { key: 'aiReview', label: 'AI Review' },
    { key: 'manuallyReviewed', label: 'Reviewed' },
    { key: 'createdAt', label: 'Created' },
    { key: 'actions', label: 'Actions', align: 'right' },
  ];

  // ── Skill Graph node — "what is this Lesson linked to" (2026-08-12) — same Details slide-over
  // the Skill Graph page's context menu and the Lesson detail page's Classification card open, so
  // there's one place that renders a node's prerequisites/unlocks, not three. ────────────────────
  skillGraphNodeDetailsOpen = signal(false);
  skillGraphNodeDetailsId = signal<string | null>(null);
  openSkillGraphNodeDetails(nodeId: string | null): void {
    if (!nodeId) return;
    this.skillGraphNodeDetailsId.set(nodeId);
    this.skillGraphNodeDetailsOpen.set(true);
  }
  closeSkillGraphNodeDetails(): void { this.skillGraphNodeDetailsOpen.set(false); }
  viewSkillGraphNode(id: string): void {
    this.skillGraphNodeDetailsOpen.set(false);
    this.router.navigate(['/admin/skill-graph/nodes', id]);
  }
  editSkillGraphNode(id: string): void {
    this.skillGraphNodeDetailsOpen.set(false);
    this.router.navigate(['/admin/skill-graph/nodes', id, 'edit']);
  }

  // ── AI Review issue indicator (2026-08-11) — a hover icon per row when the Lesson's latest AI
  // Review found something (NeedsWork/Fail), so an admin can spot problem Lessons across the
  // whole list without opening each one. Deliberately silent for Pass/never-reviewed — the ask
  // was "if any issue found", not a status column for every Lesson.
  aiReviewFindings(item: LessonDto): LessonAiReviewFinding[] {
    if (!item.aiReviewFindingsJson) return [];
    try {
      return (JSON.parse(item.aiReviewFindingsJson) as Record<string, unknown>[]).map(normalizeAiReviewFinding);
    } catch {
      return [];
    }
  }

  aiReviewHasIssues(item: LessonDto): boolean {
    return !!item.aiReviewVerdict && item.aiReviewVerdict !== 'Pass' && this.aiReviewFindings(item).length > 0;
  }

  aiReviewTooltip(item: LessonDto): string {
    const findings = this.aiReviewFindings(item);
    const header = `AI Review: ${item.aiReviewVerdict} (${findings.length} issue${findings.length === 1 ? '' : 's'})`;
    return [header, ...findings.map(f => `[${f.severity} · ${f.category}] ${f.summary}`)].join('\n');
  }

  lessonsBulkEditMode = signal(false);
  onLessonsBulkEditModeChange(enabled: boolean): void {
    this.lessonsBulkEditMode.set(enabled);
    if (!enabled) this.clearSelection();
  }

  onLessonsSelectionChange(indices: number[]): void {
    const rows = this.items();
    const ids = indices.map(i => rows[i]?.id).filter((id): id is string => !!id);
    this.selectedIds.set(new Set(ids));
  }

  onRowClick(row: unknown): void {
    this.openDetail(row as unknown as LessonDto);
  }

  items = signal<LessonDto[]>([]);
  loading = signal(true);
  error = signal('');
  actionError = signal('');
  actionSuccess = signal('');

  searchQuery = signal('');
  statusFilter = signal<string>('all');
  cefrLevelFilter = signal<string>('all');
  skillFilter = signal<string>('all');
  manuallyReviewedFilter = signal<string>('all');
  page = signal(1);

  readonly pageSize = PAGE_SIZE;
  totalCount = signal(0);
  readonly totalPages = computed(() => Math.max(1, Math.ceil(this.totalCount() / this.pageSize)));

  readonly statusOptions = [{ value: 'all', label: 'All statuses' }, ...LESSON_REVIEW_STATUSES.map(s => ({ value: s, label: s }))];
  readonly cefrLevelOptions = [{ value: 'all', label: 'All levels' }, ...RESOURCE_BANK_CEFR_LEVELS.map(l => ({ value: l, label: l }))];
  readonly skillOptions = [{ value: 'all', label: 'All skills' }, ...CURRICULUM_SKILLS.map(s => ({ value: s, label: s }))];
  readonly manuallyReviewedOptions = [
    { value: 'all', label: 'All' },
    { value: 'true', label: 'Reviewed' },
    { value: 'false', label: 'Not reviewed' },
  ];

  // ── Phase K3 — bulk selection + bulk actions (client-side sequential loop over the existing
  // single-item endpoints, continue-on-error per item) ────────────────────────────────────────
  selectedIds = signal<Set<string>>(new Set());
  bulkRunning = signal(false);
  bulkResultSummary = signal('');
  bulkRejectModalOpen = signal(false);
  bulkRejectReasonDraft = '';

  readonly selectedCount = computed(() => this.selectedIds().size);

  // ── Audit summary (2026-08-11) — a single lightweight count driving a "N issues — Lesson Audit →"
  // link in the header. User correction: repair-issue banner, content-quality-issue banner (with
  // its own expandable detail list), and "Review All with AI" used to all live directly on this
  // page, stacked on top of an already-long Lesson table — moved to a dedicated
  // /admin/lesson-library/audit page (mirrors the same correction already made for the Skill Graph
  // — see admin-skill-graph-audit.component.ts). Only the two summary *counts* stay here (cheap
  // calls, already existed) so there's still a visible signal something needs attention; every
  // finding, explanation, and fix/review action lives on the Audit page now. AI Review issues are
  // NOT counted here (that would need the expensive fetch-every-Lesson call this page shouldn't
  // pay for) — the per-row hover icon already surfaces those for whatever's on the current page,
  // and the Audit page covers the full picture.
  issuesSummary = signal<IssuesSummary | null>(null);
  contentQualityIssueCount = signal(0);
  readonly totalAuditIssueCount = computed(() =>
    (this.issuesSummary()?.itemsWithIssues ?? 0) + this.contentQualityIssueCount());

  // ── 2026-09-04 — KPI strip at the top of the list: total/approved/pending/manually-reviewed
  // across every non-archived Lesson (not just the current page — see AdminLessonService.kpiSummary
  // doc comment), plus a "how many of each type" breakdown by SourceMode. ───────────────────────
  kpiSummary = signal<LessonKpiSummaryDto | null>(null);

  private static readonly SOURCE_MODE_LABELS: Record<string, string> = {
    Manual: 'Manual',
    GeneratedFromResources: 'Generated',
    Imported: 'Imported',
  };
  private static readonly BREAKDOWN_TONES: SpAdminDistributionTone[] =
    ['indigo', 'teal', 'violet', 'amber', 'green', 'orange', 'slate', 'red'];

  sourceModeBreakdownItems = computed<SpAdminDistributionItem[]>(() => {
    const summary = this.kpiSummary();
    if (!summary) return [];
    return [...summary.bySourceMode]
      .sort((a, b) => b.count - a.count)
      .map((row, i) => ({
        key: row.sourceMode,
        label: AdminLessonsComponent.SOURCE_MODE_LABELS[row.sourceMode] ?? row.sourceMode,
        value: row.count,
        tone: AdminLessonsComponent.BREAKDOWN_TONES[i % AdminLessonsComponent.BREAKDOWN_TONES.length],
      }));
  });

  loadKpiSummary(): void {
    this.lessonSvc.kpiSummary().subscribe({
      next: summary => this.kpiSummary.set(summary),
      error: () => this.kpiSummary.set(null),
    });
  }

  constructor(
    private lessonSvc: AdminLessonService,
    private exerciseSvc: AdminExerciseService,
    private router: Router,
  ) {}

  // Search input goes through its own debounce + distinctUntilChanged before it ever touches
  // `reload$`; every other filter (status/level/page) reloads immediately. `reload$` itself is
  // switchMap'd into the actual HTTP call so a reload triggered while a previous one is still
  // in flight (e.g. the user pauses just long enough to fire a search, then types again before
  // that response lands) cancels the stale request instead of letting two responses race and
  // land out of order — without this, the list could visibly flicker mid-typing, which is the
  // "search fires on every letter" symptom users actually notice even though the request itself
  // was already debounced.
  private readonly searchInput$ = new Subject<string>();
  private readonly reload$ = new Subject<void>();

  ngOnInit(): void {
    this.searchInput$.pipe(debounceTime(300), distinctUntilChanged()).subscribe(value => {
      this.searchQuery.set(value);
      this.page.set(1);
      this.reload$.next();
    });

    this.reload$.pipe(
      switchMap(() => {
        this.loading.set(true);
        this.error.set('');
        const status = this.statusFilter() === 'all' ? undefined : this.statusFilter();
        const cefrLevel = this.cefrLevelFilter() === 'all' ? undefined : this.cefrLevelFilter();
        const skill = this.skillFilter() === 'all' ? undefined : this.skillFilter();
        const manuallyReviewed = this.manuallyReviewedFilter() === 'all' ? undefined : this.manuallyReviewedFilter() === 'true';
        return this.lessonSvc
          .list(this.page(), this.pageSize, status, cefrLevel, skill, undefined, undefined, undefined, undefined,
            this.searchQuery() || undefined, undefined, undefined, manuallyReviewed)
          .pipe(catchError(err => {
            this.loading.set(false);
            this.error.set(err.error?.error ?? 'Could not load Lessons.');
            return EMPTY;
          }));
      }),
    ).subscribe(result => {
      this.items.set(result.items);
      this.totalCount.set(result.totalCount);
      this.loading.set(false);
    });

    this.loadAll();
    this.loadIssuesSummary();
    this.loadContentQualityIssueCount();
    this.loadKpiSummary();
  }

  loadIssuesSummary(): void {
    this.lessonSvc.issuesSummary().subscribe({
      next: summary => this.issuesSummary.set(summary),
      error: () => this.issuesSummary.set(null),
    });
  }

  loadContentQualityIssueCount(): void {
    this.lessonSvc.contentQualityIssues().subscribe({
      next: result => this.contentQualityIssueCount.set(result.totalCount),
      error: () => this.contentQualityIssueCount.set(0),
    });
  }

  openAudit(): void {
    this.router.navigate(['/admin/lesson-library/audit']);
  }

  loadAll(): void {
    this.reload$.next();
  }

  onSearchChange(value: string): void {
    this.searchInput$.next(value);
  }

  ngOnDestroy(): void {
    this.searchInput$.complete();
    this.reload$.complete();
  }

  onStatusFilterChange(value: string): void {
    this.statusFilter.set(value);
    this.page.set(1);
    this.loadAll();
  }

  onCefrLevelFilterChange(value: string): void {
    this.cefrLevelFilter.set(value);
    this.page.set(1);
    this.loadAll();
  }

  onSkillFilterChange(value: string): void {
    this.skillFilter.set(value);
    this.page.set(1);
    this.loadAll();
  }

  onManuallyReviewedFilterChange(value: string): void {
    this.manuallyReviewedFilter.set(value);
    this.page.set(1);
    this.loadAll();
  }

  lessonsFilters = computed<SpAdminTableFilter[]>(() => [
    { key: 'status', label: 'Status', options: this.statusOptions, value: this.statusFilter() },
    { key: 'cefrLevel', label: 'Level', options: this.cefrLevelOptions, value: this.cefrLevelFilter() },
    { key: 'skill', label: 'Skill', options: this.skillOptions, value: this.skillFilter() },
    { key: 'manuallyReviewed', label: 'Reviewed', options: this.manuallyReviewedOptions, value: this.manuallyReviewedFilter() },
  ]);

  onLessonsFilterChange(event: { key: string; value: string }): void {
    if (event.key === 'status') this.onStatusFilterChange(event.value);
    else if (event.key === 'cefrLevel') this.onCefrLevelFilterChange(event.value);
    else if (event.key === 'skill') this.onSkillFilterChange(event.value);
    else if (event.key === 'manuallyReviewed') this.onManuallyReviewedFilterChange(event.value);
  }

  onPageChange(page: number): void {
    this.page.set(page);
    this.selectedIds.set(new Set());
    this.loadAll();
  }

  openDetail(item: LessonDto): void {
    this.router.navigate(['/admin/lesson-library', item.id]);
  }

  rowActions(_item: LessonDto): SpAdminRowAction[] {
    return [
      { id: 'view', label: 'View', icon: 'view' },
      { id: 'edit', label: 'Edit', icon: 'edit' },
      { id: 'delete', label: 'Delete', icon: 'delete', tone: 'danger', dividerBefore: true },
    ];
  }

  onRowAction(actionId: string, item: LessonDto): void {
    switch (actionId) {
      case 'view': this.openDetail(item); break;
      case 'edit': this.router.navigate(['/admin/lesson-library', item.id, 'edit']); break;
      case 'delete': this.deleteItem(item); break;
    }
  }

  private deleteItem(item: LessonDto): void {
    this.lessonSvc.archive([item.id]).subscribe({
      next: () => { this.actionSuccess.set(`"${item.title}" deleted.`); this.loadAll(); this.loadKpiSummary(); },
      error: err => { this.actionError.set(err.error?.error ?? 'Could not delete this Lesson.'); },
    });
  }

  statusTone(status: string): 'success' | 'neutral' | 'danger' | 'warning' {
    if (status === 'Approved') return 'success';
    if (status === 'Rejected') return 'danger';
    if (status === 'PendingReview') return 'warning';
    return 'neutral';
  }

  // ── Selection ────────────────────────────────────────────────────────────────

  clearSelection(): void {
    this.selectedIds.set(new Set());
    this.lessonsTableRef?.clearSelection();
  }

  // ── Bulk actions ─────────────────────────────────────────────────────────────

  private selectedItems(): LessonDto[] {
    const ids = this.selectedIds();
    return this.items().filter(i => ids.has(i.id));
  }

  private runBulk(verb: string, call: (item: LessonDto) => Observable<unknown>): void {
    const targets = this.selectedItems();
    if (targets.length === 0) return;
    this.bulkRunning.set(true);
    this.actionError.set('');
    this.bulkResultSummary.set('');

    from(targets).pipe(
      concatMap(item => call(item).pipe(
        map((): BulkItemResult => ({ success: true, title: item.title, error: null })),
        catchError((err: { error?: { error?: string } }) =>
          of<BulkItemResult>({ success: false, title: item.title, error: err.error?.error ?? 'failed' })),
      )),
      toArray(),
    ).subscribe(results => {
      this.bulkRunning.set(false);
      const succeeded = results.filter(r => r.success).length;
      const failed = results.length - succeeded;
      this.bulkResultSummary.set(
        `${succeeded} of ${results.length} ${verb} succeeded` +
        (failed > 0 ? ` — ${failed} failed: ${results.filter(r => !r.success).map(r => r.title + ' (' + r.error + ')').join('; ')}` : '.'));
      this.selectedIds.set(new Set());
      this.loadAll();
      this.loadKpiSummary();
    });
  }

  bulkApprove(): void {
    this.runBulk('approvals', item => this.lessonSvc.approve(item.id));
  }

  openBulkReject(): void {
    if (this.selectedCount() === 0) return;
    this.bulkRejectReasonDraft = '';
    this.actionError.set('');
    this.bulkRejectModalOpen.set(true);
  }

  closeBulkReject(): void {
    this.bulkRejectModalOpen.set(false);
  }

  confirmBulkReject(): void {
    if (!this.bulkRejectReasonDraft.trim()) {
      this.actionError.set('A rejection reason is required.');
      return;
    }
    this.bulkRejectModalOpen.set(false);
    this.runBulk('rejections', item => this.lessonSvc.reject(item.id, this.bulkRejectReasonDraft.trim()));
  }

  // Phase K5 — one Exercise per selected Lesson via the batch endpoint (null type = auto-pick),
  // which also auto-creates/extends each Lesson's Module. Replaces the old separate
  // "Generate Exercise" + "Generate Module" bulk actions.
  bulkGenerateActivity(): void {
    this.runBulk('Exercise generations', item =>
      this.exerciseSvc.generateActivitiesFromLesson({ lessonId: item.id, specs: [{ activityType: null, count: 1 }] }));
  }

  bulkDelete(): void {
    this.runBulk('deletions', item => this.lessonSvc.archive([item.id]));
  }

  // 2026-08-11 — bulk AI Review across selected Lessons. Same content/media/structure/style/
  // pedagogy audit as the single-Lesson "Review with AI" action, sequentially over the selection
  // (continue-on-error, per runBulk's existing shape) so one Lesson's AI failure doesn't block the
  // rest. loadAll() afterward (via runBulk) refreshes each row's aiReview* fields, which the
  // AI Review column immediately reflects.
  bulkAiReview(): void {
    this.runBulk('AI reviews', item => this.lessonSvc.aiReview(item.id));
  }
}
