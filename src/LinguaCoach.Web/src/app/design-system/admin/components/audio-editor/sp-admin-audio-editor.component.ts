import {
  Component, ElementRef, EventEmitter, Input, OnDestroy, Output, ViewChild, signal,
} from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import WaveSurfer from 'wavesurfer.js';
import RegionsPlugin, { Region } from 'wavesurfer.js/dist/plugins/regions.esm.js';
import { AdminGeneratedMediaService } from '../../../../core/services/admin-generated-media.service';
import { GeneratedMediaAssetDto } from '../../../../core/models/generated-media.models';
import { SpAdminButtonComponent } from '../button/sp-admin-button.component';
import { SpAdminAlertComponent } from '../alert/sp-admin-alert.component';
import { applyFade, applyGain, bufferToWavBlob, cutOutBuffer, decodeAudioFile, trimBuffer } from './audio-edit-engine';

/**
 * Reusable "cut and edit audio" surface: wavesurfer.js (BSD-3, npm) renders the waveform and
 * drag-to-select regions; the actual sample math (trim / delete-selection / fade / gain) runs
 * client-side against the decoded `AudioBuffer` via audio-edit-engine.ts, never a server round
 * trip. Nothing is written to the asset until "Save changes" — every op before that only touches
 * an in-memory working buffer + undo stack, so closing without saving silently discards edits,
 * same convention as AdminMediaEditorComponent's Photopea/chat panels.
 *
 * Deliberately generic — takes only an `assetId` and fetches its own asset, so any admin surface
 * that generates or embeds audio can drop this in (Media Library's AdminMediaEditorComponent,
 * the Lesson rich-text editor's inline audio embeds, and any future one) without feature-specific
 * wiring beyond `[assetId]` / `(saved)` / `(closeRequested)`.
 */
@Component({
  selector: 'sp-admin-audio-editor',
  standalone: true,
  imports: [CommonModule, FormsModule, SpAdminButtonComponent, SpAdminAlertComponent],
  templateUrl: './sp-admin-audio-editor.component.html',
  styleUrl: './sp-admin-audio-editor.component.css',
})
export class SpAdminAudioEditorComponent implements OnDestroy {
  @Input() set assetId(value: string) {
    this._assetId = value;
    this.load();
  }
  get assetId(): string { return this._assetId; }
  private _assetId = '';

  @Output() saved = new EventEmitter<GeneratedMediaAssetDto>();
  @Output() closeRequested = new EventEmitter<void>();

  @ViewChild('waveformHost') private waveformHost?: ElementRef<HTMLDivElement>;

  loading = signal(true);
  loadError = signal('');
  asset = signal<GeneratedMediaAssetDto | null>(null);

  playing = signal(false);
  duration = signal(0);
  hasSelection = signal(false);
  canUndo = signal(false);
  dirty = signal(false);

  fadeInSec = 0.5;
  fadeOutSec = 0.5;
  volumePercent = 100;

  saving = signal(false);
  saveError = signal('');

  private ws: WaveSurfer | null = null;
  private regions: RegionsPlugin | null = null;
  private activeRegion: Region | null = null;
  private workingBuffer: AudioBuffer | null = null;
  private originalBuffer: AudioBuffer | null = null;
  private history: AudioBuffer[] = [];
  private pendingWaveformInit = false;

  constructor(private mediaSvc: AdminGeneratedMediaService) {}

  private load(): void {
    if (!this._assetId) return;
    this.loading.set(true);
    this.loadError.set('');
    this.mediaSvc.getById(this._assetId).subscribe({
      next: asset => {
        this.asset.set(asset);
        this.loading.set(false);
        this.pendingWaveformInit = true;
        // The waveform host <div> only renders once loading() flips false, so it isn't in the DOM
        // yet on this tick — defer to the next one, same reasoning as AdminMediaEditorComponent
        // waiting for its @if(asset) block before touching ViewChild-bound elements.
        queueMicrotask(() => this.initWaveformIfPending());
      },
      error: err => {
        this.loadError.set(err?.error?.error ?? (err?.status === 404 ? 'This audio asset no longer exists.' : 'Failed to load this audio asset.'));
        this.loading.set(false);
      },
    });
  }

  private initWaveformIfPending(): void {
    if (!this.pendingWaveformInit) return;
    const host = this.waveformHost?.nativeElement;
    const current = this.asset();
    if (!host || !current) {
      // View not painted yet — try again next frame rather than silently giving up.
      requestAnimationFrame(() => this.initWaveformIfPending());
      return;
    }
    this.pendingWaveformInit = false;

    this.regions = RegionsPlugin.create();
    this.ws = WaveSurfer.create({
      container: host,
      waveColor: '#B7AEF0',
      progressColor: '#5B4BE8',
      cursorColor: '#211B36',
      height: 280,
      normalize: true,
      plugins: [this.regions],
    });

    this.regions.enableDragSelection({ color: 'rgba(91, 75, 232, 0.15)' });
    this.regions.on('region-created', (region: Region) => {
      // Single-selection editor — a fresh drag replaces whatever was selected before.
      this.regions?.getRegions().forEach(r => { if (r.id !== region.id) r.remove(); });
      this.activeRegion = region;
      this.hasSelection.set(true);
    });
    this.regions.on('region-updated', (region: Region) => { this.activeRegion = region; });
    this.regions.on('region-removed', () => {
      this.activeRegion = null;
      this.hasSelection.set(false);
    });

    this.ws.on('play', () => this.playing.set(true));
    this.ws.on('pause', () => this.playing.set(false));
    this.ws.on('finish', () => this.playing.set(false));
    this.ws.on('ready', () => this.duration.set(this.ws?.getDuration() ?? 0));

    this.ws.load(this.displayUrl(current));
    this.loadFullQualityBuffer(this.displayUrl(current));
  }

  /** WaveSurfer's own `getDecodedData()` is decoded at its `sampleRate` option, which defaults to
   *  8000Hz — plenty for drawing waveform peaks, but far too lossy to actually edit/re-export from
   *  (audibly distorted and quieter, since most of the source's frequency content gets thrown away).
   *  So the editing buffer is decoded separately, at the browser's native/full sample rate, and
   *  WaveSurfer is used purely for the visual waveform + playback UI. */
  private async loadFullQualityBuffer(url: string): Promise<void> {
    if (this.originalBuffer) return; // first load only — captures the pristine buffer for "Reset to original".
    try {
      const res = await fetch(url);
      const data = await res.arrayBuffer();
      const decoded = await decodeAudioFile(data);
      if (this.originalBuffer) return; // a second load raced in first — keep whichever landed first
      this.originalBuffer = decoded;
      this.workingBuffer = decoded;
    } catch {
      // Fall back to WaveSurfer's already-decoded (lower-quality) buffer rather than leaving
      // editing unusable if the direct fetch/decode fails for some reason (e.g. CORS).
      const decoded = this.ws?.getDecodedData() ?? null;
      this.originalBuffer = decoded;
      this.workingBuffer = decoded;
    }
  }

  displayUrl(asset: GeneratedMediaAssetDto): string {
    return asset.url;
  }

  togglePlay(): void {
    this.ws?.playPause();
  }

  get selectionLabel(): string {
    if (!this.activeRegion) return 'Drag on the waveform to select a range.';
    return `Selection: ${this.activeRegion.start.toFixed(2)}s – ${this.activeRegion.end.toFixed(2)}s`;
  }

  private pushHistory(): void {
    if (this.workingBuffer) this.history.push(this.workingBuffer);
    this.canUndo.set(this.history.length > 0);
  }

  /** Every destructive op funnels through here: snapshot for undo, compute the new buffer, then
   *  reload the waveform from it (re-encoding to WAV is the only way to hand wavesurfer a fresh
   *  AudioBuffer short of re-implementing its own peak-rendering). */
  private applyEdit(next: AudioBuffer): void {
    this.pushHistory();
    this.workingBuffer = next;
    this.dirty.set(true);
    this.reloadWaveformFromWorkingBuffer();
  }

  private reloadWaveformFromWorkingBuffer(): void {
    if (!this.ws || !this.workingBuffer) return;
    this.activeRegion = null;
    this.hasSelection.set(false);
    this.ws.loadBlob(bufferToWavBlob(this.workingBuffer));
  }

  trimToSelection(): void {
    const region = this.activeRegion;
    if (!region || !this.workingBuffer) return;
    this.applyEdit(trimBuffer(this.workingBuffer, region.start, region.end));
  }

  deleteSelection(): void {
    const region = this.activeRegion;
    if (!region || !this.workingBuffer) return;
    this.applyEdit(cutOutBuffer(this.workingBuffer, region.start, region.end));
  }

  applyFadeIn(): void {
    if (!this.workingBuffer || this.fadeInSec <= 0) return;
    this.applyEdit(applyFade(this.workingBuffer, 'in', this.fadeInSec));
  }

  applyFadeOut(): void {
    if (!this.workingBuffer || this.fadeOutSec <= 0) return;
    this.applyEdit(applyFade(this.workingBuffer, 'out', this.fadeOutSec));
  }

  applyVolume(): void {
    if (!this.workingBuffer || this.volumePercent === 100) return;
    this.applyEdit(applyGain(this.workingBuffer, this.volumePercent / 100));
  }

  undo(): void {
    const previous = this.history.pop();
    this.canUndo.set(this.history.length > 0);
    if (!previous) return;
    this.workingBuffer = previous;
    this.dirty.set(this.history.length > 0 || previous !== this.originalBuffer);
    this.reloadWaveformFromWorkingBuffer();
  }

  resetToOriginal(): void {
    if (!this.originalBuffer) return;
    this.history = [];
    this.canUndo.set(false);
    this.workingBuffer = this.originalBuffer;
    this.dirty.set(false);
    this.reloadWaveformFromWorkingBuffer();
  }

  saveChanges(): void {
    const current = this.asset();
    if (!current || !this.workingBuffer || this.saving()) return;
    this.saving.set(true);
    this.saveError.set('');
    const blob = bufferToWavBlob(this.workingBuffer);
    const file = new File([blob], 'edited.wav', { type: 'audio/wav' });
    this.mediaSvc.replaceFile(current.id, file).subscribe({
      next: updated => {
        this.saving.set(false);
        this.saved.emit(updated);
        this.closeRequested.emit();
      },
      error: err => {
        this.saving.set(false);
        this.saveError.set(err?.error?.error ?? 'Failed to save the edited audio.');
      },
    });
  }

  cancel(): void {
    this.closeRequested.emit();
  }

  ngOnDestroy(): void {
    this.ws?.destroy();
  }
}
