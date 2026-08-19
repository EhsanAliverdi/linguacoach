import { Injectable } from '@angular/core';
import { PDFDocument, PDFFont, PDFPage, StandardFonts, rgb } from 'pdf-lib';
import { LessonDto, LessonLinkedExerciseDto } from '../models/admin-lesson.models';
import { ExerciseDto } from '../models/admin-exercise.models';
import { ModuleDto } from '../models/admin-module.models';

/** One block extracted from a Lesson's rendered HTML body, in document order. Deliberately a
 *  small, closed set matching the actual shapes `LessonHtmlSanitizer`/`LessonBodyFormatter`/
 *  `LessonMediaGapFillService` ever produce (see rich-text-media-nodes.ts and
 *  LessonMediaGapFillService.BuildEmbedHtml) — not a general HTML-to-PDF engine. Anything outside
 *  this set (tables, code blocks, task lists) falls back to `text` via `innerText`, which reads
 *  fine even if formatting is lost. */
type LessonPdfBlock =
  | { kind: 'heading'; text: string }
  | { kind: 'text'; text: string }
  | { kind: 'list-item'; text: string }
  | { kind: 'image'; src: string; caption: string | null }
  | { kind: 'audio'; src: string; transcript: string | null }
  | { kind: 'video'; src: string; caption: string | null };

/** One renderable piece of an Exercise's Form.io schema, walked generically from its `components`
 *  tree (see FormioComponent below) — covers every component type this app's exercise pattern
 *  engine actually emits (ExerciseGenerationService.cs: content/html passages, textfield/textarea
 *  free-response prompts, radio/selectboxes/select choice questions), plus falls back gracefully
 *  (prints just the label) for anything else rather than silently dropping a question. */
type FormioBlock =
  | { kind: 'passage'; text: string }
  | { kind: 'prompt'; label: string }
  | { kind: 'choice'; label: string; options: string[]; multi: boolean };

interface FormioComponent {
  type?: string;
  label?: string;
  html?: string;
  values?: { label?: string }[];
  components?: FormioComponent[];
  columns?: { components?: FormioComponent[] }[];
  rows?: FormioComponent[][];
}

function parseFormioSchema(formSchemaJson: string | null): FormioBlock[] {
  if (!formSchemaJson) return [];
  let schema: { components?: FormioComponent[] };
  try {
    schema = JSON.parse(formSchemaJson);
  } catch {
    return [];
  }
  return walkFormioComponents(schema.components ?? []);
}

function walkFormioComponents(components: FormioComponent[]): FormioBlock[] {
  const blocks: FormioBlock[] = [];
  for (const component of components) {
    blocks.push(...walkFormioComponent(component));
  }
  return blocks;
}

function walkFormioComponent(component: FormioComponent): FormioBlock[] {
  switch (component.type) {
    case 'content':
    case 'htmlelement': {
      const text = component.html ? stripHtml(component.html) : '';
      return text ? [{ kind: 'passage', text }] : [];
    }
    case 'radio':
    case 'select':
    case 'selectboxes': {
      const options = (component.values ?? []).map(v => v.label ?? '').filter(Boolean);
      return component.label
        ? [{ kind: 'choice', label: component.label, options, multi: component.type === 'selectboxes' }]
        : [];
    }
    case 'textfield':
    case 'textarea':
    case 'email':
    case 'number':
      return component.label ? [{ kind: 'prompt', label: component.label }] : [];
    default: {
      // Container types (panel/well/fieldset/columns/table/datagrid) — recurse rather than drop
      // whatever they hold. Anything else with just a label (a type this app doesn't currently
      // emit) still prints as a prompt instead of vanishing silently.
      const nested = [
        ...(component.components ?? []),
        ...(component.columns ?? []).flatMap(c => c.components ?? []),
        ...(component.rows ?? []).flat(),
      ];
      if (nested.length > 0) return walkFormioComponents(nested);
      return component.label ? [{ kind: 'prompt', label: component.label }] : [];
    }
  }
}

const PAGE_WIDTH = 595.28; // A4 at 72dpi
const PAGE_HEIGHT = 841.89;
const MARGIN = 50;
const CONTENT_WIDTH = PAGE_WIDTH - MARGIN * 2;

/**
 * Exports a Lesson, an Exercise, or a Module to a downloadable PDF, fully client-side via
 * pdf-lib, no backend endpoint needed. Images embed as real drawn page content. Audio can't play
 * inside a PDF page (no viewer renders that reliably across platforms), so it embeds as a genuine
 * PDF file attachment (the same "paperclip" mechanism Acrobat/Preview/most viewers support for
 * extracting an embedded file) — the transcript already stored in the Lesson body's `<details>`
 * block prints as real page text right where the audio was, so the lesson content is never
 * silently dropped even if the reader doesn't surface attachments.
 *
 * 2026-08-13 — extended from Lesson-only to also cover Exercise (`exportExercise`) and Module
 * (`exportModule`), reusing the same entity-agnostic `PdfWriter`/`parseFormioSchema` machinery.
 * Also fixed a duplicate-print bug in the Exercise section: `ExerciseDto.instructions` is now
 * derived server-side from the same Form.io schema's own embedded "instructions" content
 * component that `parseFormioSchema` already walks and renders as a `passage` block — printing
 * both meant every Exercise's instructions appeared twice. Now the formio block walk is the only
 * place instructions text is printed.
 */
@Injectable({ providedIn: 'root' })
export class LessonPdfExportService {
  async exportLesson(lesson: LessonDto, exercises: LessonLinkedExerciseDto[] = []): Promise<void> {
    const doc = await PDFDocument.create();
    const font = await doc.embedFont(StandardFonts.Helvetica);
    const boldFont = await doc.embedFont(StandardFonts.HelveticaBold);

    const writer = new PdfWriter(doc, font, boldFont);
    writer.heading(lesson.title, 20);
    writer.spacer(6);
    if (lesson.cefrLevel || lesson.skill) {
      writer.text([lesson.cefrLevel, lesson.skill, lesson.subskill].filter(Boolean).join(' · '), { size: 10, color: rgb(0.45, 0.45, 0.45) });
      writer.spacer(10);
    }

    for (const block of parseLessonBody(lesson.body)) {
      await writer.renderBlock(block, doc);
    }

    writer.renderLessonSupplementarySections(lesson);

    const activeExercises = exercises.filter(e => !e.isArchived);
    if (activeExercises.length > 0) {
      writer.spacer(20);
      writer.heading('Exercises', 18);
      writer.text(`${activeExercises.length} Exercise(s) generated from this Lesson.`, { size: 10, color: rgb(0.45, 0.45, 0.45) });
      for (const exercise of activeExercises) {
        writer.spacer(10);
        writer.heading(exercise.title, 13);
        writer.text(exercise.activityType, { size: 9, color: rgb(0.45, 0.45, 0.45) });
        writer.spacer(4);
        if (exercise.description) writer.text(stripHtml(exercise.description), { size: 11 });

        // The full practice content (passages, questions, choices, instructions) walked straight
        // from the same Form.io schema FormioRendererComponent renders live for a student/admin
        // preview — instructions are embedded in this schema, not printed separately (see this
        // class's own doc comment for the duplicate-print bug this replaced).
        const formioBlocks = parseFormioSchema(exercise.formSchemaJson);
        if (formioBlocks.length > 0) {
          writer.spacer(8);
          for (const block of formioBlocks) writer.renderFormioBlock(block);
        }
      }
    }

    writer.renderAttachmentsSummary();

    const bytes = await doc.save();
    downloadBlob(new Blob([bytes as BlobPart], { type: 'application/pdf' }), `${slugify(lesson.title)}.pdf`);
  }

  /** 2026-08-13 — Exercise Audit/Detail's own "Export PDF", reusing the same generic Form.io
   *  schema walker Lesson export already uses for its Exercises section. */
  async exportExercise(exercise: ExerciseDto): Promise<void> {
    const doc = await PDFDocument.create();
    const font = await doc.embedFont(StandardFonts.Helvetica);
    const boldFont = await doc.embedFont(StandardFonts.HelveticaBold);
    const writer = new PdfWriter(doc, font, boldFont);

    writer.heading(exercise.title, 20);
    writer.spacer(6);
    const metaLine = [exercise.cefrLevel, exercise.skill, exercise.subskill, exercise.activityType].filter(Boolean).join(' · ');
    if (metaLine) {
      writer.text(metaLine, { size: 10, color: rgb(0.45, 0.45, 0.45) });
      writer.spacer(10);
    }
    if (exercise.description) {
      writer.text(stripHtml(exercise.description), { size: 11 });
      writer.spacer(8);
    }

    // Instructions are embedded in the schema itself (see this class's own doc comment) — the
    // formio block walk is the only place that content is printed.
    for (const block of parseFormioSchema(exercise.formSchemaJson)) writer.renderFormioBlock(block);

    const bytes = await doc.save();
    downloadBlob(new Blob([bytes as BlobPart], { type: 'application/pdf' }), `${slugify(exercise.title)}.pdf`);
  }

  /** 2026-08-13 — Module Audit/Detail's own "Export PDF": every linked Lesson's full content
   *  followed by every linked Exercise's full content, one PDF document. Callers fetch full
   *  `LessonDto`/`ExerciseDto` per linked ID themselves (richer than the Module Preview endpoint's
   *  DTOs — see admin-module-detail.component.ts's own doc comment for why). */
  async exportModule(module: ModuleDto, lessons: LessonDto[], exercises: ExerciseDto[]): Promise<void> {
    const doc = await PDFDocument.create();
    const font = await doc.embedFont(StandardFonts.Helvetica);
    const boldFont = await doc.embedFont(StandardFonts.HelveticaBold);
    const writer = new PdfWriter(doc, font, boldFont);

    writer.heading(module.title, 20);
    writer.spacer(6);
    if (module.description) {
      writer.text(stripHtml(module.description), { size: 11 });
      writer.spacer(10);
    }

    for (const lesson of lessons) {
      writer.spacer(16);
      writer.heading(lesson.title, 16);
      if (lesson.cefrLevel || lesson.skill) {
        writer.text([lesson.cefrLevel, lesson.skill, lesson.subskill].filter(Boolean).join(' · '), { size: 10, color: rgb(0.45, 0.45, 0.45) });
        writer.spacer(8);
      }
      for (const block of parseLessonBody(lesson.body)) await writer.renderBlock(block, doc);
      writer.renderLessonSupplementarySections(lesson);
    }

    if (exercises.length > 0) {
      writer.spacer(20);
      writer.heading('Exercises', 18);
      for (const exercise of exercises) {
        writer.spacer(10);
        writer.heading(exercise.title, 13);
        writer.text(exercise.activityType, { size: 9, color: rgb(0.45, 0.45, 0.45) });
        writer.spacer(4);
        if (exercise.description) writer.text(stripHtml(exercise.description), { size: 11 });

        const formioBlocks = parseFormioSchema(exercise.formSchemaJson);
        if (formioBlocks.length > 0) {
          writer.spacer(8);
          for (const block of formioBlocks) writer.renderFormioBlock(block);
        }
      }
    }

    writer.renderAttachmentsSummary();

    const bytes = await doc.save();
    downloadBlob(new Blob([bytes as BlobPart], { type: 'application/pdf' }), `${slugify(module.title)}.pdf`);
  }
}

// ── HTML → block parsing ──────────────────────────────────────────────────────────────────────

function parseLessonBody(html: string): LessonPdfBlock[] {
  const container = new DOMParser().parseFromString(html, 'text/html').body;
  const blocks: LessonPdfBlock[] = [];

  for (const el of Array.from(container.children)) {
    blocks.push(...parseTopLevelElement(el));
  }
  return blocks;
}

function parseTopLevelElement(el: Element): LessonPdfBlock[] {
  const tag = el.tagName.toLowerCase();

  if (tag === 'h1' || tag === 'h2' || tag === 'h3') {
    return [{ kind: 'heading', text: el.textContent?.trim() ?? '' }];
  }
  if (tag === 'ul' || tag === 'ol') {
    return Array.from(el.querySelectorAll(':scope > li')).map(li => ({
      kind: 'list-item' as const, text: li.textContent?.trim() ?? '',
    }));
  }
  if (tag === 'figure') {
    const audio = el.querySelector('audio');
    if (audio) {
      const transcript = el.querySelector('details')?.textContent?.replace(/^Show transcript/, '').trim() ?? null;
      return [{ kind: 'audio', src: audio.getAttribute('src') ?? '', transcript }];
    }
    const video = el.querySelector('video');
    if (video) {
      const caption = el.querySelector('figcaption')?.textContent?.trim() ?? null;
      return [{ kind: 'video', src: video.getAttribute('src') ?? '', caption }];
    }
    const img = el.querySelector('img');
    if (img) {
      const caption = el.querySelector('figcaption')?.textContent?.trim() ?? null;
      return [{ kind: 'image', src: img.getAttribute('src') ?? '', caption }];
    }
    return [];
  }
  if (tag === 'p' || tag === 'blockquote') {
    const text = el.textContent?.trim() ?? '';
    return text ? [{ kind: 'text', text }] : [];
  }
  // Fallback for anything else (table, pre, details not already handled above, etc.) — plain text
  // beats silently dropping the content.
  const text = el.textContent?.trim() ?? '';
  return text ? [{ kind: 'text', text }] : [];
}

function parseJsonArray(json: string | null | undefined): string[] {
  if (!json) return [];
  try {
    const parsed = JSON.parse(json);
    return Array.isArray(parsed) ? parsed.filter((v): v is string => typeof v === 'string') : [];
  } catch {
    return [];
  }
}

function stripHtml(html: string): string {
  return new DOMParser().parseFromString(html, 'text/html').body.textContent?.trim() ?? html;
}

// ── PDF layout ────────────────────────────────────────────────────────────────────────────────

/** Minimal top-down text/image layout engine — word-wraps at CONTENT_WIDTH, adds a fresh page
 *  whenever the current one runs out of vertical room. Not a general typesetting engine; just
 *  enough structure (heading / paragraph / bullet / image) to make an exported Lesson readable. */
class PdfWriter {
  private page: PDFPage;
  private y: number;
  readonly attachmentNotes: string[] = [];
  private attachedKeys = new Set<string>();

  constructor(private doc: PDFDocument, private font: PDFFont, private boldFont: PDFFont) {
    this.page = doc.addPage([PAGE_WIDTH, PAGE_HEIGHT]);
    this.y = PAGE_HEIGHT - MARGIN;
  }

  spacer(amount: number): void {
    this.y -= amount;
  }

  private ensureRoom(lineHeight: number): void {
    if (this.y - lineHeight < MARGIN) {
      this.page = this.doc.addPage([PAGE_WIDTH, PAGE_HEIGHT]);
      this.y = PAGE_HEIGHT - MARGIN;
    }
  }

  heading(text: string, size: number): void {
    const lines = wrapText(text, this.boldFont, size, CONTENT_WIDTH);
    for (const line of lines) {
      this.ensureRoom(size + 6);
      this.page.drawText(line, { x: MARGIN, y: this.y, size, font: this.boldFont, color: rgb(0.13, 0.11, 0.21) });
      this.y -= size + 6;
    }
  }

  text(text: string, opts: { size: number; color?: ReturnType<typeof rgb>; indent?: number }): void {
    const indent = opts.indent ?? 0;
    const width = CONTENT_WIDTH - indent;
    const lines = wrapText(text, this.font, opts.size, width);
    for (const line of lines) {
      this.ensureRoom(opts.size + 4);
      this.page.drawText(line, { x: MARGIN + indent, y: this.y, size: opts.size, font: this.font, color: opts.color ?? rgb(0.1, 0.1, 0.1) });
      this.y -= opts.size + 4;
    }
  }

  async renderBlock(block: LessonPdfBlock, doc: PDFDocument): Promise<void> {
    switch (block.kind) {
      case 'heading':
        this.spacer(6);
        this.heading(block.text, 14);
        break;
      case 'text':
        this.text(block.text, { size: 11 });
        this.spacer(4);
        break;
      case 'list-item':
        this.text(`•  ${block.text}`, { size: 11, indent: 10 });
        break;
      case 'image':
        await this.renderImage(block, doc);
        break;
      case 'audio':
        await this.renderAudioAttachment(block, doc);
        break;
      case 'video':
        await this.renderVideoAttachment(block, doc);
        break;
    }
  }

  /** Examples/Common mistakes/Remember/Usage notes for one Lesson — factored out of exportLesson
   *  so exportModule (which prints these per linked Lesson) doesn't duplicate the same blocks. */
  renderLessonSupplementarySections(lesson: LessonDto): void {
    const examples = parseJsonArray(lesson.examplesJson);
    if (examples.length > 0) {
      this.spacer(14);
      this.heading('Examples', 14);
      for (const example of examples) this.text(`• ${stripHtml(example)}`, { size: 11 });
    }

    const commonMistakes = parseJsonArray(lesson.commonMistakesJson);
    if (commonMistakes.length > 0) {
      this.spacer(14);
      this.heading('Common mistakes', 14);
      for (const mistake of commonMistakes) this.text(`• ${stripHtml(mistake)}`, { size: 11 });
    }

    const remember = parseJsonArray(lesson.rememberJson);
    if (remember.length > 0) {
      this.spacer(14);
      this.heading('Remember', 14);
      for (const point of remember) this.text(`• ${stripHtml(point)}`, { size: 11 });
    }

    if (lesson.usageNotes) {
      this.spacer(14);
      this.heading('Usage notes', 14);
      this.text(stripHtml(lesson.usageNotes), { size: 11 });
    }
  }

  /** Shared "Attached media files" closing section, printed once per exported PDF — factored out
   *  so exportLesson/exportModule don't duplicate it. No-op when nothing was attached. Covers both
   *  audio and video attachments (same pdf-lib attach() mechanism either way). */
  renderAttachmentsSummary(): void {
    if (this.attachmentNotes.length === 0) return;
    this.spacer(14);
    this.heading('Attached media files', 12);
    this.text('This PDF has the following audio/video file(s) embedded as attachments — open your PDF viewer\'s attachments/paperclip panel to play or save them.', { size: 10, color: rgb(0.45, 0.45, 0.45) });
    for (const note of this.attachmentNotes) this.text(`• ${note}`, { size: 10 });
  }

  renderFormioBlock(block: FormioBlock): void {
    switch (block.kind) {
      case 'passage':
        this.text(block.text, { size: 11 });
        this.spacer(6);
        break;
      case 'prompt':
        this.text(block.label, { size: 11, color: rgb(0.13, 0.11, 0.21) });
        this.text('_______________________________________', { size: 11, indent: 10, color: rgb(0.6, 0.6, 0.6) });
        this.spacer(4);
        break;
      case 'choice':
        this.text(block.label, { size: 11, color: rgb(0.13, 0.11, 0.21) });
        for (const option of block.options) {
          // Plain ASCII checkbox/radio markers, not Unicode ☐/○ — those fall outside pdf-lib's
          // standard-font WinAnsi encoding and would just vanish (see sanitizeForPdf) exactly
          // like the emoji bug this file already fixed once.
          this.text(`${block.multi ? '[ ]' : '( )'}  ${option}`, { size: 11, indent: 14 });
        }
        this.spacer(4);
        break;
    }
  }

  private async renderImage(block: Extract<LessonPdfBlock, { kind: 'image' }>, doc: PDFDocument): Promise<void> {
    const bytes = await fetchBytes(block.src);
    if (!bytes) {
      this.text(`[Image could not be loaded: ${block.src}]`, { size: 10, color: rgb(0.6, 0.2, 0.2) });
      return;
    }

    let image;
    try {
      image = block.src.toLowerCase().endsWith('.jpg') || block.src.toLowerCase().endsWith('.jpeg')
        ? await doc.embedJpg(bytes)
        : await doc.embedPng(bytes);
    } catch {
      this.text(`[Unsupported image format: ${block.src}]`, { size: 10, color: rgb(0.6, 0.2, 0.2) });
      return;
    }

    const maxWidth = CONTENT_WIDTH;
    const scale = Math.min(1, maxWidth / image.width);
    const drawWidth = image.width * scale;
    const drawHeight = image.height * scale;

    this.spacer(6);
    this.ensureRoom(drawHeight);
    this.page.drawImage(image, { x: MARGIN, y: this.y - drawHeight, width: drawWidth, height: drawHeight });
    this.y -= drawHeight + 4;

    if (block.caption) {
      this.text(block.caption, { size: 9, color: rgb(0.45, 0.45, 0.45) });
    }
    this.spacer(8);
  }

  private async renderAudioAttachment(block: Extract<LessonPdfBlock, { kind: 'audio' }>, doc: PDFDocument): Promise<void> {
    const filename = block.src.split('/').pop() ?? 'audio-attachment';
    this.spacer(4);
    this.text(`Audio: ${filename} (embedded as a PDF attachment — see the attachments panel to play it)`, { size: 10, color: rgb(0.3, 0.3, 0.55) });
    if (block.transcript) {
      this.text(`Transcript: ${block.transcript}`, { size: 10, indent: 10 });
    }
    this.spacer(6);

    if (this.attachedKeys.has(block.src)) return; // same audio embedded twice in one Lesson — attach once
    const bytes = await fetchBytes(block.src);
    if (!bytes) {
      this.attachmentNotes.push(`${filename} — could not be downloaded, not attached.`);
      return;
    }
    const mimeType = filename.toLowerCase().endsWith('.mp3') ? 'audio/mpeg' : 'audio/wav';
    await doc.attach(bytes, filename, { mimeType, description: block.transcript ?? undefined });
    this.attachedKeys.add(block.src);
    this.attachmentNotes.push(filename);
  }

  /** Same "attach the actual file, print a note" pattern as renderAudioAttachment — a PDF page
   *  can't play a video inline, but pdf-lib's attach() is format-agnostic, so the clip travels
   *  with the exported PDF the same way an audio clip does. */
  private async renderVideoAttachment(block: Extract<LessonPdfBlock, { kind: 'video' }>, doc: PDFDocument): Promise<void> {
    const filename = block.src.split('/').pop() ?? 'video-attachment';
    this.spacer(4);
    this.text(`Video: ${filename} (embedded as a PDF attachment — see the attachments panel to watch it)`, { size: 10, color: rgb(0.3, 0.3, 0.55) });
    if (block.caption) {
      this.text(block.caption, { size: 10, indent: 10, color: rgb(0.45, 0.45, 0.45) });
    }
    this.spacer(6);

    if (this.attachedKeys.has(block.src)) return; // same video embedded twice in one Lesson — attach once
    const bytes = await fetchBytes(block.src);
    if (!bytes) {
      this.attachmentNotes.push(`${filename} — could not be downloaded, not attached.`);
      return;
    }
    const mimeType = filename.toLowerCase().endsWith('.webm') ? 'video/webm' : 'video/mp4';
    await doc.attach(bytes, filename, { mimeType, description: block.caption ?? undefined });
    this.attachedKeys.add(block.src);
    this.attachmentNotes.push(filename);
  }
}

// pdf-lib's standard fonts only encode WinAnsi (Windows-1252) — emoji and most non-Latin scripts
// throw at draw time and would abort the whole export (a real bug this caught: the Lesson body's
// own "🎧 Listen:" framing paragraph, and this file's own "🎧 Audio:" label, both hit it). Strip
// anything outside WinAnsi's range rather than letting one bad character fail the entire PDF —
// losing an emoji is harmless, losing the whole export is not. The typographic punctuation marks
// (smart quotes, em/en dash, ellipsis) are explicitly allowed since WinAnsi does map those despite
// sitting outside the 0x00–0xFF Latin-1 block.
const WINANSI_EXTRAS = new Set(['‘', '’', '“', '”', '–', '—', '…']);
function sanitizeForPdf(text: string): string {
  return Array.from(text)
    .filter(ch => (ch.codePointAt(0) ?? 0) <= 0xFF || WINANSI_EXTRAS.has(ch))
    .join('');
}

function wrapText(text: string, font: PDFFont, size: number, maxWidth: number): string[] {
  const words = sanitizeForPdf(text).split(/\s+/).filter(Boolean);
  const lines: string[] = [];
  let current = '';

  for (const word of words) {
    const candidate = current ? `${current} ${word}` : word;
    if (font.widthOfTextAtSize(candidate, size) > maxWidth && current) {
      lines.push(current);
      current = word;
    } else {
      current = candidate;
    }
  }
  if (current) lines.push(current);
  return lines.length > 0 ? lines : [''];
}

async function fetchBytes(url: string): Promise<Uint8Array | null> {
  if (!url) return null;
  try {
    const response = await fetch(url);
    if (!response.ok) return null;
    return new Uint8Array(await response.arrayBuffer());
  } catch {
    return null;
  }
}

function downloadBlob(blob: Blob, filename: string): void {
  const url = URL.createObjectURL(blob);
  const link = document.createElement('a');
  link.href = url;
  link.download = filename;
  document.body.appendChild(link);
  link.click();
  link.remove();
  URL.revokeObjectURL(url);
}

function slugify(title: string): string {
  return title.toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-+|-+$/g, '') || 'lesson';
}
