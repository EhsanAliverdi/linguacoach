import { Component, OnInit, computed, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router } from '@angular/router';
import { AdminExerciseService } from '../../../core/services/admin-exercise.service';
import { LessonPdfExportService } from '../../../core/services/lesson-pdf-export.service';
import { ExerciseDto, ExercisePreviewSubmitResult, ExerciseFullFixProposal } from '../../../core/models/admin-exercise.models';
import { DiagnosticIssue } from '../../../core/models/admin-repair.models';
import {
  AiReviewFinding,
  AiReviewResult,
  normalizeAiReviewFinding,
  aiReviewVerdictTone,
  aiReviewSeverityTone,
} from '../../../core/models/ai-review.models';
import { FormioRendererComponent } from '../../../shared/formio/formio-renderer.component';
import { isNumberableQuestion } from '../../../shared/formio/quiz-scoring-rule.model';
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
  SpAdminPageBodyComponent,
  SpAdminPageHeaderComponent,
  SpAdminSectionHeaderComponent,
  SpAdminTaxonomyBadgeComponent,
  SpAdminTextareaComponent,
  SpAdminToggleComponent,
} from '../../../design-system/admin';

/** One scored question, ready to render as its own card under "Answer key" — merges the backend's
 *  ScoringRulesJson (component key → rule) with the matching Form.io component from
 *  FormSchemaJson (for a human prompt and option labels), so option *values* like "q1_opt_0" show
 *  as their actual option text instead of an internal id. */
interface AnswerKeyQuestion {
  key: string;
  prompt: string;
  questionNumber: number | null;
  kind: string;
  correctAnswerLabels: string[];
  points: number;
  correctFeedback: string;
  incorrectFeedback: string;
  optionFeedback: { optionLabel: string; feedback: string }[];
}

interface FormComponentMeta {
  label: string;
  values: { value: string; label: string }[];
  /** 1-based, in the same order + counting rule as FormioRendererComponent.numberQuestions() —
   *  every scorable type counts as one question each, except gapFillCloze, where each blank counts
   *  as its own question (see GapFillClozeComponent.numberBlanks()). Lets the Answer key list use
   *  the same "Question N" an admin sees stamped on the rendered form, instead of e.g. a
   *  gapFillCloze blank's own raw key ("answer_0") or (worse) the whole cloze passage's template
   *  text repeated once per blank. */
  questionNumber: number;
}

/** Walks a Form.io schema (radio/select/selectboxes/checkbox/textfield/textarea/gapFillCloze/
 *  reorder-datagrid, recursing into panel/columns/table/wizard containers) collecting each
 *  component's label, option list, and question number, keyed by component key — same container
 *  shape FormIoQuizAnnotationCodec walks server-side. Numbering rule kept in sync with
 *  isNumberableQuestion (shared with the renderer/builder's own DOM numbering). */
function parseFormComponents(schemaJson: string | null | undefined): Map<string, FormComponentMeta> {
  const result = new Map<string, FormComponentMeta>();
  if (!schemaJson) return result;
  let schema: any;
  try {
    schema = JSON.parse(schemaJson);
  } catch {
    return result;
  }

  let questionNumber = 0;
  const containerProps = ['components', 'columns', 'rows'];
  const walkArray = (nodes: unknown): void => {
    if (!Array.isArray(nodes)) return;
    for (const node of nodes) walkComponent(node);
  };
  const walkComponent = (component: any): void => {
    if (!component || typeof component !== 'object') return;
    if (typeof component.key === 'string' && isNumberableQuestion(component)) {
      questionNumber++;
      // A reorder datagrid's "options" are its own shuffled rows (itemId → displayed text),
      // needed to resolve a correctOrder id list into readable words later.
      const values = component.type === 'datagrid' && Array.isArray(component.defaultValue)
        ? component.defaultValue.map((row: any) => ({ value: String(row.itemId), label: String(row.text ?? row.itemId) }))
        : Array.isArray(component.values)
          ? component.values.map((v: any) => ({ value: String(v.value), label: v.label ?? String(v.value) }))
          : [];
      result.set(component.key, {
        label: component.label || component.title || component.key,
        values,
        questionNumber,
      });
    }
    // gapFillCloze scores per-blank (each blank is its own top-level submission key, not the
    // gapFillCloze component's own key — see FormIoQuizAnnotationCodec.SplitGapFillClozeBlanks),
    // so each blank needs its own entry (and its own question number) here too.
    if (component.type === 'gapFillCloze' && Array.isArray(component.blanks)) {
      for (const blank of component.blanks) {
        if (typeof blank?.key === 'string') {
          questionNumber++;
          result.set(blank.key, { label: `Question ${questionNumber}`, values: [], questionNumber });
        }
      }
    }
    // A reorder datagrid's own `components` are its row-cell templates (e.g. the hidden itemId
    // + disabled textfield/textarea reorder_words/reorder_paragraphs use), not sibling questions
    // — the datagrid itself was already counted as one question above. Recursing into them here
    // matched textfield/textarea against isNumberableQuestion and numbered every word/paragraph
    // cell too. Skip descending into a datagrid entirely.
    if (component.type === 'datagrid') return;
    for (const prop of containerProps) {
      const arr = component[prop];
      if (!Array.isArray(arr)) continue;
      for (const child of arr) {
        if (!child || typeof child !== 'object') continue;
        if (Array.isArray(child.components)) walkArray(child.components);
        else if (child.type) walkComponent(child);
      }
    }
  };
  walkArray(schema?.components);
  return result;
}

function optionLabel(meta: FormComponentMeta | undefined, value: string): string {
  return meta?.values.find(v => v.value === value)?.label ?? value;
}

/** 2026-08-13 — real ScoringRulesJson exists in both PascalCase (ExerciseGenerationService/
 *  AiExerciseGenerationService serialize with no camelCase options — the C# record's own property
 *  names) and camelCase (anything saved through the Quiz tab, via IFormIoQuizSchemaSplitter).
 *  Same case-insensitive-property fix as the backend's FormIoQuizAnnotationCodec.ParseScoringRules
 *  — plain `obj.components`/`rule.correctAnswer` property access here is case-sensitive in JS and
 *  silently misses every PascalCase document, which is what made every generated Exercise's
 *  Answer key fall back to "Could not be parsed for display" despite valid data. */
function ci<T = any>(obj: any, key: string): T | undefined {
  if (!obj || typeof obj !== 'object') return undefined;
  if (key in obj) return obj[key];
  const lower = key.toLowerCase();
  const match = Object.keys(obj).find(k => k.toLowerCase() === lower);
  return match !== undefined ? obj[match] : undefined;
}

function parseScoringRules(scoringRulesJson: string | null | undefined, formSchemaJson: string | null | undefined): AnswerKeyQuestion[] {
  if (!scoringRulesJson) return [];
  let doc: any;
  try {
    doc = JSON.parse(scoringRulesJson);
  } catch {
    return [];
  }
  const components = ci<Record<string, any>>(doc, 'components') ?? {};
  const formMeta = parseFormComponents(formSchemaJson);

  const questions = Object.entries<any>(components).map(([key, rawRule]) => {
    const meta = formMeta.get(key);
    const rule = {
      kind: ci<string>(rawRule, 'kind'),
      correctAnswer: ci<string>(rawRule, 'correctAnswer'),
      correctAnswers: ci<string[]>(rawRule, 'correctAnswers'),
      correctOrder: ci<string[]>(rawRule, 'correctOrder'),
      points: ci<number>(rawRule, 'points'),
      correctFeedback: ci<string>(rawRule, 'correctFeedback'),
      incorrectFeedback: ci<string>(rawRule, 'incorrectFeedback'),
      optionFeedback: ci<Record<string, string>>(rawRule, 'optionFeedback'),
    };
    // ordered_sequence (reorder datagrid) has neither correctAnswer nor correctAnswers — its
    // answer is a sequence of item ids, resolved through the same option-label map (built from
    // the datagrid's own rows in parseFormComponents) to show the actual words in order.
    const rawAnswers: string[] = rule.correctAnswer !== undefined && rule.correctAnswer !== null
      ? [String(rule.correctAnswer)]
      : Array.isArray(rule.correctAnswers) ? rule.correctAnswers.map(String)
      : Array.isArray(rule.correctOrder) ? rule.correctOrder.map(String)
      : [];
    const optionFeedback: { optionLabel: string; feedback: string }[] = rule.optionFeedback && typeof rule.optionFeedback === 'object'
      ? Object.entries<string>(rule.optionFeedback).map(([value, feedback]) => ({ optionLabel: optionLabel(meta, value), feedback }))
      : [];
    // Prefix with the question number wherever we have one (matches the rendered form's own
    // top-left number badge — FormioRendererComponent.numberQuestions()); gapFillCloze blanks
    // already got "Question N" as their whole label (parseFormComponents), since the raw template
    // text repeated once per blank was the actual complaint this replaced.
    const prompt = meta ? (meta.label.startsWith('Question ') ? meta.label : `${meta.questionNumber}. ${meta.label}`) : key;

    return {
      key,
      prompt,
      questionNumber: meta?.questionNumber ?? null,
      kind: rule.kind ?? '—',
      correctAnswerLabels: rawAnswers.length > 0 ? rawAnswers.map(v => optionLabel(meta, v)) : ['—'],
      points: rule?.points ?? 1,
      correctFeedback: rule?.correctFeedback ?? '',
      incorrectFeedback: rule?.incorrectFeedback ?? '',
      optionFeedback,
    };
  });

  // Same left-to-right/top-to-bottom order the rendered form shows its questions in — the raw
  // ScoringRulesJson dictionary's own key order doesn't reliably match that.
  return questions.sort((a, b) => (a.questionNumber ?? Number.MAX_SAFE_INTEGER) - (b.questionNumber ?? Number.MAX_SAFE_INTEGER));
}

function parseJsonArray(json: string | null | undefined): string[] {
  if (!json) return [];
  try {
    const parsed = JSON.parse(json);
    return Array.isArray(parsed) ? parsed.filter(v => typeof v === 'string') : [];
  } catch {
    return [];
  }
}

/**
 * Phase K4 — Exercise detail as its own routed page (/admin/exercises/:id), replacing the old
 * in-place slide-in drawer.
 *
 * Phase K5 — removed the manual "Generate Module" action (Modules are now created/extended
 * automatically whenever Exercises are generated from a Lesson — see AdminLessonDetailComponent).
 * Added admin Edit — AI-generated Exercise content is not immutable.
 *
 * 2026-08-12 — redesigned to mirror admin-lesson-detail's card layout (sp-admin-card +
 * sp-admin-section-header, classification grid, header-driven Review & status actions, a reason
 * modal for Reject) instead of the older flat sp-admin-section-card blocks. Also now surfaces
 * Context/Focus tags, which existed on ExerciseDto but were never rendered here.
 */
@Component({
  selector: 'app-admin-exercise-detail',
  standalone: true,
  imports: [
    CommonModule,
    FormsModule,
    SpAdminAlertComponent,
    SpAdminBadgeComponent,
    SpAdminButtonComponent,
    SpAdminCardComponent,
    SpAdminErrorStateComponent,
    SpAdminFormFieldComponent,
    SpAdminHelpIconComponent,
    SpAdminLoadingStateComponent,
    SpAdminModalComponent,
    SpAdminPageBodyComponent,
    SpAdminPageHeaderComponent,
    SpAdminSectionHeaderComponent,
    SpAdminTaxonomyBadgeComponent,
    SpAdminTextareaComponent,
    SpAdminToggleComponent,
    FormioRendererComponent,
  ],
  templateUrl: './admin-exercise-detail.component.html',
})
export class AdminExerciseDetailComponent implements OnInit {
  itemId = '';
  item = signal<ExerciseDto | null>(null);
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

  parsedSchema = signal<any>(null);

  // ── Phase K7 — Preview as Student modal ─────────────────────────────────
  previewModalOpen = signal(false);
  previewSubmitting = signal(false);
  previewError = signal('');
  previewResult = signal<ExercisePreviewSubmitResult | null>(null);

  // ── Phase K8 — "Fix with AI" repair ──────────────────────────────────────
  issues = signal<DiagnosticIssue[]>([]);
  repairing = signal(false);
  repairSuccess = signal('');
  repairError = signal('');

  // ── AI Review (2026-08-13) — on-demand audit of content/media/structure/style/pedagogy,
  // mirroring admin-lesson-detail.component.ts's own AI Review section exactly. ────────────────
  aiReviewOpen = signal(false);
  aiReviewing = signal(false);
  aiReviewError = signal('');
  aiReviewResult = signal<AiReviewResult | null>(null);
  readonly aiReviewVerdictTone = aiReviewVerdictTone;
  readonly aiReviewSeverityTone = aiReviewSeverityTone;

  // 2026-08-14 — per-finding "Fix with AI" removed (product decision: only "Fix All with AI" is
  // offered for Exercises — it already regenerates media/audio and self-verifies, which the
  // narrower single-finding path couldn't do as reliably). See fixAllProposal et al. below.

  constructor(
    private exerciseSvc: AdminExerciseService,
    private route: ActivatedRoute,
    private router: Router,
    private pdfExportSvc: LessonPdfExportService,
  ) {}

  ngOnInit(): void {
    this.itemId = this.route.snapshot.paramMap.get('id') ?? '';
    if (!this.itemId) return;
    this.load();
  }

  load(): void {
    this.loading.set(true);
    this.error.set('');
    this.exerciseSvc.get(this.itemId).subscribe({
      next: item => {
        this.item.set(item);
        this.loading.set(false);
        this.rejectReasonDraft = '';
        try {
          this.parsedSchema.set(item.formSchemaJson ? JSON.parse(item.formSchemaJson) : null);
        } catch {
          this.parsedSchema.set(null);
        }
      },
      error: err => { this.loading.set(false); this.error.set(err.error?.error ?? 'Could not load this Exercise.'); },
    });
    this.exerciseSvc.diagnose(this.itemId).subscribe({
      next: issues => this.issues.set(issues),
      error: () => this.issues.set([]),
    });
  }

  get autoFixableIssues(): DiagnosticIssue[] {
    return this.issues().filter(i => i.autoFixable);
  }

  fixWithAi(): void {
    this.repairing.set(true);
    this.repairError.set('');
    this.repairSuccess.set('');
    this.exerciseSvc.repair(this.itemId).subscribe({
      next: result => {
        this.repairing.set(false);
        this.repairSuccess.set(`Fixed ${result.issuesFixed.length} issue(s)` + (result.providerName ? ` using ${result.providerName}/${result.modelName}.` : '.'));
        this.load();
      },
      error: err => { this.repairing.set(false); this.repairError.set(err.error?.error ?? 'Could not repair this Exercise.'); },
    });
  }

  backToList(): void {
    this.router.navigateByUrl('/admin/exercises');
  }

  // 2026-08-13 — mirrors admin-lesson-detail.component.ts's own exportPdf(), client-side via
  // pdf-lib, no backend endpoint needed.
  async exportPdf(exercise: ExerciseDto): Promise<void> {
    this.exportingPdf.set(true);
    this.actionError.set('');
    try {
      await this.pdfExportSvc.exportExercise(exercise);
    } catch (err) {
      this.actionError.set('Failed to export this Exercise as a PDF. ' + (err instanceof Error ? err.message : ''));
    } finally {
      this.exportingPdf.set(false);
    }
  }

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
    this.exerciseSvc.setManuallyReviewed(item.id, value).subscribe({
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
    this.exerciseSvc.approve(item.id).subscribe({
      next: updated => {
        this.approving.set(false);
        this.item.set(updated);
        this.actionSuccess.set('Exercise approved.');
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
    this.exerciseSvc.reject(item.id, this.rejectReasonDraft.trim()).subscribe({
      next: updated => {
        this.rejecting.set(false);
        this.item.set(updated);
        this.actionSuccess.set('Exercise rejected.');
        this.rejectModalOpen.set(false);
      },
      error: err => { this.rejecting.set(false); this.actionError.set(err.error?.error ?? 'Could not reject.'); },
    });
  }

  contextTagsFor(item: ExerciseDto): string[] { return parseJsonArray(item.contextTagsJson); }
  focusTagsFor(item: ExerciseDto): string[] { return parseJsonArray(item.focusTagsJson); }

  // ── Answer key (2026-08-13) — one styled card per scored question instead of a flat table or
  // raw JSON, merging ScoringRulesJson with the matching Form.io component (for its prompt text
  // and option labels) via parseScoringRules() above. Falls back to the raw <pre> block in the
  // template if this ever returns empty for a non-empty scoringRulesJson (malformed/legacy shape).
  answerKeyQuestions = computed<AnswerKeyQuestion[]>(() =>
    parseScoringRules(this.item()?.scoringRulesJson, this.item()?.formSchemaJson));

  // Runs a fresh review. Shows the freshly-returned result immediately (no need to re-fetch the
  // Exercise), but also reloads it so its saved aiReview* fields (used by openLastAiReview()
  // below) reflect this run without a page refresh.
  runAiReview(exerciseId: string): void {
    this.aiReviewing.set(true);
    this.aiReviewError.set('');
    this.exerciseSvc.aiReview(exerciseId).subscribe({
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

  // Shows the Exercise's already-saved latest review (no new AI call) — the same shape as a
  // fresh run, reconstructed from the Exercise's own aiReview* fields.
  openLastAiReview(exercise: ExerciseDto): void {
    if (!exercise.aiReviewVerdict || !exercise.aiReviewFindingsJson) return;
    let findings: AiReviewFinding[] = [];
    try {
      findings = JSON.parse(exercise.aiReviewFindingsJson).map(normalizeAiReviewFinding);
    } catch {
      findings = [];
    }
    this.aiReviewResult.set({
      verdict: exercise.aiReviewVerdict as AiReviewResult['verdict'],
      findings,
      provider: exercise.aiReviewProvider ?? 'unknown',
      model: exercise.aiReviewModel,
      reviewedAtUtc: exercise.aiReviewedAtUtc ?? '',
    });
    this.aiReviewOpen.set(true);
  }

  closeAiReview(): void {
    this.aiReviewOpen.set(false);
    this.closeFixAllPanel();
  }

  // ── Fix All with AI (2026-08-14) — resolves every current finding in one AI call, materialized
  // server-side as a brand-new, separate Exercise (never edits this one). Shown expanded inline in
  // the AI Review modal, same before/after comparison + self-verification the Exercise Audit page
  // uses (admin-exercise-audit.component.ts), until the admin confirms (replaces this Exercise —
  // navigates to the replacement's own detail page) or discards (deletes the draft). ─────────────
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

  proposeFullFix(): void {
    const exercise = this.item();
    const findings = this.aiReviewResult()?.findings ?? [];
    if (!exercise || findings.length === 0) return;
    this.proposingFixAll.set(true);
    this.fixAllError.set('');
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
    this.fixAllProposal.set(null);
    this.fixAllError.set('');
  }

  confirmFullFix(): void {
    const exercise = this.item();
    const proposal = this.fixAllProposal();
    if (!exercise || !proposal) return;
    this.confirmingFixAll.set(true);
    this.fixAllError.set('');
    this.exerciseSvc.confirmFullFix(exercise.id, proposal.draftExercise.id).subscribe({
      next: replacement => {
        this.confirmingFixAll.set(false);
        this.closeFixAllPanel();
        this.closeAiReview();
        this.actionSuccess.set('This Exercise was replaced with the fixed version.');
        // The old Exercise is now archived under its old id — jump straight to the replacement's
        // own detail page instead of reloading a now-archived row.
        this.itemId = replacement.id;
        this.router.navigate(['/admin/exercises', replacement.id], { replaceUrl: true });
        this.load();
      },
      error: err => {
        this.confirmingFixAll.set(false);
        this.fixAllError.set(err?.error?.error ?? 'Failed to replace this Exercise with the fixed version.');
      },
    });
  }

  discardFullFix(): void {
    const exercise = this.item();
    const proposal = this.fixAllProposal();
    if (!exercise || !proposal) return;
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

  goToLesson(lessonId: string): void {
    this.router.navigate(['/admin/lesson-library', lessonId]);
  }

  goToEdit(): void {
    this.router.navigateByUrl(`/admin/exercises/${this.itemId}/edit`);
  }

  deleteItem(): void {
    this.archiving.set(true);
    this.actionError.set('');
    this.exerciseSvc.archive([this.itemId]).subscribe({
      next: () => { this.archiving.set(false); this.backToList(); },
      error: err => { this.archiving.set(false); this.actionError.set(err.error?.error ?? 'Could not delete this Exercise.'); },
    });
  }

  restoreItem(): void {
    this.archiving.set(true);
    this.actionError.set('');
    this.exerciseSvc.unarchive([this.itemId]).subscribe({
      next: () => { this.archiving.set(false); this.load(); },
      error: err => { this.archiving.set(false); this.actionError.set(err.error?.error ?? 'Could not restore this Exercise.'); },
    });
  }

  openPreview(): void {
    this.previewError.set('');
    this.previewResult.set(null);
    this.previewModalOpen.set(true);
  }

  closePreview(): void {
    this.previewModalOpen.set(false);
  }

  onPreviewSubmit(answers: Record<string, unknown>): void {
    this.previewSubmitting.set(true);
    this.previewError.set('');
    this.exerciseSvc.previewSubmit(this.itemId, { answers }).subscribe({
      next: result => {
        this.previewSubmitting.set(false);
        this.previewResult.set(result);
      },
      error: err => {
        this.previewSubmitting.set(false);
        this.previewError.set(err.error?.error ?? 'Could not score the preview submission.');
      },
    });
  }
}
