import {
  AfterViewInit, Component, ElementRef, EventEmitter, forwardRef, Input, OnDestroy, Output, ViewChild,
} from '@angular/core';
import { CommonModule } from '@angular/common';
import { ControlValueAccessor, FormsModule, NG_VALUE_ACCESSOR } from '@angular/forms';
import { Editor, Extension } from '@tiptap/core';
import { NodeSelection } from '@tiptap/pm/state';
import StarterKit from '@tiptap/starter-kit';
import { Table } from '@tiptap/extension-table';
import { TableRow } from '@tiptap/extension-table-row';
import { TableHeader } from '@tiptap/extension-table-header';
import { TableCell } from '@tiptap/extension-table-cell';
import { TextAlign } from '@tiptap/extension-text-align';
import { TextStyle } from '@tiptap/extension-text-style';
import { Color } from '@tiptap/extension-color';
import { Highlight } from '@tiptap/extension-highlight';
import { TaskList } from '@tiptap/extension-task-list';
import { TaskItem } from '@tiptap/extension-task-item';
import { CodeBlockLowlight } from '@tiptap/extension-code-block-lowlight';
import { createLowlight, common } from 'lowlight';
import { Subscript } from '@tiptap/extension-subscript';
import { Superscript } from '@tiptap/extension-superscript';
import { CharacterCount } from '@tiptap/extension-character-count';
import { Placeholder } from '@tiptap/extension-placeholder';
import { Typography } from '@tiptap/extension-typography';
import { Focus } from '@tiptap/extension-focus';
import { FileHandler } from '@tiptap/extension-file-handler';
import { Observable } from 'rxjs';
import {
  AtomImage, AudioEmbed, VideoEmbed, Collapsible, CollapsibleSummary, CollapsibleContent,
} from './rich-text-media-nodes';
import { SlashCommand, buildSlashMenuItems } from './slash-command';
import { IndentBlock } from './indent';
import { SpAdminGenerateMediaModalComponent } from '../generate-media-modal/sp-admin-generate-media-modal.component';
import { SpAdminMediaLibraryPickerModalComponent } from '../media-library-picker/sp-admin-media-library-picker-modal.component';
import { SpAdminModalComponent } from '../modal/sp-admin-modal.component';
import { SpAdminButtonComponent } from '../button/sp-admin-button.component';
import { SpAdminFormFieldComponent } from '../form-field/sp-admin-form-field.component';
import { SpAdminInputComponent } from '../input/sp-admin-input.component';
import { SpAdminTextareaComponent } from '../textarea/sp-admin-textarea.component';
import { GeneratedMediaAssetDto, SpAdminRichTextMediaMeta } from '../../../../core/models/generated-media.models';
import { AdminGeneratedMediaService } from '../../../../core/services/admin-generated-media.service';

export interface SpAdminRichTextUploadResult {
  url: string;
  mimeType: string;
}

export type { SpAdminRichTextMediaMeta };

/** Tab/Shift-Tab are unbound outside a list or table — ProseMirror's own keymaps only claim Tab
 *  inside `listItem`/`taskItem` (sink/lift, via @tiptap/extension-list) and don't touch tables at
 *  all, so pressing Tab anywhere else falls through to the browser's default focus-navigation and
 *  jumps out of the editor entirely (reported as "the editor doesn't have tab"). Explicit,
 *  state-checked handling here rather than relying on keymap fall-through order: table cell ↔
 *  cell, list item indent/outdent (already the default elsewhere, restated here so this extension
 *  is a complete, self-contained Tab story), and plain paragraph/heading text.
 *
 *  2026-08-24: a non-empty selection spanning plain text (not list/table) used to fall through to
 *  `insertContent`, which — like any ProseMirror insert — replaces the selected text, i.e. Tab
 *  silently deleted whatever was selected (reported as "select multiple lines, press Tab, it
 *  deletes them"). Word's own behavior on a multi-line selection is to indent every selected line
 *  as a block, not touch the text — `indentBlock`/`outdentBlock` (indent.ts) walk every
 *  paragraph/heading the selection touches and bump its `indent` level, leaving text untouched.
 *  A collapsed (empty) selection keeps the old "insert a visible indent at the cursor" behavior —
 *  real "\t" is CSS-collapsed under the editor's `white-space: normal` content, so non-breaking
 *  spaces are used instead. */
const TabHandling = Extension.create({
  name: 'tabHandling',
  addKeyboardShortcuts() {
    return {
      Tab: () => {
        if (this.editor.isActive('table')) return this.editor.commands.goToNextCell();
        if (this.editor.isActive('listItem')) return this.editor.commands.sinkListItem('listItem');
        if (this.editor.isActive('taskItem')) return this.editor.commands.sinkListItem('taskItem');
        if (!this.editor.state.selection.empty) return this.editor.commands.indentBlock();
        return this.editor.commands.insertContent('    ');
      },
      'Shift-Tab': () => {
        if (this.editor.isActive('table')) return this.editor.commands.goToPreviousCell();
        if (this.editor.isActive('listItem')) return this.editor.commands.liftListItem('listItem');
        if (this.editor.isActive('taskItem')) return this.editor.commands.liftListItem('taskItem');
        return this.editor.commands.outdentBlock();
      },
    };
  },
});

/**
 * TipTap-backed rich text editor with inline image/audio/video embeds, replacing the plain
 * textarea + "one value per line" convention previously used for Lesson Body/Examples/Common
 * Mistakes/Usage Notes. `ControlValueAccessor` value is the editor's sanitized-on-save HTML
 * string — same contract `sp-admin-textarea` already has, so it drops into existing
 * `[(ngModel)]` bindings unchanged.
 *
 * Media upload is intentionally NOT baked in: the caller supplies `[uploadMedia]`, a function
 * that uploads a `File` + `SpAdminRichTextMediaMeta` and resolves to `{ url, mimeType }` (see
 * `AdminLessonService.uploadMedia`) — keeps this design-system component free of any
 * feature-specific HTTP dependency, matching `sp-admin-file-dropzone`'s emit-only convention as
 * closely as an inline-insert editor allows.
 *
 * Every upload path (file picker, drag/drop, paste) first opens a small "Insert media" prompt
 * (see `mediaMetaOpen`) asking for a required description/prompt (+ optional tags/content) before
 * calling `uploadMedia` — 2026-08-19: matches the "Generate with AI" modal's fields, so an
 * uploaded file is just as findable/reviewable in the Media Library as a generated one.
 */
@Component({
  selector: 'sp-admin-rich-text',
  standalone: true,
  imports: [
    CommonModule, FormsModule,
    SpAdminGenerateMediaModalComponent, SpAdminMediaLibraryPickerModalComponent, SpAdminModalComponent,
    SpAdminButtonComponent, SpAdminFormFieldComponent, SpAdminInputComponent, SpAdminTextareaComponent,
  ],
  providers: [
    {
      provide: NG_VALUE_ACCESSOR,
      useExisting: forwardRef(() => SpAdminRichTextComponent),
      multi: true,
    },
  ],
  template: `
    <div class="sp-adm-richtext" [class.sp-adm-richtext--compact]="compact" [class.sp-adm-richtext--disabled]="isDisabled">
      <div class="sp-adm-richtext-toolbar" role="toolbar" aria-label="Formatting">
        <button type="button" class="sp-adm-rt-btn" [class.sp-adm-rt-btn--active]="isActive('bold')"
                [disabled]="isDisabled" (click)="toggleBold()" title="Bold"><strong>B</strong></button>
        <button type="button" class="sp-adm-rt-btn" [class.sp-adm-rt-btn--active]="isActive('italic')"
                [disabled]="isDisabled" (click)="toggleItalic()" title="Italic"><em>I</em></button>
        <button type="button" class="sp-adm-rt-btn" [class.sp-adm-rt-btn--active]="isActive('underline')"
                [disabled]="isDisabled" (click)="toggleUnderline()" title="Underline"><u>U</u></button>
        <button type="button" class="sp-adm-rt-btn" [class.sp-adm-rt-btn--active]="isActive('strike')"
                [disabled]="isDisabled" (click)="toggleStrike()" title="Strikethrough"><s>S</s></button>
        <button type="button" class="sp-adm-rt-btn" [class.sp-adm-rt-btn--active]="isActive('subscript')"
                [disabled]="isDisabled" (click)="toggleSubscript()" title="Subscript">X&#8322;</button>
        <button type="button" class="sp-adm-rt-btn" [class.sp-adm-rt-btn--active]="isActive('superscript')"
                [disabled]="isDisabled" (click)="toggleSuperscript()" title="Superscript">X&#178;</button>
        <span class="sp-adm-rt-sep"></span>
        <button type="button" class="sp-adm-rt-btn" [class.sp-adm-rt-btn--active]="isActive('heading', { level: 1 })"
                [disabled]="isDisabled" (click)="toggleHeading(1)" title="Heading 1">H1</button>
        <button type="button" class="sp-adm-rt-btn" [class.sp-adm-rt-btn--active]="isActive('heading', { level: 2 })"
                [disabled]="isDisabled" (click)="toggleHeading(2)" title="Heading 2">H2</button>
        <button type="button" class="sp-adm-rt-btn" [class.sp-adm-rt-btn--active]="isActive('heading', { level: 3 })"
                [disabled]="isDisabled" (click)="toggleHeading(3)" title="Heading 3">H3</button>
        <span class="sp-adm-rt-sep"></span>
        <button type="button" class="sp-adm-rt-btn" [class.sp-adm-rt-btn--active]="isActive('bulletList')"
                [disabled]="isDisabled" (click)="toggleBulletList()" title="Bullet list">&bull; List</button>
        <button type="button" class="sp-adm-rt-btn" [class.sp-adm-rt-btn--active]="isActive('orderedList')"
                [disabled]="isDisabled" (click)="toggleOrderedList()" title="Numbered list">1. List</button>
        <button type="button" class="sp-adm-rt-btn" [class.sp-adm-rt-btn--active]="isActive('taskList')"
                [disabled]="isDisabled" (click)="toggleTaskList()" title="Task list">&#9745; List</button>
        <button type="button" class="sp-adm-rt-btn"
                [disabled]="isDisabled" (click)="outdent()" title="Decrease indent">&#8676;&#124;</button>
        <button type="button" class="sp-adm-rt-btn"
                [disabled]="isDisabled" (click)="indent()" title="Increase indent">&#8677;&#124;</button>
        <button type="button" class="sp-adm-rt-btn" [class.sp-adm-rt-btn--active]="isActive('blockquote')"
                [disabled]="isDisabled" (click)="toggleBlockquote()" title="Blockquote">&ldquo; &rdquo;</button>
        <button type="button" class="sp-adm-rt-btn"
                [disabled]="isDisabled" (click)="insertCollapsible()" title="Collapsible section">&#9656; Details</button>
        <span class="sp-adm-rt-sep"></span>
        <button type="button" class="sp-adm-rt-btn" [class.sp-adm-rt-btn--active]="isActive('code')"
                [disabled]="isDisabled" (click)="toggleCode()" title="Inline code">&lt;/&gt;</button>
        <button type="button" class="sp-adm-rt-btn" [class.sp-adm-rt-btn--active]="isActive('codeBlock')"
                [disabled]="isDisabled" (click)="toggleCodeBlock()" title="Code block">Code</button>
        <button type="button" class="sp-adm-rt-btn"
                [disabled]="isDisabled" (click)="setHorizontalRule()" title="Horizontal rule">&mdash;</button>
        <span class="sp-adm-rt-sep"></span>
        <button type="button" class="sp-adm-rt-btn" [class.sp-adm-rt-btn--active]="isAlignActive('left')"
                [disabled]="isDisabled" (click)="setTextAlign('left')" title="Align left">&#8676;</button>
        <button type="button" class="sp-adm-rt-btn" [class.sp-adm-rt-btn--active]="isAlignActive('center')"
                [disabled]="isDisabled" (click)="setTextAlign('center')" title="Align center">&#8596;</button>
        <button type="button" class="sp-adm-rt-btn" [class.sp-adm-rt-btn--active]="isAlignActive('right')"
                [disabled]="isDisabled" (click)="setTextAlign('right')" title="Align right">&#8677;</button>
        <span class="sp-adm-rt-sep"></span>
        <label class="sp-adm-rt-color" title="Text color">
          A<input type="color" [disabled]="isDisabled" (input)="setColor($any($event.target).value)" />
        </label>
        <button type="button" class="sp-adm-rt-btn" [class.sp-adm-rt-btn--active]="isActive('highlight')"
                [disabled]="isDisabled" (click)="toggleHighlight()" title="Highlight">&#9998;</button>
        <button type="button" class="sp-adm-rt-btn"
                [disabled]="isDisabled" (click)="clearColorAndHighlight()" title="Clear color/highlight">&#8856;</button>
        <span class="sp-adm-rt-sep"></span>
        <button type="button" class="sp-adm-rt-btn" [class.sp-adm-rt-btn--active]="isActive('link')"
                [disabled]="isDisabled" (click)="toggleLink()" title="Link">Link</button>
        <span class="sp-adm-rt-sep"></span>
        <button type="button" class="sp-adm-rt-btn"
                [disabled]="isDisabled || !canUndo()" (click)="undo()" title="Undo">&#8634;</button>
        <button type="button" class="sp-adm-rt-btn"
                [disabled]="isDisabled || !canRedo()" (click)="redo()" title="Redo">&#8635;</button>
        <span class="sp-adm-rt-sep"></span>
        @if (!isActive('table')) {
          <button type="button" class="sp-adm-rt-btn" [disabled]="isDisabled" (click)="insertTable()" title="Insert table">Table</button>
        } @else {
          <button type="button" class="sp-adm-rt-btn" [disabled]="isDisabled" (click)="addColumnAfter()" title="Add column">+Col</button>
          <button type="button" class="sp-adm-rt-btn" [disabled]="isDisabled" (click)="deleteColumn()" title="Delete column">-Col</button>
          <button type="button" class="sp-adm-rt-btn" [disabled]="isDisabled" (click)="addRowAfter()" title="Add row">+Row</button>
          <button type="button" class="sp-adm-rt-btn" [disabled]="isDisabled" (click)="deleteRow()" title="Delete row">-Row</button>
          <button type="button" class="sp-adm-rt-btn sp-adm-rt-btn--danger" [disabled]="isDisabled" (click)="deleteTable()" title="Delete table">Del Table</button>
        }
        @if (uploadMedia) {
          <span class="sp-adm-rt-sep"></span>
          <button type="button" class="sp-adm-rt-btn" [disabled]="isDisabled || uploading" (click)="mediaChooserOpen = true" title="Insert media">Media</button>
          @if (uploading) { <span class="sp-adm-rt-uploading">Uploading…</span> }
        }
      </div>
      @if (selectedImage) {
        <div class="sp-adm-rt-img-edit">
          <label>Alt text
            <input type="text" [value]="selectedImage.alt" [disabled]="isDisabled"
                   (change)="applyImageAlt($any($event.target).value)" placeholder="Describe the image" />
          </label>
          <label>Width
            <input type="text" [value]="selectedImage.width" [disabled]="isDisabled"
                   (change)="applyImageWidth($any($event.target).value)" placeholder="e.g. 320px or 50%" />
          </label>
          <label>Caption
            <input type="text" [value]="selectedImage.caption" [disabled]="isDisabled"
                   (change)="applyImageCaption($any($event.target).value)" placeholder="Optional caption" />
          </label>
          <button type="button" class="sp-adm-rt-btn sp-adm-rt-btn--danger" [disabled]="isDisabled" (click)="removeSelectedImage()">Remove image</button>
        </div>
      }
      <div #editorHost class="sp-adm-richtext-content"></div>
      @if (uploadError) { <p class="sp-adm-rt-error">{{ uploadError }}</p> }
      @if (!compact) {
        <div class="sp-adm-rt-footer">
          <span>{{ wordCount() }} words &middot; {{ characterCount() }} characters</span>
          <span class="sp-adm-rt-footer-hint">Type "/" for quick insert</span>
        </div>
      }
    </div>
    <input #imageInput type="file" accept="image/png,image/jpeg,image/webp,image/gif" class="sp-adm-rt-hidden-input"
           (change)="onFileSelected($event, 'image')" />
    <input #audioInput type="file" accept="audio/webm,audio/wav,audio/mpeg,audio/mp4,audio/ogg" class="sp-adm-rt-hidden-input"
           (change)="onFileSelected($event, 'audio')" />
    <input #videoInput type="file" accept="video/mp4,video/webm" class="sp-adm-rt-hidden-input"
           (change)="onFileSelected($event, 'video')" />

    @if (uploadMedia) {
      <sp-admin-modal [open]="mediaChooserOpen" title="Insert media" subtitle="Choose how to add it."
                       size="sm" (closed)="mediaChooserOpen = false">
        <div class="sp-adm-rt-media-choices">
          <button type="button" class="sp-adm-rt-media-choice" (click)="chooseMedia('upload-image')">
            <span class="sp-adm-rt-media-choice-icon">🖼️</span> Upload image
          </button>
          <button type="button" class="sp-adm-rt-media-choice" (click)="chooseMedia('upload-audio')">
            <span class="sp-adm-rt-media-choice-icon">🎵</span> Upload audio
          </button>
          <button type="button" class="sp-adm-rt-media-choice" (click)="chooseMedia('upload-video')">
            <span class="sp-adm-rt-media-choice-icon">🎬</span> Upload video
          </button>
          <button type="button" class="sp-adm-rt-media-choice" (click)="chooseMedia('ai-image')">
            <span class="sp-adm-rt-media-choice-icon">✨</span> Generate image with AI
          </button>
          <button type="button" class="sp-adm-rt-media-choice" (click)="chooseMedia('ai-audio')">
            <span class="sp-adm-rt-media-choice-icon">✨</span> Generate audio with AI
          </button>
          <button type="button" class="sp-adm-rt-media-choice" (click)="chooseMedia('ai-video')">
            <span class="sp-adm-rt-media-choice-icon">✨</span> Generate video with AI
          </button>
          <button type="button" class="sp-adm-rt-media-choice" (click)="chooseMedia('library')">
            <span class="sp-adm-rt-media-choice-icon">📁</span> Browse media library
          </button>
        </div>
      </sp-admin-modal>
      <sp-admin-generate-media-modal
        mediaType="Image" [open]="aiImageModalOpen"
        (attached)="onGenerated($event, 'image')" (closed)="aiImageModalOpen = false" />
      <sp-admin-generate-media-modal
        mediaType="Audio" [open]="aiAudioModalOpen"
        (attached)="onGenerated($event, 'audio')" (closed)="aiAudioModalOpen = false" />
      <sp-admin-generate-media-modal
        mediaType="Video" [open]="aiVideoModalOpen"
        (attached)="onGenerated($event, 'video')" (closed)="aiVideoModalOpen = false" />
      <sp-admin-media-library-picker-modal
        mediaType="Image" [open]="libraryPickerOpen"
        (selected)="onLibrarySelected($event)" (closed)="libraryPickerOpen = false" />
      <sp-admin-modal [open]="mediaMetaOpen" title="Insert media" subtitle="Needed for the Media Library entry."
                       variant="form" (closed)="cancelMediaMeta()">
        <div class="sp-admin-form-stack">
          <sp-admin-form-field label="Description / prompt" [required]="true" [hint]="mediaMetaHint">
            <sp-admin-textarea [(ngModel)]="mediaMetaSourceText" [rows]="3" />
          </sp-admin-form-field>
          <sp-admin-form-field label="Content / transcript" hint="What the file actually says or depicts, if different from the description above. Optional.">
            <sp-admin-textarea [(ngModel)]="mediaMetaContent" [rows]="2" />
          </sp-admin-form-field>
          <sp-admin-form-field label="Tags" hint="Comma-separated — helps find this again later.">
            <sp-admin-input [(ngModel)]="mediaMetaTags" />
          </sp-admin-form-field>
        </div>
        <div slot="footer">
          <sp-admin-button variant="neutral" appearance="outline" (clicked)="cancelMediaMeta()">Cancel</sp-admin-button>
          <sp-admin-button variant="primary" [disabled]="!mediaMetaSourceText.trim() || uploading" (clicked)="submitMediaMeta()">
            {{ uploading ? 'Uploading…' : 'Insert' }}
          </sp-admin-button>
        </div>
      </sp-admin-modal>
    }
  `,
  styles: [`
    :host { display: block; min-width: 0; }
    .sp-adm-richtext { border: 1px solid var(--sp-admin-border, #ECE9F5); border-radius: 8px; background: transparent; overflow: hidden; }
    .sp-adm-richtext--disabled { opacity: .55; }

    .sp-adm-richtext-toolbar { display: flex; align-items: center; gap: 4px; flex-wrap: wrap; padding: 6px 8px; border-bottom: 1px solid var(--sp-admin-border, #ECE9F5); background: var(--sp-admin-surface-subtle, #FBFAFE); }
    .sp-adm-richtext--compact .sp-adm-richtext-toolbar { padding: 4px 6px; gap: 2px; }

    .sp-adm-rt-btn { border: 1px solid transparent; background: transparent; border-radius: 6px; padding: 4px 8px; font-size: 12.5px; color: var(--sp-admin-text, #211B36); cursor: pointer; }
    .sp-adm-rt-btn:hover:not(:disabled) { background: var(--sp-admin-border, #ECE9F5); }
    .sp-adm-rt-btn--active { background: var(--sp-admin-primary-bg, rgba(91,75,232,.12)); color: var(--sp-admin-primary, #5B4BE8); }
    .sp-adm-rt-btn:disabled { cursor: not-allowed; opacity: .5; }
    .sp-adm-rt-sep { width: 1px; align-self: stretch; background: var(--sp-admin-border, #ECE9F5); margin: 2px 2px; }
    .sp-adm-rt-uploading { font-size: 12px; color: var(--sp-admin-text-muted, #8B85A0); padding-left: 4px; }
    .sp-adm-rt-error { margin: 4px 8px; font-size: 12px; color: #ef4444; }
    .sp-adm-rt-hidden-input { position: absolute; width: 1px; height: 1px; overflow: hidden; clip: rect(0 0 0 0); white-space: nowrap; }

    .sp-adm-rt-img-edit { display: flex; align-items: end; gap: 10px; flex-wrap: wrap; padding: 8px 10px; border-bottom: 1px solid var(--sp-admin-border, #ECE9F5); background: var(--sp-admin-primary-bg, rgba(91,75,232,.06)); }
    .sp-adm-rt-img-edit label { display: flex; flex-direction: column; gap: 2px; font-size: 11px; color: var(--sp-admin-text-muted, #8B85A0); }
    .sp-adm-rt-img-edit input { border: 1px solid var(--sp-admin-border, #ECE9F5); border-radius: 6px; padding: 4px 6px; font-size: 12.5px; min-width: 120px; }
    .sp-adm-rt-btn--danger { color: #ef4444; }
    .sp-adm-rt-btn--danger:hover:not(:disabled) { background: rgba(239,68,68,.1); }
    .sp-adm-rt-color { display: inline-flex; align-items: center; gap: 2px; font-size: 12.5px; padding: 4px 4px 4px 8px; cursor: pointer; }
    .sp-adm-rt-color input[type="color"] { width: 18px; height: 18px; padding: 0; border: none; background: none; cursor: pointer; }

    .sp-adm-rt-media-choices { display: grid; grid-template-columns: 1fr 1fr; gap: 8px; }
    .sp-adm-rt-media-choice { display: flex; align-items: center; gap: 8px; border: 1px solid var(--sp-admin-border, #ECE9F5); border-radius: 8px; padding: 10px 12px; background: transparent; font-size: 13px; color: var(--sp-admin-text, #211B36); cursor: pointer; text-align: left; }
    .sp-adm-rt-media-choice:hover { background: var(--sp-admin-primary-bg, rgba(91,75,232,.08)); border-color: var(--sp-admin-primary, #5B4BE8); }
    .sp-adm-rt-media-choice-icon { font-size: 16px; line-height: 1; }

    .sp-adm-rt-footer { display: flex; align-items: center; justify-content: space-between; gap: 8px; padding: 4px 10px; font-size: 11px; color: var(--sp-admin-text-muted, #8B85A0); border-top: 1px solid var(--sp-admin-border, #ECE9F5); }
    .sp-adm-rt-footer-hint { opacity: .7; }

    /* TipTap/ProseMirror injects editor content via direct DOM manipulation, bypassing Angular's
       template compiler — Angular's emulated view encapsulation never stamps those elements with
       its scoping attribute, so scoped selectors can't reach them. ::ng-deep pierces that for the
       editor content subtree specifically (not used anywhere else in this component). */
    .sp-adm-richtext-content { padding: 10px 12px; font-size: 13px; color: var(--sp-admin-text, #0F172A); min-height: 120px; }
    .sp-adm-richtext--compact .sp-adm-richtext-content { min-height: 56px; padding: 8px 10px; font-size: 12.5px; }
    .sp-adm-richtext-content ::ng-deep .ProseMirror { outline: none; min-height: inherit; }
    .sp-adm-richtext-content ::ng-deep p { margin: 0 0 8px; }
    .sp-adm-richtext-content ::ng-deep p:last-child { margin-bottom: 0; }
    /* Tailwind v4 preflight resets every ul/ol to list-style: none globally — restore real
       bullets/numbers for authored + pasted lists here (an ordered list pasted from Word/Google
       Docs otherwise renders with no visible "1. 2. 3." at all, and the toolbar's own List/
       Numbered List buttons look "broken" the same way). */
    .sp-adm-richtext-content ::ng-deep ul { margin: 0 0 8px; padding-left: 20px; list-style: disc; }
    .sp-adm-richtext-content ::ng-deep ol { margin: 0 0 8px; padding-left: 20px; list-style: decimal; }
    .sp-adm-richtext-content ::ng-deep ul ul { list-style: circle; }
    .sp-adm-richtext-content ::ng-deep li { display: list-item; }
    .sp-adm-richtext-content ::ng-deep img { max-width: 100%; border-radius: 6px; margin: 6px 0; }
    .sp-adm-richtext-content ::ng-deep audio, .sp-adm-richtext-content ::ng-deep video { max-width: 100%; margin: 6px 0; }
    .sp-adm-richtext-content ::ng-deep a { color: var(--sp-admin-primary, #5B4BE8); }
    .sp-adm-richtext-content ::ng-deep h1 { font-size: 1.5em; font-weight: 700; margin: 12px 0 8px; }
    .sp-adm-richtext-content ::ng-deep h2 { font-size: 1.25em; font-weight: 700; margin: 10px 0 6px; }
    .sp-adm-richtext-content ::ng-deep h3 { font-size: 1.1em; font-weight: 600; margin: 8px 0 6px; }
    .sp-adm-richtext-content ::ng-deep blockquote { border-left: 3px solid var(--sp-admin-border, #ECE9F5); margin: 6px 0; padding: 2px 12px; color: var(--sp-admin-text-muted, #8B85A0); }
    .sp-adm-richtext-content ::ng-deep code { background: var(--sp-admin-surface-subtle, #FBFAFE); border-radius: 4px; padding: 1px 5px; font-size: .9em; font-family: ui-monospace, SFMono-Regular, Menlo, monospace; }
    .sp-adm-richtext-content ::ng-deep pre { background: var(--sp-admin-surface-subtle, #FBFAFE); border-radius: 6px; padding: 10px 12px; margin: 6px 0; overflow-x: auto; }
    .sp-adm-richtext-content ::ng-deep pre code { background: none; padding: 0; }
    .sp-adm-richtext-content ::ng-deep hr { border: none; border-top: 1px solid var(--sp-admin-border, #ECE9F5); margin: 10px 0; }
    .sp-adm-richtext-content ::ng-deep table { border-collapse: collapse; width: 100%; margin: 6px 0; table-layout: fixed; }
    .sp-adm-richtext-content ::ng-deep th, .sp-adm-richtext-content ::ng-deep td { border: 1px solid var(--sp-admin-border, #ECE9F5); padding: 6px 8px; vertical-align: top; position: relative; }
    .sp-adm-richtext-content ::ng-deep th { background: var(--sp-admin-surface-subtle, #FBFAFE); font-weight: 600; text-align: left; }
    .sp-adm-richtext-content ::ng-deep .selectedCell { background: var(--sp-admin-primary-bg, rgba(91,75,232,.1)); }
    .sp-adm-richtext-content ::ng-deep .column-resize-handle { position: absolute; right: -2px; top: 0; bottom: 0; width: 4px; background: var(--sp-admin-primary, #5B4BE8); pointer-events: none; }
    .sp-adm-richtext-content ::ng-deep figure { margin: 6px 0; }
    .sp-adm-richtext-content ::ng-deep figcaption { font-size: 12px; color: var(--sp-admin-text-muted, #8B85A0); text-align: center; margin-top: 4px; }
    .sp-adm-richtext-content ::ng-deep mark { border-radius: 3px; padding: 0 1px; }

    /* Live editing view of an inserted image — rendered by AtomImage's NodeView
       (rich-text-media-nodes.ts), not by Angular, hence ::ng-deep. Saved HTML (editor.getHTML())
       goes through the schema's renderHTML instead and is a plain <img>/<figure> — this styling
       only affects what the admin sees while editing. */
    .sp-adm-richtext-content ::ng-deep .sp-rt-img-node { position: relative; display: inline-block; max-width: 100%; vertical-align: top; margin: 6px 0; }
    .sp-adm-richtext-content ::ng-deep .sp-rt-img-node img { display: block; width: 100%; max-width: 100%; border-radius: 6px; margin: 0; }
    .sp-adm-richtext-content ::ng-deep .sp-rt-img-node--selected img { outline: 2px solid var(--sp-admin-primary, #5B4BE8); outline-offset: 2px; }
    .sp-adm-richtext-content ::ng-deep .sp-rt-img-caption { display: block; font-size: 12px; color: var(--sp-admin-text-muted, #8B85A0); text-align: center; margin-top: 4px; }
    .sp-adm-richtext-content ::ng-deep .sp-rt-img-toolbar { position: absolute; top: 6px; right: 6px; display: none; gap: 4px; background: rgba(15,23,42,.75); border-radius: 6px; padding: 2px; }
    .sp-adm-richtext-content ::ng-deep .sp-rt-img-node:hover .sp-rt-img-toolbar,
    .sp-adm-richtext-content ::ng-deep .sp-rt-img-node--selected .sp-rt-img-toolbar { display: flex; }
    .sp-adm-richtext-content ::ng-deep .sp-rt-img-toolbar-btn { border: none; background: transparent; color: #fff; cursor: pointer; font-size: 11px; line-height: 1; width: 20px; height: 20px; border-radius: 4px; }
    .sp-adm-richtext-content ::ng-deep .sp-rt-img-toolbar-btn:hover { background: rgba(255,255,255,.25); }
    .sp-adm-richtext-content ::ng-deep .sp-rt-img-handle { position: absolute; right: -5px; bottom: -5px; width: 12px; height: 12px; border-radius: 3px; background: var(--sp-admin-primary, #5B4BE8); border: 2px solid #fff; box-shadow: 0 1px 2px rgba(0,0,0,.3); cursor: nwse-resize; display: none; }
    .sp-adm-richtext-content ::ng-deep .sp-rt-img-node:hover .sp-rt-img-handle,
    .sp-adm-richtext-content ::ng-deep .sp-rt-img-node--selected .sp-rt-img-handle { display: block; }

    /* Live editing view of an inserted video — rendered by VideoEmbed's NodeView
       (rich-text-media-nodes.ts); reuses .sp-rt-img-handle's styling for the resize corner.
       Saved HTML goes through the schema's renderHTML instead (plain <figure><video>). */
    .sp-adm-richtext-content ::ng-deep .sp-rt-video-node { position: relative; display: inline-block; max-width: 100%; vertical-align: top; margin: 6px 0; }
    .sp-adm-richtext-content ::ng-deep .sp-rt-video-node video { display: block; width: 100%; max-width: 100%; border-radius: 6px; }
    .sp-adm-richtext-content ::ng-deep .sp-rt-video-node--selected video { outline: 2px solid var(--sp-admin-primary, #5B4BE8); outline-offset: 2px; }
    .sp-adm-richtext-content ::ng-deep .sp-rt-video-node:hover .sp-rt-img-handle,
    .sp-adm-richtext-content ::ng-deep .sp-rt-video-node--selected .sp-rt-img-handle { display: block; }

    /* Live editing view of an inserted audio clip — rendered by AudioEmbed's NodeView
       (rich-text-media-nodes.ts). Reuses .sp-rt-img-toolbar/.sp-rt-img-toolbar-btn's styling
       (defined above for images) for the hover Edit/Remove buttons — just re-anchored to this
       wrapper via its own hover/selected rules, since those buttons are otherwise only shown
       under a hovered/selected .sp-rt-img-node. */
    .sp-adm-richtext-content ::ng-deep .sp-rt-audio-node { position: relative; display: block; max-width: 100%; margin: 6px 0; }
    .sp-adm-richtext-content ::ng-deep .sp-rt-audio-node audio { display: block; width: 100%; }
    .sp-adm-richtext-content ::ng-deep .sp-rt-audio-node--selected audio { outline: 2px solid var(--sp-admin-primary, #5B4BE8); outline-offset: 2px; border-radius: 6px; }
    .sp-adm-richtext-content ::ng-deep .sp-rt-audio-node:hover .sp-rt-img-toolbar,
    .sp-adm-richtext-content ::ng-deep .sp-rt-audio-node--selected .sp-rt-img-toolbar { display: flex; }

    /* Task list checkboxes (@tiptap/extension-task-list + -task-item). */
    .sp-adm-richtext-content ::ng-deep ul[data-type="taskList"] { list-style: none; padding-left: 4px; margin: 0 0 8px; }
    .sp-adm-richtext-content ::ng-deep ul[data-type="taskList"] li { display: flex; align-items: flex-start; gap: 6px; }
    .sp-adm-richtext-content ::ng-deep ul[data-type="taskList"] li > label { margin-top: 2px; }
    .sp-adm-richtext-content ::ng-deep ul[data-type="taskList"] li > div { flex: 1; }
    .sp-adm-richtext-content ::ng-deep ul[data-type="taskList"] li[data-checked="true"] > div { color: var(--sp-admin-text-muted, #8B85A0); text-decoration: line-through; }

    /* Code block syntax highlighting (@tiptap/extension-code-block-lowlight, highlight.js token
       classes — a minimal palette, not a full theme, to match the editor's own light chrome). */
    .sp-adm-richtext-content ::ng-deep pre code .hljs-keyword,
    .sp-adm-richtext-content ::ng-deep pre code .hljs-selector-tag { color: #d73a49; }
    .sp-adm-richtext-content ::ng-deep pre code .hljs-string,
    .sp-adm-richtext-content ::ng-deep pre code .hljs-attr { color: #032f62; }
    .sp-adm-richtext-content ::ng-deep pre code .hljs-comment { color: #6a737d; font-style: italic; }
    .sp-adm-richtext-content ::ng-deep pre code .hljs-number,
    .sp-adm-richtext-content ::ng-deep pre code .hljs-literal { color: #005cc5; }
    .sp-adm-richtext-content ::ng-deep pre code .hljs-title,
    .sp-adm-richtext-content ::ng-deep pre code .hljs-function { color: #6f42c1; }

    /* Collapsible <details>/<summary> — Collapsible/CollapsibleSummary/CollapsibleContent NodeView
       in rich-text-media-nodes.ts. */
    .sp-adm-richtext-content ::ng-deep .sp-rt-collapsible { border: 1px solid var(--sp-admin-border, #ECE9F5); border-radius: 8px; margin: 6px 0; padding: 0; }
    .sp-adm-richtext-content ::ng-deep .sp-rt-collapsible > summary { cursor: pointer; padding: 8px 10px; font-weight: 600; list-style: none; }
    .sp-adm-richtext-content ::ng-deep .sp-rt-collapsible > summary::-webkit-details-marker { display: none; }
    .sp-adm-richtext-content ::ng-deep .sp-rt-collapsible > summary::before { content: '▸'; display: inline-block; margin-right: 6px; transition: transform .15s; }
    .sp-adm-richtext-content ::ng-deep .sp-rt-collapsible[open] > summary::before { transform: rotate(90deg); }
    .sp-adm-richtext-content ::ng-deep .sp-rt-collapsible-inner { padding: 0 10px 8px 26px; }
    .sp-adm-richtext-content ::ng-deep .sp-rt-collapsible-inner > *:last-child { margin-bottom: 0; }

    /* Placeholder (@tiptap/extension-placeholder) + Focus ring (@tiptap/extension-focus). */
    .sp-adm-richtext-content ::ng-deep p.is-editor-empty:first-child::before { content: attr(data-placeholder); float: left; height: 0; pointer-events: none; color: var(--sp-admin-text-muted, #8B85A0); opacity: .7; }
    .sp-adm-richtext-content ::ng-deep .sp-rt-focused { outline: 2px solid var(--sp-admin-primary-bg, rgba(91,75,232,.25)); outline-offset: 2px; border-radius: 3px; }
  `,
  /* The slash-command menu (slash-command.ts) is appended straight to document.body — outside
     any component's DOM subtree, since ProseMirror's Suggestion plugin positions it against a
     live text-caret rect that can be anywhere on the page. Genuinely global, unscoped CSS. */
  `
    ::ng-deep .sp-rt-slash-menu { position: absolute; z-index: 10000; min-width: 220px; max-height: 280px; overflow-y: auto; background: #fff; border: 1px solid var(--sp-admin-border, #ECE9F5); border-radius: 8px; box-shadow: 0 8px 24px rgba(15,23,42,.15); padding: 4px; }
    ::ng-deep .sp-rt-slash-item { display: flex; align-items: center; justify-content: space-between; gap: 8px; width: 100%; text-align: left; border: none; background: transparent; border-radius: 6px; padding: 6px 8px; font-size: 12.5px; color: var(--sp-admin-text, #211B36); cursor: pointer; }
    ::ng-deep .sp-rt-slash-item:hover, ::ng-deep .sp-rt-slash-item--active { background: var(--sp-admin-primary-bg, rgba(91,75,232,.1)); }
    ::ng-deep .sp-rt-slash-hint { font-size: 10.5px; color: var(--sp-admin-text-muted, #8B85A0); }
    ::ng-deep .sp-rt-slash-empty { padding: 8px; font-size: 12px; color: var(--sp-admin-text-muted, #8B85A0); }
  `],
})
export class SpAdminRichTextComponent implements ControlValueAccessor, AfterViewInit, OnDestroy {
  @Input() compact = false;
  @Input() placeholder = '';
  @Input() uploadMedia?: (file: File, meta: SpAdminRichTextMediaMeta) => Observable<SpAdminRichTextUploadResult>;
  /** Emits an embedded image's src when its toolbar's "Edit" button is clicked — wired
   *  unconditionally onto every image node (see AtomImage.addOptions in
   *  rich-text-media-nodes.ts); a host with no listener simply never observes the emission. */
  @Output() editImage = new EventEmitter<string>();
  /** Same as `editImage`, for an embedded audio clip's toolbar "Edit" button — see
   *  AudioEmbed.addOptions in rich-text-media-nodes.ts. */
  @Output() editAudio = new EventEmitter<string>();

  @ViewChild('editorHost', { static: true }) private editorHost!: ElementRef<HTMLDivElement>;

  private editor: Editor | null = null;
  private pendingValue = '';
  uploading = false;
  uploadError = '';
  mediaChooserOpen = false;
  aiImageModalOpen = false;
  aiAudioModalOpen = false;
  aiVideoModalOpen = false;
  libraryPickerOpen = false;
  selectedImage: { alt: string; width: string; caption: string; align: 'left' | 'center' | 'right' } | null = null;

  // ── "Insert media" metadata prompt — required before any upload (file picker, drag/drop,
  // paste) is actually sent, so every uploaded asset gets a Media Library entry with the same
  // description/prompt an AI generation would have. See class doc comment.
  mediaMetaOpen = false;
  mediaMetaSourceText = '';
  mediaMetaContent = '';
  mediaMetaTags = '';
  private pendingUpload: { file: File; kind: 'image' | 'audio' | 'video'; pos?: number } | null = null;

  @ViewChild('imageInput') private imageInputRef!: ElementRef<HTMLInputElement>;
  @ViewChild('audioInput') private audioInputRef!: ElementRef<HTMLInputElement>;
  @ViewChild('videoInput') private videoInputRef!: ElementRef<HTMLInputElement>;

  private _disabled = false;
  private onChange: (value: string) => void = () => {};
  private onTouched: () => void = () => {};

  constructor(private mediaSvc: AdminGeneratedMediaService) {}

  get isDisabled(): boolean { return this._disabled; }

  ngAfterViewInit(): void {
    this.editor = new Editor({
      element: this.editorHost.nativeElement,
      extensions: [
        StarterKit.configure({ link: { openOnClick: false }, codeBlock: false }),
        CodeBlockLowlight.configure({ lowlight: createLowlight(common) }),
        AtomImage.configure({ onEditRequest: (src: string) => this.editImage.emit(src) }),
        AudioEmbed.configure({ onEditRequest: (src: string) => this.editAudio.emit(src) }),
        VideoEmbed,
        Table.configure({ resizable: true }), TableRow, TableHeader, TableCell,
        TextAlign.configure({ types: ['heading', 'paragraph'] }),
        TextStyle, Color, Highlight.configure({ multicolor: true }),
        TaskList, TaskItem.configure({ nested: true }),
        Subscript, Superscript,
        CharacterCount,
        Placeholder.configure({ placeholder: this.placeholder || 'Start typing…' }),
        Typography,
        Focus.configure({ className: 'sp-rt-focused', mode: 'shallowest' }),
        Collapsible, CollapsibleSummary, CollapsibleContent,
        IndentBlock,
        TabHandling,
        SlashCommand(buildSlashMenuItems(!!this.uploadMedia), () => { this.mediaChooserOpen = true; }),
        ...(this.uploadMedia ? [FileHandler.configure({
          allowedMimeTypes: [
            'image/png', 'image/jpeg', 'image/webp', 'image/gif',
            'audio/webm', 'audio/wav', 'audio/mpeg', 'audio/mp4', 'audio/ogg',
            'video/mp4', 'video/webm',
          ],
          onDrop: (_editor, files, pos) => files.forEach(file => this.uploadAndInsertFile(file, pos)),
          onPaste: (_editor, files) => files.forEach(file => this.uploadAndInsertFile(file)),
        })] : []),
      ],
      content: this.pendingValue,
      editable: !this._disabled,
      onUpdate: ({ editor }) => {
        const html = editor.getHTML();
        this.onChange(html);
        this.syncSelectedImage();
      },
      onSelectionUpdate: () => this.syncSelectedImage(),
      onBlur: () => this.onTouched(),
    });

    // The first click into the editor after it wasn't focused — e.g. clicking a line to place
    // the cursor, while scrolled down a long Lesson Body — makes the contenteditable <div> gain
    // DOM focus. Neither ProseMirror's own click handling nor the browser's native
    // click-focuses-contenteditable behavior calls that focus with `{ preventScroll: true }` (we
    // don't control either call site), so the browser's default "scroll the newly focused element
    // into view" kicks in and snaps the whole page back toward the editor's top — reported
    // 2026-08-20 as "click a line to edit, it auto-scrolls up". Neutralize it generically:
    // remember the scroll position on mousedown, then restore it next frame if the resulting
    // focus event moved it. Only fires on that first focusing click — once focused, later clicks
    // to reposition the cursor don't refire `focusin` and are unaffected.
    const host = this.editorHost.nativeElement;
    let savedScroll: { x: number; y: number } | null = null;
    host.addEventListener('mousedown', () => {
      savedScroll = { x: window.scrollX, y: window.scrollY };
    }, true);
    host.addEventListener('focusin', () => {
      const saved = savedScroll;
      savedScroll = null;
      if (!saved) return;
      requestAnimationFrame(() => {
        if (window.scrollX !== saved.x || window.scrollY !== saved.y) {
          window.scrollTo(saved.x, saved.y);
        }
      });
    });
  }

  private syncSelectedImage(): void {
    const editor = this.editor;
    const selection = editor?.state.selection;
    if (!editor || !(selection instanceof NodeSelection) || selection.node.type.name !== 'image') {
      this.selectedImage = null;
      return;
    }
    const attrs = selection.node.attrs;
    this.selectedImage = {
      alt: attrs['alt'] ?? '',
      width: attrs['width'] ?? '',
      caption: attrs['caption'] ?? '',
      align: (attrs['align'] as 'left' | 'center' | 'right' | null) ?? 'left',
    };
  }

  ngOnDestroy(): void {
    this.editor?.destroy();
  }

  writeValue(value: string): void {
    this.pendingValue = value ?? '';
    if (this.editor && this.editor.getHTML() !== this.pendingValue) {
      this.editor.commands.setContent(this.pendingValue, { emitUpdate: false });
    }
  }

  registerOnChange(fn: (value: string) => void): void { this.onChange = fn; }
  registerOnTouched(fn: () => void): void { this.onTouched = fn; }

  setDisabledState(isDisabled: boolean): void {
    this._disabled = isDisabled;
    this.editor?.setEditable(!isDisabled);
  }

  isActive(name: string | Record<string, unknown>, attrs?: Record<string, unknown>): boolean {
    if (!this.editor) return false;
    return typeof name === 'string' ? this.editor.isActive(name, attrs) : this.editor.isActive(name);
  }
  toggleBold(): void { this.editor?.chain().focus().toggleBold().run(); }
  toggleItalic(): void { this.editor?.chain().focus().toggleItalic().run(); }
  toggleUnderline(): void { this.editor?.chain().focus().toggleUnderline().run(); }
  toggleStrike(): void { this.editor?.chain().focus().toggleStrike().run(); }
  toggleSubscript(): void { this.editor?.chain().focus().toggleSubscript().run(); }
  toggleSuperscript(): void { this.editor?.chain().focus().toggleSuperscript().run(); }
  toggleTaskList(): void { this.editor?.chain().focus().toggleTaskList().run(); }
  insertCollapsible(): void { this.editor?.chain().focus().setCollapsible().run(); }
  wordCount(): number { return this.editor?.storage['characterCount']?.words() ?? 0; }
  characterCount(): number { return this.editor?.storage['characterCount']?.characters() ?? 0; }
  toggleHeading(level: 1 | 2 | 3): void { this.editor?.chain().focus().toggleHeading({ level }).run(); }
  toggleBulletList(): void { this.editor?.chain().focus().toggleBulletList().run(); }
  toggleOrderedList(): void { this.editor?.chain().focus().toggleOrderedList().run(); }
  toggleBlockquote(): void { this.editor?.chain().focus().toggleBlockquote().run(); }
  toggleCode(): void { this.editor?.chain().focus().toggleCode().run(); }
  toggleCodeBlock(): void { this.editor?.chain().focus().toggleCodeBlock().run(); }
  setHorizontalRule(): void { this.editor?.chain().focus().setHorizontalRule().run(); }
  canUndo(): boolean { return this.editor?.can().undo() ?? false; }
  canRedo(): boolean { return this.editor?.can().redo() ?? false; }
  undo(): void { this.editor?.chain().focus().undo().run(); }
  redo(): void { this.editor?.chain().focus().redo().run(); }

  insertTable(): void { this.editor?.chain().focus().insertTable({ rows: 3, cols: 3, withHeaderRow: true }).run(); }

  /** Toolbar equivalent of the Tab/Shift-Tab handling in `TabHandling` (above) — list items sink
   *  into a deeper list, table cells move focus, and plain paragraphs/headings gain/lose an
   *  `indentBlock`/`outdentBlock` level (indent.ts). Kept as its own pair of methods (rather than
   *  routing the button through a synthetic keydown) so it stays a plain command call like every
   *  other toolbar button here. */
  indent(): void {
    const editor = this.editor;
    if (!editor) return;
    if (editor.isActive('table')) return;
    if (editor.isActive('listItem')) { editor.chain().focus().sinkListItem('listItem').run(); return; }
    if (editor.isActive('taskItem')) { editor.chain().focus().sinkListItem('taskItem').run(); return; }
    editor.chain().focus().indentBlock().run();
  }

  outdent(): void {
    const editor = this.editor;
    if (!editor) return;
    if (editor.isActive('table')) return;
    if (editor.isActive('listItem')) { editor.chain().focus().liftListItem('listItem').run(); return; }
    if (editor.isActive('taskItem')) { editor.chain().focus().liftListItem('taskItem').run(); return; }
    editor.chain().focus().outdentBlock().run();
  }

  /** Image/video-aware: TipTap's stock TextAlign extension only writes `text-align` onto its
   *  configured node types (paragraph/heading), which is meaningless CSS on an `<img>`/`<video>`
   *  — so when either is the current selection, this writes that node's own `align` attribute
   *  instead (see AtomImage/VideoEmbed in rich-text-media-nodes.ts for why that needs a
   *  completely different CSS approach). Computed from live selection rather than the cached
   *  `selectedImage` field — that field only ever tracked images (it also backs the alt/width/
   *  caption edit bar, which video has no equivalent of), so align previously silently no-op'd
   *  whenever a video was selected instead of an image. */
  private selectedMediaAlignNode(): { type: 'image' | 'videoEmbed'; align: 'left' | 'center' | 'right' } | null {
    const selection = this.editor?.state.selection;
    if (!this.editor || !(selection instanceof NodeSelection)) return null;
    const type = selection.node.type.name;
    if (type !== 'image' && type !== 'videoEmbed') return null;
    return { type, align: (selection.node.attrs['align'] as 'left' | 'center' | 'right' | null) ?? 'left' };
  }

  setTextAlign(align: 'left' | 'center' | 'right'): void {
    const media = this.selectedMediaAlignNode();
    if (media) {
      this.editor?.chain().focus().updateAttributes(media.type, { align: align === 'left' ? null : align }).run();
      this.syncSelectedImage();
      return;
    }
    this.editor?.chain().focus().setTextAlign(align).run();
  }

  isAlignActive(align: 'left' | 'center' | 'right'): boolean {
    const media = this.selectedMediaAlignNode();
    if (media) return media.align === align;
    return this.isActive({ textAlign: align });
  }
  setColor(color: string): void { this.editor?.chain().focus().setColor(color).run(); }
  toggleHighlight(): void { this.editor?.chain().focus().toggleHighlight({ color: '#fff176' }).run(); }
  clearColorAndHighlight(): void { this.editor?.chain().focus().unsetColor().unsetHighlight().run(); }

  addColumnAfter(): void { this.editor?.chain().focus().addColumnAfter().run(); }
  deleteColumn(): void { this.editor?.chain().focus().deleteColumn().run(); }
  addRowAfter(): void { this.editor?.chain().focus().addRowAfter().run(); }
  deleteRow(): void { this.editor?.chain().focus().deleteRow().run(); }
  deleteTable(): void { this.editor?.chain().focus().deleteTable().run(); }

  toggleLink(): void {
    if (!this.editor) return;
    if (this.editor.isActive('link')) {
      this.editor.chain().focus().unsetLink().run();
      return;
    }
    // eslint-disable-next-line no-alert
    const url = window.prompt('Link URL');
    if (url) this.editor.chain().focus().setLink({ href: url }).run();
  }

  chooseMedia(option: 'upload-image' | 'upload-audio' | 'upload-video' | 'ai-image' | 'ai-audio' | 'ai-video' | 'library'): void {
    this.mediaChooserOpen = false;
    switch (option) {
      case 'upload-image': this.imageInputRef.nativeElement.click(); break;
      case 'upload-audio': this.audioInputRef.nativeElement.click(); break;
      case 'upload-video': this.videoInputRef.nativeElement.click(); break;
      case 'ai-image': this.aiImageModalOpen = true; break;
      case 'ai-audio': this.aiAudioModalOpen = true; break;
      case 'ai-video': this.aiVideoModalOpen = true; break;
      case 'library': this.libraryPickerOpen = true; break;
    }
  }

  /** Shared by FileHandler's onDrop/onPaste — mime-sniffs since drag/drop and paste have no
   *  "which hidden input did they use" context the way the Media chooser's file inputs do. Stages
   *  the file and opens the metadata prompt rather than uploading immediately; the actual upload
   *  happens in submitMediaMeta() once the admin fills in a description. */
  private uploadAndInsertFile(file: File, pos?: number): void {
    const kind = file.type.startsWith('image/') ? 'image'
      : file.type.startsWith('audio/') ? 'audio'
      : file.type.startsWith('video/') ? 'video'
      : null;
    if (!kind || !this.uploadMedia || !this.editor) return;

    this.stageUpload(file, kind, pos);
  }

  onFileSelected(event: Event, kind: 'image' | 'audio' | 'video'): void {
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0] ?? null;
    input.value = '';
    if (!file || !this.uploadMedia || !this.editor) return;

    this.stageUpload(file, kind);
  }

  private stageUpload(file: File, kind: 'image' | 'audio' | 'video', pos?: number): void {
    this.pendingUpload = { file, kind, pos };
    this.mediaMetaSourceText = '';
    this.mediaMetaContent = '';
    this.mediaMetaTags = '';
    this.uploadError = '';
    this.mediaMetaOpen = true;
  }

  get mediaMetaHint(): string {
    const kind = this.pendingUpload?.kind;
    if (kind === 'audio') return 'The exact text this audio reads aloud (its script/transcript).';
    if (kind === 'video') return 'Describe the short clip.';
    return 'Describe what the image shows.';
  }

  cancelMediaMeta(): void {
    this.mediaMetaOpen = false;
    this.pendingUpload = null;
  }

  submitMediaMeta(): void {
    const pending = this.pendingUpload;
    const sourceText = this.mediaMetaSourceText.trim();
    if (!pending || !sourceText || !this.uploadMedia || !this.editor) return;

    const tags = this.mediaMetaTags.split(',').map(t => t.trim()).filter(t => t.length > 0);
    this.uploading = true;
    this.uploadError = '';
    this.uploadMedia(pending.file, {
      sourceText,
      tags: tags.length > 0 ? tags : undefined,
      content: this.mediaMetaContent.trim() || undefined,
    }).subscribe({
      next: result => {
        this.uploading = false;
        this.mediaMetaOpen = false;
        this.pendingUpload = null;
        if (!this.editor) return;
        const chain = this.editor.chain().focus();
        if (pending.pos != null) chain.setTextSelection(pending.pos);
        if (pending.kind === 'image') chain.setImage({ src: result.url }).run();
        else if (pending.kind === 'audio') chain.setAudio({ src: result.url }).run();
        else chain.setVideo({ src: result.url }).run();
      },
      error: err => {
        this.uploading = false;
        this.uploadError = err?.error?.error ?? 'Upload failed.';
      },
    });
  }

  onGenerated(result: { url: string; mimeType: string }, kind: 'image' | 'audio' | 'video'): void {
    if (!this.editor) return;
    if (kind === 'image') this.editor.chain().focus().setImage({ src: result.url }).run();
    else if (kind === 'audio') this.editor.chain().focus().setAudio({ src: result.url }).run();
    else this.editor.chain().focus().setVideo({ src: result.url }).run();
    if (kind === 'image') this.aiImageModalOpen = false;
    else if (kind === 'audio') this.aiAudioModalOpen = false;
    else this.aiVideoModalOpen = false;
  }

  applyImageAlt(value: string): void {
    this.editor?.chain().focus().updateAttributes('image', { alt: value || null }).run();
    this.syncSelectedImage();
  }

  applyImageWidth(value: string): void {
    this.editor?.chain().focus().updateAttributes('image', { width: value.trim() || null }).run();
    this.syncSelectedImage();
  }

  applyImageCaption(value: string): void {
    this.editor?.chain().focus().updateAttributes('image', { caption: value.trim() || null }).run();
    this.syncSelectedImage();
  }

  removeSelectedImage(): void {
    this.editor?.chain().focus().deleteSelection().run();
    this.selectedImage = null;
  }

  onLibrarySelected(asset: GeneratedMediaAssetDto): void {
    if (!this.editor) return;
    this.editor.chain().focus().setImage({ src: asset.url }).run();
    this.mediaSvc.markAttached(asset.id).subscribe({ error: () => {} });
    this.libraryPickerOpen = false;
  }

  /** Called by a host (admin-lesson-edit's onEditImage/closeImageEditor) after the full media
   *  editor closes — replace/regenerate there deliberately keep the same URL (so the Lesson body
   *  itself never has to change), which means the browser's own HTTP cache has no signal the
   *  underlying bytes changed. Walks the doc for every image node with this `src` and re-points
   *  its *live* `<img>` element at a cache-busted URL — the node's own `src` attr (what
   *  `getHTML()`/save actually persists) is left untouched, so this is purely a "make the admin
   *  see the new bytes without a full page reload" fix, not a document edit. */
  refreshImage(src: string): void {
    const editor = this.editor;
    if (!editor) return;
    const bust = Date.now();
    editor.state.doc.descendants((node, pos) => {
      if (node.type.name === 'image' && node.attrs['src'] === src) {
        const dom = editor.view.nodeDOM(pos);
        const img = dom instanceof HTMLImageElement ? dom : (dom as HTMLElement | null)?.querySelector?.('img');
        if (img instanceof HTMLImageElement) {
          img.src = `${src}${src.includes('?') ? '&' : '?'}v=${bust}`;
        }
      }
      return true;
    });
  }

  /** Same purpose as refreshImage() above, for an embedded audio clip after sp-admin-audio-editor
   *  saves — replace-file keeps the same URL, so bust the *live* `<audio src>` element's cache
   *  without touching the node's own saved attrs. */
  refreshAudio(src: string): void {
    const editor = this.editor;
    if (!editor) return;
    const bust = Date.now();
    editor.state.doc.descendants((node, pos) => {
      if (node.type.name === 'audioEmbed' && node.attrs['src'] === src) {
        const dom = editor.view.nodeDOM(pos);
        const audio = dom instanceof HTMLAudioElement ? dom : (dom as HTMLElement | null)?.querySelector?.('audio');
        if (audio instanceof HTMLAudioElement) {
          audio.src = `${src}${src.includes('?') ? '&' : '?'}v=${bust}`;
        }
      }
      return true;
    });
  }
}
