import { Component, EventEmitter, Input, Output } from '@angular/core';
import { CommonModule } from '@angular/common';

let nextId = 0;

/**
 * Flowbite-styled file input — the raw `<input type="file">` has no design-system treatment
 * anywhere in the app; this wraps the project's standard Flowbite markup/classes (mapped to the
 * `flowbite-admin-theme.css` tokens: --color-heading, --color-body, --color-brand,
 * --color-neutral-secondary-medium, --color-default-medium, --radius-base) so file pickers look
 * consistent with the rest of the admin UI instead of the unstyled browser default.
 *
 * The base Flowbite markup alone renders the native "Choose File" button as flat, unstyled inline
 * text — Tailwind v4's own preflight explicitly zeroes out `::file-selector-button`'s
 * padding/border/background/border-radius (see node_modules/tailwindcss/preflight.css). The
 * `file:*` utilities below restore a real themed button on top of that reset.
 */
@Component({
  selector: 'sp-admin-file-input',
  standalone: true,
  imports: [CommonModule],
  template: `
    <div>
      @if (label) {
      <label class="block mb-2.5 text-sm font-medium text-heading" [for]="inputId">{{ label }}</label>
      }
      <input
        class="cursor-pointer bg-neutral-secondary-medium border border-default-medium text-heading text-sm rounded-base focus:ring-brand focus:border-brand block w-full shadow-xs placeholder:text-body disabled:cursor-not-allowed disabled:opacity-60
               file:cursor-pointer file:mr-4 file:px-4 file:py-2.5 file:rounded-l-base file:border-0 file:text-sm file:font-medium file:bg-[#2563EB] file:text-white hover:file:opacity-90"
        [id]="inputId"
        type="file"
        [accept]="accept"
        [disabled]="disabled"
        (change)="onChange($event)"
      />
    </div>
  `,
})
export class SpAdminFileInputComponent {
  @Input() label = '';
  @Input() accept = '';
  @Input() disabled = false;
  @Output() fileSelected = new EventEmitter<File | null>();

  readonly inputId = `sp-adm-file-input-${nextId++}`;

  onChange(event: Event): void {
    const input = event.target as HTMLInputElement;
    this.fileSelected.emit(input.files?.[0] ?? null);
  }
}
