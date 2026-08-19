import { ComponentFixture, TestBed } from '@angular/core/testing';
import { SpLessonStudentPreviewComponent } from './sp-lesson-student-preview.component';
import { LessonDto } from '../../../../core/models/admin-lesson.models';

const LESSON: LessonDto = {
  id: 'lesson-1', title: 'Present Perfect', body: '<p><strong>Used</strong> for past actions.</p>',
  examplesJson: '["<p>I have <em>visited</em> Paris.</p>"]', commonMistakesJson: '["<p>Confusing with simple past</p>"]',
  rememberJson: '[]',
  usageNotes: '<p>Common in <strong>spoken</strong> English.</p>', cefrLevel: 'B1', skill: 'grammar', subskill: 'Tenses',
  contextTagsJson: '[]', focusTagsJson: '[]', difficultyBand: 3, estimatedMinutes: 5,
  sourceMode: 'Manual', generationProvider: null, generationModel: null, reviewStatus: 'PendingReview',
  createdByUserId: null, reviewedByUserId: null, approvedAtUtc: null, rejectedAtUtc: null, rejectionReason: null,
  reviewNotes: null, createdAt: '2026-07-01T00:00:00Z', updatedAtUtc: '2026-07-01T00:00:00Z', links: [],
  isArchived: false,
  aiReviewVerdict: null, aiReviewFindingsJson: null, aiReviewedAtUtc: null, aiReviewProvider: null, aiReviewModel: null, skillGraphNodeId: null,
  manuallyReviewed: false,
};

describe('SpLessonStudentPreviewComponent', () => {
  let fixture: ComponentFixture<SpLessonStudentPreviewComponent>;

  beforeEach(async () => {
    await TestBed.configureTestingModule({ imports: [SpLessonStudentPreviewComponent] }).compileComponents();
    fixture = TestBed.createComponent(SpLessonStudentPreviewComponent);
    fixture.componentInstance.lesson = LESSON;
    fixture.detectChanges();
  });

  it('renders Body as actual HTML, not escaped tags', () => {
    const html = fixture.nativeElement.innerHTML as string;
    expect(html).toContain('<strong>Used</strong>');
    expect(html).not.toContain('&lt;strong&gt;');
  });

  it('renders each Example as HTML', () => {
    const html = fixture.nativeElement.innerHTML as string;
    expect(html).toContain('<em>visited</em>');
  });

  it('renders Usage Notes and Common Mistakes as HTML', () => {
    const html = fixture.nativeElement.innerHTML as string;
    expect(html).toContain('<strong>spoken</strong>');
    expect(html).toContain('Confusing with simple past');
  });

  // 2026-08-06 — "Show transcript doesn't work" (live user report). trustHtml() is called inline
  // from the template ([innerHTML]="trustHtml(lesson.body)"), so it runs on every change-detection
  // pass, not just when lesson.body actually changes. bypassSecurityTrustHtml() returns a *new*
  // SafeHtml wrapper object each call, so [innerHTML] sees a "changed" binding on every CD tick and
  // re-sets element.innerHTML — destroying and recreating the whole subtree, including any
  // <details open> state a student had just toggled. A click is itself a zone.js-patched event
  // that schedules CD, so the reset happens within the same tick as the click.
  it('does not reset an already-opened <details> disclosure on an unrelated change-detection pass', () => {
    fixture.componentInstance.lesson = {
      ...LESSON,
      body: '<p>Intro.</p><figure class="lesson-media"><audio controls src="/x.wav"></audio>'
        + '<figcaption><details><summary>Show transcript</summary>Secret transcript text.</details></figcaption></figure>',
    };
    fixture.detectChanges();

    const details: HTMLDetailsElement = fixture.nativeElement.querySelector('details');
    details.open = true;
    expect(fixture.nativeElement.textContent).toContain('Secret transcript text.');

    // Simulate the change-detection pass zone.js schedules after any DOM event (a click included)
    // — nothing about `lesson` actually changed.
    fixture.detectChanges();

    const detailsAfter: HTMLDetailsElement = fixture.nativeElement.querySelector('details');
    expect(detailsAfter.open).toBe(true);
    expect(fixture.nativeElement.textContent).toContain('Secret transcript text.');
  });
});
