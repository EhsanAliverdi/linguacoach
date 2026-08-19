import { Component, Input } from '@angular/core';
import { CommonModule } from '@angular/common';
import { DomSanitizer, SafeHtml } from '@angular/platform-browser';
import { LessonDto } from '../../../../core/models/admin-lesson.models';

interface SkillBadge {
  label: string;
  background: string;
  color: string;
}

// Same pastel badge convention already used by the real student Teach page
// (activity-teach-page's presenters) — grammar/pronunciation/fluency/confidence/collocation
// didn't have a badge yet since no student-facing surface showed those skills before Lessons did.
const SKILL_BADGES: Record<string, SkillBadge> = {
  vocabulary: { label: 'Vocabulary', background: '#ede9fe', color: '#6d28d9' },
  listening: { label: 'Listening', background: '#e0f2fe', color: '#0369a1' },
  reading: { label: 'Reading', background: '#dcfce7', color: '#15803d' },
  speaking: { label: 'Speaking', background: '#fef3c7', color: '#92400e' },
  writing: { label: 'Writing', background: 'var(--sp-writing-soft)', color: 'var(--sp-writing-ink)' },
  grammar: { label: 'Grammar', background: '#fee2e2', color: '#b91c1c' },
  pronunciation: { label: 'Pronunciation', background: '#fce7f3', color: '#a21caf' },
  fluency: { label: 'Fluency', background: '#e0e7ff', color: '#3730a3' },
  confidence: { label: 'Confidence', background: '#fff7ed', color: '#c2410c' },
  collocation: { label: 'Collocation', background: '#ecfccb', color: '#4d7c0f' },
};
const DEFAULT_BADGE: SkillBadge = { label: 'Lesson', background: 'var(--sp-canvas2)', color: 'var(--sp-muted)' };

function parseJsonStringArray(json: string | null | undefined): string[] {
  if (!json) return [];
  try {
    const parsed = JSON.parse(json);
    return Array.isArray(parsed) ? parsed.filter(v => typeof v === 'string') : [];
  } catch {
    return [];
  }
}

/**
 * 2026-08-04 — renders a Lesson exactly the way a student sees teaching content elsewhere in the
 * app: same markup/classes/CSS custom properties as the real Teach page's `stagedLearning` case
 * (activity-teach-page.component.html), not an admin-styled preview. Used by the admin Lesson
 * detail page's "View as Student" modal so what an admin approves is visibly the same thing a
 * student would be taught — Lesson content has no other student-facing renderer today (the H10
 * runtime bridge only ever launches an Exercise's practice form, never a Lesson's explanation).
 */
@Component({
  selector: 'app-lesson-student-preview',
  standalone: true,
  imports: [CommonModule],
  template: `
    <div style="display:flex;flex-direction:column;gap:16px">
      <div style="display:flex;align-items:center;gap:10px;margin-bottom:4px">
        <span class="sp-skill-badge" [style.background]="badge.background" [style.color]="badge.color">
          {{ badge.label }}
        </span>
        @if (lesson.cefrLevel) {
          <span style="font-size:12px;font-weight:600;color:var(--sp-muted)">{{ lesson.cefrLevel }}</span>
        }
        @if (lesson.difficultyBand) {
          <span style="font-size:12px;font-weight:600;color:var(--sp-muted);margin-left:auto">Difficulty {{ lesson.difficultyBand }}/5</span>
        }
      </div>

      <h2 style="font-size:18px;font-weight:800;color:var(--sp-ink);letter-spacing:-.01em;margin:0">{{ lesson.title }}</h2>

      <div class="sp-card" style="padding:18px">
        <div class="sp-lsp-html" style="font-size:14.5px;color:var(--sp-text);line-height:1.65" [innerHTML]="bodyHtml"></div>
      </div>

      @if (exampleHtmls.length > 0) {
        <div style="display:flex;flex-direction:column;gap:8px">
          <p style="font-size:12px;font-weight:700;color:var(--sp-muted);text-transform:uppercase;letter-spacing:.06em;margin-bottom:2px">Examples</p>
          @for (example of exampleHtmls; track $index) {
            <div class="sp-card" style="padding:14px;border-left:3px solid var(--sp-listening,#0369a1)">
              <div class="sp-lsp-html" style="font-size:14px;color:var(--sp-ink)" [innerHTML]="example"></div>
            </div>
          }
        </div>
      }

      @if (usageNotesHtml) {
        <div style="display:flex;align-items:flex-start;gap:10px;padding:12px 16px;background:var(--sp-canvas2);border-radius:12px">
          <svg style="flex-shrink:0;margin-top:2px" width="16" height="16" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" viewBox="0 0 24 24"><circle cx="12" cy="12" r="10"/><path d="M12 8v4l3 3"/></svg>
          <div style="font-size:13px;color:var(--sp-text);line-height:1.6"><strong>Usage:</strong> <span class="sp-lsp-html" [innerHTML]="usageNotesHtml"></span></div>
        </div>
      }

      @if (commonMistakeHtmls.length > 0) {
        <div class="sp-alert-info" style="font-size:13px">
          <strong>Watch out for:</strong>
          <ul style="margin:6px 0 0;padding-left:18px">
            @for (mistake of commonMistakeHtmls; track $index) {
              <li class="sp-lsp-html" [innerHTML]="mistake"></li>
            }
          </ul>
        </div>
      }

      @if (rememberHtmls.length > 0) {
        <div class="sp-card" style="padding:14px;border-left:3px solid var(--sp-vocabulary,#6d28d9)">
          <p style="font-size:12px;font-weight:700;color:var(--sp-muted);text-transform:uppercase;letter-spacing:.06em;margin:0 0 6px">Remember</p>
          <ul style="margin:0;padding-left:18px;font-size:14px;color:var(--sp-ink)">
            @for (point of rememberHtmls; track $index) {
              <li class="sp-lsp-html" [innerHTML]="point"></li>
            }
          </ul>
        </div>
      }

      <button type="button" class="sp-button-primary" style="width:100%" disabled>Start practice</button>
    </div>
  `,
  styles: [`
    /* Tailwind v4 preflight zeroes out list markers and heading sizes globally; the rich-text
       editor's own content pane restores these (sp-admin-rich-text.component.ts) but this
       [innerHTML] preview is a separate DOM subtree that never picked up that fix, so authored
       headings/lists rendered here looked like plain unstyled paragraphs.
       .sp-lsp-html marks every element bound via [innerHTML] above — an Angular property binding
       leaves no matching DOM attribute, so an [innerHTML] CSS selector would never match. */
    :host ::ng-deep .sp-lsp-html ul { list-style: disc; padding-left: 20px; margin: 0 0 8px; }
    :host ::ng-deep .sp-lsp-html ol { list-style: decimal; padding-left: 20px; margin: 0 0 8px; }
    :host ::ng-deep .sp-lsp-html li, :host ::ng-deep li.sp-lsp-html { display: list-item; }
    :host ::ng-deep .sp-lsp-html h1 { font-size: 1.5em; font-weight: 700; margin: 12px 0 8px; }
    :host ::ng-deep .sp-lsp-html h2 { font-size: 1.25em; font-weight: 700; margin: 10px 0 6px; }
    :host ::ng-deep .sp-lsp-html h3 { font-size: 1.1em; font-weight: 600; margin: 8px 0 6px; }
    :host ::ng-deep .sp-lsp-html img, :host ::ng-deep .sp-lsp-html video { max-width: 100%; border-radius: 6px; }
  `],
})
export class SpLessonStudentPreviewComponent {
  private _lesson!: LessonDto;

  // 2026-08-06 — "Show transcript doesn't work" (live user report, confirmed with a failing test
  // before this fix): the old template called trustHtml(lesson.body) inline in [innerHTML], which
  // ran on *every* change-detection pass, not just when the Lesson actually changed.
  // bypassSecurityTrustHtml() returns a new SafeHtml wrapper object each call, so Angular saw a
  // "changed" binding on every CD tick and re-set element.innerHTML — destroying and recreating
  // the whole subtree, including any <details open> state a student had just toggled. A click is
  // itself a zone.js-patched event that schedules CD, so the reset happened within the same tick
  // as the click, making the disclosure look permanently broken. Fix: compute every SafeHtml value
  // exactly once, when `lesson` is actually set, and bind the template to those cached fields.
  bodyHtml: SafeHtml = '';
  usageNotesHtml: SafeHtml | null = null;
  exampleHtmls: SafeHtml[] = [];
  commonMistakeHtmls: SafeHtml[] = [];
  rememberHtmls: SafeHtml[] = [];

  @Input({ required: true })
  set lesson(value: LessonDto) {
    this._lesson = value;
    this.bodyHtml = this.trustHtml(value.body);
    this.usageNotesHtml = value.usageNotes ? this.trustHtml(value.usageNotes) : null;
    this.exampleHtmls = parseJsonStringArray(value.examplesJson).map(e => this.trustHtml(e));
    this.commonMistakeHtmls = parseJsonStringArray(value.commonMistakesJson).map(m => this.trustHtml(m));
    this.rememberHtmls = parseJsonStringArray(value.rememberJson).map(r => this.trustHtml(r));
  }
  get lesson(): LessonDto {
    return this._lesson;
  }

  constructor(private sanitizer: DomSanitizer) {}

  get badge(): SkillBadge {
    const key = (this._lesson.skill ?? '').trim().toLowerCase();
    return SKILL_BADGES[key] ?? DEFAULT_BADGE;
  }

  /** Body/UsageNotes/Examples/CommonMistakes are rich-text HTML, sanitized server-side on every
   *  save (see LessonHtmlSanitizer) — safe to render as trusted HTML here. Called once per value
   *  from the `lesson` setter above, never from the template — see the class-doc note on why. */
  private trustHtml(html: string | null | undefined): SafeHtml {
    return this.sanitizer.bypassSecurityTrustHtml(html ?? '');
  }
}
