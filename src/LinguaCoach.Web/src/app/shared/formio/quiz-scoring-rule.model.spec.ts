import { finalizeQuizAnnotations } from './quiz-scoring-rule.model';

describe('finalizeQuizAnnotations — ai_graded mode', () => {
  it('produces kind "ai_graded" with requiresManualOrAiEvaluation:true, no correctAnswer', () => {
    const schema = {
      components: [
        {
          type: 'textarea',
          key: 'answer',
          quiz: { enabled: true, matchMode: 'ai_graded', rule: { points: 1 } },
        },
      ],
    };

    const finalized = finalizeQuizAnnotations(schema);
    const rule = finalized.components[0].quiz.rule;

    expect(rule.kind).toBe('ai_graded');
    expect(rule.requiresManualOrAiEvaluation).toBe(true);
    expect(rule.correctAnswer).toBeUndefined();
  });

  it('carries evaluationCriteria through when authored', () => {
    const schema = {
      components: [
        {
          type: 'textarea',
          key: 'answer',
          quiz: {
            enabled: true,
            matchMode: 'ai_graded',
            rule: { points: 1, evaluationCriteria: 'Must ask a clarifying question.' },
          },
        },
      ],
    };

    const finalized = finalizeQuizAnnotations(schema);

    expect(finalized.components[0].quiz.rule.evaluationCriteria).toBe('Must ask a clarifying question.');
  });

  it('omits evaluationCriteria when left blank', () => {
    const schema = {
      components: [
        { type: 'textarea', key: 'answer', quiz: { enabled: true, matchMode: 'ai_graded', rule: { points: 1, evaluationCriteria: '  ' } } },
      ],
    };

    const finalized = finalizeQuizAnnotations(schema);

    expect(finalized.components[0].quiz.rule.evaluationCriteria).toBeUndefined();
  });

  it('still produces text_normalized for the default (non-ai_graded) match mode — regression guard', () => {
    const schema = {
      components: [
        { type: 'textfield', key: 'answer', quiz: { enabled: true, matchMode: 'text_normalized', rule: { correctAnswer: 'resilient', points: 1 } } },
      ],
    };

    const finalized = finalizeQuizAnnotations(schema);
    const rule = finalized.components[0].quiz.rule;

    expect(rule.kind).toBe('text_normalized');
    expect(rule.correctAnswer).toBe('resilient');
    expect(rule.requiresManualOrAiEvaluation).toBeUndefined();
  });

  it('applies to spellingDrill too (shares TEXT_TYPES with textfield/textarea)', () => {
    const schema = {
      components: [
        { type: 'spellingDrill', key: 'spelling', quiz: { enabled: true, matchMode: 'ai_graded', rule: { points: 1 } } },
      ],
    };

    const finalized = finalizeQuizAnnotations(schema);

    expect(finalized.components[0].quiz.rule.kind).toBe('ai_graded');
  });
});
