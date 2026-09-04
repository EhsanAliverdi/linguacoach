import {
  Component,
  ElementRef,
  OnChanges,
  OnDestroy,
  SimpleChanges,
  ViewChild,
  input,
  output,
} from '@angular/core';
import { CommonModule } from '@angular/common';
import { Formio } from '@formio/js';
import { PlacementFormioContext } from './placement-context.model';
import { isNumberableQuestion } from './quiz-scoring-rule.model';

/**
 * Thin standalone wrapper around @formio/js's plain Formio.createForm() API — used to render
 * onboarding's admin-authored wizard and placement's per-item adaptive forms. Deliberately does
 * NOT use @formio/angular (pulls in ngx-bootstrap/Bootstrap CSS, conflicting with this project's
 * Tailwind design system).
 *
 * Styling lives in the global styles.css under `.formio-scope` (Formio.createForm() injects raw
 * DOM outside Angular's template compiler, so per-component scoped/emulated styles never reach
 * it — only global CSS matched by class name does).
 */
@Component({
  selector: 'app-formio-renderer',
  standalone: true,
  imports: [CommonModule],
  template: `<div class="formio-scope" #host></div>`,
})
export class FormioRendererComponent implements OnChanges, OnDestroy {
  /** Parsed Form.io schema JSON object (not a string). */
  schema = input.required<any>();
  /** Optional prefill submission data object (Formio submission.data shape, not the whole submission). */
  submissionData = input<any>(null);
  /** Disables the rendered form (e.g. while a submit request is in flight). */
  disabled = input<boolean>(false);
  /** Resolved audio URL for a schema-embedded "audioPlayer" component (placement listening
   *  items) — pushed into the live component via its setAudioSrc() method rather than authored
   *  in the schema, since the real audio is generated per-assessment server-side. */
  audioSrc = input<string | null>(null);
  /** Supplies the vanilla "speakingResponse" Form.io component with a way to upload its
   *  recording — see PlacementFormioContext for why this can't just be Angular's HttpClient. */
  placementContext = input<PlacementFormioContext | null>(null);
  /** 2026-08-13 — opt-in: numbers every scorable top-level question (radio/select/selectboxes/
   *  checkbox/textfield/textarea/gapFillCloze) 1, 2, 3… in schema order, with the number shown at
   *  the question's top-left corner (see `.sf-question-number` in styles.css). Off by default —
   *  Placement/Onboarding render one item/step at a time and were never asked for this; turned on
   *  explicitly by Exercise-rendering callers (admin preview + the real student runtime), where an
   *  Exercise can contain several scored questions in one form. */
  showQuestionNumbers = input(false);

  /** Emits the Form.io submission's `.data` object whenever the form is submitted. */
  submit = output<any>();
  /** Emits the current submission `.data` object on every change — for debounced draft-saving. */
  change = output<any>();
  /** Emits once the Form.io instance has finished creating and is ready to use. */
  formReady = output<any>();

  @ViewChild('host', { static: true }) host!: ElementRef<HTMLDivElement>;

  private formInstance: any = null;
  private lastSchema: any = undefined;

  ngOnChanges(changes: SimpleChanges): void {
    const schemaChanged = changes['schema'] && changes['schema'].currentValue !== this.lastSchema;
    if (schemaChanged) {
      this.lastSchema = this.schema();
      this.buildForm();
      return;
    }
    if (changes['disabled'] && this.formInstance) {
      this.formInstance.disabled = this.disabled();
    }
    if (changes['audioSrc'] && !schemaChanged) {
      this.applyAudioSrc();
    }
  }

  ngOnDestroy(): void {
    this.destroyForm();
  }

  /** Triggers Form.io's own submission pipeline (validation + the 'submit' event) programmatically
   *  — useful if a caller wants its own "Submit" button instead of relying on the form's last-page
   *  submit button (Form.io wizards render one natively, which is usually sufficient). */
  submitForm(): void {
    this.formInstance?.submit();
  }

  private buildForm(): void {
    this.destroyForm();
    const schema = this.schema();
    if (!schema || !this.host?.nativeElement) return;

    Formio.createForm(this.host.nativeElement, schema, {
      submission: { data: this.submissionData() ?? {} },
      noAlerts: false,
      placementContext: this.placementContext(),
    }).then((instance: any) => {
      this.formInstance = instance;
      if (this.disabled()) instance.disabled = true;

      instance.on('submit', (submission: any) => {
        this.submit.emit(submission?.data ?? {});
      });
      instance.on('change', (value: any) => {
        this.change.emit(value?.data ?? this.formInstance?.submission?.data ?? {});
      });

      this.formReady.emit(instance);
      this.applyAudioSrc();
      if (this.showQuestionNumbers()) this.numberQuestions();
    });
  }

  /** Finds the schema's "audioPlayer" component (if any) and pushes the resolved URL into it. */
  private applyAudioSrc(): void {
    if (!this.formInstance?.everyComponent) return;
    this.formInstance.everyComponent((component: any) => {
      if (component?.component?.type === 'audioPlayer' && typeof component.setAudioSrc === 'function') {
        component.setAudioSrc(this.audioSrc());
      }
    });
  }

  /** Numbers every scorable question 1, 2, 3… in the order Form.io walks them (which matches
   *  schema/visual order), continuing the same running count across the whole form.
   *
   *  Most types get one number each, stamped as a `.sf-question-number` badge at the top-left
   *  corner of their rendered element (`.sf-question-numbered` makes that element the positioning
   *  context). "gapFillCloze" is different: each of its blanks is its own independently-scored
   *  answer (its own top-level submission key — see GapFillClozeComponent's own doc comment), so
   *  each blank gets its own small number at its own top-left corner instead of one number for the
   *  whole passage — delegated to GapFillClozeComponent.numberBlanks(), which also returns the
   *  updated running count. Re-run per schema rebuild since Form.io recreates its DOM. */
  private numberQuestions(): void {
    if (!this.formInstance?.everyComponent) return;
    let n = 0;
    this.formInstance.everyComponent((component: any) => {
      const type = component?.component?.type;
      if (type === 'gapFillCloze' && typeof component.numberBlanks === 'function') {
        n = component.numberBlanks(n);
        return;
      }
      // A reorder datagrid (reorder_words/reorder_paragraphs) is one question as a whole —
      // isNumberableQuestion() already counts the datagrid itself. Its row cells are plain
      // textfield/textarea components under the hood (so they'd otherwise match TEXT_TYPES and
      // get their own numbers too, one per word/paragraph). Skip anything nested inside a
      // datagrid; only the datagrid's own top-level number should show.
      if (this.isInsideDatagrid(component)) return;
      if (!isNumberableQuestion(component?.component)) return;
      const el: HTMLElement | undefined = component.element;
      if (!el) return;
      n++;
      el.classList.add('sf-question-numbered');
      let badge = el.querySelector(':scope > .sf-question-number') as HTMLElement | null;
      if (!badge) {
        badge = document.createElement('span');
        badge.className = 'sf-question-number';
        el.insertBefore(badge, el.firstChild);
      }
      badge.textContent = String(n);
    });
  }

  /** Walks up a Form.io component instance's `.parent` chain to check whether it lives inside a
   *  datagrid (used to exclude reorder-datagrid row cells from top-level question numbering). */
  private isInsideDatagrid(component: any): boolean {
    let parent = component?.parent;
    while (parent) {
      if (parent?.component?.type === 'datagrid') return true;
      parent = parent.parent;
    }
    return false;
  }

  private destroyForm(): void {
    if (this.formInstance) {
      try {
        this.formInstance.destroy(true);
      } catch {
        // best-effort teardown
      }
      this.formInstance = null;
    }
  }
}
