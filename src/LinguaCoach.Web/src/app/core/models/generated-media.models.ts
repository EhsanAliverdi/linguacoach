// Reusable AI media generation — an admin supplies a text prompt/script, previews the result,
// and decides whether to attach it anywhere. Not scoped to Lessons; see
// LinguaCoach.Application/Media/GeneratedMediaContracts.cs for the backend contract this mirrors.

export type GeneratedMediaType = 'Image' | 'Audio' | 'Video';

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
  /** Audio only. When true, sourceText is a free-form generation brief (purpose/script/delivery
   * instructions — pacing, pauses, tone) followed as direction rather than read aloud literally.
   * Routed through the separate "tts.media-generation-prompt" AI Config category. */
  promptMode?: boolean;
  /** Optional human-authored description of what this asset is/depicts — distinct from
   * sourceText (the prompt actually sent to the provider) and content (the verbatim transcript). */
  description?: string | null;
}

/** Metadata captured for a manually-uploaded (not AI-generated) file before it's registered as a
 * Media Library asset — the sp-admin-rich-text "Insert media" prompt collects this for every
 * upload path (file picker, drag/drop, paste) so an upload is just as findable/reviewable as a
 * generation. Mirrors LinguaCoach.Application/Media/GeneratedMediaContracts.cs's
 * RegisterUploadedAssetRequest (minus the file itself/storage key, which the upload call fills in
 * server-side). */
export interface SpAdminRichTextMediaMeta {
  /** Required. What this file is/depicts — an upload has no AI generation prompt, so this is
   * what makes it findable/reviewable (distinct from `content`, the verbatim transcript). */
  description: string;
  tags?: string[];
  content?: string;
}

export interface UpdateMediaAssetRequestBody {
  /** What was sent to the AI provider. Null for manual uploads — see `description` instead. */
  sourceText: string | null;
  tags?: string[] | null;
  content?: string | null;
  /** Human-authored description of what this asset is/depicts — distinct from both sourceText
   * (the prompt) and content (the verbatim transcript). */
  description?: string | null;
}

export interface MediaUsageDto {
  lessonId: string;
  lessonTitle: string;
}

/** One prior turn of an image-edit chat, text-only — the image itself is never replayed; see
 * ImageEditChatRequestBody.referenceImageDataUrl for how the current turn's reference image is
 * supplied. */
export interface ImageEditChatTurn {
  role: 'user' | 'model';
  text: string;
}

export interface ImageEditChatRequestBody {
  message: string;
  history?: ImageEditChatTurn[];
  /** Data URL of the image to edit this turn — omit on the first turn of a session (edits the
   * asset's current stored file); pass the previous turn's result to keep iterating on it. */
  referenceImageDataUrl?: string | null;
}

export interface ImageEditChatResultDto {
  imageDataUrl: string;
  responseText: string | null;
}

/** Preview-only result of an AI regenerate request — nothing is persisted until confirmRegenerate
 * is called with this dataUrl. */
export interface RegeneratePreviewResultDto {
  dataUrl: string;
  contentType: string;
}

export interface RegenerateConfirmRequestBody {
  dataUrl: string;
  sourceText: string;
  tags?: string[] | null;
  content?: string | null;
  description?: string | null;
}

export interface GeneratedMediaAssetDto {
  id: string;
  mediaType: string;
  /** What was sent to the AI provider. Null for manual uploads — see `description` instead. */
  sourceText: string | null;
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
  /** Admin-facing "manually reviewed" flag. Defaults false; only an explicit admin toggle sets it. */
  manuallyReviewed: boolean;
  /** Audio only. True if sourceText is a generation brief (see GenerateMediaRequestBody.promptMode)
   * rather than a literal transcript — sticky across regenerate. */
  promptMode: boolean;
  /** Human-authored description of what this asset is/depicts — distinct from both sourceText
   * (the AI prompt, if any) and content (the verbatim transcript/exact contents). */
  description: string | null;
}
