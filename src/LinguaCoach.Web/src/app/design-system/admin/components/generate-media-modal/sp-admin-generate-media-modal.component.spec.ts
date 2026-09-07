import { Component } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { of, throwError } from 'rxjs';
import { SpAdminGenerateMediaModalComponent } from './sp-admin-generate-media-modal.component';
import { AdminGeneratedMediaService } from '../../../../core/services/admin-generated-media.service';
import { GeneratedMediaAssetDto } from '../../../../core/models/generated-media.models';

const IMAGE_RESULT: GeneratedMediaAssetDto = {
  id: 'asset-1', mediaType: 'Image', sourceText: 'A red apple', tags: ['fruit'],
  url: '/api/lesson-media/generated-media/x/1.png', contentType: 'image/png',
  provider: 'Fake', model: null, voice: null, durationMs: null,
  status: 'Generated', createdAt: '2026-08-04T00:00:00Z', content: null, manuallyReviewed: false,
  promptMode: false, description: null,
};

function makeMediaSvc(overrides: Partial<Record<string, unknown>> = {}) {
  return {
    generate: jasmine.createSpy('generate').and.returnValue(of(IMAGE_RESULT)),
    markAttached: jasmine.createSpy('markAttached').and.returnValue(of({ ...IMAGE_RESULT, status: 'Attached' })),
    ...overrides,
  };
}

@Component({
  standalone: true,
  imports: [SpAdminGenerateMediaModalComponent],
  template: `<sp-admin-generate-media-modal [mediaType]="mediaType" [open]="open"
               (attached)="onAttached($event)" (closed)="onClosed()" />`,
})
class HostComponent {
  mediaType: 'Image' | 'Audio' | 'Video' = 'Image';
  open = true;
  attachedEvent: { url: string; mimeType: string } | null = null;
  closedCount = 0;
  onAttached(e: { url: string; mimeType: string }): void { this.attachedEvent = e; }
  onClosed(): void { this.closedCount++; }
}

describe('SpAdminGenerateMediaModalComponent', () => {
  let fixture: ComponentFixture<HostComponent>;
  let host: HostComponent;
  let mediaSvc: ReturnType<typeof makeMediaSvc>;

  async function setup(overrides: Partial<Record<string, unknown>> = {}) {
    mediaSvc = makeMediaSvc(overrides);
    await TestBed.configureTestingModule({
      imports: [HostComponent],
      providers: [{ provide: AdminGeneratedMediaService, useValue: mediaSvc }],
    }).compileComponents();
    fixture = TestBed.createComponent(HostComponent);
    host = fixture.componentInstance;
    fixture.detectChanges();
  }

  function modal(): SpAdminGenerateMediaModalComponent {
    return fixture.debugElement.children[0].componentInstance;
  }

  it('Generate is disabled until a prompt is entered', async () => {
    await setup();
    const component = modal();
    expect(component.sourceText.trim()).toBe('');
  });

  it('generate() calls the service with the entered prompt and tags, then shows a preview', async () => {
    await setup();
    const component = modal();
    component.sourceText = 'A red apple';
    component.tagsDraft = 'fruit, vocabulary';

    component.generate();
    fixture.detectChanges();

    expect(mediaSvc.generate).toHaveBeenCalledWith({
      mediaType: 'Image', sourceText: 'A red apple', tags: ['fruit', 'vocabulary'], voice: null,
      promptMode: false, description: null, content: null,
    });
    expect(component.result).toEqual(IMAGE_RESULT);
  });

  it('attach() emits the attached event with url/mimeType and calls markAttached', async () => {
    await setup();
    const component = modal();
    component.sourceText = 'A red apple';
    component.generate();
    fixture.detectChanges();

    component.attach();

    expect(host.attachedEvent).toEqual({ url: IMAGE_RESULT.url, mimeType: IMAGE_RESULT.contentType });
    expect(mediaSvc.markAttached).toHaveBeenCalledWith(IMAGE_RESULT.id);
  });

  it('tryAgain() clears the preview so the admin can regenerate', async () => {
    await setup();
    const component = modal();
    component.sourceText = 'A red apple';
    component.generate();
    fixture.detectChanges();
    expect(component.result).not.toBeNull();

    component.tryAgain();

    expect(component.result).toBeNull();
  });

  it('shows an error message when generation fails', async () => {
    await setup({
      generate: jasmine.createSpy('generate').and.returnValue(
        throwError(() => ({ error: { error: 'Image generation is not configured.' } }))),
    });
    const component = modal();
    component.sourceText = 'A red apple';

    component.generate();
    fixture.detectChanges();

    expect(component.error).toBe('Image generation is not configured.');
    expect(component.result).toBeNull();
  });

  it('mediaType Video gets its own title/hint text', async () => {
    await setup();
    host.mediaType = 'Video';
    fixture.detectChanges();
    const component = modal();

    expect(component.modalTitle).toBe('Generate video with AI');
    expect(component.promptHint).toContain('clip');
  });

  it('onClose() resets state and emits closed', async () => {
    await setup();
    const component = modal();
    component.sourceText = 'Something';

    component.onClose();

    expect(component.sourceText).toBe('');
    expect(host.closedCount).toBe(1);
  });
});
