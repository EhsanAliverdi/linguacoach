import { Injectable } from '@angular/core';
import { HttpClient, HttpParams } from '@angular/common/http';
import { Observable } from 'rxjs';
import { environment } from '../../../environments/environment';
import {
  ModuleDto,
  ModuleListResult,
  CreateModuleRequestBody,
  UpdateModuleRequestBody,
  GenerateModuleFromItemsRequestBody,
  GenerateModuleFromResourceRequestBody,
  GenerateModuleFromLessonRequestBody,
  GenerateModuleFromExerciseRequestBody,
  GenerateModuleResult,
  ModulePreviewResult,
  ModulePreviewSubmitRequestBody,
  ModulePreviewSubmitResult,
  ModuleArchiveResult,
  ModuleRepairResult,
  ModuleContentQualityIssuesResult,
  ModuleAiFixProposal,
} from '../models/admin-module.models';
import { DiagnosticIssue, IssuesSummary, BulkRepairResult, RepairableItemSummary } from '../models/admin-repair.models';
import { AiReviewFinding, AiReviewResult } from '../models/ai-review.models';

@Injectable({ providedIn: 'root' })
export class AdminModuleService {
  private readonly base = `${environment.apiUrl}/admin/modules`;

  constructor(private http: HttpClient) {}

  list(
    page: number, pageSize: number, status?: string, cefrLevel?: string, skill?: string, subskill?: string,
    contextTag?: string, focusTag?: string, difficultyBand?: number, lessonId?: string,
    exerciseId?: string, search?: string, manuallyReviewed?: boolean,
  ): Observable<ModuleListResult> {
    let params = new HttpParams().set('page', page).set('pageSize', pageSize);
    if (status && status !== 'all') params = params.set('status', status);
    if (cefrLevel && cefrLevel !== 'all') params = params.set('cefrLevel', cefrLevel);
    if (skill) params = params.set('skill', skill);
    if (subskill) params = params.set('subskill', subskill);
    if (contextTag) params = params.set('contextTag', contextTag);
    if (focusTag) params = params.set('focusTag', focusTag);
    if (difficultyBand !== undefined && difficultyBand !== null) params = params.set('difficultyBand', difficultyBand);
    if (lessonId) params = params.set('lessonId', lessonId);
    if (exerciseId) params = params.set('exerciseId', exerciseId);
    if (search) params = params.set('search', search);
    if (manuallyReviewed !== undefined && manuallyReviewed !== null) params = params.set('manuallyReviewed', manuallyReviewed);
    return this.http.get<ModuleListResult>(this.base, { params });
  }

  get(id: string): Observable<ModuleDto> {
    return this.http.get<ModuleDto>(`${this.base}/${id}`);
  }

  /** Phase K3 — manual create, wired to the backend's previously-unreachable POST endpoint. */
  create(body: CreateModuleRequestBody): Observable<ModuleDto> {
    return this.http.post<ModuleDto>(this.base, body);
  }

  /** Phase K5 — admin edit of an AI/deterministically-generated Module. */
  update(id: string, body: UpdateModuleRequestBody): Observable<ModuleDto> {
    return this.http.put<ModuleDto>(`${this.base}/${id}`, body);
  }

  preview(id: string): Observable<ModulePreviewResult> {
    return this.http.get<ModulePreviewResult>(`${this.base}/${id}/preview`);
  }

  previewSubmit(id: string, body: ModulePreviewSubmitRequestBody): Observable<ModulePreviewSubmitResult> {
    return this.http.post<ModulePreviewSubmitResult>(`${this.base}/${id}/preview/submit`, body);
  }

  generateFromItems(body: GenerateModuleFromItemsRequestBody): Observable<GenerateModuleResult> {
    return this.http.post<GenerateModuleResult>(`${this.base}/generate-from-items`, body);
  }

  generateFromResource(body: GenerateModuleFromResourceRequestBody): Observable<GenerateModuleResult> {
    return this.http.post<GenerateModuleResult>(`${this.base}/generate-from-resource`, body);
  }

  generateFromResourceWithAi(body: GenerateModuleFromResourceRequestBody): Observable<GenerateModuleResult> {
    return this.http.post<GenerateModuleResult>(`${this.base}/generate-from-resource/ai`, body);
  }

  generateFromLesson(body: GenerateModuleFromLessonRequestBody): Observable<GenerateModuleResult> {
    return this.http.post<GenerateModuleResult>(`${this.base}/generate-from-lesson`, body);
  }

  generateFromExercise(body: GenerateModuleFromExerciseRequestBody): Observable<GenerateModuleResult> {
    return this.http.post<GenerateModuleResult>(`${this.base}/generate-from-exercise`, body);
  }

  approve(id: string, notes?: string | null): Observable<ModuleDto> {
    return this.http.post<ModuleDto>(`${this.base}/${id}/approve`, { notes: notes ?? null });
  }

  reject(id: string, reason: string): Observable<ModuleDto> {
    return this.http.post<ModuleDto>(`${this.base}/${id}/reject`, { reason });
  }

  setManuallyReviewed(id: string, value: boolean): Observable<ModuleDto> {
    return this.http.patch<ModuleDto>(`${this.base}/${id}/manually-reviewed`, { value });
  }

  archive(ids: string[]): Observable<ModuleArchiveResult> {
    return this.http.post<ModuleArchiveResult>(`${this.base}/archive`, { ids });
  }

  unarchive(ids: string[]): Observable<ModuleArchiveResult> {
    return this.http.post<ModuleArchiveResult>(`${this.base}/unarchive`, { ids });
  }

  diagnose(id: string): Observable<DiagnosticIssue[]> {
    return this.http.get<DiagnosticIssue[]>(`${this.base}/${id}/diagnostics`);
  }

  repair(id: string): Observable<ModuleRepairResult> {
    return this.http.post<ModuleRepairResult>(`${this.base}/${id}/repair`, {});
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

  /** 2026-08-13 — Module Audit's cross-entity section: Lesson+Exercise pairs linked into the
   *  same Module whose answer keys aren't traceable to the Lesson's audio transcript. */
  contentQualityIssues(): Observable<ModuleContentQualityIssuesResult> {
    return this.http.get<ModuleContentQualityIssuesResult>(`${this.base}/content-quality-issues`);
  }

  /** 2026-08-13 — on-demand AI Review, mirroring AdminLessonService's own pair. */
  aiReview(id: string): Observable<AiReviewResult> {
    return this.http.post<AiReviewResult>(`${this.base}/${id}/ai-review`, {});
  }

  proposeAiFix(id: string, finding: AiReviewFinding): Observable<ModuleAiFixProposal> {
    return this.http.post<ModuleAiFixProposal>(`${this.base}/${id}/ai-review/fix`, finding);
  }
}
