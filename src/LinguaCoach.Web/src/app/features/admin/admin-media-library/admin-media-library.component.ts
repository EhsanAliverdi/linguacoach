import { Component, OnInit, computed, signal } from '@angular/core';
import { CommonModule } from '@angular/common';
import { FormsModule } from '@angular/forms';
import {
  SpAdminAlertComponent,
  SpAdminBadgeComponent,
  SpAdminButtonComponent,
  SpAdminButtonGroupComponent,
  SpAdminCardComponent,
  SpAdminEmptyStateComponent,
  SpAdminErrorStateComponent,
  SpAdminGenerateMediaModalComponent,
  SpAdminIconComponent,
  SpAdminInputComponent,
  SpAdminLoadingStateComponent,
  SpAdminPageBodyComponent,
  SpAdminPageHeaderComponent,
  SpAdminSegmentedToggleComponent,
  SpAdminSlideOverComponent,
  SpAdminTableActionsComponent,
} from '../../../design-system/admin';
import { Router } from '@angular/router';
import { AdminGeneratedMediaService } from '../../../core/services/admin-generated-media.service';
import { GeneratedMediaAssetDto } from '../../../core/models/generated-media.models';

@Component({
  selector: 'app-admin-media-library',
  standalone: true,
  imports: [
    CommonModule, FormsModule,
    SpAdminAlertComponent, SpAdminBadgeComponent, SpAdminButtonComponent, SpAdminButtonGroupComponent,
    SpAdminCardComponent, SpAdminEmptyStateComponent, SpAdminErrorStateComponent,
    SpAdminIconComponent, SpAdminInputComponent, SpAdminLoadingStateComponent,
    SpAdminPageBodyComponent, SpAdminPageHeaderComponent, SpAdminSegmentedToggleComponent,
    SpAdminSlideOverComponent, SpAdminTableActionsComponent, SpAdminGenerateMediaModalComponent,
  ],
  templateUrl: './admin-media-library.component.html',
  styleUrl: './admin-media-library.component.css',
})
export class AdminMediaLibraryComponent implements OnInit {
  assets = signal<GeneratedMediaAssetDto[]>([]);
  loading = signal(true);
  loadError = signal('');

  typeFilter = signal<'All' | 'Image' | 'Audio' | 'Video'>('All');
  reviewedFilter = signal<'All' | 'Reviewed' | 'NotReviewed'>('All');
  searchTerm = signal('');

  readonly typeOptions = [
    { value: 'All', label: 'All' },
    { value: 'Image', label: 'Image' },
    { value: 'Audio', label: 'Audio' },
    { value: 'Video', label: 'Video' },
  ];

  readonly reviewedOptions = [
    { value: 'All', label: 'All' },
    { value: 'Reviewed', label: 'Reviewed' },
    { value: 'NotReviewed', label: 'Not reviewed' },
  ];

  generateVideoOpen = signal(false);

  deleteTarget = signal<GeneratedMediaAssetDto | null>(null);
  deleteBusy = signal(false);
  deleteError = signal('');

  readonly filteredAssets = computed(() => {
    const type = this.typeFilter();
    const reviewed = this.reviewedFilter();
    const term = this.searchTerm().trim().toLowerCase();
    return this.assets().filter(a => {
      if (type !== 'All' && a.mediaType !== type) return false;
      if (reviewed === 'Reviewed' && !a.manuallyReviewed) return false;
      if (reviewed === 'NotReviewed' && a.manuallyReviewed) return false;
      if (!term) return true;
      return this.assetLabel(a).toLowerCase().includes(term)
        || a.tags.some(t => t.toLowerCase().includes(term));
    });
  });

  assetLabel(asset: GeneratedMediaAssetDto): string {
    return asset.description ?? asset.content ?? asset.sourceText ?? '';
  }

  readonly summary = computed(() => {
    const list = this.assets();
    return {
      total: list.length,
      images: list.filter(a => a.mediaType === 'Image').length,
      audio: list.filter(a => a.mediaType === 'Audio').length,
      video: list.filter(a => a.mediaType === 'Video').length,
      attached: list.filter(a => a.status === 'Attached').length,
    };
  });

  constructor(private mediaSvc: AdminGeneratedMediaService, private router: Router) {}

  ngOnInit(): void {
    this.load();
  }

  load(): void {
    this.loading.set(true);
    this.loadError.set('');
    this.mediaSvc.list().subscribe({
      next: assets => { this.assets.set(assets); this.loading.set(false); },
      error: err => { this.loadError.set(err?.error?.error ?? 'Failed to load media library.'); this.loading.set(false); },
    });
  }

  // Standalone "Generate video" — not scoped to a Lesson (that's the rich-text editor's own
  // generate flow, which embeds directly into a Lesson body). Pronunciation videos in particular
  // are pre-generated into the library ahead of being attached to any specific Lesson.
  openGenerateVideo(): void {
    this.generateVideoOpen.set(true);
  }

  onGenerateVideoClosed(): void {
    this.generateVideoOpen.set(false);
    this.load();
  }

  // "View" and "Edit" are the same full page now — it already shows the full-size file,
  // content/prompt, and Used in Lessons, so there's no separate read-only view left to maintain.
  openEdit(asset: GeneratedMediaAssetDto): void {
    this.router.navigate(['/admin/media-library', asset.id, 'edit']);
  }

  openDelete(asset: GeneratedMediaAssetDto): void {
    this.deleteTarget.set(asset);
    this.deleteError.set('');
  }

  cancelDelete(): void {
    this.deleteTarget.set(null);
  }

  deleteFooterActions = computed(() => [
    { id: 'delete', label: 'Delete', variant: 'danger' as const, appearance: 'solid' as const, loading: this.deleteBusy(), disabled: this.deleteBusy() },
    { id: 'cancel', label: 'Cancel', variant: 'neutral' as const, appearance: 'outline' as const },
  ]);

  onDeleteFooterAction(id: string): void {
    if (id === 'delete') this.confirmDelete();
    else this.cancelDelete();
  }

  confirmDelete(): void {
    const target = this.deleteTarget();
    if (!target) return;
    this.deleteBusy.set(true);
    this.deleteError.set('');
    this.mediaSvc.delete(target.id).subscribe({
      next: () => {
        this.assets.update(list => list.filter(a => a.id !== target.id));
        this.deleteBusy.set(false);
        this.deleteTarget.set(null);
      },
      error: err => {
        this.deleteBusy.set(false);
        this.deleteError.set(err?.error?.error ?? 'Failed to delete asset.');
      },
    });
  }

  readonly rowActions = [
    { id: 'edit', label: 'Open (view / edit)', icon: 'edit' },
    { id: 'delete', label: 'Delete', icon: 'delete', tone: 'danger' as const },
  ];

  onRowAction(id: string, asset: GeneratedMediaAssetDto): void {
    if (id === 'edit') this.openEdit(asset);
    else if (id === 'delete') this.openDelete(asset);
  }
}
