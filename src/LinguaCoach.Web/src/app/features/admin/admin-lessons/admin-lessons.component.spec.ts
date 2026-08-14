import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { Router } from '@angular/router';
import { of } from 'rxjs';
import { AdminLessonsComponent } from './admin-lessons.component';
import { AdminLessonService } from '../../../core/services/admin-lesson.service';
import { AdminExerciseService } from '../../../core/services/admin-exercise.service';
import { LessonDto, LessonAiReviewResult, LessonListResult } from '../../../core/models/admin-lesson.models';

function makeLesson(overrides: Partial<LessonDto> = {}): LessonDto {
  return {
    id: 'lesson-1', title: 'Countries', body: '<p>Body.</p>',
    examplesJson: '[]', commonMistakesJson: '[]', rememberJson: '[]', usageNotes: null,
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
      contentQualityIssues: jasmine.createSpy('contentQualityIssues').and.returnValue(of({ totalCount: 0, issues: [] })),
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

  // "Review All with AI" (walking every Lesson, with a skip-already-reviewed option) moved to the
  // dedicated /admin/lesson-library/audit page (2026-08-11 user correction — this list page had
  // accumulated too many stacked audit banners/actions) — see admin-lesson-audit.component.spec.ts
  // for those tests.

  it('openAudit navigates to the Lesson Audit page', async () => {
    await setup();
    const router = TestBed.inject(Router);

    component.openAudit();

    expect(router.navigate).toHaveBeenCalledWith(['/admin/lesson-library/audit']);
  });

  it('totalAuditIssueCount combines the repair and content-quality counts', async () => {
    await setup();
    component.issuesSummary.set({ totalItems: 10, itemsWithIssues: 3 });
    component.contentQualityIssueCount.set(2);

    expect(component.totalAuditIssueCount()).toBe(5);
  });
});
