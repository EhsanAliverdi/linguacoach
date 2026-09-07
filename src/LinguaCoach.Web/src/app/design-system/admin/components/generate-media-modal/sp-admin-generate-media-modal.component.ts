import { Component, EventEmitter, Input, Output } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { AdminGeneratedMediaService } from '../../../../core/services/admin-generated-media.service';
import { GeneratedMediaAssetDto, GeneratedMediaType } from '../../../../core/models/generated-media.models';
import { SpAdminModalComponent } from '../modal/sp-admin-modal.component';
import { SpAdminButtonComponent } from '../button/sp-admin-button.component';
import { SpAdminAlertComponent } from '../alert/sp-admin-alert.component';
import { SpAdminFormFieldComponent } from '../form-field/sp-admin-form-field.component';
import { SpAdminInputComponent } from '../input/sp-admin-input.component';
import { SpAdminTextareaComponent } from '../textarea/sp-admin-textarea.component';
import { SpAdminAudioEditorComponent } from '../audio-editor/sp-admin-audio-editor.component';

/**
 * Reusable "Generate with AI" flow: an admin types a text prompt/script, generates an
 * image or audio preview, and either attaches it (emits `attached` with the stable serving URL,
 * same shape `[uploadMedia]` callers already expect) or discards it (just closes — the
 * generation itself is never deleted, it stays in the AI media library for reuse per
 * IGeneratedMediaAssetService's contract). Deliberately generic — not aware of Lessons or any
 * other specific feature, so any admin content-authoring surface can reuse this component.
 */
@Component({
  selector: 'sp-admin-generate-media-modal',
  standalone: true,
  imports: [
    CommonModule,
    FormsModule,
    SpAdminModalComponent,
    SpAdminButtonComponent,
    SpAdminAlertComponent,
    SpAdminFormFieldComponent,
    SpAdminInputComponent,
    SpAdminTextareaComponent,
    SpAdminAudioEditorComponent,
  ],
  template: `
    <sp-admin-modal
      [open]="open"
      [title]="modalTitle"
      subtitle="Preview before deciding whether to attach it."
      variant="form"
      size="2xl"
      (closed)="onClose()"
    >
      <div class="sp-admin-form-stack">
        @if (mediaType === 'Audio') {
          <label class="sp-admin-hint" style="display:flex;align-items:center;gap:8px;cursor:pointer">
            <input type="checkbox" [(ngModel)]="promptMode" [disabled]="generating" />
            Prompt mode — write a generation brief (purpose/script/delivery instructions) instead of a literal transcript
          </label>
        }

        <sp-admin-form-field label="Prompt" [required]="true" [hint]="promptHint">
          <sp-admin-textarea [(ngModel)]="sourceText" [rows]="promptMode ? 12 : 4" [disabled]="generating" />
        </sp-admin-form-field>

        <sp-admin-form-field label="Description" hint="What this asset is/depicts, for the Media Library — distinct from the prompt above. Optional; can be filled in later.">
          <sp-admin-textarea [(ngModel)]="description" [rows]="2" [disabled]="generating" />
        </sp-admin-form-field>

        <sp-admin-form-field label="Content / transcript" [hint]="contentHint">
          <sp-admin-textarea [(ngModel)]="content" [rows]="2" [disabled]="generating" />
        </sp-admin-form-field>

        @if (mediaType === 'Audio') {
          <sp-admin-form-field label="Voice" hint="Leave blank to use the configured default voice.">
            <sp-admin-input [(ngModel)]="voice" [disabled]="generating" />
          </sp-admin-form-field>
        }

        @if (mediaType === 'Video') {
          <sp-admin-alert variant="info">
            Video generation can take several minutes (30s-6min) — the page will wait for it.
          </sp-admin-alert>
        }

        @if (mediaType === 'Audio' && promptMode) {
          <sp-admin-alert variant="info">
            A longer script (multiple vocabulary passes, several named pauses) can take a minute
            or more to generate — the page will wait for it.
          </sp-admin-alert>
        }

        <sp-admin-form-field label="Tags" hint="Comma-separated — helps find this again later.">
          <sp-admin-input [(ngModel)]="tagsDraft" [disabled]="generating" />
        </sp-admin-form-field>

        @if (error) { <sp-admin-alert variant="error">{{ error }}</sp-admin-alert> }

        @if (!result) {
          <sp-admin-button variant="primary" [disabled]="generating || !sourceText.trim()" (clicked)="generate()">
            {{ generating ? (mediaType === 'Video' ? 'Generating… (this can take a few minutes)' : 'Generating…') : 'Generate' }}
          </sp-admin-button>
        } @else {
          <div class="sp-admin-form-stack">
            @if (mediaType === 'Image') {
              <img [src]="result.url" alt="Generated preview" style="max-width:100%;border-radius:12px;display:block" />
            } @else if (mediaType === 'Video') {
              <video [src]="result.url" controls style="max-width:100%;border-radius:12px;display:block"></video>
            } @else {
              <audio [src]="displayAudioUrl" controls style="width:100%"></audio>
              <sp-admin-button variant="secondary" appearance="outline" size="sm" (clicked)="openAudioEditor()">
                ✂️ Edit audio
              </sp-admin-button>
            }
            <span class="sp-admin-hint">{{ result.provider }}{{ result.model ? ' · ' + result.model : '' }}</span>
          </div>
        }
      </div>

      <div slot="footer">
        @if (result) {
          <sp-admin-button variant="neutral" appearance="outline" (clicked)="tryAgain()">Try again</sp-admin-button>
          <sp-admin-button variant="primary" (clicked)="attach()">Attach</sp-admin-button>
        } @else {
          <sp-admin-button variant="neutral" appearance="outline" (clicked)="onClose()">Cancel</sp-admin-button>
        }
      </div>
    </sp-admin-modal>

    @if (showAudioEditor && result) {
      <sp-admin-audio-editor [assetId]="result.id" (saved)="onAudioEditorSaved($event)" (closeRequested)="closeAudioEditor()" />
    }
  `,
})
export class SpAdminGenerateMediaModalComponent {
  @Input() mediaType: GeneratedMediaType = 'Image';
  @Input() open = false;
  @Output() attached = new EventEmitter<{ url: string; mimeType: string }>();
  @Output() closed = new EventEmitter<void>();

  sourceText = '';
  description = '';
  content = '';
  voice = '';
  tagsDraft = '';
  promptMode = false;
  generating = false;
  error = '';
  result: GeneratedMediaAssetDto | null = null;

  // ── Edit audio before attaching (2026-08-21) — sp-admin-audio-editor edits the just-generated
  // (already-persisted-but-unattached) asset in place via the same replace-file endpoint every
  // other editor here uses; the returned asset (same id, same url, new bytes) replaces `result`
  // so "Attach" picks up the edited version. Cache-bust the preview <audio> the same way
  // AdminMediaEditorComponent.displayUrl() does — replace-file keeps the URL identical, so the
  // browser has no other signal the bytes changed.
  showAudioEditor = false;
  private audioCacheBustToken = Date.now();

  get displayAudioUrl(): string {
    return this.result ? `${this.result.url}?v=${this.audioCacheBustToken}` : '';
  }

  openAudioEditor(): void {
    if (!this.result) return;
    this.showAudioEditor = true;
  }

  closeAudioEditor(): void {
    this.showAudioEditor = false;
  }

  onAudioEditorSaved(asset: GeneratedMediaAssetDto): void {
    this.result = asset;
    this.audioCacheBustToken = Date.now();
  }

  constructor(private mediaSvc: AdminGeneratedMediaService) {}

  get modalTitle(): string {
    if (this.mediaType === 'Image') return 'Generate image with AI';
    if (this.mediaType === 'Video') return 'Generate video with AI';
    return 'Generate audio with AI';
  }

  get promptHint(): string {
    if (this.mediaType === 'Image') return 'Describe the image to generate.';
    if (this.mediaType === 'Video') return 'Describe the short clip to generate (a few seconds).';
    if (this.promptMode) {
      return 'Purpose, Script, and Generation instructions — e.g. "Script:" section is what gets '
        + 'spoken, everything else steers delivery (pacing, tone, pauses).';
    }
    return 'The exact text to read aloud.';
  }

  get contentHint(): string {
    if (this.mediaType === 'Audio') return 'The full transcript, if different from the prompt above. Optional — defaults to the prompt for a plain read-aloud.';
    return 'What the file actually shows/says — an AI image can\'t be trusted to render this accurately itself. Optional.';
  }

  private parseTags(): string[] {
    return this.tagsDraft.split(',').map(t => t.trim()).filter(t => t.length > 0);
  }

  generate(): void {
    if (!this.sourceText.trim()) return;
    this.generating = true;
    this.error = '';
    this.mediaSvc.generate({
      mediaType: this.mediaType,
      sourceText: this.sourceText.trim(),
      tags: this.parseTags(),
      voice: this.mediaType === 'Audio' ? (this.voice.trim() || null) : null,
      promptMode: this.mediaType === 'Audio' ? this.promptMode : false,
      description: this.description.trim() || null,
      content: this.content.trim() || null,
    }).subscribe({
      next: result => {
        this.generating = false;
        this.result = result;
      },
      error: err => {
        this.generating = false;
        this.error = err?.error?.error ?? 'Generation failed.';
      },
    });
  }

  tryAgain(): void {
    this.result = null;
    this.error = '';
    this.showAudioEditor = false;
  }

  attach(): void {
    if (!this.result) return;
    const { url, contentType, id } = this.result;
    this.attached.emit({ url, mimeType: contentType });
    this.mediaSvc.markAttached(id).subscribe({ error: () => {} });
    this.reset();
  }

  onClose(): void {
    this.reset();
    this.closed.emit();
  }

  private reset(): void {
    this.sourceText = '';
    this.description = '';
    this.content = '';
    this.voice = '';
    this.tagsDraft = '';
    this.promptMode = false;
    this.generating = false;
    this.error = '';
    this.result = null;
    this.showAudioEditor = false;
  }
}
