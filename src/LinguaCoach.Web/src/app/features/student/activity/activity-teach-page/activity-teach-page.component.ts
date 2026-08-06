import { Component, EventEmitter, Input, Output } from '@angular/core';
import { CommonModule } from '@angular/common';
import { DomSanitizer, SafeHtml } from '@angular/platform-browser';
import { ActivityDto } from '../../../../core/models/activity.models';
import { LessonContentViewModel, TeachViewModel } from '../presenters/activity-page-presenter';

function parseJsonStringArray(value: unknown): string[] {
  return Array.isArray(value) ? value.filter((v): v is string => typeof v === 'string') : [];
}

@Component({
  selector: 'app-activity-teach-page',
  standalone: true,
  imports: [CommonModule],
  templateUrl: './activity-teach-page.component.html',
})
export class ActivityTeachPageComponent {
  @Input({ required: true }) activity!: ActivityDto;

  // Batch 6 (2026-08-07) — the 'lessonContent' block renders real Lesson.Body/examples/
  // commonMistakes/usageNotes HTML (images/audio included). Precomputed once per `teach`
  // assignment, never inline in the template — bypassSecurityTrustHtml() returns a *new*
  // wrapper object every call, and a template expression re-runs on every change-detection
  // pass, not just when `teach` actually changes. That exact bug silently reset the admin
  // "Show transcript" disclosure right after a click (see docs/handoffs/current-product-
  // state.md, 2026-08-06) — this component follows the same fixed pattern from day one.
  lessonBodyHtml: SafeHtml = '';
  lessonUsageNotesHtml: SafeHtml | null = null;
  lessonExampleHtmls: SafeHtml[] = [];
  lessonCommonMistakeHtmls: SafeHtml[] = [];

  private _teach!: TeachViewModel;
  @Input({ required: true })
  set teach(value: TeachViewModel) {
    this._teach = value;
    if (value.block === 'lessonContent') {
      const lesson = (value as LessonContentViewModel).lesson;
      this.lessonBodyHtml = this.trustHtml(lesson.body);
      this.lessonUsageNotesHtml = lesson.usageNotes ? this.trustHtml(lesson.usageNotes) : null;
      this.lessonExampleHtmls = parseJsonStringArray(lesson.examples).map(e => this.trustHtml(e));
      this.lessonCommonMistakeHtmls = parseJsonStringArray(lesson.commonMistakes).map(m => this.trustHtml(m));
    }
  }
  get teach(): TeachViewModel {
    return this._teach;
  }

  @Input() isAiGenerated = false;

  @Output() startPractice = new EventEmitter<void>();
  @Output() startWriting = new EventEmitter<void>();
  @Output() backToDashboard = new EventEmitter<void>();

  constructor(private sanitizer: DomSanitizer) {}

  onCta(): void {
    if (this.teach.ctaAction === 'startPractice') {
      this.startPractice.emit();
    } else {
      this.startWriting.emit();
    }
  }

  /** Lesson HTML fields are sanitized server-side on every save (LessonHtmlSanitizer) — safe to
   *  render as trusted HTML. Called only from the `teach` setter above, never the template. */
  private trustHtml(html: string | null | undefined): SafeHtml {
    return this.sanitizer.bypassSecurityTrustHtml(html ?? '');
  }
}

