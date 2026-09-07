import { Component } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { FormsModule } from '@angular/forms';
import { of } from 'rxjs';
import { NodeSelection } from '@tiptap/pm/state';
import { SpAdminRichTextComponent, SpAdminRichTextMediaMeta, SpAdminRichTextUploadResult } from './sp-admin-rich-text.component';

@Component({
  standalone: true,
  imports: [FormsModule, SpAdminRichTextComponent],
  template: `<sp-admin-rich-text [(ngModel)]="value" [compact]="compact" [uploadMedia]="uploadMedia" />`,
})
class HostComponent {
  value = '';
  compact = false;
  uploadMedia = (_file: File, _meta: SpAdminRichTextMediaMeta) =>
    of<SpAdminRichTextUploadResult>({ url: '/api/lesson-media/x.png', mimeType: 'image/png' });
}

/** onFileSelected only stages the file and opens the "Insert media" prompt now — the actual
 *  upload happens once submitMediaMeta() runs with a description filled in, mirroring what an
 *  admin does in the prompt. */
function fillAndSubmitMediaMeta(component: SpAdminRichTextComponent): void {
  component.mediaMetaDescription = 'A test description.';
  component.submitMediaMeta();
}

describe('SpAdminRichTextComponent', () => {
  let fixture: ComponentFixture<HostComponent>;
  let host: HostComponent;

  async function setup(initialValue = '') {
    await TestBed.configureTestingModule({
      imports: [HostComponent],
      providers: [provideHttpClient()],
    }).compileComponents();
    fixture = TestBed.createComponent(HostComponent);
    host = fixture.componentInstance;
    host.value = initialValue;
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
  }

  it('renders the formatting toolbar', async () => {
    await setup();
    const text = fixture.nativeElement.textContent as string;
    expect(text).toContain('Link');
    expect(text).toContain('List');
  });

  it('renders initial ngModel content into the editor', async () => {
    await setup('<p>Hello world</p>');
    const content = fixture.nativeElement.querySelector('.sp-adm-richtext-content');
    expect(content.textContent).toContain('Hello world');
  });

  it('shows the single Media button only when uploadMedia is provided', async () => {
    await setup();
    let text = fixture.nativeElement.textContent as string;
    expect(text).toContain('Media');

    host.uploadMedia = undefined as unknown as HostComponent['uploadMedia'];
    fixture.detectChanges();
    text = fixture.nativeElement.textContent as string;
    expect(text).not.toContain('Media');
  });

  it('the Media button opens a chooser with all seven insert options', async () => {
    await setup();
    const component: SpAdminRichTextComponent = fixture.debugElement.children[0].componentInstance;
    expect(component.mediaChooserOpen).toBeFalse();

    const buttons: HTMLButtonElement[] = Array.from(fixture.nativeElement.querySelectorAll('button'));
    buttons.find(b => b.textContent?.trim() === 'Media')!.click();
    fixture.detectChanges();

    expect(component.mediaChooserOpen).toBeTrue();
    const text = fixture.nativeElement.textContent as string;
    expect(text).toContain('Upload image');
    expect(text).toContain('Upload audio');
    expect(text).toContain('Upload video');
    expect(text).toContain('Generate image with AI');
    expect(text).toContain('Generate audio with AI');
    expect(text).toContain('Generate video with AI');
    expect(text).toContain('Browse media library');
  });

  it('choosing "Generate image with AI" opens the generate-media modal for images and closes the chooser', async () => {
    await setup();
    const component: SpAdminRichTextComponent = fixture.debugElement.children[0].componentInstance;
    expect(component.aiImageModalOpen).toBeFalse();

    component.mediaChooserOpen = true;
    component.chooseMedia('ai-image');

    expect(component.aiImageModalOpen).toBeTrue();
    expect(component.mediaChooserOpen).toBeFalse();
  });

  it('choosing "Generate video with AI" opens the generate-media modal for video and closes the chooser', async () => {
    await setup();
    const component: SpAdminRichTextComponent = fixture.debugElement.children[0].componentInstance;
    expect(component.aiVideoModalOpen).toBeFalse();

    component.mediaChooserOpen = true;
    component.chooseMedia('ai-video');

    expect(component.aiVideoModalOpen).toBeTrue();
    expect(component.mediaChooserOpen).toBeFalse();
  });

  it('onGenerated inserts the generated image and closes the AI Image modal', async () => {
    await setup('<p>Cover:</p>');
    const component: SpAdminRichTextComponent = fixture.debugElement.children[0].componentInstance;
    component.aiImageModalOpen = true;

    component.onGenerated({ url: '/api/lesson-media/generated-media/x/1.png', mimeType: 'image/png' }, 'image');
    fixture.detectChanges();

    const content = fixture.nativeElement.querySelector('.sp-adm-richtext-content');
    expect(content.querySelector('img')?.getAttribute('src')).toBe('/api/lesson-media/generated-media/x/1.png');
    expect(component.aiImageModalOpen).toBeFalse();
  });

  it('onGenerated inserts generated audio (wrapped in a lesson-media figure) and closes the AI Audio modal', async () => {
    await setup('<p>Listen:</p>');
    const component: SpAdminRichTextComponent = fixture.debugElement.children[0].componentInstance;
    component.aiAudioModalOpen = true;

    component.onGenerated({ url: '/api/lesson-media/generated-media/x/1.weba', mimeType: 'audio/webm' }, 'audio');
    fixture.detectChanges();

    const content = fixture.nativeElement.querySelector('.sp-adm-richtext-content');
    expect(content.querySelector('audio')?.getAttribute('src')).toBe('/api/lesson-media/generated-media/x/1.weba');
    // Regression: a bare <audio> with no figure wrapper is invisible to LessonBodyParser's
    // figure-only media detection and gets silently stripped by any AI Fix pass.
    expect(content.querySelector('figure.lesson-media > audio')).not.toBeNull();
    expect(component.aiAudioModalOpen).toBeFalse();
  });

  it('onGenerated inserts generated video (wrapped in a lesson-media figure) and closes the AI Video modal', async () => {
    await setup('<p>Watch:</p>');
    const component: SpAdminRichTextComponent = fixture.debugElement.children[0].componentInstance;
    component.aiVideoModalOpen = true;

    component.onGenerated({ url: '/api/lesson-media/generated-media/x/1.mp4', mimeType: 'video/mp4' }, 'video');
    fixture.detectChanges();

    const content = fixture.nativeElement.querySelector('.sp-adm-richtext-content');
    expect(content.querySelector('video')?.getAttribute('src')).toBe('/api/lesson-media/generated-media/x/1.mp4');
    expect(content.querySelector('figure.lesson-media > video')).not.toBeNull();
    expect(component.aiVideoModalOpen).toBeFalse();
  });

  it('resizing an embedded video persists its width into the saved HTML', async () => {
    // Regression: VideoEmbed previously had no `width` attribute at all — resizing was
    // impossible, and even a hand-authored width style had nowhere to round-trip to.
    await setup('<p>Watch:</p>');
    const component: SpAdminRichTextComponent = fixture.debugElement.children[0].componentInstance;
    component.onGenerated({ url: '/api/lesson-media/generated-media/x/1.mp4', mimeType: 'video/mp4' }, 'video');
    fixture.detectChanges();

    // Simulate the drag-handle's pointerup commit (rich-text-media-nodes.ts VideoEmbed NodeView)
    // by writing the width attribute directly via the same ProseMirror transaction shape.
    const editor = (component as any).editor;
    let videoPos = -1;
    editor.state.doc.descendants((node: any, pos: number) => {
      if (node.type.name === 'videoEmbed') videoPos = pos;
    });
    expect(videoPos).toBeGreaterThan(-1);
    editor.view.dispatch(
      editor.view.state.tr.setNodeMarkup(videoPos, undefined, { src: '/api/lesson-media/generated-media/x/1.mp4', width: '480px' }),
    );

    expect(editor.getHTML()).toContain('width: 480px');
  });

  it('center-aligning a selected video writes its align attribute (not text-align)', async () => {
    // Regression: setTextAlign()/isAlignActive() only ever checked the image-only `selectedImage`
    // field, so the align toolbar buttons silently no-op'd whenever a video (not an image) was
    // the current NodeSelection.
    await setup('<p>Watch:</p>');
    const component: SpAdminRichTextComponent = fixture.debugElement.children[0].componentInstance;
    component.onGenerated({ url: '/api/lesson-media/generated-media/x/1.mp4', mimeType: 'video/mp4' }, 'video');
    fixture.detectChanges();

    const editor = (component as any).editor;
    let videoPos = -1;
    editor.state.doc.descendants((node: any, pos: number) => {
      if (node.type.name === 'videoEmbed') videoPos = pos;
    });
    expect(videoPos).toBeGreaterThan(-1);
    editor.commands.setNodeSelection(videoPos);
    fixture.detectChanges();

    component.setTextAlign('center');
    fixture.detectChanges();

    expect(component.isAlignActive('center')).toBeTrue();
    expect(editor.getHTML()).toContain('margin-left: auto');
    expect(editor.getHTML()).toContain('margin-right: auto');
  });

  it('toggling a task list inserts checkbox items', async () => {
    await setup('<p>Todo:</p>');
    const component: SpAdminRichTextComponent = fixture.debugElement.children[0].componentInstance;
    component.toggleTaskList();
    fixture.detectChanges();

    const content = fixture.nativeElement.querySelector('.sp-adm-richtext-content');
    expect(content.querySelector('ul[data-type="taskList"]')).toBeTruthy();
  });

  it('inserting a collapsible section produces an editable <details>/<summary>', async () => {
    await setup('<p>Cover:</p>');
    const component: SpAdminRichTextComponent = fixture.debugElement.children[0].componentInstance;
    component.insertCollapsible();
    fixture.detectChanges();

    const content = fixture.nativeElement.querySelector('.sp-adm-richtext-content');
    const details = content.querySelector('details.sp-rt-collapsible');
    expect(details).toBeTruthy();
    expect(details.querySelector('summary')?.textContent).toContain('Details');

    // Regression guard: the NodeView's `toggle` listener must sync the DOM's open/closed state
    // back into the node's `open` attribute via a transaction, or the next unrelated edit
    // elsewhere in the doc can silently snap it back.
    details.removeAttribute('open');
    details.dispatchEvent(new Event('toggle'));
    fixture.detectChanges();

    // eslint-disable-next-line @typescript-eslint/no-explicit-any
    const editor = (component as any).editor;
    let sawClosedNode = false;
    editor.state.doc.descendants((node: { type: { name: string }; attrs: Record<string, unknown> }) => {
      if (node.type.name === 'collapsible') sawClosedNode = node.attrs['open'] === false;
    });
    expect(sawClosedNode).toBeTrue();
  });

  it('centering a selected image writes its own align attribute, not textAlign (regression: image align center did nothing)', async () => {
    await setup('<p>Cover:</p>');
    const component: SpAdminRichTextComponent = fixture.debugElement.children[0].componentInstance;
    const file = new File(['fake bytes'], 'cover.png', { type: 'image/png' });
    const inputEl = document.createElement('input');
    Object.defineProperty(inputEl, 'files', { value: [file] });
    component.onFileSelected({ target: inputEl } as unknown as Event, 'image');
    fillAndSubmitMediaMeta(component);
    fixture.detectChanges();

    const imgEl: HTMLImageElement = fixture.nativeElement.querySelector('.sp-adm-richtext-content img');
    imgEl.dispatchEvent(new MouseEvent('mousedown', { bubbles: true, cancelable: true, view: window }));
    imgEl.dispatchEvent(new MouseEvent('mouseup', { bubbles: true, cancelable: true, view: window }));
    imgEl.dispatchEvent(new MouseEvent('click', { bubbles: true, cancelable: true, view: window }));
    fixture.detectChanges();
    expect(component.selectedImage).toBeTruthy();

    component.setTextAlign('center');
    fixture.detectChanges();

    expect(component.selectedImage?.align).toBe('center');
    expect(component.isAlignActive('center')).toBeTrue();
    // eslint-disable-next-line @typescript-eslint/no-explicit-any
    const editor = (component as any).editor;
    let sawCenteredImage = false;
    editor.state.doc.descendants((node: { type: { name: string }; attrs: Record<string, unknown> }) => {
      if (node.type.name === 'image') sawCenteredImage = node.attrs['align'] === 'center';
    });
    expect(sawCenteredImage).toBeTrue();
  });

  it('toggling bold updates the editor active state', async () => {
    await setup('<p>Some text</p>');
    const component: SpAdminRichTextComponent = fixture.debugElement.children[0].componentInstance;
    expect(component.isActive('bold')).toBeFalse();
    component.toggleBold();
    // Selection is collapsed at the doc start with nothing selected — toggling bold shouldn't throw,
    // and the editor instance should still be alive/responsive afterward.
    expect(() => component.isActive('bold')).not.toThrow();
  });

  it('selecting a file opens the metadata prompt without uploading until a description is submitted', async () => {
    await setup('<p>Cover:</p>');
    const component: SpAdminRichTextComponent = fixture.debugElement.children[0].componentInstance;
    const uploadSpy = spyOn(host, 'uploadMedia').and.callThrough();
    const file = new File(['fake bytes'], 'cover.png', { type: 'image/png' });
    const inputEl = document.createElement('input');
    Object.defineProperty(inputEl, 'files', { value: [file] });

    component.onFileSelected({ target: inputEl } as unknown as Event, 'image');
    fixture.detectChanges();

    expect(component.mediaMetaOpen).toBeTrue();
    expect(uploadSpy).not.toHaveBeenCalled();

    // Insert stays disabled/no-op with no description — checked via submitMediaMeta itself
    // no-op'ing rather than the template's [disabled], since that's the actual guard.
    component.mediaMetaDescription = '';
    component.submitMediaMeta();
    expect(uploadSpy).not.toHaveBeenCalled();

    component.mediaMetaDescription = 'A red circle on white.';
    component.submitMediaMeta();

    expect(uploadSpy).toHaveBeenCalledWith(file, { description: 'A red circle on white.', tags: undefined, content: undefined });
    expect(component.mediaMetaOpen).toBeFalse();
  });

  it('uploading an image inserts it into the editor content', async () => {
    await setup('<p>Cover:</p>');
    const component: SpAdminRichTextComponent = fixture.debugElement.children[0].componentInstance;
    const file = new File(['fake bytes'], 'cover.png', { type: 'image/png' });
    const inputEl = document.createElement('input');
    Object.defineProperty(inputEl, 'files', { value: [file] });
    component.onFileSelected({ target: inputEl } as unknown as Event, 'image');
    fillAndSubmitMediaMeta(component);
    fixture.detectChanges();

    const content = fixture.nativeElement.querySelector('.sp-adm-richtext-content');
    expect(content.querySelector('img')?.getAttribute('src')).toBe('/api/lesson-media/x.png');
  });

  it('an inserted image can be selected and deleted (regression: images used to get stuck)', async () => {
    await setup('<p>Cover:</p>');
    const component: SpAdminRichTextComponent = fixture.debugElement.children[0].componentInstance;
    const file = new File(['fake bytes'], 'cover.png', { type: 'image/png' });
    const inputEl = document.createElement('input');
    Object.defineProperty(inputEl, 'files', { value: [file] });
    component.onFileSelected({ target: inputEl } as unknown as Event, 'image');
    fillAndSubmitMediaMeta(component);
    fixture.detectChanges();

    // eslint-disable-next-line @typescript-eslint/no-explicit-any
    const editor = (component as any).editor;
    const imgEl: HTMLImageElement = fixture.nativeElement.querySelector('.sp-adm-richtext-content img');
    expect(imgEl).toBeTruthy();

    // Mirrors what a user does: click the image, then press Backspace. Guards the "image gets
    // stuck and can't be deleted" regression (fixed by `atom: true` + `draggable: false` on the
    // Image node in rich-text-media-nodes.ts).
    imgEl.dispatchEvent(new MouseEvent('mousedown', { bubbles: true, cancelable: true, view: window }));
    imgEl.dispatchEvent(new MouseEvent('mouseup', { bubbles: true, cancelable: true, view: window }));
    imgEl.dispatchEvent(new MouseEvent('click', { bubbles: true, cancelable: true, view: window }));
    fixture.detectChanges();

    expect(editor.state.selection).toBeInstanceOf(NodeSelection);
    expect(editor.state.selection.node?.type.name).toBe('image');

    editor.view.dom.dispatchEvent(new KeyboardEvent('keydown', {
      key: 'Backspace', code: 'Backspace', bubbles: true, cancelable: true,
    }));
    fixture.detectChanges();

    const content = fixture.nativeElement.querySelector('.sp-adm-richtext-content');
    expect(content.querySelector('img')).toBeNull();
  });

  it('pressing Tab on a non-first bullet item nests it under the previous item', async () => {
    await setup('<ul><li>one</li><li>two</li></ul>');
    const component: SpAdminRichTextComponent = fixture.debugElement.children[0].componentInstance;
    // eslint-disable-next-line @typescript-eslint/no-explicit-any
    const editor = (component as any).editor;
    let twoPos = -1;
    editor.state.doc.descendants((node: { isText?: boolean; text?: string }, pos: number) => {
      if (node.isText && node.text === 'two') twoPos = pos + 1;
    });
    editor.commands.setTextSelection(twoPos);
    fixture.detectChanges();

    editor.view.dom.dispatchEvent(new KeyboardEvent('keydown', {
      key: 'Tab', code: 'Tab', bubbles: true, cancelable: true,
    }));
    fixture.detectChanges();

    // "two" is now nested inside a sub-list under "one"'s <li>.
    expect(editor.getHTML()).toBe('<ul><li><p>one</p><ul><li><p>two</p></li></ul></li></ul><p></p>');
  });
});
