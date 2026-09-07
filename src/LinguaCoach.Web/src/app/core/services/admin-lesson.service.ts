import { Injectable } from '@angular/core';
import { HttpClient, HttpParams } from '@angular/common/http';
import { Observable } from 'rxjs';
import { environment } from '../../../environments/environment';
import {
  LessonDto,
  LessonListResult,
  CreateLessonRequestBody,
  UpdateLessonRequestBody,
  GenerateLessonFromResourcesRequestBody,
  GenerateLessonFromResourcesResult,
  LessonArchiveResult,
  LessonRepairResult,
  LessonMediaUploadResult,
  LessonContentQualityIssuesResult,
  LessonAiReviewResult,
  LessonAiReviewFinding,
  LessonAiFixProposal,
  LessonFullFixProposal,
  LessonLinkedExerciseDto,
  TargetSoundDto,
  LessonPronunciationVideoDto,
  LessonJsonExportResponse,
  ImportLessonRequestBody,
  ImportLessonResult,
  LessonWithExercisesExportResponse,
  ImportLessonAllRequestBody,
  ImportLessonAllResult,
  LessonKpiSummaryDto,
} from '../models/admin-lesson.models';
import { DiagnosticIssue, IssuesSummary, BulkRepairResult, RepairableItemSummary } from '../models/admin-repair.models';
import { SpAdminRichTextMediaMeta } from '../models/generated-media.models';

@Injectable({ providedIn: 'root' })
export class AdminLessonService {
  private readonly base = `${environment.apiUrl}/admin/lessons`;

  constructor(private http: HttpClient) {}

  list(
    page: number, pageSize: number, status?: string, cefrLevel?: string, skill?: string, subskill?: string,
    contextTag?: string, focusTag?: string, difficultyBand?: number, search?: string,
    resourceType?: string, resourceId?: string, manuallyReviewed?: boolean,
  ): Observable<LessonListResult> {
    let params = new HttpParams().set('page', page).set('pageSize', pageSize);
    if (status && status !== 'all') params = params.set('status', status);
    if (cefrLevel && cefrLevel !== 'all') params = params.set('cefrLevel', cefrLevel);
    if (skill && skill !== 'all') params = params.set('skill', skill);
    if (subskill) params = params.set('subskill', subskill);
    if (contextTag) params = params.set('contextTag', contextTag);
    if (focusTag) params = params.set('focusTag', focusTag);
    if (difficultyBand !== undefined && difficultyBand !== null) params = params.set('difficultyBand', difficultyBand);
    if (search) params = params.set('search', search);
    if (resourceType) params = params.set('resourceType', resourceType);
    if (resourceId) params = params.set('resourceId', resourceId);
    if (manuallyReviewed !== undefined && manuallyReviewed !== null) params = params.set('manuallyReviewed', manuallyReviewed);
    return this.http.get<LessonListResult>(this.base, { params });
  }

  // 2026-09-04 — Lessons list page KPI strip. Counts every non-archived Lesson regardless of the
  // list's own current page/filters.
  kpiSummary(): Observable<LessonKpiSummaryDto> {
    return this.http.get<LessonKpiSummaryDto>(`${this.base}/kpi-summary`);
  }

  get(id: string): Observable<LessonDto> {
    return this.http.get<LessonDto>(`${this.base}/${id}`);
  }

  create(body: CreateLessonRequestBody): Observable<LessonDto> {
    return this.http.post<LessonDto>(this.base, body);
  }

  generateFromResources(body: GenerateLessonFromResourcesRequestBody): Observable<GenerateLessonFromResourcesResult> {
    return this.http.post<GenerateLessonFromResourcesResult>(`${this.base}/generate-from-resources`, body);
  }

  generateFromResourcesWithAi(body: GenerateLessonFromResourcesRequestBody): Observable<GenerateLessonFromResourcesResult> {
    return this.http.post<GenerateLessonFromResourcesResult>(`${this.base}/generate-from-resources/ai`, body);
  }

  update(id: string, body: UpdateLessonRequestBody): Observable<LessonDto> {
    return this.http.put<LessonDto>(`${this.base}/${id}`, body);
  }

  approve(id: string, notes?: string | null): Observable<LessonDto> {
    return this.http.post<LessonDto>(`${this.base}/${id}/approve`, { notes: notes ?? null });
  }

  reject(id: string, reason: string): Observable<LessonDto> {
    return this.http.post<LessonDto>(`${this.base}/${id}/reject`, { reason });
  }

  setManuallyReviewed(id: string, value: boolean): Observable<LessonDto> {
    return this.http.patch<LessonDto>(`${this.base}/${id}/manually-reviewed`, { value });
  }

  archive(ids: string[]): Observable<LessonArchiveResult> {
    return this.http.post<LessonArchiveResult>(`${this.base}/archive`, { ids });
  }

  unarchive(ids: string[]): Observable<LessonArchiveResult> {
    return this.http.post<LessonArchiveResult>(`${this.base}/unarchive`, { ids });
  }

  diagnose(id: string): Observable<DiagnosticIssue[]> {
    return this.http.get<DiagnosticIssue[]>(`${this.base}/${id}/diagnostics`);
  }

  repair(id: string): Observable<LessonRepairResult> {
    return this.http.post<LessonRepairResult>(`${this.base}/${id}/repair`, {});
  }

  issuesSummary(): Observable<IssuesSummary> {
    return this.http.get<IssuesSummary>(`${this.base}/issues-summary`);
  }

  /** Runs a fresh AI Review (content/media/structure/style/pedagogy) and persists it as the
   *  Lesson's latest — the returned Lesson (re-fetch via get()) carries the same result in its
   *  aiReview* fields for later display without re-running. */
  aiReview(id: string): Observable<LessonAiReviewResult> {
    return this.http.post<LessonAiReviewResult>(`${this.base}/${id}/ai-review`, {});
  }

  /** Exercises directly linked to this Lesson (Exercise.LessonId) — the practice already built
   *  from it, shown on the Lesson detail page and folded into the AI Review/PDF export. */
  getLinkedExercises(id: string): Observable<LessonLinkedExerciseDto[]> {
    return this.http.get<LessonLinkedExerciseDto[]>(`${this.base}/${id}/linked-exercises`);
  }

  /** Phase 3 of video support — AI-extracts the distinct pronunciation sounds this Lesson
   *  teaches. Preview-only: nothing is saved until saveTargetSounds() is called. */
  proposeTargetSounds(id: string): Observable<TargetSoundDto[]> {
    return this.http.post<TargetSoundDto[]>(`${this.base}/${id}/pronunciation-sounds/propose`, {});
  }

  getTargetSounds(id: string): Observable<LessonPronunciationVideoDto[]> {
    return this.http.get<LessonPronunciationVideoDto[]>(`${this.base}/${id}/pronunciation-sounds`);
  }

  /** Persists an admin-reviewed sound list and reconciles the underlying work-queue rows
   *  Phase 4's batch video generation drains. */
  saveTargetSounds(id: string, sounds: TargetSoundDto[]): Observable<LessonPronunciationVideoDto[]> {
    return this.http.put<LessonPronunciationVideoDto[]>(`${this.base}/${id}/pronunciation-sounds`, { sounds });
  }

  /** Requeues a Failed (or Generated, for a manual re-generate) pronunciation video row so the
   *  batch job picks it up again next tick. */
  retryPronunciationVideo(videoId: string): Observable<LessonPronunciationVideoDto> {
    return this.http.post<LessonPronunciationVideoDto>(`${this.base}/pronunciation-sounds/${videoId}/retry`, {});
  }

  /** Every Pending/Failed pronunciation video row across all Lessons — backs the Lesson Audit
   *  page's "Pronunciation videos" section. */
  listPronunciationVideosNeedingAttention(): Observable<LessonPronunciationVideoDto[]> {
    return this.http.get<LessonPronunciationVideoDto[]>(`${this.base}/pronunciation-sounds/needing-attention`);
  }

  /** Clears this row's attached video (and deletes the underlying Media Library asset/file),
   *  resetting it to Pending so the batch job generates a fresh one — the sound itself (ipa/
   *  exampleWord) is not removed. */
  deletePronunciationVideo(videoId: string): Observable<LessonPronunciationVideoDto> {
    return this.http.delete<LessonPronunciationVideoDto>(`${this.base}/pronunciation-sounds/${videoId}/video`);
  }

  /** Manually uploads (or replaces) this row's video, bypassing AI generation entirely — works
   *  on any row regardless of status (Pending/Failed included, not just Generated). */
  uploadPronunciationVideo(videoId: string, file: File): Observable<LessonPronunciationVideoDto> {
    const form = new FormData();
    form.append('file', file, file.name);
    return this.http.post<LessonPronunciationVideoDto>(`${this.base}/pronunciation-sounds/${videoId}/video`, form);
  }

  /** Preview-only — proposes a fix for one finding. Apply it (or a tweaked version) via the
   *  existing update() method below, exactly like any other manual edit. */
  proposeAiFix(id: string, finding: LessonAiReviewFinding): Observable<LessonAiFixProposal> {
    return this.http.post<LessonAiFixProposal>(`${this.base}/${id}/ai-review/fix`, finding);
  }

  /** 2026-08-17 — "Fix All with AI": resolves every current finding in one call, returning a
   *  complete replacement Lesson (already persisted, archived/hidden) for the admin to review. */
  proposeFullFix(id: string, findings: LessonAiReviewFinding[]): Observable<LessonFullFixProposal> {
    return this.http.post<LessonFullFixProposal>(`${this.base}/${id}/ai-review/fix-all`, { findings });
  }

  /** Accepts a previously-proposed full fix — repoints every Module/Exercise link, archives the
   *  original, unarchives the draft. */
  confirmFullFix(id: string, draftLessonId: string): Observable<LessonDto> {
    return this.http.post<LessonDto>(`${this.base}/${id}/ai-review/fix-all/confirm`, { draftLessonId });
  }

  /** Rejects a previously-proposed full fix — permanently deletes the still-archived draft. */
  discardFullFix(id: string, draftLessonId: string): Observable<{ success: boolean }> {
    return this.http.post<{ success: boolean }>(`${this.base}/${id}/ai-review/fix-all/discard`, { draftLessonId });
  }

  repairAll(): Observable<BulkRepairResult> {
    return this.http.post<BulkRepairResult>(`${this.base}/repair-all`, {});
  }

  listWithIssues(): Observable<RepairableItemSummary[]> {
    return this.http.get<RepairableItemSummary[]>(`${this.base}/with-issues`);
  }

  /** 2026-08-07 Starter/A1 audit — Lesson body/media/exercise consistency issues (the "Daniel
   *  Cole" phone-number lesson's exact class of bug). Advisory only, no auto-fix action exists. */
  contentQualityIssues(): Observable<LessonContentQualityIssuesResult> {
    return this.http.get<LessonContentQualityIssuesResult>(`${this.base}/content-quality-issues`);
  }

  /** Uploads an image/audio/video file for embedding into a Lesson's rich-text fields (Body,
   *  Usage Notes, Examples, Common Mistakes) or as the cover image. `meta.description` is required
   *  server-side — it's what registers the upload as a Media Library asset (see
   *  `RegisterUploadedAssetRequest`); an upload has no AI prompt, so this is what makes it
   *  findable/reviewable. */
  // ── 2026-09-03 — Lesson detail page gear menu: "Export Lesson as JSON"/"Import Lesson"/
  // "Export All"/"Import All" — persist-on-confirm, distinct from the edit page's client-only
  // Export/Import JSON (which only populates form fields). ────────────────────────────────────

  /** "Export Lesson as JSON" — every editable field of this Lesson in a round-trippable shape. */
  exportLesson(id: string): Observable<LessonJsonExportResponse> {
    return this.http.get<LessonJsonExportResponse>(`${this.base}/${id}/export`);
  }

  /** "Import Lesson from JSON" — a lessonId that still resolves to a real Lesson is updated in
   *  place; anything else creates a new one. The frontend always shows an admin-confirmed
   *  before/after preview before calling this. */
  importLesson(body: ImportLessonRequestBody): Observable<ImportLessonResult> {
    return this.http.post<ImportLessonResult>(`${this.base}/import`, body);
  }

  /** "Export All" — this Lesson plus every non-archived Exercise linked to it, in one file. */
  exportLessonAll(id: string): Observable<LessonWithExercisesExportResponse> {
    return this.http.get<LessonWithExercisesExportResponse>(`${this.base}/${id}/export-all`);
  }

  /** "Import All" — imports the Lesson (create-or-update, same as importLesson() above), then
   *  batch-imports the Exercises against the resulting Lesson id. */
  importLessonAll(body: ImportLessonAllRequestBody): Observable<ImportLessonAllResult> {
    return this.http.post<ImportLessonAllResult>(`${this.base}/import-all`, body);
  }

  uploadMedia(file: File, meta: SpAdminRichTextMediaMeta): Observable<LessonMediaUploadResult> {
    const form = new FormData();
    form.append('file', file, file.name);
    form.append('description', meta.description);
    if (meta.tags?.length) form.append('tags', meta.tags.join(','));
    if (meta.content) form.append('content', meta.content);
    return this.http.post<LessonMediaUploadResult>(`${this.base}/media`, form);
  }
}
