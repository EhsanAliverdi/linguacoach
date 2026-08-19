import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { ActivatedRoute, Router, convertToParamMap } from '@angular/router';
import { of } from 'rxjs';
import { AdminLessonEditComponent } from './admin-lesson-edit.component';
import { AdminLessonService } from '../../../core/services/admin-lesson.service';
import { LessonDto, LessonMediaUploadResult, UpdateLessonRequestBody, LessonAiReviewResult, LessonAiFixProposal } from '../../../core/models/admin-lesson.models';

const LESSON: LessonDto = {
  id: 'lesson-1', title: 'Present Perfect', body: '<p>Used for past actions.</p>',
  examplesJson: '["<p>I have visited Paris.</p>"]', commonMistakesJson: '["<p>Confusing with simple past</p>"]',
  rememberJson: '[]',
  usageNotes: '<p>Common in spoken English.</p>', cefrLevel: 'B1', skill: 'Grammar', subskill: 'Tenses',
  contextTagsJson: '["travel"]', focusTagsJson: '["past-experience"]', difficultyBand: 3, estimatedMinutes: 5,
  sourceMode: 'Manual', generationProvider: null, generationModel: null, reviewStatus: 'PendingReview',
  createdByUserId: null, reviewedByUserId: null, approvedAtUtc: null, rejectedAtUtc: null, rejectionReason: null,
  reviewNotes: null, createdAt: '2026-07-01T00:00:00Z', updatedAtUtc: '2026-07-01T00:00:00Z', links: [],
  isArchived: false,
  aiReviewVerdict: null, aiReviewFindingsJson: null, aiReviewedAtUtc: null, aiReviewProvider: null, aiReviewModel: null, skillGraphNodeId: null,
  manuallyReviewed: false,
};

function makeLessonService(overrides: Partial<Record<string, unknown>> = {}) {
  return {
    get: jasmine.createSpy('get').and.returnValue(of(LESSON)),
    update: jasmine.createSpy('update').and.returnValue(of({ ...LESSON, id: 'lesson-1' })),
    uploadMedia: jasmine.createSpy('uploadMedia').and.returnValue(
      of<LessonMediaUploadResult>({ storageKey: 'lesson-media/a/1.png', url: '/api/lesson-media/lesson-media/a/1.png', mimeType: 'image/png' })),
    aiReview: jasmine.createSpy('aiReview').and.returnValue(of<LessonAiReviewResult>({
      lessonId: 'lesson-1', verdict: 'NeedsWork',
      findings: [{ category: 'Content', severity: 'Warning', summary: 'Something is off.', detail: null }],
      provider: 'gemini', model: 'gemini-2.5-flash', reviewedAtUtc: '2026-08-11T00:00:00Z',
    })),
    proposeAiFix: jasmine.createSpy('proposeAiFix').and.returnValue(of<LessonAiFixProposal>({
      lessonId: 'lesson-1', explanation: 'Fixed the issue.', title: 'Present Perfect (fixed)',
      body: '<p>Corrected body.</p>', examples: ['<p>New example.</p>'], commonMistakes: [], remember: [], usageNotes: null,
      provider: 'gemini', model: 'gemini-2.5-flash',
    })),
    ...overrides,
  };
}

describe('AdminLessonEditComponent', () => {
  let fixture: ComponentFixture<AdminLessonEditComponent>;
  let component: AdminLessonEditComponent;
  let lessonSvc: ReturnType<typeof makeLessonService>;
  let router: Router;

  async function setup(overrides: Partial<Record<string, unknown>> = {}) {
    lessonSvc = makeLessonService(overrides);
    await TestBed.configureTestingModule({
      imports: [AdminLessonEditComponent],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: AdminLessonService, useValue: lessonSvc },
        {
          provide: ActivatedRoute,
          useValue: { snapshot: { paramMap: convertToParamMap({ id: 'lesson-1' }) } },
        },
      ],
    }).compileComponents();
    fixture = TestBed.createComponent(AdminLessonEditComponent);
    component = fixture.componentInstance;
    router = TestBed.inject(Router);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
  }

  it('loads the lesson and parses examples/commonMistakes into arrays of HTML strings', async () => {
    await setup();
    expect(component.title).toBe('Present Perfect');
    expect(component.body).toBe('<p>Used for past actions.</p>');
    expect(component.examples).toEqual(['<p>I have visited Paris.</p>']);
    expect(component.commonMistakes).toEqual(['<p>Confusing with simple past</p>']);
  });

  it('addExample/removeExample mutate the examples array', async () => {
    await setup();
    component.addExample();
    expect(component.examples.length).toBe(2);
    component.removeExample(0);
    expect(component.examples).toEqual(['']);
  });

  it('save requires a non-empty title and body (HTML tags alone do not count as content)', async () => {
    await setup();
    component.title = 'Present Perfect';
    component.body = '<p></p>';

    component.save();

    expect(component.error()).toContain('required');
    expect(lessonSvc.update).not.toHaveBeenCalled();
  });

  it('save sends the rich-text HTML as-is and drops blank example/mistake rows', async () => {
    await setup();
    const navigateSpy = spyOn(router, 'navigateByUrl');
    component.examples = ['<p>Real example</p>', '<p></p>', ''];
    component.commonMistakes = ['   ', '<p>Real mistake</p>'];

    component.save();

    const body = lessonSvc.update.calls.mostRecent().args[1] as UpdateLessonRequestBody;
    expect(body.body).toBe('<p>Used for past actions.</p>');
    expect(body.examples).toEqual(['<p>Real example</p>']);
    expect(body.commonMistakes).toEqual(['<p>Real mistake</p>']);
    expect(navigateSpy).toHaveBeenCalledWith('/admin/lesson-library/lesson-1');
  });

  it('openStudentPreview/closeStudentPreview toggle the preview modal', async () => {
    await setup();
    expect(component.studentPreviewOpen()).toBeFalse();
    component.openStudentPreview();
    expect(component.studentPreviewOpen()).toBeTrue();
    component.closeStudentPreview();
    expect(component.studentPreviewOpen()).toBeFalse();
  });

  // 2026-08-06: previewLesson is now a snapshot taken when the preview is opened (not a live
  // getter re-evaluated every change-detection pass — see the doc comment on openStudentPreview
  // for why: a fresh object on every CD tick reset any interactive state, e.g. an audio embed's
  // "Show transcript" disclosure, a moment after it was opened).
  it('previewLesson snapshots the live unsaved edits at the moment the preview is opened', async () => {
    await setup();
    component.title = 'Edited title (unsaved)';
    component.body = '<p>Edited body</p>';
    component.examples = ['<p>New example</p>'];

    component.openStudentPreview();
    const preview = component.previewLesson!;

    expect(preview.title).toBe('Edited title (unsaved)');
    expect(preview.body).toBe('<p>Edited body</p>');
    expect(JSON.parse(preview.examplesJson)).toEqual(['<p>New example</p>']);
    expect(preview.id).toBe('lesson-1');
  });

  it('runAiReview shows the result and does not overwrite unsaved form edits', async () => {
    await setup();
    component.title = 'Unsaved edited title';

    component.runAiReview();

    expect(lessonSvc.aiReview).toHaveBeenCalledWith('lesson-1');
    expect(component.aiReviewOpen()).toBeTrue();
    expect(component.aiReviewResult()?.verdict).toBe('NeedsWork');
    // The point of patching `item` directly instead of calling load(): unsaved form edits survive.
    expect(component.title).toBe('Unsaved edited title');
    expect(component.item?.aiReviewVerdict).toBe('NeedsWork');
  });

  it('openLastAiReview reconstructs the result from the Lesson\'s saved fields, accepting either casing', async () => {
    await setup({
      get: jasmine.createSpy('get').and.returnValue(of({
        ...LESSON,
        aiReviewVerdict: 'Fail',
        aiReviewFindingsJson: JSON.stringify([{ Category: 'Content', Severity: 'Critical', Summary: 'Old PascalCase finding.', Detail: null }]),
        aiReviewedAtUtc: '2026-08-10T00:00:00Z',
        aiReviewProvider: 'gemini',
        aiReviewModel: null,
      })),
    });

    component.openLastAiReview();

    expect(component.aiReviewOpen()).toBeTrue();
    expect(component.aiReviewResult()?.findings[0].summary).toBe('Old PascalCase finding.');
    expect(component.aiReviewResult()?.findings[0].severity).toBe('Critical');
  });

  it('applyFixToForm writes the proposal into the form fields without saving', async () => {
    await setup();
    component.proposeFix({ category: 'Content', severity: 'Warning', summary: 'Something is off.', detail: null });

    component.applyFixToForm();

    expect(component.title).toBe('Present Perfect (fixed)');
    expect(component.body).toBe('<p>Corrected body.</p>');
    expect(component.examples).toEqual(['<p>New example.</p>']);
    expect(component.fixApplied()).toBeTrue();
    expect(lessonSvc.update).not.toHaveBeenCalled();
  });
});
