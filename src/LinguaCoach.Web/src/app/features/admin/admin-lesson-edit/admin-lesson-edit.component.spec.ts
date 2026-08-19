import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ActivatedRoute, Router, convertToParamMap } from '@angular/router';
import { of } from 'rxjs';
import { AdminLessonEditComponent } from './admin-lesson-edit.component';
import { AdminLessonService } from '../../../core/services/admin-lesson.service';
import { LessonDto, LessonMediaUploadResult, UpdateLessonRequestBody, LessonAiReviewResult, LessonAiFixProposal } from '../../../core/models/admin-lesson.models';
import { environment } from '../../../../environments/environment';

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

  // ── Backward compatibility (2026-08-19): "Edit image" on an embed that predates Media Library
  // auto-registration used to be a dead end ("This image was not generated through the Media
  // Library, so it has no editor entry."). It now offers to register the existing file on the
  // spot instead. AdminGeneratedMediaService isn't mocked here (only AdminLessonService is), so
  // these go through the real HttpClient + HttpTestingController like an integration test of the
  // component's own wiring.
  describe('onEditImage backward compatibility', () => {
    let httpMock: HttpTestingController;
    const src = '/api/lesson-media/lesson-media/legacy/old.png';

    beforeEach(async () => {
      await setup();
      httpMock = TestBed.inject(HttpTestingController);
    });

    afterEach(() => httpMock.verify());

    it('opens the register-existing prompt when the embed has no Media Library entry (404)', () => {
      component.onEditImage(src);
      httpMock.expectOne(r => r.url === `${environment.apiUrl}/admin/generated-media/by-url`)
        .flush({ error: 'Not found' }, { status: 404, statusText: 'Not Found' });

      expect(component.registerExistingOpen()).toBeTrue();
      expect(component.registerExistingSrc()).toBe(src);
      expect(component.imageEditorLoadError()).toBe('');
    });

    it('shows the plain error for a non-404 failure instead of the register prompt', () => {
      component.onEditImage(src);
      httpMock.expectOne(r => r.url === `${environment.apiUrl}/admin/generated-media/by-url`)
        .flush({ error: 'Server exploded.' }, { status: 500, statusText: 'Server Error' });

      expect(component.registerExistingOpen()).toBeFalse();
      expect(component.imageEditorLoadError()).toBe('Server exploded.');
    });

    it('submitRegisterExisting registers the file and opens the media editor with the returned asset', () => {
      component.openRegisterExisting(src);
      component.registerExistingSourceText = 'A legacy diagram.';
      component.registerExistingTags = 'legacy, diagram';

      component.submitRegisterExisting();

      const req = httpMock.expectOne(`${environment.apiUrl}/admin/generated-media/register-existing`);
      expect(req.request.body).toEqual({ url: src, sourceText: 'A legacy diagram.', tags: ['legacy', 'diagram'], content: undefined });
      req.flush({
        id: 'asset-1', mediaType: 'Image', sourceText: 'A legacy diagram.', tags: ['legacy', 'diagram'],
        url: src, contentType: 'image/png', provider: 'Manual Upload', model: null, voice: null,
        durationMs: null, status: 'Attached', createdAt: '2026-08-19T00:00:00Z', content: null, manuallyReviewed: false,
      });

      expect(component.registerExistingOpen()).toBeFalse();
      expect(component.editingImageAssetId()).toBe('asset-1');
    });

    it('submitRegisterExisting surfaces a backend error without closing the prompt', () => {
      component.openRegisterExisting(src);
      component.registerExistingSourceText = 'A legacy diagram.';

      component.submitRegisterExisting();

      httpMock.expectOne(`${environment.apiUrl}/admin/generated-media/register-existing`)
        .flush({ error: 'This file no longer exists in storage.' }, { status: 400, statusText: 'Bad Request' });

      expect(component.registerExistingOpen()).toBeTrue();
      expect(component.registerExistingError()).toBe('This file no longer exists in storage.');
      expect(component.editingImageAssetId()).toBeNull();
    });
  });
});
