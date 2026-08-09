import { Injectable } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable } from 'rxjs';
import { environment } from '../../../environments/environment';
import { GenerateMediaRequestBody, GeneratedMediaAssetDto, MediaUsageDto, UpdateMediaAssetRequestBody } from '../models/generated-media.models';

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

  list(mediaType?: 'Image' | 'Audio'): Observable<GeneratedMediaAssetDto[]> {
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

  regenerate(id: string, body: { sourceText: string; tags?: string[] | null; content?: string | null }): Observable<GeneratedMediaAssetDto> {
    return this.http.post<GeneratedMediaAssetDto>(`${this.base}/${id}/regenerate`, body);
  }
}
