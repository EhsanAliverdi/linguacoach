import { Injectable } from '@angular/core';
import { HttpClient, HttpParams } from '@angular/common/http';
import { Observable } from 'rxjs';
import { environment } from '../../../environments/environment';
import {
  ExerciseDto,
  ExerciseListResult,
  GenerateActivityFromLessonRequestBody,
  GenerateExerciseResult,
  UpdateExerciseRequestBody,
  GenerateActivitiesFromLessonRequestBody,
  GenerateActivitiesFromLessonResult,
  ExerciseArchiveResult,
  ExercisePreviewSubmitRequestBody,
  ExercisePreviewSubmitResult,
  ExerciseRepairResult,
  ExerciseAiFixProposal,
  ExerciseAiFixAudioPreview,
  ExerciseAiFixAudioConfirmRequest,
  ExerciseFullFixProposal,
  ImportExerciseRequestBody,
  ImportExerciseResult,
  LessonExercisesExportJson,
  ImportExercisesBatchRequestBody,
  ImportExercisesBatchResult,
} from '../models/admin-exercise.models';
import { DiagnosticIssue, IssuesSummary, BulkRepairResult, RepairableItemSummary } from '../models/admin-repair.models';
import { AiReviewFinding, AiReviewResult } from '../models/ai-review.models';

@Injectable({ providedIn: 'root' })
export class AdminExerciseService {
  private readonly base = `${environment.apiUrl}/admin/exercises`;

  constructor(private http: HttpClient) {}

  list(
    page: number, pageSize: number, status?: string, activityType?: string, rendererType?: string,
    cefrLevel?: string, skill?: string, subskill?: string, contextTag?: string, focusTag?: string,
    difficultyBand?: number, lessonId?: string, search?: string, manuallyReviewed?: boolean,
  ): Observable<ExerciseListResult> {
    let params = new HttpParams().set('page', page).set('pageSize', pageSize);
    if (status && status !== 'all') params = params.set('status', status);
    if (activityType && activityType !== 'all') params = params.set('activityType', activityType);
    if (rendererType && rendererType !== 'all') params = params.set('rendererType', rendererType);
    if (cefrLevel && cefrLevel !== 'all') params = params.set('cefrLevel', cefrLevel);
    if (skill) params = params.set('skill', skill);
    if (subskill) params = params.set('subskill', subskill);
    if (contextTag) params = params.set('contextTag', contextTag);
    if (focusTag) params = params.set('focusTag', focusTag);
    if (difficultyBand !== undefined && difficultyBand !== null) params = params.set('difficultyBand', difficultyBand);
    if (lessonId) params = params.set('lessonId', lessonId);
    if (search) params = params.set('search', search);
    if (manuallyReviewed !== undefined && manuallyReviewed !== null) params = params.set('manuallyReviewed', manuallyReviewed);
    return this.http.get<ExerciseListResult>(this.base, { params });
  }

  get(id: string): Observable<ExerciseDto> {
    return this.http.get<ExerciseDto>(`${this.base}/${id}`);
  }

  generateFromLesson(body: GenerateActivityFromLessonRequestBody): Observable<GenerateExerciseResult> {
    return this.http.post<GenerateExerciseResult>(`${this.base}/generate-from-lesson`, body);
  }

  /** 2026-08-25 — "Import Exercise from JSON" at the Linked Exercises level: creates a brand-new
   *  Exercise from a previously-exported ExerciseExportJson file and auto-links it into the
   *  target Lesson's Module, same end state as generateActivitiesFromLesson. */
  importExercise(body: ImportExerciseRequestBody): Observable<ImportExerciseResult> {
    return this.http.post<ImportExerciseResult>(`${this.base}/import`, body);
  }

  /** 2026-08-26 — "Export Exercises" (Linked Exercises level): every non-archived Exercise linked
   *  to this Lesson, in the same round-trippable shape as the single-Exercise export. */
  exportLessonExercises(lessonId: string): Observable<LessonExercisesExportJson> {
    return this.http.get<LessonExercisesExportJson>(`${this.base}/export`, { params: { lessonId } });
  }

  /** 2026-08-26 — "Import Exercises" batch counterpart to importExercise() above: updates any item
   *  whose exerciseId still resolves to a real Exercise, creates+Module-links every other item. */
  importExercisesBatch(body: ImportExercisesBatchRequestBody): Observable<ImportExercisesBatchResult> {
    return this.http.post<ImportExercisesBatchResult>(`${this.base}/import-batch`, body);
  }

  /** Phase K5 — admin picks a count per Exercise type (e.g. 5 gap_fill + 5 multiple_choice_single).
   *  Auto-creates-or-extends the linking Module — no separate "Generate Module" call needed. */
  generateActivitiesFromLesson(body: GenerateActivitiesFromLessonRequestBody): Observable<GenerateActivitiesFromLessonResult> {
    return this.http.post<GenerateActivitiesFromLessonResult>(`${this.base}/generate-from-lesson/batch`, body);
  }

  /** Phase K5 — admin edit of an AI/deterministically-generated Exercise. */
  update(id: string, body: UpdateExerciseRequestBody): Observable<ExerciseDto> {
    return this.http.put<ExerciseDto>(`${this.base}/${id}`, body);
  }

  approve(id: string, notes?: string | null): Observable<ExerciseDto> {
    return this.http.post<ExerciseDto>(`${this.base}/${id}/approve`, { notes: notes ?? null });
  }

  reject(id: string, reason: string): Observable<ExerciseDto> {
    return this.http.post<ExerciseDto>(`${this.base}/${id}/reject`, { reason });
  }

  setManuallyReviewed(id: string, value: boolean): Observable<ExerciseDto> {
    return this.http.patch<ExerciseDto>(`${this.base}/${id}/manually-reviewed`, { value });
  }

  archive(ids: string[]): Observable<ExerciseArchiveResult> {
    return this.http.post<ExerciseArchiveResult>(`${this.base}/archive`, { ids });
  }

  unarchive(ids: string[]): Observable<ExerciseArchiveResult> {
    return this.http.post<ExerciseArchiveResult>(`${this.base}/unarchive`, { ids });
  }

  previewSubmit(id: string, body: ExercisePreviewSubmitRequestBody): Observable<ExercisePreviewSubmitResult> {
    return this.http.post<ExercisePreviewSubmitResult>(`${this.base}/${id}/preview/submit`, body);
  }

  diagnose(id: string): Observable<DiagnosticIssue[]> {
    return this.http.get<DiagnosticIssue[]>(`${this.base}/${id}/diagnostics`);
  }

  repair(id: string): Observable<ExerciseRepairResult> {
    return this.http.post<ExerciseRepairResult>(`${this.base}/${id}/repair`, {});
  }

  issuesSummary(): Observable<IssuesSummary> {
    return this.http.get<IssuesSummary>(`${this.base}/issues-summary`);
  }

  repairAll(): Observable<BulkRepairResult> {
    return this.http.post<BulkRepairResult>(`${this.base}/repair-all`, {});
  }

  listWithIssues(): Observable<RepairableItemSummary[]> {
    return this.http.get<RepairableItemSummary[]>(`${this.base}/with-issues`);
  }

  /** 2026-08-13 — on-demand AI Review, mirroring AdminLessonService's own pair. */
  aiReview(id: string): Observable<AiReviewResult> {
    return this.http.post<AiReviewResult>(`${this.base}/${id}/ai-review`, {});
  }

  proposeAiFix(id: string, finding: AiReviewFinding): Observable<ExerciseAiFixProposal> {
    return this.http.post<ExerciseAiFixProposal>(`${this.base}/${id}/ai-review/fix`, finding);
  }

  /** 2026-08-13 — previews what the Exercise's existing audio would sound like with `script`.
   *  Nothing persisted until confirmAudioFix. */
  previewAudioFix(id: string, script: string): Observable<ExerciseAiFixAudioPreview> {
    return this.http.post<ExerciseAiFixAudioPreview>(`${this.base}/${id}/ai-review/fix/audio-preview`, { script });
  }

  /** 2026-08-13 — persists the previously-previewed audio in place and applies the paired pending
   *  schema/scoring in one action. */
  confirmAudioFix(id: string, request: ExerciseAiFixAudioConfirmRequest): Observable<ExerciseDto> {
    return this.http.post<ExerciseDto>(`${this.base}/${id}/ai-review/fix/audio-confirm`, request);
  }

  /** 2026-08-14 — "Fix All with AI": resolves every current finding in one call, returning a
   *  complete replacement Exercise (already persisted, archived/hidden) for the admin to review. */
  proposeFullFix(id: string, findings: AiReviewFinding[]): Observable<ExerciseFullFixProposal> {
    return this.http.post<ExerciseFullFixProposal>(`${this.base}/${id}/ai-review/fix-all`, { findings });
  }

  /** Accepts a previously-proposed full fix — repoints every Module link, archives the original,
   *  unarchives the draft. */
  confirmFullFix(id: string, draftExerciseId: string): Observable<ExerciseDto> {
    return this.http.post<ExerciseDto>(`${this.base}/${id}/ai-review/fix-all/confirm`, { draftExerciseId });
  }

  /** Rejects a previously-proposed full fix — permanently deletes the still-archived draft. */
  discardFullFix(id: string, draftExerciseId: string): Observable<{ success: boolean }> {
    return this.http.post<{ success: boolean }>(`${this.base}/${id}/ai-review/fix-all/discard`, { draftExerciseId });
  }
}
