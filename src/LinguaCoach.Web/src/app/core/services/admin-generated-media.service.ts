import { Injectable } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable } from 'rxjs';
import { environment } from '../../../environments/environment';
import {
  GenerateMediaRequestBody, GeneratedMediaAssetDto, ImageEditChatRequestBody, ImageEditChatResultDto,
  MediaUsageDto, RegenerateConfirmRequestBody, RegeneratePreviewResultDto, SpAdminRichTextMediaMeta,
  UpdateMediaAssetRequestBody,
} from '../models/generated-media.models';

@Injectable({ providedIn: 'root' })
export class AdminGeneratedMediaService {
  private readonly base = `${environment.apiUrl}/admin/generated-media`;

  constructor(private http: HttpClient) {}

  generate(body: GenerateMediaRequestBody): Observable<GeneratedMediaAssetDto> {
    return this.http.post<GeneratedMediaAssetDto>(this.base, body);
  }

  markAttached(id: string): Observable<GeneratedMediaAssetDto> {
    return this.http.post<GeneratedMediaAssetDto>(`${this.base}/${id}/mark-attached`, {});
  }

  setManuallyReviewed(id: string, value: boolean): Observable<GeneratedMediaAssetDto> {
    return this.http.patch<GeneratedMediaAssetDto>(`${this.base}/${id}/manually-reviewed`, { value });
  }

  list(mediaType?: 'Image' | 'Audio' | 'Video'): Observable<GeneratedMediaAssetDto[]> {
    const params: Record<string, string> = mediaType ? { mediaType } : {};
    return this.http.get<GeneratedMediaAssetDto[]>(this.base, { params });
  }

  update(id: string, body: UpdateMediaAssetRequestBody): Observable<GeneratedMediaAssetDto> {
    return this.http.put<GeneratedMediaAssetDto>(`${this.base}/${id}`, body);
  }

  delete(id: string): Observable<void> {
    return this.http.delete<void>(`${this.base}/${id}`);
  }

  usages(id: string): Observable<MediaUsageDto[]> {
    return this.http.get<MediaUsageDto[]>(`${this.base}/${id}/usages`);
  }

  getById(id: string): Observable<GeneratedMediaAssetDto> {
    return this.http.get<GeneratedMediaAssetDto>(`${this.base}/${id}`);
  }

  /** Resolves a Lesson-embedded <img>/<audio> src URL to its asset — used by the Lesson editor's
   *  "Edit" button on an embedded image, which only has the rendered src, never the asset id. */
  getByUrl(url: string): Observable<GeneratedMediaAssetDto> {
    return this.http.get<GeneratedMediaAssetDto>(`${this.base}/by-url`, { params: { url } });
  }

  replaceFile(id: string, file: File): Observable<GeneratedMediaAssetDto> {
    const form = new FormData();
    form.append('file', file, file.name);
    return this.http.post<GeneratedMediaAssetDto>(`${this.base}/${id}/replace-file`, form);
  }

  /** Generates a replacement from a new/edited prompt but persists nothing — preview only.
   *  Call confirmRegenerate() with the result's dataUrl to actually replace the file. */
  regeneratePreview(id: string, sourceText: string): Observable<RegeneratePreviewResultDto> {
    return this.http.post<RegeneratePreviewResultDto>(`${this.base}/${id}/regenerate-preview`, { sourceText });
  }

  confirmRegenerate(id: string, body: RegenerateConfirmRequestBody): Observable<GeneratedMediaAssetDto> {
    return this.http.post<GeneratedMediaAssetDto>(`${this.base}/${id}/regenerate-confirm`, body);
  }

  /** One turn of the "Chat with AI" image-edit panel — preview only, writes nothing until the
   *  admin accepts a result via replaceFile(). */
  editChat(id: string, body: ImageEditChatRequestBody): Observable<ImageEditChatResultDto> {
    return this.http.post<ImageEditChatResultDto>(`${this.base}/${id}/edit-chat`, body);
  }

  /** Backfills a Media Library entry for a Lesson-embedded image/audio/video whose src predates
   *  2026-08-19 auto-registration — used when getByUrl() 404s ("This image was not generated
   *  through the Media Library"). Idempotent: registering the same url twice returns the same
   *  asset rather than creating a duplicate. */
  registerExisting(url: string, meta: SpAdminRichTextMediaMeta): Observable<GeneratedMediaAssetDto> {
    return this.http.post<GeneratedMediaAssetDto>(`${this.base}/register-existing`, {
      url, description: meta.description, tags: meta.tags, content: meta.content,
    });
  }
}
