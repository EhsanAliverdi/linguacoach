import { Formio } from '@formio/js';
import { escapeHtml } from '../escape-html';

/**
 * Custom Form.io component (registered via Formio.Components.addComponent in
 * register-custom-components.ts) — renders a text template with one or more blanks INLINE, at the
 * exact position they occur in the sentence/passage, book-style. Replaces the previous shape every
 * gap_fill/reading_fill_in_blanks/listening_fill_in_blanks Exercise used: a "content" component
 * showing the whole passage as flat text (blanks marked "(1) _____"), followed by a completely
 * separate stack of plain `textfield` components below it — visually disconnected from the text
 * they belonged to, which is the actual "doesn't feel like gap fill" bug (see 2026-08-12 review).
 *
 * Schema (student-safe — no correct answers, see ExerciseGenerationService.BuildCloze /
 * AiExerciseGenerationService.ComposeGapFill on the backend):
 *   {
 *     type: "gapFillCloze", key: "cloze", input: false,
 *     template: "Hi Maria, {{answer_0}} you coming to the party {{answer_1}} Friday?\nSure!",
 *     blanks: [{ key: "answer_0", widthCh: 8 }, { key: "answer_1", widthCh: 10 }],
 *   }
 * `template` splits on "\n" into separate lines/paragraphs (so a multi-line dialogue transcript
 * keeps its own line breaks, instead of being flattened into one paragraph) and each `{{key}}`
 * token becomes a real inline text input at that position.
 *
 * Each blank is a genuine nested Form.io `textfield` component (not a hand-rolled `<input>`),
 * created via the same Components.create()/init()/render()/attach() sequence Form.io's own
 * NestedComponent uses for its children (Table/Panel/Columns) — see NestedComponent.createComponent
 * in @formio/js. Critically, each nested textfield is given THIS component's own `this.data` (the
 * same data object this component's parent gave it — for a top-level component, that's the root
 * submission's `data` object), so every blank contributes its OWN top-level key
 * (`submission.data.answer_0`, `.answer_1`, …) exactly like today's flat `textfield`s did — no
 * change needed to ScoringRulesJson/ComponentAnswerScorer, which look up scores by that same flat
 * top-level key (see FormIoPatternEvaluator/PlacementScoringService.ScoreSubmission).
 */
const FormioComponentBase = (Formio as any).Components.components.base;

interface GapFillBlankSpec {
  key: string;
  widthCh?: number;
}

const BLANK_TOKEN_RE = /\{\{\s*([a-zA-Z0-9_]+)\s*\}\}/g;

export class GapFillClozeComponent extends FormioComponentBase {
  static schema(...extend: any[]) {
    return FormioComponentBase.schema(
      {
        type: 'gapFillCloze',
        label: 'Fill in the blanks',
        key: 'cloze',
        input: false,
        template: '',
        blanks: [] as GapFillBlankSpec[],
      },
      ...extend,
    );
  }

  static get builderInfo() {
    return {
      title: 'Gap Fill (Cloze)',
      group: 'basic',
      icon: 'i-cursor',
      weight: 93,
      schema: GapFillClozeComponent.schema(),
    };
  }

  static savedValueTypes() {
    return [];
  }

  /** 2026-08-13 — every stock Form.io component gets `.editForm` wired up explicitly by
   *  @formio/js's own `components/builder.js` (each type maps to its own `*.form.js`); a custom
   *  component registered via `Components.addComponent` gets none of that and must define its own
   *  `static editForm()`, or the builder has no settings-dialog schema to render for it — which is
   *  the actual cause of "can't drop it onto the canvas / can't open its edit button": both
   *  interactions open this same settings dialog (drop opens it immediately so the admin can set
   *  the template before the component is actually added), and with no editForm to render it
   *  either silently no-ops or throws.
   *
   *  Uses `Components.baseEditForm` — the same underlying mechanism the shared Quiz tab
   *  (quiz-edit-tab.ts) already extends stock components with — to get the standard Display tab
   *  (Label/Key/Tooltip/etc.) for free, and adds one new "Cloze" tab for this component's own
   *  `template`/`blanks` schema fields, PLUS each blank's own correct answer + optional feedback.
   *
   *  2026-08-13 — gapFillCloze doesn't get a "Quiz" tab like radio/select/textfield/etc. do
   *  (QUIZ_EDIT_FORM_OVERRIDES only maps those types) — it can't: one gapFillCloze component has
   *  *several* independently-scored blanks (each its own top-level submission key, not a single
   *  component-level answer), so a single "quiz.rule.correctAnswer" per component can't represent
   *  it. Instead each blank authors its own answer directly on itself; the backend's
   *  FormIoQuizAnnotationCodec.SplitGapFillClozeBlanks/EmbedGapFillClozeBlanks handle these the
   *  same way as the Quiz tab (student-safe schema keeps only key/widthCh; the answer/feedback move
   *  to ScoringRulesJson, keyed by each blank's own key). */
  static editForm(...extend: unknown[]) {
    const clozeTab = {
      key: 'cloze',
      label: 'Cloze',
      weight: 5,
      components: [
        {
          type: 'textarea',
          input: true,
          key: 'template',
          label: 'Template',
          rows: 6,
          weight: 0,
          tooltip: 'Use {{key}} tokens to mark each blank\'s position, e.g. "Hi Maria, {{answer_0}} you coming to the party {{answer_1}} Friday?". Use \\n for a line break.',
        },
        {
          type: 'datagrid',
          input: true,
          key: 'blanks',
          label: 'Blanks — one row per {{key}} token used above',
          weight: 10,
          tooltip: 'Width is optional. Correct answer is matched case/whitespace-insensitively. Feedback is optional and backend-only.',
          components: [
            { type: 'textfield', input: true, key: 'key', label: 'Blank key', weight: 0 },
            { type: 'number', input: true, key: 'widthCh', label: 'Width (characters)', weight: 10 },
            { type: 'textfield', input: true, key: 'correctAnswer', label: 'Correct answer', weight: 20 },
            { type: 'textarea', input: true, key: 'correctFeedback', label: 'Feedback when correct', rows: 2, weight: 30 },
            { type: 'textarea', input: true, key: 'incorrectFeedback', label: 'Feedback when incorrect', rows: 2, weight: 40 },
          ],
        },
      ],
    };
    return (Formio as any).Components.baseEditForm([clozeTab], ...extend);
  }

  get defaultSchema() {
    return GapFillClozeComponent.schema();
  }

  /** @formio/js's own base Component class is untyped (loaded dynamically off Formio.Components,
   *  not imported as a typed module) — this narrows `this` to `any` for calls into that API,
   *  since accessing them directly off `this` trips noPropertyAccessFromIndexSignature. */
  private get fio(): any {
    return this;
  }

  private get blanks(): GapFillBlankSpec[] {
    const raw = this.fio.component?.blanks;
    return Array.isArray(raw) ? raw : [];
  }

  private blankComponents: any[] = [];

  render(): string {
    const template: string = this.fio.component?.template ?? '';
    const lines = template.split('\n');
    const linesHtml = lines
      .map((line) => this.renderLine(line))
      .filter((html) => html.length > 0)
      .map((html) => `<p class="sf-gapfill-line">${html}</p>`)
      .join('');

    return super.render(`
      <div class="sf-gapfill">${linesHtml}</div>
    `);
  }

  /** Splits one template line on {{key}} tokens, escaping text segments and emitting a
   *  placeholder <span> (mounted with a real textfield component in attach()) for each blank. */
  private renderLine(line: string): string {
    if (line.trim().length === 0) return '';
    let out = '';
    let lastIndex = 0;
    BLANK_TOKEN_RE.lastIndex = 0;
    let match: RegExpExecArray | null;
    while ((match = BLANK_TOKEN_RE.exec(line)) !== null) {
      out += escapeHtml(line.slice(lastIndex, match.index));
      const key = match[1];
      out += `<span ref="blank" data-blank-key="${escapeHtml(key)}" class="sf-gapfill-blank"></span>`;
      lastIndex = BLANK_TOKEN_RE.lastIndex;
    }
    out += escapeHtml(line.slice(lastIndex));
    return out;
  }

  attach(element: HTMLElement) {
    this.fio.loadRefs(element, { blank: 'multiple' });
    this.mountBlanks();
    return super.attach(element);
  }

  /** 2026-08-13 — called by FormioRendererComponent's opt-in showQuestionNumbers: each blank is
   *  its own independently-scored answer (its own top-level submission key, not the gapFillCloze
   *  component's own key — see this file's top doc comment), so each gets its own small number
   *  badge at its own top-left corner rather than one number for the whole passage. `startNumber`
   *  is the running count from earlier questions in the form; returns the updated count so the
   *  caller can keep numbering whatever comes after this component. */
  numberBlanks(startNumber: number): number {
    const placeholders: HTMLElement[] = this.fio.refs?.blank ?? [];
    let n = startNumber;
    for (const placeholder of placeholders) {
      n++;
      let badge = placeholder.querySelector(':scope > .sf-blank-number') as HTMLElement | null;
      if (!badge) {
        badge = document.createElement('span');
        badge.className = 'sf-blank-number';
        placeholder.insertBefore(badge, placeholder.firstChild);
      }
      badge.textContent = String(n);
    }
    return n;
  }

  private mountBlanks(): void {
    this.destroyBlanks();
    const placeholders: HTMLElement[] = this.fio.refs?.blank ?? [];
    const specsByKey = new Map(this.blanks.map((b) => [b.key, b]));

    for (const placeholder of placeholders) {
      const key = placeholder.getAttribute('data-blank-key');
      if (!key) continue;
      const spec = specsByKey.get(key);

      const childSchema = {
        type: 'textfield',
        key,
        input: true,
        hideLabel: true,
        label: '',
        placeholder: '',
        autocomplete: 'off',
        tableView: false,
      };

      // Mirrors NestedComponent.createComponent's own sequence (see @formio/js
      // components/_classes/nested/NestedComponent.js) — this.data is passed through unchanged
      // (not namespaced under this component's own key), which is exactly what makes the child's
      // value land as a flat top-level submission.data[key], same as a sibling top-level component.
      const options = { ...this.fio.options, parent: this, parentVisible: this.fio.visible, root: this.fio.root || this, skipInit: true };
      const child = (Formio as any).Components.create(childSchema, options, this.fio.data, true);
      child.init();

      placeholder.innerHTML = child.render();
      child.attach(placeholder);
      if (spec?.widthCh) {
        const input: HTMLElement | null = placeholder.querySelector('input');
        if (input) input.style.width = `${spec.widthCh}ch`;
      }
      child.disabled = this.fio.disabled;
      this.blankComponents.push(child);
    }
  }

  private destroyBlanks(): void {
    for (const child of this.blankComponents) {
      try {
        child.destroy?.();
      } catch {
        // best-effort teardown — a stale child failing to detach cleanly must not block a redraw
      }
    }
    this.blankComponents = [];
  }

  /** Propagates disabled state to every blank's nested textfield. NestedComponent's own children
   *  get this for free by being registered in `this.components` (its `parentDisabled` setter
   *  iterates that array — see @formio/js NestedComponent.js) — our blanks live in a private
   *  `blankComponents` array instead, so it's forwarded explicitly here. Matters in practice:
   *  FormioRendererComponent disables the whole form while a submit request is in flight.
   *
   *  2026-08-13 — `?? []` guard: the base `Component` constructor calls `this.disabled = ...`
   *  synchronously from inside `super()` (see the constructor chain in the builder's
   *  "can't open edit" crash this was found from) — i.e. *before* this subclass's own
   *  `blankComponents = []` field initializer has run (class fields only initialize after `super()`
   *  returns). At that point `this.blankComponents` is still `undefined`, not yet `[]`. */
  set disabled(value: boolean) {
    super.disabled = value;
    for (const child of this.blankComponents ?? []) {
      if (child) child.disabled = value;
    }
  }

  get disabled(): boolean {
    return super.disabled;
  }

  detach(): void {
    this.destroyBlanks();
    super.detach?.();
  }

  destroy(all?: boolean): void {
    this.destroyBlanks();
    super.destroy?.(all);
  }
}
