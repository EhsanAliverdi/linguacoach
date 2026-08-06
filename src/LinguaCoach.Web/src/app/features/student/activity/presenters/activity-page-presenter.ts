import { ActivityDto, ActivityFeedbackDto, LearnContentVm, LessonContentVm } from '../../../../core/models/activity.models';

export type SkillIcon = 'speaking' | 'vocab' | 'listening' | 'writing' | 'reading';

export interface SkillBadge {
  label: string;
  background: string;
  color: string;
  icon: SkillIcon;
}

export type TeachBlock =
  | 'speakingScenario'
  | 'vocabLearning'
  | 'listeningLearning'
  | 'writingLearning'
  | 'patternLearning'
  | 'stagedLearning'
  | 'lessonContent'
  | 'exerciseRenderer';

export interface StagedLearningViewModel {
  block: 'stagedLearning';
  skillBadge: SkillBadge;
  ctaLabel: string;
  ctaAction: 'startPractice' | 'startWriting';
  learn: LearnContentVm;
}

/** Batch 6 (2026-08-07) — real Lesson content, used instead of AI-generated `learn` content
 *  whenever the activity traces back to a Lesson-linked Module (see ActivityDto.lesson). */
export interface LessonContentViewModel {
  block: 'lessonContent';
  skillBadge: SkillBadge;
  ctaLabel: string;
  ctaAction: 'startPractice' | 'startWriting';
  lesson: LessonContentVm;
}

export interface PatternLearningViewModel {
  block: 'patternLearning';
  skillBadge: SkillBadge;
  ctaLabel: string;
  ctaAction: 'startPractice' | 'startWriting';
  title?: string;
  learningGoal?: string;
  instructions?: string;
  teachingNote?: string;
  skillFocus?: string;
  instructionInSourceLanguage?: string;
  toneGuidance?: string;
}

export type PracticeBlock =
  | 'speakingRecord'
  | 'vocabPractice'
  | 'listeningPractice'
  | 'writingPractice'
  | 'exerciseRenderer';

export type FeedbackLayout = 'pattern' | 'legacy';

export interface BaseTeachViewModel {
  block: Exclude<TeachBlock, 'patternLearning' | 'stagedLearning' | 'lessonContent'>;
  skillBadge: SkillBadge;
  ctaLabel: string;
  ctaAction: 'startPractice' | 'startWriting';
}

export type TeachViewModel =
  | BaseTeachViewModel
  | PatternLearningViewModel
  | StagedLearningViewModel
  | LessonContentViewModel;

export interface PracticeViewModel {
  block: PracticeBlock;
  skillBadge: SkillBadge;
  scenario?: string;
  situation?: string;
  audience?: string;
  tone?: string;
  targetPhrases?: string[];
  targetVocabulary?: string[];
  exampleText?: string;
  commonMistakeToAvoid?: string;
  speakerRole?: string;
  listenerRole?: string;
}

/**
 * One presenter per ExercisePatternKey (PatternBackedPresenter) or per legacy
 * ActivityType (Legacy*Presenter bridges). Templates switch on
 * `.block`/`.layout` instead of `activityType`/`interactionMode` directly, so
 * new pattern keys only need a PatternBackedPresenter branch, not template changes.
 */
export interface ActivityPagePresenter {
  teachContent(activity: ActivityDto): TeachViewModel;
  practiceContent(activity: ActivityDto): PracticeViewModel;
  feedbackLayout(feedback: ActivityFeedbackDto): FeedbackLayout;
}

export function defaultFeedbackLayout(feedback: ActivityFeedbackDto): FeedbackLayout {
  return feedback.patternEvaluation ? 'pattern' : 'legacy';
}

/** Batch 6 (2026-08-07) — badge for a real Lesson, keyed off the Lesson's own `skill` taxonomy
 *  (grammar/vocabulary/pronunciation/listening/speaking/reading/writing) rather than reverse-
 *  engineering from an activity's interactionMode, since the real skill is already known. */
export function skillBadgeForLesson(skill: string | null): SkillBadge {
  switch (skill?.toLowerCase()) {
    case 'vocabulary':
      return { label: 'Vocabulary', background: '#ede9fe', color: '#6d28d9', icon: 'vocab' };
    case 'listening':
      return { label: 'Listening', background: '#e0f2fe', color: '#0369a1', icon: 'listening' };
    case 'reading':
      return { label: 'Reading', background: '#dcfce7', color: '#15803d', icon: 'reading' };
    case 'speaking':
      return { label: 'Speaking', background: '#fef3c7', color: '#92400e', icon: 'speaking' };
    case 'pronunciation':
      return { label: 'Pronunciation', background: '#fef3c7', color: '#92400e', icon: 'speaking' };
    case 'writing':
      return { label: 'Writing', background: 'var(--sp-writing-soft)', color: 'var(--sp-writing-ink)', icon: 'writing' };
    case 'grammar':
    default:
      return { label: 'Grammar', background: '#ede9fe', color: '#6d28d9', icon: 'vocab' };
  }
}

