import { Injectable } from '@angular/core';
import { PDFDocument, PDFFont, PDFPage, StandardFonts, rgb } from 'pdf-lib';
import { LessonDto, LessonLinkedExerciseDto } from '../models/admin-lesson.models';
import { ExerciseDto } from '../models/admin-exercise.models';
import { ModuleDto } from '../models/admin-module.models';

/** A run of text sharing one inline style, extracted from `<strong>/<b>`, `<em>/<i>`, `<u>/<ins>`,
 *  `<s>/<del>/<strike>`, `<code>`, `<mark>` (highlight), `<a>`, and inline `style="color:…"`
 *  spans (TipTap's TextStyle/Color extension) — the marks `sp-admin-rich-text.component.ts`'s
 *  toolbar can actually produce; see `extractRuns` below. This is what makes bold/italic/
 *  underline/strike/code/highlight/color text in a Lesson body survive into the PDF instead of
 *  collapsing to plain black text, matching what a student sees rendered via `.sp-rich-html`. */
interface PdfRun {
  text: string;
  bold: boolean;
  italic: boolean;
  underline: boolean;
  strike: boolean;
  link: boolean;
  code: boolean;
  /** Raw CSS color (hex or `rgb(...)`) from an inline `style="color:…"` span, or null — parsed
   *  to an actual drawing color by `parseColor` only at render time. */
  color: string | null;
  /** Raw CSS color from a `<mark>`'s `style="background-color:…"`, or null. */
  highlight: string | null;
}

/** One block extracted from a Lesson's rendered HTML body, in document order. Deliberately a
 *  small, closed set matching the actual shapes `LessonHtmlSanitizer`/`LessonBodyFormatter`/
 *  `LessonMediaGapFillService` ever produce (see rich-text-media-nodes.ts and
 *  LessonMediaGapFillService.BuildEmbedHtml), plus every remaining toolbar feature the sanitizer
 *  allows (`h1`-`h3`, `hr`, `pre`/code block, `table`, task lists) — not a general HTML-to-PDF
 *  engine. Anything still outside this set falls back to `text` via `textContent`. */
type LessonPdfBlock =
  | { kind: 'heading'; level: 1 | 2 | 3; runs: PdfRun[] }
  | { kind: 'text'; runs: PdfRun[] }
  | { kind: 'blockquote'; runs: PdfRun[] }
  | { kind: 'list-item'; runs: PdfRun[]; ordered: boolean; number: number; checked: boolean | null }
  | { kind: 'image'; src: string; caption: string | null }
  | { kind: 'audio'; src: string; transcript: string | null }
  | { kind: 'video'; src: string; caption: string | null }
  | { kind: 'hr' }
  | { kind: 'code'; text: string }
  | { kind: 'table'; rows: { header: boolean; cells: string[] }[] };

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
    const writer = await PdfWriter.create(doc);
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
    const writer = await PdfWriter.create(doc);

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
    const writer = await PdfWriter.create(doc);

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
    const level = Number(tag[1]) as 1 | 2 | 3;
    return [{ kind: 'heading', level, runs: extractRuns(el) }];
  }
  if (tag === 'ul' || tag === 'ol') {
    const ordered = tag === 'ol';
    // TipTap's TaskList/TaskItem extensions (toggleTaskList in sp-admin-rich-text.component.ts)
    // render as `<ul data-type="taskList"><li data-checked="true|false">…</li></ul>` — checkbox
    // marker instead of bullet/number. `checked: null` on every other list means "not a task
    // list", read by list-item rendering below to pick the marker.
    const checkedList = el.getAttribute('data-type') === 'taskList';
    return Array.from(el.querySelectorAll(':scope > li')).map((li, i) => ({
      kind: 'list-item' as const,
      runs: extractRuns(li),
      ordered,
      number: i + 1,
      checked: checkedList ? li.getAttribute('data-checked') === 'true' : null,
    }));
  }
  if (tag === 'figure') {
    return parseMediaFigure(el);
  }
  if (tag === 'hr') {
    return [{ kind: 'hr' }];
  }
  if (tag === 'pre') {
    // CodeBlockLowlight (toggleCodeBlock) renders `<pre><code>…</code></pre>` — textContent keeps
    // the source's literal newlines (CSS `white-space: pre` only affects display, not the DOM
    // text), so splitting on '\n' at render time reproduces the original lines.
    const codeEl = el.querySelector('code');
    const text = (codeEl ?? el).textContent ?? '';
    return text.trim() ? [{ kind: 'code', text }] : [];
  }
  if (tag === 'table') {
    return [parseTable(el)];
  }
  // AtomImage only wraps in a <figure> when it has a caption (rich-text-media-nodes.ts's
  // AtomImage.renderHTML) — a plain inserted image with no caption saves as a bare block-level
  // <img>, sitting directly as a body child rather than under 'figure' above. Without this branch
  // that image silently vanished from the export entirely (no placeholder, no error) — the actual
  // bug behind "doesn't have image attached". Bare <audio>/<video> are handled defensively too:
  // AudioEmbed/VideoEmbed's parseHTML matches those unwrapped (content saved before the
  // figure-wrapping fix — see their own doc comments), even though current saves always wrap them.
  if (tag === 'img') {
    return [{ kind: 'image', src: el.getAttribute('src') ?? '', caption: null }];
  }
  if (tag === 'audio') {
    return [{ kind: 'audio', src: el.getAttribute('src') ?? '', transcript: null }];
  }
  if (tag === 'video') {
    return [{ kind: 'video', src: el.getAttribute('src') ?? '', caption: null }];
  }
  if (tag === 'blockquote') {
    const runs = extractRuns(el);
    return runs.length > 0 ? [{ kind: 'blockquote', runs }] : [];
  }
  if (tag === 'p') {
    const runs = extractRuns(el);
    return runs.length > 0 ? [{ kind: 'text', runs }] : [];
  }
  // Fallback for anything else (details not already handled above, etc.) — plain text beats
  // silently dropping the content.
  const text = el.textContent?.trim() ?? '';
  return text ? [{ kind: 'text', runs: [plainRun(text)] }] : [];
}

function plainRun(text: string): PdfRun {
  return { text, bold: false, italic: false, underline: false, strike: false, link: false, code: false, color: null, highlight: null };
}

/** Flattens a `<table>` into plain per-cell text (no inline formatting inside cells — rare enough
 *  in Lesson bodies that it's not worth the run-wrapping machinery `runs()` needs). `header` is
 *  true for any row under `<thead>` or containing a `<th>`, driving the bold/shaded header row
 *  `renderTable` draws to match `.sp-rich-html th`'s styling. Colspan/rowspan aren't modeled —
 *  the sanitizer allows the attributes but the toolbar's own "Insert table" never produces merged
 *  cells, so an equal-width grid is a faithful rendering of anything actually authored. */
function parseTable(table: Element): Extract<LessonPdfBlock, { kind: 'table' }> {
  const rows = Array.from(table.querySelectorAll('tr')).map(tr => ({
    header: tr.parentElement?.tagName.toLowerCase() === 'thead' || !!tr.querySelector('th'),
    cells: Array.from(tr.querySelectorAll('th,td')).map(cell => cell.textContent?.trim() ?? ''),
  }));
  return { kind: 'table', rows };
}

/** Parses a CSS color (hex `#rgb`/`#rrggbb`, or the `rgb(r, g, b)` the browser normalizes an
 *  inline `style.color`/`style.backgroundColor` assignment to) into pdf-lib's 0–1 float triple.
 *  Returns null for anything else (named colors, `rgba()` with alpha, unset) rather than guessing
 *  — the caller falls back to its own default color in that case. */
function parseColor(css: string | null | undefined): [number, number, number] | null {
  if (!css) return null;
  const rgbMatch = css.match(/rgba?\(\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)/i);
  if (rgbMatch) return [Number(rgbMatch[1]) / 255, Number(rgbMatch[2]) / 255, Number(rgbMatch[3]) / 255];
  const hexMatch = css.trim().match(/^#([0-9a-f]{3}|[0-9a-f]{6})$/i);
  if (hexMatch) {
    const hex = hexMatch[1].length === 3 ? hexMatch[1].split('').map(c => c + c).join('') : hexMatch[1];
    const num = parseInt(hex, 16);
    return [((num >> 16) & 255) / 255, ((num >> 8) & 255) / 255, (num & 255) / 255];
  }
  return null;
}

/** A `<figure>` wraps exactly one of audio/video/image (see rich-text-media-nodes.ts's
 *  AudioEmbed/VideoEmbed/AtomImage `renderHTML`) — checked in this order since an image `<figure>`
 *  never also contains an audio/video element, but checking image first would still be safe; this
 *  order just matches the AI-authored gap-fill HTML's own precedence (BuildEmbedHtml). */
function parseMediaFigure(el: Element): LessonPdfBlock[] {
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

/** Walks an element's inline content into style-tagged `PdfRun`s, so bold/italic/underline/
 *  strike/code/highlight/color/link marks applied in the rich-text editor (toggleBold/
 *  toggleItalic/toggleUnderline/toggleStrike/toggleCode/toggleHighlight in
 *  sp-admin-rich-text.component.ts, plus a plain `<a>`) survive into the PDF instead of
 *  collapsing to plain `textContent`. Adjacent text nodes under the same mark combination are
 *  merged into one run so word-wrapping downstream doesn't fragment mid-word. */
function extractRuns(root: Element): PdfRun[] {
  const runs: PdfRun[] = [];
  const style: Omit<PdfRun, 'text'> = {
    bold: false, italic: false, underline: false, strike: false, link: false, code: false, color: null, highlight: null,
  };

  const walk = (node: Node): void => {
    if (node.nodeType === Node.TEXT_NODE) {
      const text = node.textContent ?? '';
      if (!text.trim()) return;
      const last = runs[runs.length - 1];
      if (last && last.bold === style.bold && last.italic === style.italic && last.underline === style.underline
        && last.strike === style.strike && last.link === style.link && last.code === style.code
        && last.color === style.color && last.highlight === style.highlight) {
        last.text += text;
      } else {
        runs.push({ text, ...style });
      }
      return;
    }
    if (node.nodeType !== Node.ELEMENT_NODE) return;
    const el = node as HTMLElement;
    const tag = el.tagName.toLowerCase();
    // Block-level media/children (e.g. a stray <img> a passage sometimes carries), plus a task
    // list item's own checkbox <input>/<label> chrome, don't belong in an inline run — this walk
    // only extracts text.
    if (tag === 'img' || tag === 'audio' || tag === 'video' || tag === 'figure' || tag === 'input' || tag === 'label') return;

    const prev = { ...style };
    if (tag === 'strong' || tag === 'b') style.bold = true;
    if (tag === 'em' || tag === 'i') style.italic = true;
    if (tag === 'u' || tag === 'ins') style.underline = true;
    if (tag === 's' || tag === 'del' || tag === 'strike') style.strike = true;
    if (tag === 'code') style.code = true;
    if (tag === 'a') style.link = true;
    // Highlight (toggleHighlight) writes both `data-color` and an inline `background-color` on
    // <mark> — either one is enough to read the color back.
    if (tag === 'mark') style.highlight = el.getAttribute('data-color') || el.style.backgroundColor || null;
    // Text color (Color extension, applied via TextStyle's <span>) writes inline `style="color:…"`.
    if (el.style?.color) style.color = el.style.color;
    for (const child of Array.from(el.childNodes)) walk(child);
    Object.assign(style, prev);
  };

  for (const child of Array.from(root.childNodes)) walk(child);
  return runs.map(r => ({ ...r, text: r.text.replace(/\s+/g, ' ') })).filter(r => r.text.trim().length > 0);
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

  // Matches `.sp-rich-html`'s own palette (styles.css) so the export reads like what a student/
  // admin sees on screen rather than plain black-on-white: ink for headings/body text, muted
  // gray for blockquote/captions, subtle off-white for code/table-header backgrounds, border gray
  // for rules/table grid lines.
  private static readonly INK = rgb(0.13, 0.11, 0.21); // --sp-admin-text / --sp-ink
  private static readonly MUTED = rgb(0.545, 0.522, 0.627); // --sp-admin-text-muted #8B85A0
  private static readonly BORDER = rgb(0.925, 0.914, 0.961); // --sp-admin-border #ECE9F5
  private static readonly SURFACE_SUBTLE = rgb(0.984, 0.980, 0.996); // --sp-admin-surface-subtle #FBFAFE
  private static readonly LINK = rgb(0.24, 0.4, 0.85);

  private constructor(
    private doc: PDFDocument,
    private font: PDFFont,
    private boldFont: PDFFont,
    private italicFont: PDFFont,
    private boldItalicFont: PDFFont,
    private courierFont: PDFFont,
    private courierBoldFont: PDFFont,
  ) {
    this.page = doc.addPage([PAGE_WIDTH, PAGE_HEIGHT]);
    this.y = PAGE_HEIGHT - MARGIN;
  }

  /** Embeds the Helvetica variants a Lesson body's bold/italic/bold-italic runs need, plus
   *  Courier for `<code>`/`<pre>` (matching `.sp-rich-html code/pre`'s monospace font) — a bare
   *  `new PdfWriter(...)` can't await, so construction goes through this factory instead. */
  static async create(doc: PDFDocument): Promise<PdfWriter> {
    const [font, boldFont, italicFont, boldItalicFont, courierFont, courierBoldFont] = await Promise.all([
      doc.embedFont(StandardFonts.Helvetica),
      doc.embedFont(StandardFonts.HelveticaBold),
      doc.embedFont(StandardFonts.HelveticaOblique),
      doc.embedFont(StandardFonts.HelveticaBoldOblique),
      doc.embedFont(StandardFonts.Courier),
      doc.embedFont(StandardFonts.CourierBold),
    ]);
    return new PdfWriter(doc, font, boldFont, italicFont, boldItalicFont, courierFont, courierBoldFont);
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

  private fontFor(bold: boolean, italic: boolean, code = false): PDFFont {
    // Code doesn't have its own italic/bold-italic standard font pairing worth embedding two more
    // variants for — <code>/<pre> content is rarely also emphasized, so bold is the one
    // distinction worth keeping.
    if (code) return bold ? this.courierBoldFont : this.courierFont;
    if (bold && italic) return this.boldItalicFont;
    if (bold) return this.boldFont;
    if (italic) return this.italicFont;
    return this.font;
  }

  heading(text: string, size: number): void {
    const lines = wrapText(text, this.boldFont, size, CONTENT_WIDTH);
    for (const line of lines) {
      this.ensureRoom(size + 6);
      this.page.drawText(line, { x: MARGIN, y: this.y, size, font: this.boldFont, color: PdfWriter.INK });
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

  /** Draws a Lesson body paragraph/heading/list-item/blockquote's runs (bold/italic/underline/
   *  strike/code/highlight/color, from `extractRuns`), word-wrapping across run boundaries so a
   *  bold word mid-sentence doesn't break the flow. Mirrors `text()`'s indent/color/line-height
   *  contract but per-run. `leftBorder`, used by the `blockquote` case, draws a vertical rule
   *  down the left edge spanning every line this call renders — matching `.sp-rich-html
   *  blockquote`'s `border-left`. */
  private runs(runs: PdfRun[], opts: { size: number; indent?: number; baseColor?: ReturnType<typeof rgb>; bold?: boolean; leftBorder?: ReturnType<typeof rgb> }): void {
    const indent = opts.indent ?? 0;
    const maxWidth = CONTENT_WIDTH - indent;
    const baseColor = opts.baseColor ?? rgb(0.1, 0.1, 0.1);

    interface Token { text: string; font: PDFFont; color: ReturnType<typeof rgb>; underline: boolean; strike: boolean; highlight: ReturnType<typeof rgb> | null }
    const tokens: Token[] = [];
    for (const run of runs) {
      const font = this.fontFor(run.bold || !!opts.bold, run.italic, run.code);
      const customColor = parseColor(run.color);
      const color = customColor ? rgb(...customColor) : run.link ? PdfWriter.LINK : baseColor;
      const highlightColor = parseColor(run.highlight);
      for (const word of sanitizeForPdf(run.text).split(/\s+/).filter(Boolean)) {
        tokens.push({ text: word, font, color, underline: run.underline || run.link, strike: run.strike, highlight: highlightColor ? rgb(...highlightColor) : null });
      }
    }
    if (tokens.length === 0) return;

    const lines: Token[][] = [];
    let current: Token[] = [];
    let currentWidth = 0;
    for (const token of tokens) {
      const wordWidth = token.font.widthOfTextAtSize(token.text, opts.size);
      const spaceWidth = token.font.widthOfTextAtSize(' ', opts.size);
      const addWidth = current.length > 0 ? spaceWidth + wordWidth : wordWidth;
      if (currentWidth + addWidth > maxWidth && current.length > 0) {
        lines.push(current);
        current = [token];
        currentWidth = wordWidth;
      } else {
        current.push(token);
        currentWidth += addWidth;
      }
    }
    if (current.length > 0) lines.push(current);

    const borderTop = this.y;
    for (const line of lines) {
      this.ensureRoom(opts.size + 4);
      let x = MARGIN + indent;
      for (const token of line) {
        const width = token.font.widthOfTextAtSize(token.text, opts.size);
        if (token.highlight) {
          this.page.drawRectangle({ x: x - 1, y: this.y - opts.size * 0.22, width: width + 2, height: opts.size * 1.15, color: token.highlight });
        }
        this.page.drawText(token.text, { x, y: this.y, size: opts.size, font: token.font, color: token.color });
        if (token.underline) {
          this.page.drawLine({ start: { x, y: this.y - 1 }, end: { x: x + width, y: this.y - 1 }, thickness: 0.6, color: token.color });
        }
        if (token.strike) {
          const strikeY = this.y + opts.size * 0.3;
          this.page.drawLine({ start: { x, y: strikeY }, end: { x: x + width, y: strikeY }, thickness: 0.6, color: token.color });
        }
        x += width + token.font.widthOfTextAtSize(' ', opts.size);
      }
      this.y -= opts.size + 4;
    }
    // Only accurate when the whole call stayed on one page — a blockquote spanning a page break
    // is rare enough in a Lesson body that a border trimmed to the last page is an acceptable gap.
    if (opts.leftBorder && lines.length > 0 && this.y <= borderTop) {
      this.page.drawLine({
        start: { x: MARGIN + 2, y: borderTop + opts.size * 0.85 },
        end: { x: MARGIN + 2, y: this.y + opts.size * 0.85 },
        thickness: 2, color: opts.leftBorder,
      });
    }
  }

  async renderBlock(block: LessonPdfBlock, doc: PDFDocument): Promise<void> {
    switch (block.kind) {
      case 'heading': {
        this.spacer(6);
        const size = block.level === 1 ? 16 : block.level === 2 ? 14 : 12;
        this.runs(block.runs, { size, bold: true, baseColor: PdfWriter.INK });
        break;
      }
      case 'text':
        this.runs(block.runs, { size: 11 });
        this.spacer(4);
        break;
      case 'blockquote':
        this.runs(block.runs, { size: 11, indent: 12, baseColor: PdfWriter.MUTED, leftBorder: PdfWriter.BORDER });
        this.spacer(4);
        break;
      case 'list-item': {
        // '[x]'/'[ ]' for a task-list item (checked !== null), else the usual number/bullet — see
        // 'choice'/renderFormioBlock's own comment for why ASCII markers, not Unicode ☑/☐/●.
        const marker = block.checked !== null ? (block.checked ? '[x]' : '[ ]') : block.ordered ? `${block.number}.` : '•';
        this.ensureRoom(15);
        this.page.drawText(marker, { x: MARGIN, y: this.y, size: 11, font: this.font, color: rgb(0.1, 0.1, 0.1) });
        this.runs(block.runs, { size: 11, indent: 16 });
        break;
      }
      case 'hr':
        this.spacer(6);
        this.ensureRoom(4);
        this.page.drawLine({ start: { x: MARGIN, y: this.y }, end: { x: MARGIN + CONTENT_WIDTH, y: this.y }, thickness: 1, color: PdfWriter.BORDER });
        this.spacer(10);
        break;
      case 'code':
        this.renderCodeBlock(block.text);
        break;
      case 'table':
        this.renderTable(block.rows);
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

  /** `<pre><code>` (toggleCodeBlock) — a shaded box, monospace text, one PDF line per source
   *  line. Matches `.sp-rich-html pre`'s background box; doesn't re-wrap long lines (code lines
   *  overflowing the page width is rare, and mid-token wrapping would make code harder to read,
   *  not easier). */
  private renderCodeBlock(text: string): void {
    this.spacer(4);
    const lines = text.split('\n');
    const size = 9.5;
    const lineHeight = size + 3;
    const padding = 8;
    const totalHeight = lines.length * lineHeight + padding * 2;
    this.ensureRoom(totalHeight);

    const boxTop = this.y;
    this.page.drawRectangle({ x: MARGIN, y: boxTop - totalHeight, width: CONTENT_WIDTH, height: totalHeight, color: PdfWriter.SURFACE_SUBTLE });
    let cursorY = boxTop - padding - size;
    for (const line of lines) {
      this.page.drawText(sanitizeForPdf(line), { x: MARGIN + padding, y: cursorY, size, font: this.courierFont, color: rgb(0.15, 0.15, 0.15) });
      cursorY -= lineHeight;
    }
    this.y = boxTop - totalHeight;
    this.spacer(8);
  }

  /** `<table>` (Insert table) — an equal-width grid (see `parseTable`'s own comment on why
   *  colspan/rowspan aren't modeled), shaded/bold header row matching `.sp-rich-html th`, cell
   *  text wrapped with the plain `wrapText` helper (no inline formatting inside cells). */
  private renderTable(rows: { header: boolean; cells: string[] }[]): void {
    if (rows.length === 0) return;
    this.spacer(6);
    const colCount = Math.max(...rows.map(r => r.cells.length));
    if (colCount === 0) return;
    const colWidth = CONTENT_WIDTH / colCount;
    const cellPadding = 5;
    const size = 9.5;
    const lineHeight = size + 3;

    for (const row of rows) {
      const font = row.header ? this.boldFont : this.font;
      const cellLines = row.cells.map(cell => wrapText(cell, font, size, colWidth - cellPadding * 2));
      const rowHeight = Math.max(1, ...cellLines.map(l => l.length)) * lineHeight + cellPadding * 2;
      this.ensureRoom(rowHeight);

      const rowTop = this.y;
      if (row.header) {
        this.page.drawRectangle({ x: MARGIN, y: rowTop - rowHeight, width: CONTENT_WIDTH, height: rowHeight, color: PdfWriter.SURFACE_SUBTLE });
      }
      for (let col = 0; col < colCount; col++) {
        const x = MARGIN + col * colWidth;
        this.page.drawRectangle({ x, y: rowTop - rowHeight, width: colWidth, height: rowHeight, borderColor: PdfWriter.BORDER, borderWidth: 0.75 });
        let lineY = rowTop - cellPadding - size;
        for (const line of cellLines[col] ?? []) {
          this.page.drawText(sanitizeForPdf(line), { x: x + cellPadding, y: lineY, size, font, color: row.header ? PdfWriter.INK : rgb(0.1, 0.1, 0.1) });
          lineY -= lineHeight;
        }
      }
      this.y = rowTop - rowHeight;
    }
    this.spacer(10);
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

    // Both AI image providers (GeminiImageGenerationService, OpenAiImageGenerationService) always
    // return image/png regardless of what extension the media key/URL ends up with, so trusting
    // the URL's extension picked the wrong embedder (embedJpg on real PNG bytes) and threw —
    // surfacing as "[Unsupported image format]" for a perfectly valid image. Sniff the real format
    // from the file's magic bytes instead; fall back to the extension only if sniffing is
    // inconclusive (an admin-uploaded file pdf-lib can't identify by content either way).
    const format = sniffImageFormat(bytes) ?? (block.src.toLowerCase().endsWith('.jpg') || block.src.toLowerCase().endsWith('.jpeg') ? 'jpg' : 'png');
    let image;
    try {
      image = format === 'jpg' ? await doc.embedJpg(bytes) : await doc.embedPng(bytes);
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

/** Identifies an image's real format from its magic bytes — PNG's 8-byte signature, JPEG's
 *  0xFFD8 SOI marker — rather than trusting the URL's extension (see renderImage's own comment
 *  for why that was unreliable). Returns null when neither signature matches (e.g. a WEBP/GIF/AVIF
 *  pdf-lib can't embed either way — the caller's extension-based guess is no worse a fallback). */
function sniffImageFormat(bytes: Uint8Array): 'png' | 'jpg' | null {
  if (bytes.length >= 8 && bytes[0] === 0x89 && bytes[1] === 0x50 && bytes[2] === 0x4e && bytes[3] === 0x47
    && bytes[4] === 0x0d && bytes[5] === 0x0a && bytes[6] === 0x1a && bytes[7] === 0x0a) {
    return 'png';
  }
  if (bytes.length >= 2 && bytes[0] === 0xff && bytes[1] === 0xd8) {
    return 'jpg';
  }
  return null;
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
