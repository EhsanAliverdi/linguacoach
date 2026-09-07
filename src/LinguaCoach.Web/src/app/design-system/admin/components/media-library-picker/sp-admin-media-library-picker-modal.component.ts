import { Component, EventEmitter, Input, Output, OnChanges, SimpleChanges, signal, computed } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { AdminGeneratedMediaService } from '../../../../core/services/admin-generated-media.service';
import { GeneratedMediaAssetDto, GeneratedMediaType } from '../../../../core/models/generated-media.models';
import { SpAdminModalComponent } from '../modal/sp-admin-modal.component';
import { SpAdminButtonComponent } from '../button/sp-admin-button.component';
import { SpAdminInputComponent } from '../input/sp-admin-input.component';
import { SpAdminEmptyStateComponent } from '../empty-state/sp-admin-empty-state.component';
import { SpAdminLoadingStateComponent } from '../loading-state/sp-admin-loading-state.component';

/**
 * Lets an admin browse previously generated/attached media (see IGeneratedMediaAssetService) and
 * pick one to insert, instead of generating something new or uploading a fresh file. Loads its
 * own list lazily on open so it stays reusable — no caller-provided data.
 */
@Component({
  selector: 'sp-admin-media-library-picker-modal',
  standalone: true,
  imports: [
    CommonModule, FormsModule,
    SpAdminModalComponent, SpAdminButtonComponent, SpAdminInputComponent,
    SpAdminEmptyStateComponent, SpAdminLoadingStateComponent,
  ],
  template: `
    <sp-admin-modal [open]="open" title="Choose from media library" subtitle="Insert a previously generated image." variant="form" (closed)="onClose()">
      <div class="sp-admin-form-stack">
        <sp-admin-input placeholder="Search description or tags…" [(ngModel)]="searchTerm" />

        @if (loading()) {
          <sp-admin-loading-state message="Loading media library" />
        } @else if (filtered().length === 0) {
          <sp-admin-empty-state title="No images found" message="Generate an image with AI first — it'll show up here." />
        } @else {
          <div class="sp-adm-mlp-grid">
            @for (asset of filtered(); track asset.id) {
              <button type="button" class="sp-adm-mlp-tile" (click)="select(asset)" [title]="assetLabel(asset)">
                <img [src]="asset.url" [alt]="assetLabel(asset)" />
              </button>
            }
          </div>
        }
      </div>

      <div slot="footer">
        <sp-admin-button variant="neutral" appearance="outline" (clicked)="onClose()">Cancel</sp-admin-button>
      </div>
    </sp-admin-modal>
  `,
  styles: [`
    .sp-adm-mlp-grid { display: grid; grid-template-columns: repeat(auto-fill, minmax(96px, 1fr)); gap: 8px; max-height: 340px; overflow-y: auto; }
    .sp-adm-mlp-tile { border: 1px solid var(--sp-admin-border, #ECE9F5); border-radius: 8px; padding: 0; overflow: hidden; cursor: pointer; aspect-ratio: 1; background: var(--sp-admin-surface-subtle, #FBFAFE); }
    .sp-adm-mlp-tile:hover { border-color: var(--sp-admin-primary, #5B4BE8); }
    .sp-adm-mlp-tile img { width: 100%; height: 100%; object-fit: cover; display: block; }
  `],
})
export class SpAdminMediaLibraryPickerModalComponent implements OnChanges {
  @Input() open = false;
  @Input() mediaType: GeneratedMediaType = 'Image';
  @Output() selected = new EventEmitter<GeneratedMediaAssetDto>();
  @Output() closed = new EventEmitter<void>();

  private assets = signal<GeneratedMediaAssetDto[]>([]);
  loading = signal(false);
  searchTerm = '';

  readonly filtered = computed(() => {
    const term = this.searchTerm.trim().toLowerCase();
    if (!term) return this.assets();
    return this.assets().filter(a =>
      this.assetLabel(a).toLowerCase().includes(term) || a.tags.some(t => t.toLowerCase().includes(term)));
  });

  constructor(private mediaSvc: AdminGeneratedMediaService) {}

  assetLabel(asset: GeneratedMediaAssetDto): string {
    return asset.description ?? asset.content ?? asset.sourceText ?? '';
  }

  ngOnChanges(changes: SimpleChanges): void {
    if (changes['open'] && this.open) {
      this.searchTerm = '';
      this.loading.set(true);
      this.mediaSvc.list(this.mediaType).subscribe({
        next: assets => { this.assets.set(assets); this.loading.set(false); },
        error: () => { this.assets.set([]); this.loading.set(false); },
      });
    }
  }

  select(asset: GeneratedMediaAssetDto): void {
    this.selected.emit(asset);
  }

  onClose(): void {
    this.closed.emit();
  }
}
