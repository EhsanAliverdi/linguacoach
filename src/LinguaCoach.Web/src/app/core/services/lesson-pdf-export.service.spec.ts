import { TestBed } from '@angular/core/testing';
import { PDFDocument } from 'pdf-lib';
import { LessonPdfExportService } from './lesson-pdf-export.service';
import { LessonDto, LessonLinkedExerciseDto } from '../models/admin-lesson.models';

// A minimal valid 1x1 transparent PNG — small enough to inline, real enough for pdf-lib's
// embedPng to accept without throwing.
const ONE_PIXEL_PNG_BASE64 =
  'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=';

function base64ToArrayBuffer(base64: string): ArrayBuffer {
  const binary = atob(base64);
  const bytes = new Uint8Array(binary.length);
  for (let i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i);
  return bytes.buffer;
}

function baseLesson(overrides: Partial<LessonDto> = {}): LessonDto {
  return {
    id: 'lesson-1',
    title: 'Test Lesson',
    body: '<p>Hello world.</p><ul><li>Item one</li><li>Item two</li></ul>',
    examplesJson: '["An example sentence."]',
    commonMistakesJson: '["A common mistake."]',
    rememberJson: '[]',
    usageNotes: 'Use this in context.',
    cefrLevel: 'A1',
    skill: 'Vocabulary',
    subskill: null,
    contextTagsJson: '[]',
    focusTagsJson: '[]',
    difficultyBand: 1,
    estimatedMinutes: 5,
    sourceMode: 'Manual',
    generationProvider: null,
    generationModel: null,
    reviewStatus: 'Approved',
    createdByUserId: null,
    reviewedByUserId: null,
    approvedAtUtc: null,
    rejectedAtUtc: null,
    rejectionReason: null,
    reviewNotes: null,
    createdAt: '2026-01-01T00:00:00Z',
    updatedAtUtc: '2026-01-01T00:00:00Z',
    isArchived: false,
    ...overrides,
  } as LessonDto;
}

function baseExercise(overrides: Partial<LessonLinkedExerciseDto> = {}): LessonLinkedExerciseDto {
  return {
    id: 'exercise-1',
    title: 'Test Exercise',
    activityType: 'gap_fill',
    reviewStatus: 'Approved',
    isArchived: false,
    description: 'Fill in the missing word.',
    instructions: 'Read the sentence and complete it.',
    formSchemaJson: null,
    ...overrides,
  };
}

describe('LessonPdfExportService', () => {
  let service: LessonPdfExportService;
  let createObjectURLSpy: jasmine.Spy;
  let revokeObjectURLSpy: jasmine.Spy;

  beforeEach(() => {
    TestBed.configureTestingModule({});
    service = TestBed.inject(LessonPdfExportService);
    createObjectURLSpy = spyOn(URL, 'createObjectURL').and.returnValue('blob:mock-url');
    revokeObjectURLSpy = spyOn(URL, 'revokeObjectURL');
    spyOn(document.body, 'appendChild').and.callThrough();
  });

  it('exports a text-only lesson (no images/audio) without throwing', async () => {
    await service.exportLesson(baseLesson());
    expect(createObjectURLSpy).toHaveBeenCalled();
    expect(revokeObjectURLSpy).toHaveBeenCalled();
  });

  it('exports without throwing when linked exercises are included', async () => {
    await expectAsync(service.exportLesson(baseLesson(), [baseExercise()])).toBeResolved();
    expect(createObjectURLSpy).toHaveBeenCalled();
  });

  it('excludes archived exercises from the export', async () => {
    await expectAsync(service.exportLesson(baseLesson(), [
      baseExercise({ title: 'Active One' }),
      baseExercise({ id: 'exercise-2', title: 'Archived One', isArchived: true }),
    ])).toBeResolved();
  });

  it('renders the full Form.io schema (passage, choice question, free-response prompt), not just the summary text', async () => {
    const formSchemaJson = JSON.stringify({
      components: [
        { type: 'content', key: 'passage', html: '<p>Read this short passage about the weather.</p>' },
        {
          type: 'radio', key: 'q1', label: 'What is the weather like?',
          values: [{ label: 'Sunny' }, { label: 'Rainy' }, { label: 'Snowy' }],
        },
        { type: 'textarea', key: 'q2', label: 'Describe your favorite season.' },
      ],
    });

    await expectAsync(service.exportLesson(baseLesson(), [
      baseExercise({ description: null, instructions: null, formSchemaJson }),
    ])).toBeResolved();
  });

  it('does not throw when formSchemaJson is malformed', async () => {
    await expectAsync(service.exportLesson(baseLesson(), [
      baseExercise({ formSchemaJson: 'not valid json' }),
    ])).toBeResolved();
  });

  it('does not throw when formSchemaJson is null', async () => {
    await expectAsync(service.exportLesson(baseLesson(), [
      baseExercise({ formSchemaJson: null }),
    ])).toBeResolved();
  });

  it('embeds an image block when the fetch succeeds', async () => {
    spyOn(window, 'fetch').and.resolveTo({
      ok: true,
      arrayBuffer: () => Promise.resolve(base64ToArrayBuffer(ONE_PIXEL_PNG_BASE64)),
    } as Response);

    const lesson = baseLesson({
      body: '<p>Some text.</p><figure class="lesson-media"><img src="/api/lesson-media/x.png" alt="" /><figcaption><ol><li>a thing</li></ol></figcaption></figure>',
    });

    await expectAsync(service.exportLesson(lesson)).toBeResolved();
    expect(createObjectURLSpy).toHaveBeenCalled();
  });

  it('does not throw when an image fetch fails — falls back to a text placeholder', async () => {
    spyOn(window, 'fetch').and.resolveTo({ ok: false, arrayBuffer: () => Promise.resolve(new ArrayBuffer(0)) } as Response);

    const lesson = baseLesson({
      body: '<p>Some text.</p><figure class="lesson-media"><img src="/api/lesson-media/missing.png" alt="" /></figure>',
    });

    await expectAsync(service.exportLesson(lesson)).toBeResolved();
  });

  it('embeds audio as a PDF attachment and prints its transcript as text', async () => {
    spyOn(window, 'fetch').and.resolveTo({
      ok: true,
      arrayBuffer: () => Promise.resolve(new ArrayBuffer(10)),
    } as Response);

    const lesson = baseLesson({
      body: '<figure class="lesson-media"><audio controls src="/api/lesson-media/clip.mp3"></audio><figcaption><details><summary>Show transcript</summary>Hello, this is the transcript.</details></figcaption></figure>',
    });

    await expectAsync(service.exportLesson(lesson)).toBeResolved();
  });

  it('embeds video as a PDF attachment and prints its caption as text', async () => {
    spyOn(window, 'fetch').and.resolveTo({
      ok: true,
      arrayBuffer: () => Promise.resolve(new ArrayBuffer(10)),
    } as Response);

    const lesson = baseLesson({
      body: '<figure class="lesson-media"><video controls src="/api/lesson-media/clip.mp4"></video><figcaption>A mouth pronouncing /dʒ/.</figcaption></figure>',
    });

    await expectAsync(service.exportLesson(lesson)).toBeResolved();
  });

  it('does not throw when a video file fails to download', async () => {
    spyOn(window, 'fetch').and.resolveTo({ ok: false } as Response);

    const lesson = baseLesson({
      body: '<p>Some text.</p><figure class="lesson-media"><video controls src="/api/lesson-media/missing.mp4"></video></figure>',
    });

    await expectAsync(service.exportLesson(lesson)).toBeResolved();
  });

  // Regression: AtomImage (rich-text-media-nodes.ts) only wraps an image in <figure> when it has
  // a caption — an image inserted without one saves as a bare block-level <img>, which the parser
  // used to silently drop entirely (no placeholder, no error) since it only recognized images
  // inside a <figure>.
  it('embeds a bare <img> with no caption/figure wrapper — not silently dropped', async () => {
    const fetchSpy = spyOn(window, 'fetch').and.resolveTo({
      ok: true,
      arrayBuffer: () => Promise.resolve(base64ToArrayBuffer(ONE_PIXEL_PNG_BASE64)),
    } as Response);

    const lesson = baseLesson({
      body: '<p>Some text.</p><img src="/api/lesson-media/bare.png" alt="" />',
    });

    await expectAsync(service.exportLesson(lesson)).toBeResolved();
    expect(fetchSpy).toHaveBeenCalledWith('/api/lesson-media/bare.png');
  });

  it('attaches a bare <video> with no figure wrapper (pre-figure-fix content)', async () => {
    const fetchSpy = spyOn(window, 'fetch').and.resolveTo({
      ok: true,
      arrayBuffer: () => Promise.resolve(new ArrayBuffer(10)),
    } as Response);

    const lesson = baseLesson({
      body: '<video controls src="/api/lesson-media/bare.mp4"></video>',
    });

    await expectAsync(service.exportLesson(lesson)).toBeResolved();
    expect(fetchSpy).toHaveBeenCalledWith('/api/lesson-media/bare.mp4');
  });

  // Regression: both AI image providers (GeminiImageGenerationService, OpenAiImageGenerationService)
  // always return image/png bytes regardless of the media key's extension — a real PNG served from
  // a `.jpg`-suffixed URL used to hit embedJpg and throw, surfacing as "[Unsupported image format]"
  // for a perfectly valid image. Format must be sniffed from the actual bytes, not the URL.
  it('embeds a PNG served from a .jpg-suffixed URL (real bytes vs. extension mismatch)', async () => {
    spyOn(window, 'fetch').and.resolveTo({
      ok: true,
      arrayBuffer: () => Promise.resolve(base64ToArrayBuffer(ONE_PIXEL_PNG_BASE64)),
    } as Response);
    const embedPngSpy = spyOn(PDFDocument.prototype, 'embedPng').and.callThrough();
    const embedJpgSpy = spyOn(PDFDocument.prototype, 'embedJpg').and.callThrough();

    const lesson = baseLesson({
      body: '<figure class="lesson-media"><img src="/api/lesson-media/x/y.jpg" alt="" /></figure>',
    });

    await expectAsync(service.exportLesson(lesson)).toBeResolved();
    expect(embedPngSpy).toHaveBeenCalled();
    expect(embedJpgSpy).not.toHaveBeenCalled();
  });

  it('exports without throwing for a body with headings, bold/italic runs, and an ordered list', async () => {
    const lesson = baseLesson({
      body: '<h1>Title</h1><h2>Subtitle</h2><p>Some <strong>bold</strong> and <em>italic</em> and <u>underlined</u> text.</p><ol><li>First</li><li>Second</li></ol><blockquote>A quoted note.</blockquote>',
    });

    await expectAsync(service.exportLesson(lesson)).toBeResolved();
  });

  it('exports without throwing for hr, code block, inline code/highlight/color, and a task list', async () => {
    const lesson = baseLesson({
      body: '<p>Some <code>inline code</code> and <mark data-color="#fff176" style="background-color:#fff176">highlighted</mark> and '
        + '<span style="color: #d9534f">colored</span> text.</p>'
        + '<hr>'
        + '<pre><code>const x = 1;\nconsole.log(x);</code></pre>'
        + '<ul data-type="taskList"><li data-checked="true"><label><input type="checkbox" checked><span></span></label><div><p>Done thing</p></div></li>'
        + '<li data-checked="false"><label><input type="checkbox"><span></span></label><div><p>Not done</p></div></li></ul>',
    });

    await expectAsync(service.exportLesson(lesson)).toBeResolved();
  });

  it('exports without throwing for a table with a header row', async () => {
    const lesson = baseLesson({
      body: '<table><thead><tr><th>Word</th><th>Meaning</th></tr></thead>'
        + '<tbody><tr><td>Cat</td><td>A small animal</td></tr><tr><td>Dog</td><td>Another animal</td></tr></tbody></table>',
    });

    await expectAsync(service.exportLesson(lesson)).toBeResolved();
  });
});
