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
import { AdminModuleService } from '../../../core/services/admin-module.service';
import { AdminBulkRepairService } from '../../../core/services/admin-bulk-repair.service';
import { AdminBulkAiReviewService } from '../../../core/services/admin-bulk-ai-review.service';
import { IssuesSummary, RepairableItemSummary } from '../../../core/models/admin-repair.models';
import { ModuleContentQualityIssue, ModuleContentQualityIssuesResult, ModuleDto, ModuleAiFixProposal } from '../../../core/models/admin-module.models';
import { AiReviewFinding, aiReviewFindings, aiReviewHasIssues, aiReviewVerdictTone, aiReviewSeverityTone } from '../../../core/models/ai-review.models';

const PAGE_SIZE = 20;

function paginate<T>(items: T[], page: number): T[] {
  const start = (page - 1) * PAGE_SIZE;
  return items.slice(start, start + PAGE_SIZE);
}

function totalPagesFor(count: number): number {
  return Math.max(1, Math.ceil(count / PAGE_SIZE));
}

/**
 * 2026-08-13 — Module Audit, mirroring Lesson Audit's dedicated-page pattern
 * (admin-lesson-audit.component.ts). Module has no AI-review capability of its own, but it IS the
 * entity that bundles Lessons and Exercises together — so the one legitimately cross-entity check
 * (an Exercise's answer key not traceable to its linked Lesson's audio transcript) lives here,
 * scoped strictly to Lesson+Exercise pairs actually linked into the same Module. Two sections:
 * missing core fields (Module's own repair issues) and this content-quality section.
 */
@Component({
  selector: 'app-admin-module-audit',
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
  ],
  templateUrl: './admin-module-audit.component.html',
})
export class AdminModuleAuditComponent implements OnInit {
  constructor(
    private moduleSvc: AdminModuleService,
    public bulkRepair: AdminBulkRepairService,
    public bulkAiReview: AdminBulkAiReviewService,
    private router: Router,
    private location: Location,
  ) {}

  ngOnInit(): void {
    this.refreshAll();
  }

  refreshAll(): void {
    this.loadAiReviewIssues();
    this.loadRepairIssues();
    this.loadContentQualityIssues();
  }

  back(): void {
    this.location.back();
  }

  openModule(moduleId: string): void {
    this.router.navigate(['/admin/modules', moduleId]);
  }

  openLesson(lessonId: string): void {
    this.router.navigate(['/admin/lesson-library', lessonId]);
  }

  openExercise(exerciseId: string): void {
    this.router.navigate(['/admin/exercises', exerciseId]);
  }

  // ── AI Review issues — every Module whose latest review found something (NeedsWork/Fail with
  // at least one finding). Mirrors admin-lesson-audit.component.ts's own section exactly. ───────
  loadingAiReview = signal(false);
  private allModules: ModuleDto[] = [];
  aiReviewModules = signal<ModuleDto[]>([]);
  aiReviewSearch = signal('');
  aiReviewPage = signal(1);
  aiReviewColumns: SpAdminTableColumn[] = [
    { key: 'title', label: 'Module', titleColumn: true },
    { key: 'verdict', label: 'Verdict' },
    { key: 'issueCount', label: 'Issues' },
    { key: 'actions', label: 'Actions', width: '140px', align: 'right' },
  ];
  readonly aiReviewVerdictTone = aiReviewVerdictTone;
  readonly aiReviewSeverityTone = aiReviewSeverityTone;

  filteredAiReviewModules = computed(() => {
    const q = this.aiReviewSearch().trim().toLowerCase();
    const rows = this.aiReviewModules();
    return q ? rows.filter(r => r.title.toLowerCase().includes(q)) : rows;
  });
  aiReviewTotalPages = computed(() => totalPagesFor(this.filteredAiReviewModules().length));
  pagedAiReviewModules = computed(() => paginate(this.filteredAiReviewModules(), this.aiReviewPage()));

  setAiReviewSearch(value: string): void {
    this.aiReviewSearch.set(value);
    this.aiReviewPage.set(1);
  }

  loadAiReviewIssues(): void {
    this.loadingAiReview.set(true);
    this.aiReviewFindingsCache.clear();
    this.fetchAllModules().subscribe({
      next: all => {
        this.allModules = all;
        this.aiReviewModules.set(all.filter(m => aiReviewHasIssues(m.aiReviewVerdict, m.aiReviewFindingsJson)));
        this.loadingAiReview.set(false);
      },
      error: () => { this.allModules = []; this.aiReviewModules.set([]); this.loadingAiReview.set(false); },
    });
  }

  // Pages through the list endpoint until every non-archived Module is collected — this audit
  // always covers everything, not a filtered/paginated subset.
  private fetchAllModules(): Observable<ModuleDto[]> {
    const pageSize = 200;
    const fetchPage = (page: number, acc: ModuleDto[]): Observable<ModuleDto[]> =>
      this.moduleSvc.list(page, pageSize).pipe(
        concatMap(result => {
          const combined = [...acc, ...result.items];
          return result.items.length === 0 || combined.length >= result.totalCount
            ? of(combined)
            : fetchPage(page + 1, combined);
        }),
      );
    return fetchPage(1, []);
  }

  // 2026-08-13 — memoized by id (see admin-lesson-audit.component.ts's own comment on this same
  // fix): calling the free `aiReviewFindings()` parser directly from the template's `@for`
  // recreated a brand-new array/objects on every change-detection pass, breaking the
  // `aiFixTargetFinding() === f` reference check the "Proposed fix" panel depends on — the fix
  // call to the backend succeeded, but the panel could never re-find itself afterward.
  private aiReviewFindingsCache = new Map<string, AiReviewFinding[]>();

  aiReviewFindings(item: ModuleDto): AiReviewFinding[] {
    const cached = this.aiReviewFindingsCache.get(item.id);
    if (cached) return cached;
    const findings = aiReviewFindings(item.aiReviewFindingsJson);
    this.aiReviewFindingsCache.set(item.id, findings);
    return findings;
  }

  aiReviewHasIssues(item: ModuleDto): boolean {
    return aiReviewHasIssues(item.aiReviewVerdict, item.aiReviewFindingsJson);
  }

  // Expand-in-place, same convention as Lesson Audit's near-duplicate rows.
  expandedModuleId = signal<string | null>(null);
  isAiReviewRowExpanded = (row: unknown): boolean => (row as ModuleDto).id === this.expandedModuleId();

  toggleAiReviewExpand(item: ModuleDto): void {
    this.expandedModuleId.set(this.expandedModuleId() === item.id ? null : item.id);
    this.discardFix();
  }

  reviewOne(item: ModuleDto): void {
    this.bulkAiReview.run({
      targets: [{ id: item.id, title: item.title }],
      reviewOne: id => this.moduleSvc.aiReview(id),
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
    const source = this.reviewAllSkipReviewed ? this.allModules.filter(m => !m.aiReviewVerdict) : this.allModules;
    this.bulkAiReview.run({
      targets: source.map(m => ({ id: m.id, title: m.title })),
      reviewOne: id => this.moduleSvc.aiReview(id),
      onDone: () => this.loadAiReviewIssues(),
    });
  }

  // ── Fix with AI (per finding) — same preview-then-apply flow as the Module detail page. ──────
  aiFixTargetFinding = signal<AiReviewFinding | null>(null);
  aiFixProposal = signal<ModuleAiFixProposal | null>(null);
  proposingFix = signal(false);
  applyingFix = signal(false);
  aiFixError = signal('');

  proposeFix(module: ModuleDto, finding: AiReviewFinding): void {
    this.proposingFix.set(true);
    this.aiFixError.set('');
    this.aiFixTargetFinding.set(finding);
    this.moduleSvc.proposeAiFix(module.id, finding).subscribe({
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

  applyFix(module: ModuleDto): void {
    const proposal = this.aiFixProposal();
    if (!proposal) return;
    this.applyingFix.set(true);
    this.aiFixError.set('');
    this.moduleSvc.update(module.id, {
      title: proposal.title,
      description: proposal.description ?? module.description,
      cefrLevel: module.cefrLevel,
      skill: module.skill,
      subskill: module.subskill,
      contextTags: this.parseJsonArray(module.contextTagsJson),
      focusTags: this.parseJsonArray(module.focusTagsJson),
      difficultyBand: module.difficultyBand,
      estimatedMinutes: module.estimatedMinutes,
      feedbackPlanJson: proposal.feedbackPlanJson ?? module.feedbackPlanJson,
    }).subscribe({
      next: () => {
        this.applyingFix.set(false);
        this.discardFix();
        this.expandedModuleId.set(null);
        this.loadAiReviewIssues();
      },
      error: err => {
        this.applyingFix.set(false);
        this.aiFixError.set(err?.error?.error ?? 'Failed to apply this fix.');
      },
    });
  }

  private parseJsonArray(json: string | null | undefined): string[] {
    if (!json) return [];
    try {
      const parsed = JSON.parse(json);
      return Array.isArray(parsed) ? parsed.filter(v => typeof v === 'string') : [];
    } catch {
      return [];
    }
  }

  // ── Missing core fields ("Fix All with AI" repair system) ──────────────────────────────────
  repairIssuesSummary = signal<IssuesSummary | null>(null);
  repairItems = signal<RepairableItemSummary[]>([]);
  repairSearch = signal('');
  repairPage = signal(1);
  repairColumns: SpAdminTableColumn[] = [
    { key: 'title', label: 'Module', titleColumn: true },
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
    this.moduleSvc.issuesSummary().subscribe({
      next: summary => this.repairIssuesSummary.set(summary),
      error: () => this.repairIssuesSummary.set(null),
    });
    this.moduleSvc.listWithIssues().subscribe({
      next: items => { this.repairItems.set(items); this.loadingRepair.set(false); },
      error: () => { this.repairItems.set([]); this.loadingRepair.set(false); },
    });
  }

  fixAllWithAi(): void {
    this.bulkRepair.run({
      entityLabel: 'Module',
      listWithIssues: () => this.moduleSvc.listWithIssues(),
      repairOne: id => this.moduleSvc.repair(id),
      onDone: () => this.loadRepairIssues(),
    });
  }

  fixingRepairIds = signal<Set<string>>(new Set());

  isFixingRepair(item: RepairableItemSummary): boolean {
    return this.fixingRepairIds().has(item.id);
  }

  fixOneRepair(item: RepairableItemSummary): void {
    this.fixingRepairIds.update(set => new Set(set).add(item.id));
    this.moduleSvc.repair(item.id).subscribe({
      next: () => {
        this.fixingRepairIds.update(set => { const next = new Set(set); next.delete(item.id); return next; });
        this.loadRepairIssues();
      },
      error: () => {
        this.fixingRepairIds.update(set => { const next = new Set(set); next.delete(item.id); return next; });
      },
    });
  }

  // ── Content-quality mismatches (relocated from Lesson Audit, 2026-08-13) — advisory only, no
  // "Fix with AI": a human needs to decide which side is actually wrong. ─────────────────────────
  contentQualityIssues = signal<ModuleContentQualityIssuesResult | null>(null);
  contentQualitySearch = signal('');
  contentQualityPage = signal(1);
  contentQualityColumns: SpAdminTableColumn[] = [
    { key: 'moduleTitle', label: 'Module', titleColumn: true },
    { key: 'lessonTitle', label: 'Lesson' },
    { key: 'exerciseTitle', label: 'Exercise' },
    { key: 'code', label: 'Type' },
    { key: 'message', label: 'Issue' },
  ];

  filteredContentQualityIssues = computed<ModuleContentQualityIssue[]>(() => {
    const q = this.contentQualitySearch().trim().toLowerCase();
    const rows = this.contentQualityIssues()?.issues ?? [];
    return q
      ? rows.filter(r =>
          r.moduleTitle.toLowerCase().includes(q) ||
          r.lessonTitle.toLowerCase().includes(q) ||
          r.exerciseTitle.toLowerCase().includes(q) ||
          r.message.toLowerCase().includes(q))
      : rows;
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
    this.moduleSvc.contentQualityIssues().subscribe({
      next: result => { this.contentQualityIssues.set(result); this.loadingContentQuality.set(false); },
      error: () => { this.contentQualityIssues.set(null); this.loadingContentQuality.set(false); },
    });
  }
}
