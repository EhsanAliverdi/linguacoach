import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { Router } from '@angular/router';
import { of } from 'rxjs';
import { AdminLessonAuditComponent } from './admin-lesson-audit.component';
import { AdminLessonService } from '../../../core/services/admin-lesson.service';
import {
  LessonDto, LessonAiReviewResult, LessonAiFixProposal, LessonListResult,
} from '../../../core/models/admin-lesson.models';
import { RepairableItemSummary } from '../../../core/models/admin-repair.models';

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

describe('AdminLessonAuditComponent', () => {
  let fixture: ComponentFixture<AdminLessonAuditComponent>;
  let component: AdminLessonAuditComponent;
  let lessonSvc: jasmine.SpyObj<Partial<AdminLessonService>>;

  async function setup(overrides: Partial<Record<string, unknown>> = {}, listResult: LessonListResult = { items: [], totalCount: 0 }) {
    lessonSvc = {
      list: jasmine.createSpy('list').and.returnValue(of(listResult)),
      issuesSummary: jasmine.createSpy('issuesSummary').and.returnValue(of({ totalItems: 0, itemsWithIssues: 0 })),
      listWithIssues: jasmine.createSpy('listWithIssues').and.returnValue(of<RepairableItemSummary[]>([])),
      repair: jasmine.createSpy('repair').and.returnValue(of({} as never)),
      contentQualityIssues: jasmine.createSpy('contentQualityIssues').and.returnValue(of({ totalCount: 0, issues: [] })),
      aiReview: jasmine.createSpy('aiReview').and.returnValue(of<LessonAiReviewResult>({
        lessonId: 'lesson-1', verdict: 'Pass', findings: [], provider: 'gemini', model: null, reviewedAtUtc: '2026-08-11T00:00:00Z',
      })),
      proposeAiFix: jasmine.createSpy('proposeAiFix').and.returnValue(of<LessonAiFixProposal>({
        lessonId: 'lesson-1', explanation: 'Fixed it.', title: 'Countries (fixed)', body: '<p>Fixed body.</p>',
        examples: [], commonMistakes: [], remember: [], usageNotes: null, provider: 'gemini', model: null,
      })),
      update: jasmine.createSpy('update').and.returnValue(of(makeLesson())),
      listPronunciationVideosNeedingAttention: jasmine.createSpy('listPronunciationVideosNeedingAttention').and.returnValue(of([])),
      retryPronunciationVideo: jasmine.createSpy('retryPronunciationVideo').and.returnValue(of({} as never)),
      ...overrides,
    };

    await TestBed.configureTestingModule({
      imports: [AdminLessonAuditComponent],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        { provide: AdminLessonService, useValue: lessonSvc },
        { provide: Router, useValue: { navigate: jasmine.createSpy('navigate') } },
      ],
    }).compileComponents();

    fixture = TestBed.createComponent(AdminLessonAuditComponent);
    component = fixture.componentInstance;
    fixture.detectChanges();
    await fixture.whenStable();
  }

  it('loads and lists only Lessons with an open AI Review finding', async () => {
    const clean = makeLesson({ id: 'lesson-1', title: 'Clean', aiReviewVerdict: 'Pass', aiReviewFindingsJson: '[]' });
    const flagged = makeLesson({
      id: 'lesson-2', title: 'Flagged', aiReviewVerdict: 'NeedsWork',
      aiReviewFindingsJson: JSON.stringify([{ category: 'Content', severity: 'Warning', summary: 'Something is off.', detail: null }]),
    });
    await setup({}, { items: [clean, flagged], totalCount: 2 });

    expect(component.aiReviewLessons().map(l => l.id)).toEqual(['lesson-2']);
  });

  it('accepts legacy PascalCase finding JSON (pre-2026-08-10 rows)', async () => {
    const flagged = makeLesson({
      id: 'lesson-2', title: 'Flagged', aiReviewVerdict: 'Fail',
      aiReviewFindingsJson: JSON.stringify([{ Category: 'Content', Severity: 'Critical', Summary: 'Old row.', Detail: null }]),
    });
    await setup({}, { items: [flagged], totalCount: 1 });

    expect(component.aiReviewFindings(flagged)).toEqual([
      { category: 'Content', severity: 'Critical', summary: 'Old row.', detail: null },
    ]);
  });

  it('confirmReviewAll skips already-reviewed Lessons when the option is checked', async () => {
    const reviewed = makeLesson({ id: 'lesson-1', title: 'Reviewed', aiReviewVerdict: 'Pass', aiReviewFindingsJson: '[]' });
    const unreviewed = makeLesson({ id: 'lesson-2', title: 'Unreviewed' });
    await setup({}, { items: [reviewed, unreviewed], totalCount: 2 });
    component.reviewAllSkipReviewed = true;

    component.confirmReviewAll();

    expect(lessonSvc.aiReview).not.toHaveBeenCalledWith('lesson-1');
    expect(lessonSvc.aiReview).toHaveBeenCalledWith('lesson-2');
  });

  it('confirmReviewAll reviews every Lesson when the option is unchecked', async () => {
    const reviewed = makeLesson({ id: 'lesson-1', title: 'Reviewed', aiReviewVerdict: 'Pass', aiReviewFindingsJson: '[]' });
    const unreviewed = makeLesson({ id: 'lesson-2', title: 'Unreviewed' });
    await setup({}, { items: [reviewed, unreviewed], totalCount: 2 });
    component.reviewAllSkipReviewed = false;

    component.confirmReviewAll();

    expect(lessonSvc.aiReview).toHaveBeenCalledWith('lesson-1');
    expect(lessonSvc.aiReview).toHaveBeenCalledWith('lesson-2');
  });

  it('proposeFix then applyFix saves the proposal via update() and refreshes the list', async () => {
    const lesson = makeLesson({
      id: 'lesson-2', title: 'Flagged', aiReviewVerdict: 'NeedsWork',
      aiReviewFindingsJson: JSON.stringify([{ category: 'Content', severity: 'Warning', summary: 'Something is off.', detail: null }]),
    });
    await setup({}, { items: [lesson], totalCount: 1 });
    const finding = component.aiReviewFindings(lesson)[0];

    component.proposeFix(lesson, finding);
    expect(lessonSvc.proposeAiFix).toHaveBeenCalledWith('lesson-2', finding);
    expect(component.aiFixProposal()?.title).toBe('Countries (fixed)');

    component.applyFix(lesson);

    expect(lessonSvc.update).toHaveBeenCalledWith('lesson-2', jasmine.objectContaining({ title: 'Countries (fixed)', body: '<p>Fixed body.</p>' }));
    expect(component.aiFixProposal()).toBeNull();
  });

  it('fixOneRepair calls repair() and refreshes the repair list', async () => {
    const item: RepairableItemSummary = { id: 'lesson-3', title: 'Missing description' };
    await setup({ listWithIssues: jasmine.createSpy('listWithIssues').and.returnValue(of([item])) });

    expect(component.repairItems()).toEqual([item]);

    component.fixOneRepair(item);

    expect(lessonSvc.repair).toHaveBeenCalledWith('lesson-3');
  });

  it('loads content-quality issues for the advisory-only table', async () => {
    await setup({
      contentQualityIssues: jasmine.createSpy('contentQualityIssues').and.returnValue(of({
        totalCount: 1,
        issues: [{ lessonId: 'lesson-4', lessonTitle: 'Phone Numbers', code: 'transcript-mismatch', message: 'Body and audio disagree.' }],
      })),
    });

    expect(component.contentQualityIssues()?.totalCount).toBe(1);
    expect(component.filteredContentQualityIssues()[0].message).toBe('Body and audio disagree.');
  });
});
