import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { Router } from '@angular/router';
import { of } from 'rxjs';
import { AdminLessonsComponent } from './admin-lessons.component';
import { AdminLessonService } from '../../../core/services/admin-lesson.service';
import { AdminExerciseService } from '../../../core/services/admin-exercise.service';
import { AdminBulkRepairService } from '../../../core/services/admin-bulk-repair.service';
import { LessonDto, LessonAiReviewResult, LessonListResult } from '../../../core/models/admin-lesson.models';

function makeLesson(overrides: Partial<LessonDto> = {}): LessonDto {
  return {
    id: 'lesson-1', title: 'Countries', body: '<p>Body.</p>',
    examplesJson: '[]', commonMistakesJson: '[]', usageNotes: null,
    cefrLevel: 'A1', skill: 'Vocabulary', subskill: null,
    contextTagsJson: '[]', focusTagsJson: '[]', difficultyBand: 1, estimatedMinutes: 5,
    sourceMode: 'Manual', generationProvider: null, generationModel: null, reviewStatus: 'Approved',
    createdByUserId: null, reviewedByUserId: null, approvedAtUtc: null, rejectedAtUtc: null, rejectionReason: null,
    reviewNotes: null, createdAt: '2026-01-01T00:00:00Z', updatedAtUtc: '2026-01-01T00:00:00Z', links: [],
    isArchived: false,
    aiReviewVerdict: null, aiReviewFindingsJson: null, aiReviewedAtUtc: null, aiReviewProvider: null, aiReviewModel: null,
    ...overrides,
  } as LessonDto;
}

describe('AdminLessonsComponent', () => {
  let fixture: ComponentFixture<AdminLessonsComponent>;
  let component: AdminLessonsComponent;
  let lessonSvc: jasmine.SpyObj<Partial<AdminLessonService>>;

  async function setup(listResult: LessonListResult = { items: [], totalCount: 0 }) {
    lessonSvc = {
      list: jasmine.createSpy('list').and.returnValue(of(listResult)),
      issuesSummary: jasmine.createSpy('issuesSummary').and.returnValue(of(null as never)),
      contentQualityIssues: jasmine.createSpy('contentQualityIssues').and.returnValue(of(null as never)),
      aiReview: jasmine.createSpy('aiReview').and.returnValue(of<LessonAiReviewResult>({
        lessonId: 'lesson-1', verdict: 'Pass', findings: [], provider: 'gemini', model: null, reviewedAtUtc: '2026-08-11T00:00:00Z',
      })),
      archive: jasmine.createSpy('archive').and.returnValue(of(undefined as never)),
    };

    await TestBed.configureTestingModule({
      imports: [AdminLessonsComponent],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: AdminLessonService, useValue: lessonSvc },
        { provide: AdminExerciseService, useValue: {} },
        { provide: AdminBulkRepairService, useValue: { run: jasmine.createSpy('run') } },
        { provide: Router, useValue: { navigate: jasmine.createSpy('navigate') } },
      ],
    }).compileComponents();

    fixture = TestBed.createComponent(AdminLessonsComponent);
    component = fixture.componentInstance;
    fixture.detectChanges();
    await fixture.whenStable();
  }

  it('aiReviewHasIssues is false for a Lesson that has never been reviewed', async () => {
    await setup();
    expect(component.aiReviewHasIssues(makeLesson())).toBeFalse();
  });

  it('aiReviewHasIssues is false for a clean Pass verdict', async () => {
    await setup();
    const lesson = makeLesson({ aiReviewVerdict: 'Pass', aiReviewFindingsJson: '[]' });
    expect(component.aiReviewHasIssues(lesson)).toBeFalse();
  });

  it('aiReviewHasIssues is true when NeedsWork has findings, and the tooltip lists them (accepting legacy PascalCase)', async () => {
    await setup();
    const lesson = makeLesson({
      aiReviewVerdict: 'NeedsWork',
      aiReviewFindingsJson: JSON.stringify([{ Category: 'Media', Severity: 'Warning', Summary: 'Caption is jumbled.', Detail: null }]),
    });

    expect(component.aiReviewHasIssues(lesson)).toBeTrue();
    expect(component.aiReviewFindings(lesson)).toEqual([
      { category: 'Media', severity: 'Warning', summary: 'Caption is jumbled.', detail: null },
    ]);
    expect(component.aiReviewTooltip(lesson)).toContain('Caption is jumbled.');
    expect(component.aiReviewTooltip(lesson)).toContain('NeedsWork');
  });

  it('bulkAiReview calls aiReview for each selected Lesson', async () => {
    const lessons = [makeLesson({ id: 'lesson-1', title: 'Countries' }), makeLesson({ id: 'lesson-2', title: 'Colors' })];
    await setup({ items: lessons, totalCount: 2 });
    component.items.set(lessons);
    component.selectedIds.set(new Set(['lesson-1', 'lesson-2']));

    component.bulkAiReview();

    expect(lessonSvc.aiReview).toHaveBeenCalledWith('lesson-1');
    expect(lessonSvc.aiReview).toHaveBeenCalledWith('lesson-2');
  });

  it('startReviewAll skips already-reviewed Lessons when the option is checked', async () => {
    const reviewed = makeLesson({ id: 'lesson-1', title: 'Reviewed', aiReviewVerdict: 'Pass' });
    const unreviewed = makeLesson({ id: 'lesson-2', title: 'Unreviewed' });
    await setup({ items: [reviewed, unreviewed], totalCount: 2 });
    component.reviewAllSkipReviewed = true;

    component.startReviewAll();

    expect(lessonSvc.aiReview).not.toHaveBeenCalledWith('lesson-1');
    expect(lessonSvc.aiReview).toHaveBeenCalledWith('lesson-2');
    expect(component.reviewAllRunning()).toBeFalse();
    expect(component.reviewAllResultSummary()).toContain('1 of 1');
  });

  it('startReviewAll reviews every Lesson, including already-reviewed ones, when the option is unchecked', async () => {
    const reviewed = makeLesson({ id: 'lesson-1', title: 'Reviewed', aiReviewVerdict: 'Pass' });
    const unreviewed = makeLesson({ id: 'lesson-2', title: 'Unreviewed' });
    await setup({ items: [reviewed, unreviewed], totalCount: 2 });
    component.reviewAllSkipReviewed = false;

    component.startReviewAll();

    expect(lessonSvc.aiReview).toHaveBeenCalledWith('lesson-1');
    expect(lessonSvc.aiReview).toHaveBeenCalledWith('lesson-2');
    expect(component.reviewAllResultSummary()).toContain('2 of 2');
  });

  it('startReviewAll reports a friendly message when every Lesson is already reviewed and skip is on', async () => {
    const reviewed = makeLesson({ id: 'lesson-1', title: 'Reviewed', aiReviewVerdict: 'Pass' });
    await setup({ items: [reviewed], totalCount: 1 });
    component.reviewAllSkipReviewed = true;

    component.startReviewAll();

    expect(lessonSvc.aiReview).not.toHaveBeenCalled();
    expect(component.reviewAllResultSummary()).toContain('already has a review');
  });

  it('startReviewAll pages through the full Lesson list, not just one page', async () => {
    const page1 = Array.from({ length: 2 }, (_, i) => makeLesson({ id: `p1-${i}`, title: `P1-${i}` }));
    const page2 = Array.from({ length: 1 }, (_, i) => makeLesson({ id: `p2-${i}`, title: `P2-${i}` }));
    await setup({ items: page1, totalCount: 3 }); // ngOnInit's own list() call — unused by this test
    (lessonSvc.list as jasmine.Spy).calls.reset();
    // 2 calls to page through fetchAllLessons, plus a 3rd from the loadAll() refresh startReviewAll
    // triggers once the run completes.
    (lessonSvc.list as jasmine.Spy).and.returnValues(
      of({ items: page1, totalCount: 3 }), of({ items: page2, totalCount: 3 }), of({ items: [...page1, ...page2], totalCount: 3 }));

    component.startReviewAll();

    expect(lessonSvc.list).toHaveBeenCalledTimes(3);
    expect(lessonSvc.aiReview).toHaveBeenCalledWith('p1-0');
    expect(lessonSvc.aiReview).toHaveBeenCalledWith('p1-1');
    expect(lessonSvc.aiReview).toHaveBeenCalledWith('p2-0');
  });
});
