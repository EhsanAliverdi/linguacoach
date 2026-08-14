import { Formio } from '@formio/js';
import { escapeHtml } from '../escape-html';

/**
 * 2026-08-13 — custom Form.io input component (registered via Formio.Components.addComponent in
 * register-custom-components.ts) — a real letter-box spelling drill, replacing a plain `textfield`
 * some already-generated Exercises (mislabeled "gap_fill") used instead: type the word one letter
 * per box, auto-advancing focus, submitted as a single joined string exactly like any other
 * top-level text answer — so it's scored the same way a `textfield` already is
 * (ComponentAnswerScorer.ScoreText, kind text_normalized/text_exact), no new scoring path needed.
 *
 * Schema (student-safe — no correct answer, see FormIoQuizAnnotationCodec.WalkComponentSplit's
 * spellingDrill special-case, which derives `letterCount` from the Quiz tab's authored
 * `correctAnswer` at save time and strips the answer itself, same "answers never reach the
 * student" invariant every other scorable type gets):
 *   { type: "spellingDrill", key: "q1", input: true, label: "Spell the name \"Kim\"", letterCount: 3 }
 *
 * Authored via the shared Quiz tab exactly like a textfield (spellingDrill is in TEXT_TYPES,
 * quiz-scoring-rule.model.ts, and reuses TEXT_TAB, quiz-edit-tab.ts) — the admin just types the
 * whole word as "Correct answer"; this component itself never needs its own editForm field for it.
 */
const FormioComponentBase = (Formio as any).Components.components.base;

export class SpellingDrillComponent extends FormioComponentBase {
  static schema(...extend: any[]) {
    return FormioComponentBase.schema(
      {
        type: 'spellingDrill',
        label: 'Spelling drill',
        key: 'spelling',
        input: true,
        letterCount: 5,
      },
      ...extend,
    );
  }

  static get builderInfo() {
    return {
      title: 'Spelling Drill',
      group: 'basic',
      icon: 'font',
      weight: 94,
      schema: SpellingDrillComponent.schema(),
    };
  }

  static savedValueTypes() {
    return [];
  }

  /** 2026-08-13 — same reason GapFillClozeComponent needs one: a custom component gets no
   *  `.editForm` for free the way stock Form.io types do (@formio/js's components/builder.js only
   *  wires that up for its own built-in types). Delegates straight to the standard base tabs —
   *  Label/Key/Tooltip on Display is enough; the answer itself is authored via the shared Quiz tab
   *  (spellingDrill is in TEXT_TYPES, so it gets the same TEXT_TAB radio/select/textfield/textarea
   *  types already use — see quiz-edit-tab.ts). */
  static editForm(...extend: unknown[]) {
    return (Formio as any).Components.baseEditForm(...extend);
  }

  get defaultSchema() {
    return SpellingDrillComponent.schema();
  }

  get emptyValue() {
    return '';
  }

  /** @formio/js's own base Component class is untyped (loaded dynamically off Formio.Components,
   *  not imported as a typed module) — this narrows `this` to `any` for calls into that API,
   *  since accessing them directly off `this` trips noPropertyAccessFromIndexSignature. */
  private get fio(): any {
    return this;
  }

  private get letterCount(): number {
    const raw = this.fio.component?.letterCount;
    return Number.isInteger(raw) && raw > 0 ? raw : 5;
  }

  render(): string {
    // Component.render()'s generic wrapper doesn't auto-render a label for a bare `Component`
    // subclass (only Field-derived stock types do that via their own template) — this component
    // *is* the question (its `label` is the prompt, e.g. "Spell the name \"Kim\""), so it must
    // show it explicitly, same convention as SpeakingResponseComponent/HighlightWordsComponent.
    const label = escapeHtml(this.fio.component?.label ?? '');
    const boxes = Array.from({ length: this.letterCount }, (_, i) =>
      `<input ref="letterBox" type="text" maxlength="1" autocomplete="off" class="sf-spelling-box" data-index="${i}" aria-label="Letter ${i + 1}" />`,
    ).join('');
    return super.render(`
      <div class="sf-spelling-drill">
        ${label ? `<div class="sf-spelling-label">${label}</div>` : ''}
        <div ref="boxRow" class="sf-spelling-boxes">${boxes}</div>
      </div>
    `);
  }

  attach(element: HTMLElement) {
    this.fio.loadRefs(element, { letterBox: 'multiple' });
    this.applyValue(this.fio.dataValue);

    const boxes: HTMLInputElement[] = this.fio.refs?.letterBox ?? [];
    boxes.forEach((box, i) => {
      this.fio.addEventListener(box, 'input', () => {
        // Single-character boxes — keep only the last typed char (handles overtype/paste-of-one).
        box.value = box.value.slice(-1);
        this.commitValue();
        if (box.value && boxes[i + 1]) boxes[i + 1].focus();
      });
      this.fio.addEventListener(box, 'keydown', (event: KeyboardEvent) => {
        if (event.key === 'Backspace' && !box.value && boxes[i - 1]) {
          boxes[i - 1].focus();
        }
      });
      // Typing/pasting a whole word into any box fills every box from that point on — the
      // realistic way an admin previewing (or a student on desktop) actually interacts with this.
      this.fio.addEventListener(box, 'paste', (event: ClipboardEvent) => {
        const pasted = event.clipboardData?.getData('text') ?? '';
        if (!pasted) return;
        event.preventDefault();
        for (let j = 0; j < pasted.length && i + j < boxes.length; j++) {
          boxes[i + j].value = pasted[i + j - i] ?? pasted[j];
        }
        this.commitValue();
      });
    });

    return super.attach(element);
  }

  private commitValue(): void {
    const boxes: HTMLInputElement[] = this.fio.refs?.letterBox ?? [];
    this.fio.setValue(boxes.map((b) => b.value).join(''));
  }

  private applyValue(value: unknown): void {
    const boxes: HTMLInputElement[] = this.fio.refs?.letterBox ?? [];
    const chars = typeof value === 'string' ? value.split('') : [];
    boxes.forEach((box, i) => {
      box.value = chars[i] ?? '';
    });
  }

  setValue(value: unknown, flags?: unknown): boolean {
    const changed = super.setValue(value, flags);
    this.applyValue(value);
    return changed;
  }

  set disabled(value: boolean) {
    super.disabled = value;
    const boxes: HTMLInputElement[] = this.fio.refs?.letterBox ?? [];
    for (const box of boxes) box.disabled = value;
  }

  get disabled(): boolean {
    return super.disabled;
  }
}
