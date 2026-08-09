import { Component, ElementRef, EventEmitter, Input, OnDestroy, OnInit, Output, ViewChild, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { DomSanitizer, SafeResourceUrl } from '@angular/platform-browser';
import {
  SpAdminAlertComponent,
  SpAdminBadgeComponent,
  SpAdminButtonComponent,
  SpAdminCardComponent,
  SpAdminErrorStateComponent,
  SpAdminFileInputComponent,
  SpAdminFormFieldComponent,
  SpAdminInputComponent,
  SpAdminLoadingStateComponent,
  SpAdminPageBodyComponent,
  SpAdminPageHeaderComponent,
  SpAdminSectionHeaderComponent,
  SpAdminTextareaComponent,
} from '../../../design-system/admin';
import { AdminGeneratedMediaService } from '../../../core/services/admin-generated-media.service';
import { GeneratedMediaAssetDto, MediaUsageDto } from '../../../core/models/generated-media.models';

/**
 * Phase 2 (2026-08-06 media editor plan) — full-page media editor, replacing the old metadata-only
 * slide-over. Properties + replace (upload / AI regenerate-in-place) + Used-in-Lessons all live
 * here. The actual crop/filter/annotate canvas (Filerobot) is Phase 3 — this page is fully
 * functional without it, since upload-replace and AI-regenerate already cover "fix a bad image".
 */
@Component({
  selector: 'app-admin-media-editor',
  standalone: true,
  imports: [
    CommonModule, FormsModule, RouterLink,
    SpAdminAlertComponent, SpAdminBadgeComponent, SpAdminButtonComponent, SpAdminCardComponent,
    SpAdminErrorStateComponent, SpAdminFileInputComponent, SpAdminFormFieldComponent, SpAdminInputComponent,
    SpAdminLoadingStateComponent, SpAdminPageBodyComponent, SpAdminPageHeaderComponent,
    SpAdminSectionHeaderComponent, SpAdminTextareaComponent,
  ],
  templateUrl: './admin-media-editor.component.html',
  styleUrl: './admin-media-editor.component.css',
})
export class AdminMediaEditorComponent implements OnInit, OnDestroy {
  @ViewChild('photopeaFrame') photopeaFrame?: ElementRef<HTMLIFrameElement>;

  /** Set when embedded inline (e.g. inside a modal on the Lesson editor) instead of routed to
   *  directly — overrides the `:id` route param, and switches `cancel()` to emit
   *  `closeRequested` instead of navigating back to the Media Library. */
  @Input() embeddedAssetId?: string;
  @Output() closeRequested = new EventEmitter<void>();

  id = '';
  loading = signal(true);
  loadError = signal('');
  asset = signal<GeneratedMediaAssetDto | null>(null);

  usages = signal<MediaUsageDto[]>([]);
  usagesLoading = signal(false);

  // Properties panel
  content = '';
  sourceText = '';
  tagsDraft = '';
  savingProperties = signal(false);
  propertiesError = signal('');
  propertiesSaved = signal(false);

  // Replace via upload
  selectedFile: File | null = null;
  replacingFile = signal(false);
  replaceFileError = signal('');

  // Replace via AI regenerate
  regeneratePrompt = '';
  regenerating = signal(false);
  regenerateError = signal('');

  // Replace via full canvas editor — embedded Photopea (a genuine Photoshop-class editor: move
  // tool, selections, magic wand, layers, masks — well beyond what any MIT-licensed JS library
  // offers for free). Not open source, but free to embed, and no image ever leaves the browser:
  // we ship it bytes over postMessage and get bytes back the same way, never a server upload to
  // photopea.com. Protocol (confirmed live against https://www.photopea.com, not assumed from
  // docs): iframe posts back the string "done" once booted; we then postMessage() the current
  // asset as an ArrayBuffer to open it, and get another "done" once it's loaded; "Save & Replace"
  // posts a `saveToOE("png")` script, which replies with an ArrayBuffer of the exported PNG
  // followed by a trailing "done".
  showPhotopea = signal(false);
  photopeaLoading = signal(false);
  photopeaError = signal('');
  savingPhotopeaEdits = signal(false);
  photopeaSafeUrl: SafeResourceUrl | null = null;
  private photopeaBooted = false;
  private photopeaAwaitingOpen = false;
  private photopeaMessageHandler = (event: MessageEvent) => this.onPhotopeaMessage(event);
  private photopeaTimeoutHandle: ReturnType<typeof setTimeout> | null = null;

  constructor(
    private route: ActivatedRoute,
    private router: Router,
    private mediaSvc: AdminGeneratedMediaService,
    private sanitizer: DomSanitizer,
  ) {}

  ngOnInit(): void {
    this.id = this.embeddedAssetId ?? this.route.snapshot.paramMap.get('id') ?? '';
    this.load();
  }

  load(): void {
    this.loading.set(true);
    this.loadError.set('');
    this.mediaSvc.getById(this.id).subscribe({
      next: asset => {
        this.applyAsset(asset);
        this.loading.set(false);
        this.loadUsages();
      },
      error: err => {
        this.loadError.set(err?.error?.error ?? (err?.status === 404 ? 'This media asset no longer exists.' : 'Failed to load this media asset.'));
        this.loading.set(false);
      },
    });
  }

  private applyAsset(asset: GeneratedMediaAssetDto): void {
    this.asset.set(asset);
    this.content = asset.content ?? '';
    this.sourceText = asset.sourceText;
    this.tagsDraft = asset.tags.join(', ');
    this.regeneratePrompt = asset.sourceText;
    // Replace/regenerate keep the same URL by design (that's what stops Lesson embeds from
    // breaking), so the browser has no other signal that the underlying bytes changed — bust its
    // cache explicitly every time we (re)apply a freshly-loaded asset.
    this.cacheBustToken = Date.now();
  }

  private cacheBustToken = Date.now();

  loadUsages(): void {
    this.usagesLoading.set(true);
    this.mediaSvc.usages(this.id).subscribe({
      next: usages => { this.usages.set(usages); this.usagesLoading.set(false); },
      error: () => this.usagesLoading.set(false),
    });
  }

  cancel(): void {
    if (this.embeddedAssetId) {
      this.closeRequested.emit();
      return;
    }
    this.router.navigate(['/admin/media-library']);
  }

  // ── Properties (Content / Prompt / Tags) ──────────────────────────────────────────
  saveProperties(): void {
    if (!this.sourceText.trim()) {
      this.propertiesError.set('Prompt / script text is required.');
      return;
    }
    this.savingProperties.set(true);
    this.propertiesError.set('');
    this.propertiesSaved.set(false);
    const tags = this.tagsDraft.split(',').map(t => t.trim()).filter(t => t.length > 0);
    this.mediaSvc.update(this.id, { sourceText: this.sourceText.trim(), tags, content: this.content.trim() || null }).subscribe({
      next: asset => {
        this.applyAsset(asset);
        this.savingProperties.set(false);
        this.propertiesSaved.set(true);
      },
      error: err => {
        this.savingProperties.set(false);
        this.propertiesError.set(err?.error?.error ?? 'Failed to save changes.');
      },
    });
  }

  // ── Replace via upload ─────────────────────────────────────────────────────────────
  onFileSelected(file: File | null): void {
    this.selectedFile = file;
  }

  replaceWithUpload(): void {
    if (!this.selectedFile) {
      this.replaceFileError.set('Choose a file first.');
      return;
    }
    this.replacingFile.set(true);
    this.replaceFileError.set('');
    this.mediaSvc.replaceFile(this.id, this.selectedFile).subscribe({
      next: asset => {
        this.applyAsset(asset);
        this.replacingFile.set(false);
        this.selectedFile = null;
      },
      error: err => {
        this.replacingFile.set(false);
        this.replaceFileError.set(err?.error?.error ?? 'Failed to replace the file.');
      },
    });
  }

  // ── Replace via AI regenerate ───────────────────────────────────────────────────────
  regenerate(): void {
    if (!this.regeneratePrompt.trim()) {
      this.regenerateError.set('A prompt is required.');
      return;
    }
    this.regenerating.set(true);
    this.regenerateError.set('');
    this.mediaSvc.regenerate(this.id, { sourceText: this.regeneratePrompt.trim() }).subscribe({
      next: asset => {
        this.applyAsset(asset);
        this.regenerating.set(false);
      },
      error: err => {
        this.regenerating.set(false);
        this.regenerateError.set(err?.error?.error ?? 'Failed to regenerate.');
      },
    });
  }

  // Cache-bust the <img>/<audio> src after a replace/regenerate — same URL, new bytes, and the
  // browser would otherwise happily keep showing the stale cached response.
  displayUrl(asset: GeneratedMediaAssetDto): string {
    return `${asset.url}?v=${this.cacheBustToken}`;
  }

  providerSummary(asset: GeneratedMediaAssetDto): string {
    return asset.model ? `${asset.provider} · ${asset.model}` : asset.provider;
  }

  // ── Canvas editor (Photopea embed) ──────────────────────────────────────────────────
  openPhotopeaEditor(): void {
    const current = this.asset();
    if (!current || current.mediaType !== 'Image') return;

    this.photopeaError.set('');
    this.photopeaLoading.set(true);
    this.photopeaBooted = false;
    this.photopeaAwaitingOpen = false;
    const config = encodeURIComponent(JSON.stringify({ environment: { theme: 0 } }));
    this.photopeaSafeUrl = this.sanitizer.bypassSecurityTrustResourceUrl(`https://www.photopea.com#${config}`);
    this.showPhotopea.set(true);
    document.body.style.overflow = 'hidden';
    window.addEventListener('message', this.photopeaMessageHandler);

    this.photopeaTimeoutHandle = setTimeout(() => {
      if (this.photopeaLoading()) {
        this.photopeaError.set('The editor took too long to load — check your connection and try again.');
      }
    }, 30000);
  }

  closePhotopeaEditor(): void {
    window.removeEventListener('message', this.photopeaMessageHandler);
    if (this.photopeaTimeoutHandle) clearTimeout(this.photopeaTimeoutHandle);
    this.photopeaSafeUrl = null;
    this.showPhotopea.set(false);
    this.photopeaError.set('');
    this.savingPhotopeaEdits.set(false);
    document.body.style.overflow = '';
  }

  saveAndReplaceFromPhotopea(): void {
    if (this.photopeaLoading() || !this.photopeaFrame) return;
    this.savingPhotopeaEdits.set(true);
    this.photopeaError.set('');
    this.photopeaFrame.nativeElement.contentWindow?.postMessage('app.activeDocument.saveToOE("png");', '*');
  }

  private onPhotopeaMessage(event: MessageEvent): void {
    if (event.origin !== 'https://www.photopea.com') return;
    if (!this.photopeaFrame || event.source !== this.photopeaFrame.nativeElement.contentWindow) return;

    if (event.data instanceof ArrayBuffer) {
      this.handleExportedBytes(event.data);
      return;
    }
    if (event.data !== 'done') return;

    if (!this.photopeaBooted) {
      this.photopeaBooted = true;
      this.sendImageToPhotopea();
    } else if (this.photopeaAwaitingOpen) {
      this.photopeaAwaitingOpen = false;
      this.photopeaLoading.set(false);
    }
    // A trailing "done" also follows the exported-bytes message from saveToOE — no action needed,
    // handleExportedBytes already took over by the time it arrives.
  }

  private async sendImageToPhotopea(): Promise<void> {
    const current = this.asset();
    if (!current || !this.photopeaFrame) return;
    try {
      const response = await fetch(this.displayUrl(current));
      const buffer = await response.arrayBuffer();
      this.photopeaAwaitingOpen = true;
      this.photopeaFrame.nativeElement.contentWindow?.postMessage(buffer, '*');
    } catch {
      this.photopeaError.set('Failed to load the current image into the editor.');
      this.photopeaLoading.set(false);
    }
  }

  private handleExportedBytes(buffer: ArrayBuffer): void {
    const file = new File([buffer], 'edited.png', { type: 'image/png' });
    this.mediaSvc.replaceFile(this.id, file).subscribe({
      next: asset => {
        this.applyAsset(asset);
        this.closePhotopeaEditor();
      },
      error: err => {
        this.savingPhotopeaEdits.set(false);
        this.photopeaError.set(err?.error?.error ?? 'Failed to save edits.');
      },
    });
  }

  ngOnDestroy(): void {
    window.removeEventListener('message', this.photopeaMessageHandler);
    if (this.photopeaTimeoutHandle) clearTimeout(this.photopeaTimeoutHandle);
    document.body.style.overflow = '';
  }
}
