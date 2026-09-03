/** Shared with the backend's ComponentScoringRule (LinguaCoach.Application.Placement) — kept in
 * sync manually since Form.io schemas cross the TS/C# boundary as plain JSON. Written onto the
 * *authoring* schema only (never the student-facing one) as `component.quiz = { enabled, rule }`
 * by the Form.io builder's Quiz tab; the server-side IFormIoQuizSchemaSplitter is the sole
 * authority that extracts/strips it before anything is served to students. */
export type QuizScoringKind = 'single_choice' | 'multiple_choice' | 'text_exact' | 'text_normalized' | 'ai_graded';

export interface QuizScoringRule {
  kind: QuizScoringKind;
  correctAnswer?: string;
  correctAnswers?: string[];
  points?: number;
  /** 2026-08-12 — optional per-question feedback text, authored in the same Quiz tab. Backend-only,
   *  shown in the admin Preview as Student / Module preview flows (ComponentFeedbackResolver) —
   *  never sent to the real student runtime. */
  correctFeedback?: string;
  incorrectFeedback?: string;
  /** 2026-08-13 — optional feedback per wrong single/multiple-choice option, keyed by the Form.io
   *  option value. Wins over incorrectFeedback when the student picked that specific option.
   *  Authored via the Quiz tab's "Feedback per wrong answer" grid (single/multiple choice only). */
  optionFeedback?: Record<string, string>;
  /** 2026-09-04 — only used by kind 'ai_graded'. Optional admin-authored rubric/goal text fed to
   *  the AI grader alongside the exercise's own instructions text. Authored via the Quiz tab's
   *  "Evaluation criteria" field (shown only when Match mode = "AI-graded"). */
  evaluationCriteria?: string;
  /** 2026-09-04 — always true for kind 'ai_graded' (never authored directly): this is what makes
   *  ComponentAnswerScorer/PlacementScoringService exclude the component from deterministic
   *  scoring (same mechanism the backend's own AI-graded composers already rely on), so it's
   *  scored exactly once — by FormIoAiGradedEvaluator — instead of also being counted as an
   *  always-wrong deterministic item. */
  requiresManualOrAiEvaluation?: boolean;
}

export interface QuizAnnotation {
  enabled: boolean;
  rule?: QuizScoringRule;
  /** Transient, builder-UI-only field for a single boolean checkbox's Yes/No picker — finalized
   * into `rule.correctAnswers` by `finalizeQuizAnnotations` before save, never sent as-is. */
  correctBoolAnswer?: 'true' | 'false';
  /** Transient, builder-UI-only field controlling whether a text component's rule.kind becomes
   * text_exact or text_normalized — finalized the same way. */
  matchMode?: 'text_exact' | 'text_normalized' | 'ai_graded';
}

const CHOICE_SINGLE_TYPES = new Set(['radio', 'select']);
const CHOICE_MULTI_TYPES = new Set(['selectboxes']);
const TEXT_TYPES = new Set(['textfield', 'textarea', 'spellingDrill']);
const CONTAINER_ARRAY_PROPS = ['components', 'columns', 'rows'] as const;

/** Derives each enabled component's final `quiz.rule.kind` (and, for the checkbox/text-mode
 * builder-only helper fields, the actual rule shape) from its Form.io component `type`, since the
 * admin never picks a "kind" directly — mirrors FormIoQuizSchemaSplitter's container-walk shape so
 * both sides agree on what "every component" means. Call this on the builder's live schema
 * immediately before serializing it for save. */
export function finalizeQuizAnnotations(schema: any): any {
  const clone = structuredClone(schema ?? {});
  walkArray(clone.components);
  return clone;
}

function walkArray(nodes: any): void {
  if (!Array.isArray(nodes)) return;
  for (const node of nodes) {
    if (node && typeof node === 'object') walkComponent(node);
  }
}

/** The Quiz tab's "Feedback per wrong answer" field is a Form.io datagrid, so the builder's live
 *  data shape is an array of `{value, feedback}` rows, not the `Record<string,string>` the
 *  finalized/saved shape uses (and what ComponentFeedbackResolver expects server-side). Drops rows
 *  with no option picked or blank feedback text. */
function finalizeOptionFeedback(rows: unknown): Record<string, string> | undefined {
  if (!Array.isArray(rows)) return undefined;
  const result: Record<string, string> = {};
  for (const row of rows) {
    const value = row?.value?.trim();
    const feedback = row?.feedback?.trim();
    if (value && feedback) result[value] = feedback;
  }
  return Object.keys(result).length > 0 ? result : undefined;
}

function walkComponent(component: any): void {
  if (component.quiz?.enabled === true) {
    const quiz: QuizAnnotation = component.quiz;
    const points = quiz.rule?.points ?? 1;
    // Carried through unchanged regardless of type — unlike kind/correctAnswer(s), feedback text
    // isn't derived from the component type, so it's not part of any of the branches below.
    const correctFeedback = quiz.rule?.correctFeedback?.trim() || undefined;
    const incorrectFeedback = quiz.rule?.incorrectFeedback?.trim() || undefined;
    const optionFeedback = finalizeOptionFeedback((quiz.rule as any)?.optionFeedback);

    if (CHOICE_SINGLE_TYPES.has(component.type)) {
      component.quiz.rule = { kind: 'single_choice', correctAnswer: quiz.rule?.correctAnswer, points, correctFeedback, incorrectFeedback, optionFeedback };
    } else if (CHOICE_MULTI_TYPES.has(component.type)) {
      component.quiz.rule = { kind: 'multiple_choice', correctAnswers: quiz.rule?.correctAnswers ?? [], points, correctFeedback, incorrectFeedback, optionFeedback };
    } else if (component.type === 'checkbox') {
      component.quiz.rule = { kind: 'multiple_choice', correctAnswers: [quiz.correctBoolAnswer ?? 'false'], points, correctFeedback, incorrectFeedback };
    } else if (TEXT_TYPES.has(component.type)) {
      if (quiz.matchMode === 'ai_graded') {
        const evaluationCriteria = (quiz.rule as any)?.evaluationCriteria?.trim() || undefined;
        component.quiz.rule = {
          kind: 'ai_graded', points, correctFeedback, incorrectFeedback, evaluationCriteria,
          requiresManualOrAiEvaluation: true,
        };
      } else {
        component.quiz.rule = { kind: quiz.matchMode === 'text_exact' ? 'text_exact' : 'text_normalized', correctAnswer: quiz.rule?.correctAnswer, points, correctFeedback, incorrectFeedback };
      }
    } else {
      // Not a scorable type — never leave a stray quiz annotation Form.io might have carried over.
      delete component.quiz;
    }
  }

  for (const prop of CONTAINER_ARRAY_PROPS) {
    const arr = component[prop];
    if (!Array.isArray(arr)) continue;
    for (const child of arr) {
      if (!child || typeof child !== 'object') continue;
      if (Array.isArray(child.components)) walkArray(child.components);
      else if (child.type) walkComponent(child);
    }
  }
}

/** Every component `key` present anywhere in the schema (recursing into nested
 * panel/columns/table/wizard containers, same shape as the backend's
 * FormIoQuizAnnotationCodec.CollectComponentKeys). Used by the onboarding editor's "Field
 * mapping" panel to show which backend-recognized keys the current draft schema actually has,
 * live as the admin edits — before ever saving. */
export function collectComponentKeys(schema: any): Set<string> {
  const keys = new Set<string>();
  walkKeys(schema?.components);
  return keys;

  function walkKeys(nodes: any): void {
    if (!Array.isArray(nodes)) return;
    for (const node of nodes) {
      if (!node || typeof node !== 'object') continue;
      if (typeof node.key === 'string') keys.add(node.key);
      for (const prop of CONTAINER_ARRAY_PROPS) {
        const arr = node[prop];
        if (!Array.isArray(arr)) continue;
        for (const child of arr) {
          if (!child || typeof child !== 'object') continue;
          if (Array.isArray(child.components)) walkKeys(child.components);
          else if (child.type) walkKeys([child]);
        }
      }
    }
  }
}

/** True if any component in the schema has quiz scoring enabled — for the editor's
 * "X of Y questions scored" summary line. */
export function countScoredComponents(schema: any): { scored: number; total: number } {
  let scored = 0;
  let total = 0;
  walkCount(schema?.components);
  return { scored, total };

  function walkCount(nodes: any): void {
    if (!Array.isArray(nodes)) return;
    for (const node of nodes) {
      if (!node || typeof node !== 'object') continue;
      const isScorable = CHOICE_SINGLE_TYPES.has(node.type) || CHOICE_MULTI_TYPES.has(node.type)
        || node.type === 'checkbox' || TEXT_TYPES.has(node.type);
      if (isScorable) {
        total++;
        if (node.quiz?.enabled === true) scored++;
      }
      for (const prop of CONTAINER_ARRAY_PROPS) {
        const arr = node[prop];
        if (!Array.isArray(arr)) continue;
        for (const child of arr) {
          if (!child || typeof child !== 'object') continue;
          if (Array.isArray(child.components)) walkCount(child.components);
          else if (child.type) walkCount([child]);
        }
      }
    }
  }
}

/** 2026-08-13 — one question, one number: used by FormioRendererComponent/FormioBuilderComponent's
 *  showQuestionNumbers and admin-exercise-detail's Answer key list, kept in sync manually across
 *  all three (one's a live-DOM/builder-instance walk, the other's a JSON-schema walk). Covers
 *  every "quiz"-annotation-scorable type (radio/select/selectboxes/checkbox/textfield/textarea)
 *  plus a reorder-enabled stock "datagrid" (ScoringRuleKinds.OrderedSequence, e.g. reorder_words/
 *  reorder_paragraphs — scored as a whole component, not per-annotation, but still "one question,
 *  one number" the same as everything else). gapFillCloze is handled separately by its caller
 *  (each blank is its own question — see GapFillClozeComponent.numberBlanks()). */
export function isNumberableQuestion(component: { type?: string; reorder?: boolean } | null | undefined): boolean {
  if (!component) return false;
  if (component.type === 'datagrid') return component.reorder === true;
  return CHOICE_SINGLE_TYPES.has(component.type as string) || CHOICE_MULTI_TYPES.has(component.type as string)
    || component.type === 'checkbox' || TEXT_TYPES.has(component.type as string);
}
