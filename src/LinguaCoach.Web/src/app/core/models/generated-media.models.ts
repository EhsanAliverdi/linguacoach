// Reusable AI media generation — an admin supplies a text prompt/script, previews the result,
// and decides whether to attach it anywhere. Not scoped to Lessons; see
// LinguaCoach.Application/Media/GeneratedMediaContracts.cs for the backend contract this mirrors.

export type GeneratedMediaType = 'Image' | 'Audio';

export interface GenerateMediaRequestBody {
  mediaType: GeneratedMediaType;
  sourceText: string;
  tags?: string[] | null;
  voice?: string | null;
  targetLanguageCode?: string | null;
  /** What the file actually contains — the audio's transcript, or the ordered list of items an
   * image depicts. Distinct from sourceText (the generation prompt): an AI image can't be
   * trusted to accurately render text/counts/order, so this is authored/verified independently. */
  content?: string | null;
}

export interface UpdateMediaAssetRequestBody {
  sourceText: string;
  tags?: string[] | null;
  content?: string | null;
}

export interface MediaUsageDto {
  lessonId: string;
  lessonTitle: string;
}

export interface GeneratedMediaAssetDto {
  id: string;
  mediaType: string;
  sourceText: string;
  tags: string[];
  url: string;
  contentType: string;
  provider: string;
  model: string | null;
  voice: string | null;
  durationMs: number | null;
  status: string;
  createdAt: string;
  content: string | null;
}
