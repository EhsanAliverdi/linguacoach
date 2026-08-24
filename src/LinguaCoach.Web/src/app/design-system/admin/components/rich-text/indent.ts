import { CommandProps, Extension } from '@tiptap/core';
import { Node as ProseMirrorNode } from '@tiptap/pm/model';

const MAX_INDENT = 8;
const EM_PER_LEVEL = 2;

declare module '@tiptap/core' {
  interface Commands<ReturnType> {
    indentBlock: {
      /** Increase the `indent` level of every paragraph/heading touched by the current
       *  selection, up to `MAX_INDENT`. No-op (returns false) outside those node types. */
      indentBlock: () => ReturnType;
      /** Decrease the `indent` level of every paragraph/heading touched by the current
       *  selection, down to 0. No-op (returns false) outside those node types. */
      outdentBlock: () => ReturnType;
    };
  }
}

/**
 * Word-style paragraph indentation. Adds an `indent` attribute (an integer "level", rendered as
 * `margin-left: {level * 2}em`) to `paragraph`/`heading`, plus `indentBlock`/`outdentBlock`
 * commands that walk every block node touched by the current selection — not just the block the
 * cursor sits in — so selecting several lines and indenting behaves like Word's Increase/Decrease
 * Indent: every selected line shifts together, and (crucially) the selected text is never deleted
 * the way a plain "insert a tab character" approach would do on a non-empty selection.
 *
 * `sp-admin-rich-text.component.ts` wires `Tab`/`Shift-Tab` to these commands when the selection
 * is non-empty and not already inside a list/table (which have their own indent story via
 * sinkListItem/liftListItem and goToNextCell/goToPreviousCell), and exposes matching toolbar
 * buttons for discoverability.
 */
export const IndentBlock = Extension.create({
  name: 'indentBlock',

  addGlobalAttributes() {
    return [
      {
        types: ['paragraph', 'heading'],
        attributes: {
          indent: {
            default: 0,
            parseHTML: element => {
              const margin = parseFloat(element.style.marginLeft || '0');
              return margin > 0 ? Math.round(margin / EM_PER_LEVEL) : 0;
            },
            renderHTML: attributes => {
              const level = attributes['indent'];
              if (!level) return {};
              return { style: `margin-left: ${level * EM_PER_LEVEL}em` };
            },
          },
        },
      },
    ];
  },

  addCommands() {
    const step = (delta: number) => () => ({ tr, state, dispatch }: CommandProps) => {
      const { from, to } = state.selection;
      let changed = false;
      state.doc.nodesBetween(from, to, (node: ProseMirrorNode, pos: number) => {
        if (node.type.name !== 'paragraph' && node.type.name !== 'heading') return true;
        const current = node.attrs['indent'] ?? 0;
        const next = Math.min(MAX_INDENT, Math.max(0, current + delta));
        if (next !== current) {
          tr.setNodeMarkup(pos, undefined, { ...node.attrs, indent: next });
          changed = true;
        }
        return true;
      });
      if (changed && dispatch) dispatch(tr);
      return changed;
    };

    return {
      indentBlock: step(1),
      outdentBlock: step(-1),
    };
  },
});
