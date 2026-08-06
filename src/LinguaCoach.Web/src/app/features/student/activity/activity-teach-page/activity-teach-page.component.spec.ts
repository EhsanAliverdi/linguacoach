import { ComponentFixture, TestBed } from '@angular/core/testing';
import { ActivityTeachPageComponent } from './activity-teach-page.component';
import { LessonContentViewModel } from '../presenters/activity-page-presenter';
import { makeActivity } from '../presenters/test-helpers';

const LESSON_TEACH: LessonContentViewModel = {
  block: 'lessonContent',
  skillBadge: { label: 'Listening', background: '#e0f2fe', color: '#0369a1', icon: 'listening' },
  ctaLabel: 'Start practice',
  ctaAction: 'startPractice',
  lesson: {
    lessonId: 'lesson-1',
    title: 'Understanding phone numbers and email addresses',
    body: '<p>Listen for <strong>oh</strong> as zero.</p>',
    examples: ['<p>"Fourteen ninety-five" &rarr; $14.95</p>'],
    commonMistakes: ['<p>Writing "oh" as the letter O.</p>'],
    usageNotes: '<p>Common at <em>checkout</em> counters.</p>',
    cefrLevel: 'A1',
    skill: 'listening',
    difficultyBand: 2,
  },
};

// 2026-08-07 (Batch 6) — real Lesson content reaching a student for the first time. Mirrors
// SpLessonStudentPreviewComponent's own regression coverage for the same class of bug: HTML
// fields must render as actual HTML (not escaped tags), and the SafeHtml precompute-in-setter
// pattern must not reset an already-opened <details> disclosure on an unrelated CD pass.
describe('ActivityTeachPageComponent — lessonContent block', () => {
  let fixture: ComponentFixture<ActivityTeachPageComponent>;

  beforeEach(async () => {
    await TestBed.configureTestingModule({ imports: [ActivityTeachPageComponent] }).compileComponents();
    fixture = TestBed.createComponent(ActivityTeachPageComponent);
    fixture.componentInstance.activity = makeActivity({ lesson: LESSON_TEACH.lesson });
    fixture.componentInstance.teach = LESSON_TEACH;
    fixture.detectChanges();
  });

  it('renders the Lesson title and body as actual HTML, not escaped tags', () => {
    const html = fixture.nativeElement.innerHTML as string;
    expect(html).toContain(LESSON_TEACH.lesson.title);
    expect(html).toContain('<strong>oh</strong>');
    expect(html).not.toContain('&lt;strong&gt;');
  });

  it('renders examples and common mistakes as HTML', () => {
    const html = fixture.nativeElement.innerHTML as string;
    expect(html).toContain('$14.95');
    expect(html).toContain('Writing "oh" as the letter O.');
  });

  it('wires the Continue-to-Practice button to startPractice', () => {
    const emitted = jasmine.createSpy('startPractice');
    fixture.componentInstance.startPractice.subscribe(emitted);

    const button: HTMLButtonElement = fixture.nativeElement.querySelector('[data-testid="teach-cta-btn"]');
    button.click();

    expect(emitted).toHaveBeenCalled();
  });

  it('does not reset an already-opened <details> transcript on an unrelated change-detection pass', () => {
    fixture.componentInstance.teach = {
      ...LESSON_TEACH,
      lesson: {
        ...LESSON_TEACH.lesson,
        body: '<p>Intro.</p><figure class="lesson-media"><audio controls src="/x.wav"></audio>'
          + '<figcaption><details><summary>Show transcript</summary>Secret transcript text.</details></figcaption></figure>',
      },
    };
    fixture.detectChanges();

    const details: HTMLDetailsElement = fixture.nativeElement.querySelector('details');
    details.open = true;
    expect(fixture.nativeElement.textContent).toContain('Secret transcript text.');

    fixture.detectChanges(); // unrelated CD pass, nothing about `teach` actually changed
    const detailsAfter: HTMLDetailsElement = fixture.nativeElement.querySelector('details');
    expect(detailsAfter.open).toBe(true);
  });
});
