import { Component, OnInit, signal, computed } from '@angular/core';
import { CommonModule, Location } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { Observable, concatMap, of } from 'rxjs';
import {
  SpAdminAlertComponent,
  SpAdminBadgeComponent,
  SpAdminButtonComponent,
  SpAdminCardComponent,
  SpAdminHelpIconComponent,
  SpAdminModalComponent,
  SpAdminPageBodyComponent,
  SpAdminPageHeaderComponent,
  SpAdminSectionHeaderComponent,
  SpAdminTableColumn,
  SpAdminTableComponent,
} from '../../../design-system/admin';
import { AdminLessonService } from '../../../core/services/admin-lesson.service';
import { AdminBulkRepairService } from '../../../core/services/admin-bulk-repair.service';
import { AdminBulkAiReviewService } from '../../../core/services/admin-bulk-ai-review.service';
import { IssuesSummary, RepairableItemSummary } from '../../../core/models/admin-repair.models';
import {
  LessonDto,
  LessonAiReviewFinding,
  LessonAiFixProposal,
  LessonFullFixProposal,
  LessonContentQualityIssuesResult,
  LessonContentQualityIssue,
  LessonPronunciationVideoDto,
} from '../../../core/models/admin-lesson.models';
import { SpLessonStudentPreviewComponent } from '../admin-lesson-detail/lesson-student-preview/sp-lesson-student-preview.component';

const PAGE_SIZE = 20;

function paginate<T>(items: T[], page: number): T[] {
  const start = (page - 1) * PAGE_SIZE;
  return items.slice(start, start + PAGE_SIZE);
}

function totalPagesFor(count: number): number {
  return Math.max(1, Math.ceil(count / PAGE_SIZE));
}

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
 * 2026-08-11 — user correction: the Lesson Library list page had accumulated too many stacked
 * audit banners (repair-issue count, content-quality-issue count + expandable details, an AI
 * Review "issue" hover icon, and a "Review All with AI" modal) on top of an already-long Lesson
 * table — mirrors the exact same correction already made for the Skill Graph
 * (admin-skill-graph-audit.component.ts's own doc comment): move every audit finding, and every
 * batch fix/batch review action, to a dedicated page reached via a link from the list, instead of
 * cluttering the main list with them. Every finding renders as a searchable/paginated table row,
 * same convention as the Skill Graph audit and the main Lessons table.
 */
@Component({
  selector: 'app-admin-lesson-audit',
  standalone: true,
  imports: [
    CommonModule,
    FormsModule,
    SpAdminAlertComponent,
    SpAdminBadgeComponent,
    SpAdminButtonComponent,
    SpAdminCardComponent,
    SpAdminHelpIconComponent,
    SpAdminModalComponent,
    SpAdminPageBodyComponent,
    SpAdminPageHeaderComponent,
    SpAdminSectionHeaderComponent,
    SpAdminTableComponent,
    SpLessonStudentPreviewComponent,
  ],
  templateUrl: './admin-lesson-audit.component.html',
})
export class AdminLessonAuditComponent implements OnInit {
  constructor(
    private lessonSvc: AdminLessonService,
    public bulkRepair: AdminBulkRepairService,
    public bulkAiReview: AdminBulkAiReviewService,
    private router: Router,
    private location: Location,
  ) {}

  // Every audit runs automatically on load (same as the Skill Graph audit page) — the page's own
  // "Refresh" re-runs everything; each card also gets its own per-card refresh.
  ngOnInit(): void {
    this.refreshAll();
  }

  refreshAll(): void {
    this.loadAiReviewIssues();
    this.loadRepairIssues();
    this.loadContentQualityIssues();
    this.loadPronunciationVideos();
  }

  // ── Pronunciation videos (Phase 4 of video support, 2026-08-17) — every Pending/Failed
  // LessonPronunciationVideo row across all Lessons. Pending rows drain automatically via the
  // background PronunciationVideoGenerationJob (every 5 min) — this section is mainly for
  // visibility into stuck/failed generations and a one-click retry, not a bulk-fix action like the
  // other three sections above. ──────────────────────────────────────────────────────────────
  loadingPronunciationVideos = signal(false);
  pronunciationVideos = signal<LessonPronunciationVideoDto[]>([]);
  pronunciationVideoColumns: SpAdminTableColumn[] = [
    { key: 'lessonTitle', label: 'Lesson', titleColumn: true },
    { key: 'ipa', label: 'Sound' },
    { key: 'exampleWord', label: 'Example word' },
    { key: 'status', label: 'Status' },
    { key: 'actions', label: 'Actions', width: '100px', align: 'right' },
  ];

  loadPronunciationVideos(): void {
    this.loadingPronunciationVideos.set(true);
    this.lessonSvc.listPronunciationVideosNeedingAttention().subscribe({
      next: rows => { this.pronunciationVideos.set(rows); this.loadingPronunciationVideos.set(false); },
      error: () => { this.pronunciationVideos.set([]); this.loadingPronunciationVideos.set(false); },
    });
  }

  retryPronunciationVideo(row: LessonPronunciationVideoDto): void {
    this.lessonSvc.retryPronunciationVideo(row.id).subscribe({
      next: () => this.loadPronunciationVideos(),
      error: () => this.loadPronunciationVideos(),
    });
  }

  back(): void {
    this.location.back();
  }

  openLesson(lessonId: string): void {
    this.router.navigate(['/admin/lesson-library', lessonId]);
  }

  // ── AI Review issues — every Lesson whose latest review found something (NeedsWork/Fail with at
  // least one finding). Each finding is shown in full (category, severity, summary, detail — "well
  // explained", per the standing product ask) with an inline "Fix with AI" for anything text-fixable
  // (Media findings excluded — a text-rewrite prompt can't fix pixels; those route to the Lesson's
  // own image editor instead). ─────────────────────────────────────────────────────────────────
  loadingAiReview = signal(false);
  private allLessons: LessonDto[] = [];
  aiReviewLessons = signal<LessonDto[]>([]);
  aiReviewSearch = signal('');
  aiReviewPage = signal(1);
  aiReviewColumns: SpAdminTableColumn[] = [
    { key: 'title', label: 'Lesson', titleColumn: true },
    { key: 'verdict', label: 'Verdict' },
    { key: 'issueCount', label: 'Issues' },
    { key: 'actions', label: 'Actions', width: '140px', align: 'right' },
  ];

  filteredAiReviewLessons = computed(() => {
    const q = this.aiReviewSearch().trim().toLowerCase();
    const rows = this.aiReviewLessons();
    return q ? rows.filter(r => r.title.toLowerCase().includes(q)) : rows;
  });
  aiReviewTotalPages = computed(() => totalPagesFor(this.filteredAiReviewLessons().length));
  pagedAiReviewLessons = computed(() => paginate(this.filteredAiReviewLessons(), this.aiReviewPage()));

  setAiReviewSearch(value: string): void {
    this.aiReviewSearch.set(value);
    this.aiReviewPage.set(1);
  }

  loadAiReviewIssues(): void {
    this.loadingAiReview.set(true);
    this.aiReviewFindingsCache.clear();
    this.fetchAllLessons().subscribe({
      next: all => {
        this.allLessons = all;
        this.aiReviewLessons.set(all.filter(l => this.aiReviewHasIssues(l)));
        this.loadingAiReview.set(false);
      },
      error: () => { this.allLessons = []; this.aiReviewLessons.set([]); this.loadingAiReview.set(false); },
    });
  }

  // Pages through the list endpoint (server-clamped to 200/page) until every non-archived Lesson
  // is collected — this audit always covers everything, not a filtered/paginated subset.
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

  // 2026-08-13 — memoized by id: this is called directly from the template's `@for` (and from
  // `aiReviewHasIssues` below), so it re-runs on every change-detection pass. Re-parsing the JSON
  // each time produced a *new* array of *new* finding objects on every call — which broke
  // `aiFixTargetFinding() === f` reference-equality checks the moment any signal changed after a
  // "Fix with AI" click (even the click itself, via `proposingFix.set(true)`): the proposal came
  // back fine from the backend, but the "Proposed fix" panel could never find itself again against
  // a freshly-recreated `f`, so it looked like the button silently did nothing. Caching one stable
  // array per Lesson id fixes that without changing the tracking design.
  private aiReviewFindingsCache = new Map<string, LessonAiReviewFinding[]>();

  aiReviewFindings(item: LessonDto): LessonAiReviewFinding[] {
    const cached = this.aiReviewFindingsCache.get(item.id);
    if (cached) return cached;
    let findings: LessonAiReviewFinding[] = [];
    if (item.aiReviewFindingsJson) {
      try {
        findings = (JSON.parse(item.aiReviewFindingsJson) as Record<string, unknown>[]).map(normalizeAiReviewFinding);
      } catch {
        findings = [];
      }
    }
    this.aiReviewFindingsCache.set(item.id, findings);
    return findings;
  }

  aiReviewHasIssues(item: LessonDto): boolean {
    return !!item.aiReviewVerdict && item.aiReviewVerdict !== 'Pass' && this.aiReviewFindings(item).length > 0;
  }

  aiReviewVerdictTone(verdict: string): 'success' | 'warning' | 'danger' {
    return verdict === 'Pass' ? 'success' : verdict === 'Fail' ? 'danger' : 'warning';
  }

  aiReviewSeverityTone(severity: string): 'danger' | 'warning' | 'neutral' {
    return severity === 'Critical' ? 'danger' : severity === 'Warning' ? 'warning' : 'neutral';
  }

  // Expand-in-place, same convention as the Skill Graph audit's near-duplicate rows.
  expandedLessonId = signal<string | null>(null);
  isRowExpanded = (row: unknown): boolean => (row as LessonDto).id === this.expandedLessonId();

  toggleExpand(item: LessonDto): void {
    this.expandedLessonId.set(this.expandedLessonId() === item.id ? null : item.id);
    this.discardFix();
    this.closeFixAllPanel();
  }

  reviewOne(item: LessonDto): void {
    this.bulkAiReview.run({
      targets: [{ id: item.id, title: item.title }],
      reviewOne: id => this.lessonSvc.aiReview(id),
      onDone: () => this.loadAiReviewIssues(),
    });
  }

  reviewAllModalOpen = signal(false);
  reviewAllSkipReviewed = true;

  openReviewAllModal(): void {
    this.reviewAllSkipReviewed = true;
    this.reviewAllModalOpen.set(true);
  }

  closeReviewAllModal(): void {
    this.reviewAllModalOpen.set(false);
  }

  confirmReviewAll(): void {
    this.reviewAllModalOpen.set(false);
    const source = this.reviewAllSkipReviewed ? this.allLessons.filter(l => !l.aiReviewVerdict) : this.allLessons;
    this.bulkAiReview.run({
      targets: source.map(l => ({ id: l.id, title: l.title })),
      reviewOne: id => this.lessonSvc.aiReview(id),
      onDone: () => this.loadAiReviewIssues(),
    });
  }

  // ── Fix with AI (per finding) — same preview-then-apply flow as the Lesson detail/edit pages,
  // applied directly here (no separate confirmation page) so the audit table stays the one place
  // an admin needs to work through every issue. ──────────────────────────────────────────────────
  aiFixTargetFinding = signal<LessonAiReviewFinding | null>(null);
  aiFixProposal = signal<LessonAiFixProposal | null>(null);
  proposingFix = signal(false);
  applyingFix = signal(false);
  aiFixError = signal('');

  proposeFix(lesson: LessonDto, finding: LessonAiReviewFinding): void {
    this.proposingFix.set(true);
    this.aiFixError.set('');
    this.aiFixTargetFinding.set(finding);
    this.lessonSvc.proposeAiFix(lesson.id, finding).subscribe({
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

  applyFix(lesson: LessonDto): void {
    const proposal = this.aiFixProposal();
    if (!proposal) return;
    this.applyingFix.set(true);
    this.aiFixError.set('');
    this.lessonSvc.update(lesson.id, {
      title: proposal.title,
      body: proposal.body,
      examples: proposal.examples,
      commonMistakes: proposal.commonMistakes,
      usageNotes: proposal.usageNotes,
      cefrLevel: lesson.cefrLevel,
      skill: lesson.skill,
      subskill: lesson.subskill,
      contextTags: JSON.parse(lesson.contextTagsJson || '[]'),
      focusTags: JSON.parse(lesson.focusTagsJson || '[]'),
      difficultyBand: lesson.difficultyBand,
      estimatedMinutes: lesson.estimatedMinutes,
    }).subscribe({
      next: () => {
        this.applyingFix.set(false);
        this.discardFix();
        this.expandedLessonId.set(null);
        this.loadAiReviewIssues();
      },
      error: err => {
        this.applyingFix.set(false);
        this.aiFixError.set(err?.error?.error ?? 'Failed to apply this fix.');
      },
    });
  }

  // ── Fix All with AI (all findings at once) — resolves every current finding for a Lesson in one
  // AI call, materialized server-side as a brand-new, separate Lesson (never edits the original),
  // including generating/replacing audio or image media when the fix needs it. A finding that
  // needs new video is left unresolved — no video generation provider exists. Shown expanded
  // inline, next to the faulty Lesson, until the admin confirms (replaces the original, repoints
  // every Module/Exercise link) or discards (deletes the draft). Mirrors
  // admin-exercise-audit.component.ts's own Fix All block. ───────────────────────────────────────
  fixAllTargetLessonId = signal<string | null>(null);
  fixAllProposal = signal<LessonFullFixProposal | null>(null);
  proposingFixAll = signal(false);
  confirmingFixAll = signal(false);
  discardingFixAll = signal(false);
  fixAllError = signal('');

  isFixAllTarget(item: LessonDto): boolean {
    return this.fixAllTargetLessonId() === item.id;
  }

  proposeFullFix(lesson: LessonDto): void {
    const findings = this.aiReviewFindings(lesson);
    if (findings.length === 0) return;
    this.proposingFixAll.set(true);
    this.fixAllError.set('');
    this.fixAllTargetLessonId.set(lesson.id);
    this.fixAllProposal.set(null);
    this.lessonSvc.proposeFullFix(lesson.id, findings).subscribe({
      next: proposal => {
        this.fixAllProposal.set(proposal);
        this.proposingFixAll.set(false);
      },
      error: err => {
        this.proposingFixAll.set(false);
        this.fixAllError.set(err?.error?.error ?? 'Could not generate a full fix for this Lesson.');
      },
    });
  }

  closeFixAllPanel(): void {
    this.fixAllTargetLessonId.set(null);
    this.fixAllProposal.set(null);
    this.fixAllError.set('');
  }

  confirmFullFix(lesson: LessonDto): void {
    const proposal = this.fixAllProposal();
    if (!proposal) return;
    this.confirmingFixAll.set(true);
    this.fixAllError.set('');
    this.lessonSvc.confirmFullFix(lesson.id, proposal.draftLesson.id).subscribe({
      next: () => {
        this.confirmingFixAll.set(false);
        this.closeFixAllPanel();
        this.expandedLessonId.set(null);
        this.refreshAll();
      },
      error: err => {
        this.confirmingFixAll.set(false);
        this.fixAllError.set(err?.error?.error ?? 'Failed to replace this Lesson with the fixed version.');
      },
    });
  }

  discardFullFix(lesson: LessonDto): void {
    const proposal = this.fixAllProposal();
    if (!proposal) return;
    this.discardingFixAll.set(true);
    this.fixAllError.set('');
    this.lessonSvc.discardFullFix(lesson.id, proposal.draftLesson.id).subscribe({
      next: () => {
        this.discardingFixAll.set(false);
        this.closeFixAllPanel();
      },
      error: err => {
        this.discardingFixAll.set(false);
        this.fixAllError.set(err?.error?.error ?? 'Failed to discard the proposed fix.');
      },
    });
  }

  // ── Missing core fields ("Fix All with AI" repair system) — a Lesson missing a description or
  // other required text field. "Fix with AI" asks AI to write a concise, grounded replacement for
  // just that empty field; nothing else on the Lesson changes. ─────────────────────────────────
  repairIssuesSummary = signal<IssuesSummary | null>(null);
  repairItems = signal<RepairableItemSummary[]>([]);
  repairSearch = signal('');
  repairPage = signal(1);
  repairColumns: SpAdminTableColumn[] = [
    { key: 'title', label: 'Lesson', titleColumn: true },
    { key: 'actions', label: 'Actions', width: '140px', align: 'right' },
  ];

  filteredRepairItems = computed(() => {
    const q = this.repairSearch().trim().toLowerCase();
    const rows = this.repairItems();
    return q ? rows.filter(r => r.title.toLowerCase().includes(q)) : rows;
  });
  repairTotalPages = computed(() => totalPagesFor(this.filteredRepairItems().length));
  pagedRepairItems = computed(() => paginate(this.filteredRepairItems(), this.repairPage()));

  setRepairSearch(value: string): void {
    this.repairSearch.set(value);
    this.repairPage.set(1);
  }

  loadingRepair = signal(false);

  loadRepairIssues(): void {
    this.loadingRepair.set(true);
    this.lessonSvc.issuesSummary().subscribe({
      next: summary => this.repairIssuesSummary.set(summary),
      error: () => this.repairIssuesSummary.set(null),
    });
    this.lessonSvc.listWithIssues().subscribe({
      next: items => { this.repairItems.set(items); this.loadingRepair.set(false); },
      error: () => { this.repairItems.set([]); this.loadingRepair.set(false); },
    });
  }

  fixAllWithAi(): void {
    this.bulkRepair.run({
      entityLabel: 'Lesson',
      listWithIssues: () => this.lessonSvc.listWithIssues(),
      repairOne: id => this.lessonSvc.repair(id),
      onDone: () => this.loadRepairIssues(),
    });
  }

  fixingRepairIds = signal<Set<string>>(new Set());

  isFixingRepair(item: RepairableItemSummary): boolean {
    return this.fixingRepairIds().has(item.id);
  }

  fixOneRepair(item: RepairableItemSummary): void {
    this.fixingRepairIds.update(set => new Set(set).add(item.id));
    this.lessonSvc.repair(item.id).subscribe({
      next: () => {
        this.fixingRepairIds.update(set => { const next = new Set(set); next.delete(item.id); return next; });
        this.loadRepairIssues();
      },
      error: () => {
        this.fixingRepairIds.update(set => { const next = new Set(set); next.delete(item.id); return next; });
      },
    });
  }

  // ── Content-quality mismatches (2026-08-07 Starter/A1 audit) — a Lesson's body, audio
  // transcript, or Exercise answers don't agree with each other. Deliberately advisory-only, no
  // "Fix with AI" here: a content mismatch needs a human to decide which side is actually wrong
  // (the body text? the recorded audio? the exercise's answer key?) — an automated rewrite could
  // just as easily "fix" the correct side to match the wrong one. ───────────────────────────────
  contentQualityIssues = signal<LessonContentQualityIssuesResult | null>(null);
  contentQualitySearch = signal('');
  contentQualityPage = signal(1);
  contentQualityColumns: SpAdminTableColumn[] = [
    { key: 'lessonTitle', label: 'Lesson', titleColumn: true },
    { key: 'code', label: 'Type' },
    { key: 'message', label: 'Issue' },
    { key: 'actions', label: '', width: '110px', align: 'right' },
  ];

  filteredContentQualityIssues = computed<LessonContentQualityIssue[]>(() => {
    const q = this.contentQualitySearch().trim().toLowerCase();
    const rows = this.contentQualityIssues()?.issues ?? [];
    return q ? rows.filter(r => r.lessonTitle.toLowerCase().includes(q) || r.message.toLowerCase().includes(q)) : rows;
  });
  contentQualityTotalPages = computed(() => totalPagesFor(this.filteredContentQualityIssues().length));
  pagedContentQualityIssues = computed(() => paginate(this.filteredContentQualityIssues(), this.contentQualityPage()));

  setContentQualitySearch(value: string): void {
    this.contentQualitySearch.set(value);
    this.contentQualityPage.set(1);
  }

  loadingContentQuality = signal(false);

  loadContentQualityIssues(): void {
    this.loadingContentQuality.set(true);
    this.lessonSvc.contentQualityIssues().subscribe({
      next: result => { this.contentQualityIssues.set(result); this.loadingContentQuality.set(false); },
      error: () => { this.contentQualityIssues.set(null); this.loadingContentQuality.set(false); },
    });
  }
}
