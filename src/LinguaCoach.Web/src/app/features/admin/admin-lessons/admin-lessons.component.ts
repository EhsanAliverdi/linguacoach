import { Component, OnDestroy, OnInit, signal, computed, ViewChild } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import {
  EMPTY, Observable, Subject, catchError, concatMap, debounceTime, distinctUntilChanged,
  from, map, of, switchMap, tap, toArray,
} from 'rxjs';
import { AdminLessonService } from '../../../core/services/admin-lesson.service';
import { AdminExerciseService } from '../../../core/services/admin-exercise.service';
import {
  LessonDto,
  LESSON_REVIEW_STATUSES,
  LessonContentQualityIssuesResult,
  LessonAiReviewFinding,
} from '../../../core/models/admin-lesson.models';
import { RESOURCE_BANK_CEFR_LEVELS } from '../../../core/models/admin-resource-import.models';
import { IssuesSummary } from '../../../core/models/admin-repair.models';
import { AdminBulkRepairService } from '../../../core/services/admin-bulk-repair.service';
import {
  SpAdminAlertComponent,
  SpAdminBadgeComponent,
  SpAdminButtonComponent,
  SpAdminEmptyStateComponent,
  SpAdminErrorStateComponent,
  SpAdminFormFieldComponent,
  SpAdminLoadingStateComponent,
  SpAdminModalComponent,
  SpAdminPageBodyComponent,
  SpAdminPageHeaderComponent,
  SpAdminRowAction,
  SpAdminTableActionsComponent,
  SpAdminTableColumn,
  SpAdminTableComponent,
  SpAdminTableFilter,
  SpAdminTextareaComponent,
} from '../../../design-system/admin';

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
    SpAdminEmptyStateComponent,
    SpAdminErrorStateComponent,
    SpAdminFormFieldComponent,
    SpAdminLoadingStateComponent,
    SpAdminModalComponent,
    SpAdminPageBodyComponent,
    SpAdminPageHeaderComponent,
    SpAdminTableActionsComponent,
    SpAdminTableComponent,
    SpAdminTextareaComponent,
  ],
  templateUrl: './admin-lessons.component.html',
})
export class AdminLessonsComponent implements OnInit, OnDestroy {
  @ViewChild('lessonsTableRef') lessonsTableRef?: SpAdminTableComponent;

  readonly lessonColumns: SpAdminTableColumn[] = [
    { key: 'title', label: 'Title', titleColumn: true },
    { key: 'cefrLevel', label: 'Level' },
    { key: 'skill', label: 'Skill / Subskill' },
    { key: 'sourceMode', label: 'Source' },
    { key: 'reviewStatus', label: 'Status' },
    { key: 'aiReview', label: 'AI Review' },
    { key: 'createdAt', label: 'Created' },
    { key: 'actions', label: 'Actions', align: 'right' },
  ];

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
  page = signal(1);

  readonly pageSize = PAGE_SIZE;
  totalCount = signal(0);
  readonly totalPages = computed(() => Math.max(1, Math.ceil(this.totalCount() / this.pageSize)));

  readonly statusOptions = [{ value: 'all', label: 'All statuses' }, ...LESSON_REVIEW_STATUSES.map(s => ({ value: s, label: s }))];
  readonly cefrLevelOptions = [{ value: 'all', label: 'All levels' }, ...RESOURCE_BANK_CEFR_LEVELS.map(l => ({ value: l, label: l }))];

  // ── Phase K3 — bulk selection + bulk actions (client-side sequential loop over the existing
  // single-item endpoints, continue-on-error per item) ────────────────────────────────────────
  selectedIds = signal<Set<string>>(new Set());
  bulkRunning = signal(false);
  bulkResultSummary = signal('');
  bulkRejectModalOpen = signal(false);
  bulkRejectReasonDraft = '';

  readonly selectedCount = computed(() => this.selectedIds().size);

  // ── Phase K9/K11 — top-level issue count + bulk "Fix All with AI" (runs in a root service so
  // its progress toast survives navigating away from this page). ────────────────────────────
  issuesSummary = signal<IssuesSummary | null>(null);

  // ── 2026-08-07 Starter/A1 audit — Lesson body/media/exercise consistency issues (the "Daniel
  // Cole" phone-number lesson's exact class of bug). Advisory only — no auto-fix action exists,
  // since a content mismatch needs a human to decide which side (body/audio/exercise) is wrong.
  contentQualityIssues = signal<LessonContentQualityIssuesResult | null>(null);
  showContentQualityIssues = signal(false);

  constructor(
    private lessonSvc: AdminLessonService,
    private exerciseSvc: AdminExerciseService,
    public bulkRepair: AdminBulkRepairService,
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
        return this.lessonSvc
          .list(this.page(), this.pageSize, status, cefrLevel, undefined, undefined, undefined, undefined, undefined, this.searchQuery() || undefined)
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
    this.loadContentQualityIssues();
  }

  loadIssuesSummary(): void {
    this.lessonSvc.issuesSummary().subscribe({
      next: summary => this.issuesSummary.set(summary),
      error: () => this.issuesSummary.set(null),
    });
  }

  loadContentQualityIssues(): void {
    this.lessonSvc.contentQualityIssues().subscribe({
      next: result => this.contentQualityIssues.set(result),
      error: () => this.contentQualityIssues.set(null),
    });
  }

  toggleContentQualityIssues(): void {
    this.showContentQualityIssues.update(v => !v);
  }

  openLesson(lessonId: string): void {
    this.router.navigate(['/admin/lesson-library', lessonId, 'edit']);
  }

  fixAllWithAi(): void {
    this.bulkRepair.run({
      entityLabel: 'Lesson',
      listWithIssues: () => this.lessonSvc.listWithIssues(),
      repairOne: id => this.lessonSvc.repair(id),
      onDone: () => { this.loadAll(); this.loadIssuesSummary(); },
    });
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

  lessonsFilters = computed<SpAdminTableFilter[]>(() => [
    { key: 'status', label: 'Status', options: this.statusOptions, value: this.statusFilter() },
    { key: 'cefrLevel', label: 'Level', options: this.cefrLevelOptions, value: this.cefrLevelFilter() },
  ]);

  onLessonsFilterChange(event: { key: string; value: string }): void {
    if (event.key === 'status') this.onStatusFilterChange(event.value);
    else if (event.key === 'cefrLevel') this.onCefrLevelFilterChange(event.value);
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
      next: () => { this.actionSuccess.set(`"${item.title}" deleted.`); this.loadAll(); },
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

  // ── Review All with AI (2026-08-11) — walks every non-archived Lesson in the system (not just
  // the current page/filter/selection — a separate, broader action from bulkAiReview above),
  // one at a time, with an option to skip Lessons that already carry a review (so a re-run after
  // fixing a few Lessons doesn't re-spend AI calls on everything else). ────────────────────────
  reviewAllModalOpen = signal(false);
  reviewAllSkipReviewed = true;
  reviewAllRunning = signal(false);
  reviewAllProgress = signal<{ done: number; total: number } | null>(null);
  reviewAllResultSummary = signal('');

  openReviewAllModal(): void {
    this.reviewAllSkipReviewed = true;
    this.reviewAllResultSummary.set('');
    this.actionError.set('');
    this.reviewAllModalOpen.set(true);
  }

  closeReviewAllModal(): void {
    this.reviewAllModalOpen.set(false);
  }

  startReviewAll(): void {
    this.reviewAllModalOpen.set(false);
    this.reviewAllRunning.set(true);
    this.reviewAllResultSummary.set('');
    this.actionError.set('');
    const skipReviewed = this.reviewAllSkipReviewed;

    this.fetchAllLessons().subscribe({
      next: all => {
        const targets = skipReviewed ? all.filter(l => !l.aiReviewVerdict) : all;
        if (targets.length === 0) {
          this.reviewAllRunning.set(false);
          this.reviewAllResultSummary.set(
            skipReviewed ? 'Nothing to review — every Lesson already has a review.' : 'No Lessons found.');
          return;
        }

        this.reviewAllProgress.set({ done: 0, total: targets.length });
        from(targets).pipe(
          concatMap(item => this.lessonSvc.aiReview(item.id).pipe(
            map((): BulkItemResult => ({ success: true, title: item.title, error: null })),
            catchError((err: { error?: { error?: string } }) =>
              of<BulkItemResult>({ success: false, title: item.title, error: err.error?.error ?? 'failed' })),
            tap(() => this.reviewAllProgress.update(p => p ? { ...p, done: p.done + 1 } : p)),
          )),
          toArray(),
        ).subscribe(results => {
          this.reviewAllRunning.set(false);
          this.reviewAllProgress.set(null);
          const succeeded = results.filter(r => r.success).length;
          const failed = results.length - succeeded;
          this.reviewAllResultSummary.set(
            `${succeeded} of ${results.length} Lesson(s) reviewed` +
            (failed > 0 ? ` — ${failed} failed: ${results.filter(r => !r.success).map(r => r.title + ' (' + r.error + ')').join('; ')}` : '.'));
          this.loadAll();
          this.loadIssuesSummary();
        });
      },
      error: err => {
        this.reviewAllRunning.set(false);
        this.actionError.set(err.error?.error ?? 'Could not load the full Lesson list.');
      },
    });
  }

  // Pages through the list endpoint (server-clamped to 200/page) until every non-archived Lesson
  // is collected, ignoring the table's current search/status/level filters — "Review All" means
  // every Lesson in the system, not just what's currently displayed.
  private fetchAllLessons(): Observable<LessonDto[]> {
    const pageSize = 200;
    const fetchPage = (page: number, acc: LessonDto[]): Observable<LessonDto[]> =>
      this.lessonSvc.list(page, pageSize).pipe(
        concatMap(result => {
          const combined = [...acc, ...result.items];
          return result.items.length === 0 || combined.length >= result.totalCount
            ? of(combined)
            : fetchPage(page + 1, combined);
        }),
      );
    return fetchPage(1, []);
  }
}
