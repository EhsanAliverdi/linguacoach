import { Editor, Extension, Range } from '@tiptap/core';
import Suggestion, { SuggestionKeyDownProps, SuggestionProps } from '@tiptap/suggestion';

/**
 * '/' quick-insert menu — built on `@tiptap/suggestion`, the same free MIT-licensed utility
 * TipTap's own (paid) slash-command demo is built on. There's no stock "slash menu" extension to
 * install; every TipTap editor with one (including the official demos) hand-rolls it on top of
 * this exact utility, so this is the standard approach, not a shortcut.
 *
 * Framework-agnostic: `render()` returns plain DOM lifecycle hooks (no React/Vue renderer needed),
 * which fits this being an Angular host — matches the vanilla-DOM approach already used for
 * AtomImage's resize/toolbar NodeView in rich-text-media-nodes.ts.
 */
export interface SlashMenuItem {
  label: string;
  hint?: string;
  run: (editor: Editor, range: Range) => void;
}

export function buildSlashMenuItems(uploadMedia: boolean): SlashMenuItem[] {
  const items: SlashMenuItem[] = [
    { label: 'Heading 1', run: (e, r) => e.chain().focus().deleteRange(r).setNode('heading', { level: 1 }).run() },
    { label: 'Heading 2', run: (e, r) => e.chain().focus().deleteRange(r).setNode('heading', { level: 2 }).run() },
    { label: 'Heading 3', run: (e, r) => e.chain().focus().deleteRange(r).setNode('heading', { level: 3 }).run() },
    { label: 'Bullet list', run: (e, r) => e.chain().focus().deleteRange(r).toggleBulletList().run() },
    { label: 'Numbered list', run: (e, r) => e.chain().focus().deleteRange(r).toggleOrderedList().run() },
    { label: 'Task list', hint: 'checkboxes', run: (e, r) => e.chain().focus().deleteRange(r).toggleTaskList().run() },
    { label: 'Blockquote', run: (e, r) => e.chain().focus().deleteRange(r).toggleBlockquote().run() },
    { label: 'Code block', run: (e, r) => e.chain().focus().deleteRange(r).toggleCodeBlock().run() },
    { label: 'Collapsible', hint: 'toggle section', run: (e, r) => e.chain().focus().deleteRange(r).setCollapsible().run() },
    { label: 'Table', run: (e, r) => e.chain().focus().deleteRange(r).insertTable({ rows: 3, cols: 3, withHeaderRow: true }).run() },
    { label: 'Horizontal rule', run: (e, r) => e.chain().focus().deleteRange(r).setHorizontalRule().run() },
  ];
  if (uploadMedia) {
    // Media insertion needs the modal/upload flow, not a direct schema command — flagged with a
    // special "openMediaChooser" run() the component checks for instead of calling editor directly.
    items.push({ label: 'Media…', hint: 'image / audio / video', run: (e, r) => { e.chain().focus().deleteRange(r).run(); } });
  }
  return items;
}

declare module '@tiptap/core' {
  interface Storage {
    slashCommand?: { onMediaRequested?: () => void };
  }
}

export const SlashCommand = (items: SlashMenuItem[], onMediaChosen: () => void) => Extension.create({
  name: 'slashCommand',

  addOptions() {
    return {
      suggestion: {
        char: '/',
        startOfLine: false,
        command: ({ editor, range, props }: { editor: Editor; range: Range; props: SlashMenuItem }) => {
          if (props.label === 'Media…') { onMediaChosen(); editor.chain().focus().deleteRange(range).run(); return; }
          props.run(editor, range);
        },
        items: ({ query }: { query: string }) =>
          items.filter(i => i.label.toLowerCase().includes(query.toLowerCase())).slice(0, 10),
        render: () => {
          let menuEl: HTMLDivElement | null = null;
          let selectedIndex = 0;
          let currentItems: SlashMenuItem[] = [];
          let currentCommand: ((item: SlashMenuItem) => void) | null = null;

          const renderMenu = () => {
            if (!menuEl) return;
            menuEl.innerHTML = '';
            currentItems.forEach((item, i) => {
              const btn = document.createElement('button');
              btn.type = 'button';
              btn.className = 'sp-rt-slash-item' + (i === selectedIndex ? ' sp-rt-slash-item--active' : '');
              btn.innerHTML = `<span>${item.label}</span>` + (item.hint ? `<span class="sp-rt-slash-hint">${item.hint}</span>` : '');
              btn.addEventListener('mousedown', e => e.preventDefault());
              btn.addEventListener('click', () => currentCommand?.(item));
              menuEl!.appendChild(btn);
            });
            if (currentItems.length === 0) {
              const empty = document.createElement('div');
              empty.className = 'sp-rt-slash-empty';
              empty.textContent = 'No matches';
              menuEl.appendChild(empty);
            }
          };

          const position = (props: SuggestionProps<SlashMenuItem>) => {
            if (!menuEl) return;
            const rect = props.clientRect?.();
            if (!rect) return;
            menuEl.style.left = `${rect.left + window.scrollX}px`;
            menuEl.style.top = `${rect.bottom + window.scrollY + 4}px`;
          };

          return {
            onStart: (props: SuggestionProps<SlashMenuItem>) => {
              currentItems = props.items;
              currentCommand = props.command;
              selectedIndex = 0;
              menuEl = document.createElement('div');
              menuEl.className = 'sp-rt-slash-menu';
              document.body.appendChild(menuEl);
              renderMenu();
              position(props);
            },
            onUpdate: (props: SuggestionProps<SlashMenuItem>) => {
              currentItems = props.items;
              currentCommand = props.command;
              selectedIndex = 0;
              renderMenu();
              position(props);
            },
            onKeyDown: (props: SuggestionKeyDownProps) => {
              if (props.event.key === 'Escape') { menuEl?.remove(); menuEl = null; return true; }
              if (props.event.key === 'ArrowDown') {
                selectedIndex = (selectedIndex + 1) % Math.max(currentItems.length, 1);
                renderMenu();
                return true;
              }
              if (props.event.key === 'ArrowUp') {
                selectedIndex = (selectedIndex - 1 + currentItems.length) % Math.max(currentItems.length, 1);
                renderMenu();
                return true;
              }
              if (props.event.key === 'Enter') {
                const item = currentItems[selectedIndex];
                if (item) currentCommand?.(item);
                return true;
              }
              return false;
            },
            onExit: () => {
              menuEl?.remove();
              menuEl = null;
            },
          };
        },
      },
    };
  },

  addProseMirrorPlugins() {
    return [Suggestion({ editor: this.editor, ...this.options['suggestion'] })];
  },
});
