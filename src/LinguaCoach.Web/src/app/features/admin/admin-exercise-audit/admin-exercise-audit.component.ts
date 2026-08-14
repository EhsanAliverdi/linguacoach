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
import { AdminExerciseService } from '../../../core/services/admin-exercise.service';
import { AdminBulkRepairService } from '../../../core/services/admin-bulk-repair.service';
import { AdminBulkAiReviewService } from '../../../core/services/admin-bulk-ai-review.service';
import { IssuesSummary, RepairableItemSummary } from '../../../core/models/admin-repair.models';
import { ExerciseDto, ExerciseFullFixProposal } from '../../../core/models/admin-exercise.models';
import { AiReviewFinding, aiReviewFindings, aiReviewHasIssues, aiReviewVerdictTone, aiReviewSeverityTone } from '../../../core/models/ai-review.models';
import { FormioRendererComponent } from '../../../shared/formio/formio-renderer.component';

const PAGE_SIZE = 20;

function paginate<T>(items: T[], page: number): T[] {
  const start = (page - 1) * PAGE_SIZE;
  return items.slice(start, start + PAGE_SIZE);
}

function totalPagesFor(count: number): number {
  return Math.max(1, Math.ceil(count / PAGE_SIZE));
}

/**
 * 2026-08-13 — Exercise Audit, mirroring Lesson Audit's dedicated-page pattern
 * (admin-lesson-audit.component.ts). Exercise has no deterministic content-quality check of its
 * own (that cross-entity Lesson+Exercise check lives on Module Audit) — this page audits
 * Exercises only, with two sections: AI Review findings and missing core fields.
 */
@Component({
  selector: 'app-admin-exercise-audit',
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
    FormioRendererComponent,
  ],
  templateUrl: './admin-exercise-audit.component.html',
})
export class AdminExerciseAuditComponent implements OnInit {
  constructor(
    private exerciseSvc: AdminExerciseService,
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
  }

  back(): void {
    this.location.back();
  }

  openExercise(exerciseId: string): void {
    this.router.navigate(['/admin/exercises', exerciseId]);
  }

  // ── AI Review issues — every Exercise whose latest review found something (NeedsWork/Fail with
  // at least one finding). Mirrors admin-lesson-audit.component.ts's own section exactly. ───────
  loadingAiReview = signal(false);
  private allExercises: ExerciseDto[] = [];
  aiReviewExercises = signal<ExerciseDto[]>([]);
  aiReviewSearch = signal('');
  aiReviewPage = signal(1);
  aiReviewColumns: SpAdminTableColumn[] = [
    { key: 'title', label: 'Exercise', titleColumn: true },
    { key: 'verdict', label: 'Verdict' },
    { key: 'issueCount', label: 'Issues' },
    { key: 'actions', label: 'Actions', width: '140px', align: 'right' },
  ];
  readonly aiReviewVerdictTone = aiReviewVerdictTone;
  readonly aiReviewSeverityTone = aiReviewSeverityTone;

  filteredAiReviewExercises = computed(() => {
    const q = this.aiReviewSearch().trim().toLowerCase();
    const rows = this.aiReviewExercises();
    return q ? rows.filter(r => r.title.toLowerCase().includes(q)) : rows;
  });
  aiReviewTotalPages = computed(() => totalPagesFor(this.filteredAiReviewExercises().length));
  pagedAiReviewExercises = computed(() => paginate(this.filteredAiReviewExercises(), this.aiReviewPage()));

  setAiReviewSearch(value: string): void {
    this.aiReviewSearch.set(value);
    this.aiReviewPage.set(1);
  }

  loadAiReviewIssues(): void {
    this.loadingAiReview.set(true);
    this.aiReviewFindingsCache.clear();
    this.fetchAllExercises().subscribe({
      next: all => {
        this.allExercises = all;
        this.aiReviewExercises.set(all.filter(e => aiReviewHasIssues(e.aiReviewVerdict, e.aiReviewFindingsJson)));
        this.loadingAiReview.set(false);
      },
      error: () => { this.allExercises = []; this.aiReviewExercises.set([]); this.loadingAiReview.set(false); },
    });
  }

  // Pages through the list endpoint until every non-archived Exercise is collected — this audit
  // always covers everything, not a filtered/paginated subset.
  private fetchAllExercises(): Observable<ExerciseDto[]> {
    const pageSize = 200;
    const fetchPage = (page: number, acc: ExerciseDto[]): Observable<ExerciseDto[]> =>
      this.exerciseSvc.list(page, pageSize).pipe(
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
  // fix): calling the free `aiReviewFindings()` parser directly from the template's `@for` would
  // recreate a brand-new array/objects on every change-detection pass — avoided for the same reason
  // that pattern is avoided everywhere else in this file (cheap to memoize, no reason not to).
  private aiReviewFindingsCache = new Map<string, AiReviewFinding[]>();

  aiReviewFindings(item: ExerciseDto): AiReviewFinding[] {
    const cached = this.aiReviewFindingsCache.get(item.id);
    if (cached) return cached;
    const findings = aiReviewFindings(item.aiReviewFindingsJson);
    this.aiReviewFindingsCache.set(item.id, findings);
    return findings;
  }

  aiReviewHasIssues(item: ExerciseDto): boolean {
    return aiReviewHasIssues(item.aiReviewVerdict, item.aiReviewFindingsJson);
  }

  // 2026-08-14 — same memoize-by-id fix as aiReviewFindings above: this backs the "existing
  // Exercise" side of the Fix All before/after comparison, parsed fresh from the row's own
  // formSchemaJson so the admin can see exactly what they're replacing, not just the proposed
  // replacement in isolation.
  private originalSchemaCache = new Map<string, any>();

  originalSchema(item: ExerciseDto): any {
    if (this.originalSchemaCache.has(item.id)) return this.originalSchemaCache.get(item.id);
    let parsed: any = null;
    try {
      parsed = item.formSchemaJson ? JSON.parse(item.formSchemaJson) : null;
    } catch {
      parsed = null;
    }
    this.originalSchemaCache.set(item.id, parsed);
    return parsed;
  }

  // Expand-in-place, same convention as Lesson Audit's near-duplicate rows.
  expandedExerciseId = signal<string | null>(null);
  isRowExpanded = (row: unknown): boolean => (row as ExerciseDto).id === this.expandedExerciseId();

  toggleExpand(item: ExerciseDto): void {
    this.expandedExerciseId.set(this.expandedExerciseId() === item.id ? null : item.id);
    this.closeFixAllPanel();
  }

  reviewOne(item: ExerciseDto): void {
    this.bulkAiReview.run({
      targets: [{ id: item.id, title: item.title }],
      reviewOne: id => this.exerciseSvc.aiReview(id),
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
    const source = this.reviewAllSkipReviewed ? this.allExercises.filter(e => !e.aiReviewVerdict) : this.allExercises;
    this.bulkAiReview.run({
      targets: source.map(e => ({ id: e.id, title: e.title })),
      reviewOne: id => this.exerciseSvc.aiReview(id),
      onDone: () => this.loadAiReviewIssues(),
    });
  }

  // 2026-08-14 — per-finding "Fix with AI" removed for Exercise (product decision: only "Fix All
  // with AI" is offered here — it already regenerates media/audio and self-verifies, which the
  // narrower single-finding path couldn't do as reliably). See admin-exercise-detail.component.ts's
  // own history for the removed flow if it's ever needed again.

  // ── Fix All with AI (all findings at once) — resolves every current finding for an Exercise in
  // one AI call, materialized server-side as a brand-new, separate Exercise (never edits the
  // original). Shown expanded inline, next to the faulty Exercise, until the admin confirms
  // (replaces the original) or discards (deletes the draft). ────────────────────────────────────
  fixAllTargetExerciseId = signal<string | null>(null);
  fixAllProposal = signal<ExerciseFullFixProposal | null>(null);
  proposingFixAll = signal(false);
  confirmingFixAll = signal(false);
  discardingFixAll = signal(false);
  fixAllError = signal('');

  fixAllDraftSchema = computed<any>(() => {
    const json = this.fixAllProposal()?.draftExercise?.formSchemaJson;
    if (!json) return null;
    try {
      return JSON.parse(json);
    } catch {
      return null;
    }
  });

  isFixAllTarget(item: ExerciseDto): boolean {
    return this.fixAllTargetExerciseId() === item.id;
  }

  proposeFullFix(exercise: ExerciseDto): void {
    const findings = this.aiReviewFindings(exercise);
    if (findings.length === 0) return;
    this.proposingFixAll.set(true);
    this.fixAllError.set('');
    this.fixAllTargetExerciseId.set(exercise.id);
    this.fixAllProposal.set(null);
    this.exerciseSvc.proposeFullFix(exercise.id, findings).subscribe({
      next: proposal => {
        this.fixAllProposal.set(proposal);
        this.proposingFixAll.set(false);
      },
      error: err => {
        this.proposingFixAll.set(false);
        this.fixAllError.set(err?.error?.error ?? 'Could not generate a full fix for this Exercise.');
      },
    });
  }

  closeFixAllPanel(): void {
    this.fixAllTargetExerciseId.set(null);
    this.fixAllProposal.set(null);
    this.fixAllError.set('');
  }

  confirmFullFix(exercise: ExerciseDto): void {
    const proposal = this.fixAllProposal();
    if (!proposal) return;
    this.confirmingFixAll.set(true);
    this.fixAllError.set('');
    this.exerciseSvc.confirmFullFix(exercise.id, proposal.draftExercise.id).subscribe({
      next: () => {
        this.confirmingFixAll.set(false);
        this.closeFixAllPanel();
        this.expandedExerciseId.set(null);
        this.refreshAll();
      },
      error: err => {
        this.confirmingFixAll.set(false);
        this.fixAllError.set(err?.error?.error ?? 'Failed to replace this Exercise with the fixed version.');
      },
    });
  }

  discardFullFix(exercise: ExerciseDto): void {
    const proposal = this.fixAllProposal();
    if (!proposal) return;
    this.discardingFixAll.set(true);
    this.fixAllError.set('');
    this.exerciseSvc.discardFullFix(exercise.id, proposal.draftExercise.id).subscribe({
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

  // ── Missing core fields ("Fix All with AI" repair system) ──────────────────────────────────
  repairIssuesSummary = signal<IssuesSummary | null>(null);
  repairItems = signal<RepairableItemSummary[]>([]);
  repairSearch = signal('');
  repairPage = signal(1);
  repairColumns: SpAdminTableColumn[] = [
    { key: 'title', label: 'Exercise', titleColumn: true },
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
    this.exerciseSvc.issuesSummary().subscribe({
      next: summary => this.repairIssuesSummary.set(summary),
      error: () => this.repairIssuesSummary.set(null),
    });
    this.exerciseSvc.listWithIssues().subscribe({
      next: items => { this.repairItems.set(items); this.loadingRepair.set(false); },
      error: () => { this.repairItems.set([]); this.loadingRepair.set(false); },
    });
  }

  fixAllWithAi(): void {
    this.bulkRepair.run({
      entityLabel: 'Exercise',
      listWithIssues: () => this.exerciseSvc.listWithIssues(),
      repairOne: id => this.exerciseSvc.repair(id),
      onDone: () => this.loadRepairIssues(),
    });
  }

  fixingRepairIds = signal<Set<string>>(new Set());

  isFixingRepair(item: RepairableItemSummary): boolean {
    return this.fixingRepairIds().has(item.id);
  }

  fixOneRepair(item: RepairableItemSummary): void {
    this.fixingRepairIds.update(set => new Set(set).add(item.id));
    this.exerciseSvc.repair(item.id).subscribe({
      next: () => {
        this.fixingRepairIds.update(set => { const next = new Set(set); next.delete(item.id); return next; });
        this.loadRepairIssues();
      },
      error: () => {
        this.fixingRepairIds.update(set => { const next = new Set(set); next.delete(item.id); return next; });
      },
    });
  }
}
