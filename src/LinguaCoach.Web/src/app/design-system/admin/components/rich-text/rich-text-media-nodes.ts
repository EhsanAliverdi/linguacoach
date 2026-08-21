import { Node, mergeAttributes } from '@tiptap/core';
import Image, { ImageOptions } from '@tiptap/extension-image';

export interface AtomImageOptions extends ImageOptions {
  /** Callback invoked with an embedded image's `src` when its toolbar's "Edit" button is
   *  clicked — set via `.configure()` by the host (sp-admin-rich-text.component.ts). Null (the
   *  default) means no Edit button renders at all. */
  onEditRequest: ((src: string) => void) | null;
}

// TipTap ships an Image extension but has no stock audio/video node — these two mirror its shape
// (a void leaf node holding a `src` attribute pointing at `/api/lesson-media/{key}`, the stable
// serving URL from ILessonMediaService — never a raw storage-provider URL, since HTML persists
// long after any signed URL would expire).

// The stock Image extension doesn't set `atom: true`, so clicking an embedded image doesn't
// produce a clean NodeSelection and Backspace/Delete can't remove it as a unit (a real bug users
// hit — the image becomes stuck in the document). AudioEmbed/VideoEmbed below already set
// `atom: true` for exactly this reason; extend Image to match. Also drop the stock extension's
// `draggable: true` — a draggable <img> can intercept the initial mousedown into the browser's
// native drag-and-drop instead of letting ProseMirror's own click handler create the
// NodeSelection, which is a second, independent way this same "can't delete it" bug shows up.
//
// `width` and `caption` are added on top of the stock `src`/`alt`/`title` attributes so the
// rich-text toolbar's image-edit bar (sp-admin-rich-text.component.ts) has something to write
// to. `width` round-trips as a plain inline `style="width:…"` on the <img>; `caption`, when set,
// promotes the render to a <figure><img>/<figcaption> pair — parsed back by reading the nearest
// ancestor <figcaption> of whatever <img> element matched, so a plain <img> with no figure still
// parses fine (caption stays null).
export const AtomImage = Image.extend<AtomImageOptions>({
  atom: true,
  draggable: false,

  // 2026-08-07: lets a host page (the admin Lesson editor) open its already-generated image in the
  // same media editor the Media Library uses (upload-replace / AI-regenerate / Photopea canvas),
  // instead of just insert-and-remove. A plain callback rather than an Angular EventEmitter — this
  // extension has no Angular DI, so the host component supplies the wiring via `.configure()`.
  addOptions(): AtomImageOptions {
    return {
      ...this.parent?.(),
      onEditRequest: null,
    } as AtomImageOptions;
  },

  addAttributes() {
    return {
      ...this.parent?.(),
      width: {
        default: null,
        parseHTML: (element: HTMLElement) => element.style.width || null,
        renderHTML: (attributes: Record<string, unknown>) =>
          attributes['width'] ? { style: `width: ${attributes['width']}` } : {},
      },
      caption: {
        default: null,
        parseHTML: (element: HTMLElement) =>
          element.closest('figure')?.querySelector('figcaption')?.textContent?.trim() || null,
        // Not a real <img> attribute — folded into the <figcaption> by renderHTML below instead.
        renderHTML: () => ({}),
      },
      // The Align toolbar buttons target this whenever an image is the current NodeSelection
      // (see setTextAlign() in sp-admin-rich-text.component.ts) — TipTap's stock TextAlign
      // extension only ever writes `text-align` onto its configured node *types* (paragraph/
      // heading), which is meaningless CSS on the image itself (an <img> isn't a container of
      // other inline content, so `text-align` on it does nothing). Centering/right-aligning a
      // fixed-width image instead means making the element a block box and letting margin do the
      // work, so this renders as `display:block; margin-left/right:auto` — concatenated with the
      // `width` attribute's own style fragment by mergeAttributes below (`; `-joined).
      align: {
        default: null,
        parseHTML: (element: HTMLElement) => {
          if (element.style.marginLeft === 'auto' && element.style.marginRight === 'auto') return 'center';
          if (element.style.marginLeft === 'auto') return 'right';
          return null;
        },
        renderHTML: (attributes: Record<string, unknown>) => {
          if (attributes['align'] === 'center') return { style: 'display: block; margin-left: auto; margin-right: auto;' };
          if (attributes['align'] === 'right') return { style: 'display: block; margin-left: auto; margin-right: 0;' };
          return {};
        },
      },
    };
  },

  renderHTML({ node, HTMLAttributes }) {
    const img = ['img', mergeAttributes(this.options['HTMLAttributes'], HTMLAttributes)];
    if (!node.attrs['caption']) return img as any; // eslint-disable-line @typescript-eslint/no-explicit-any
    return ['figure', {}, img, ['figcaption', {}, node.attrs['caption']]] as any; // eslint-disable-line @typescript-eslint/no-explicit-any
  },

  // This NodeView only governs how the image *looks and behaves while being edited* — save/export
  // (`editor.getHTML()`) goes through the schema's `renderHTML` above instead, completely
  // unaffected by anything built here. It wraps the <img> in a small span carrying:
  //   - a bottom-right drag handle for freeform resize (writes back into the `width` attribute
  //     as a transaction on pointer-up — the same attribute the top edit bar's Width field reads
  //     from, so the two stay in sync however the width was last changed),
  //   - a tiny floating "✕ remove" button, visible on hover/selection, mirroring the always-visible
  //     TipTap demo pattern instead of forcing every removal through the top edit bar.
  addNodeView() {
    return ({ node, editor, getPos }: any) => { // eslint-disable-line @typescript-eslint/no-explicit-any
      const wrapper = document.createElement('span');
      wrapper.className = 'sp-rt-img-node';

      // Mirrors the `width`/`align` renderHTML logic above, but applied to the wrapper (not the
      // <img>) since the wrapper is what actually carries the box size during live editing —
      // the exported HTML instead sizes the bare <img> itself, since there's no wrapper there.
      const applyBox = (attrs: Record<string, unknown>) => {
        wrapper.style.width = (attrs['width'] as string) || (attrs['align'] ? 'fit-content' : '');
        // margin:auto only resolves on block-level boxes — .sp-rt-img-node's default CSS is
        // inline-block (so a plain, unaligned image still flows naturally), so centering/
        // right-aligning has to force `display:block` itself rather than relying on the stylesheet.
        if (attrs['align'] === 'center') { wrapper.style.display = 'block'; wrapper.style.marginLeft = 'auto'; wrapper.style.marginRight = 'auto'; }
        else if (attrs['align'] === 'right') { wrapper.style.display = 'block'; wrapper.style.marginLeft = 'auto'; wrapper.style.marginRight = '0'; }
        else { wrapper.style.display = ''; wrapper.style.marginLeft = ''; wrapper.style.marginRight = ''; }
      };
      applyBox(node.attrs);

      const img = document.createElement('img');
      img.src = node.attrs['src'];
      img.alt = node.attrs['alt'] || '';
      if (node.attrs['title']) img.title = node.attrs['title'];
      wrapper.appendChild(img);

      let figcaption: HTMLElement | null = null;
      const syncCaption = (attrs: Record<string, unknown>) => {
        if (attrs['caption']) {
          if (!figcaption) {
            figcaption = document.createElement('span');
            figcaption.className = 'sp-rt-img-caption';
            wrapper.insertBefore(figcaption, toolbar);
          }
          figcaption.textContent = String(attrs['caption']);
        } else if (figcaption) {
          figcaption.remove();
          figcaption = null;
        }
      };

      const toolbar = document.createElement('span');
      toolbar.className = 'sp-rt-img-toolbar';
      toolbar.contentEditable = 'false';

      const onEditRequest = (this as any).options?.onEditRequest as ((src: string) => void) | null; // eslint-disable-line @typescript-eslint/no-explicit-any
      if (onEditRequest) {
        const editBtn = document.createElement('button');
        editBtn.type = 'button';
        editBtn.className = 'sp-rt-img-toolbar-btn';
        editBtn.textContent = '✏️';
        editBtn.title = 'Edit image';
        editBtn.addEventListener('mousedown', e => e.preventDefault());
        editBtn.addEventListener('click', () => onEditRequest(node.attrs['src']));
        toolbar.appendChild(editBtn);
      }

      const removeBtn = document.createElement('button');
      removeBtn.type = 'button';
      removeBtn.className = 'sp-rt-img-toolbar-btn';
      removeBtn.textContent = '✕';
      removeBtn.title = 'Remove image';
      removeBtn.addEventListener('mousedown', e => e.preventDefault());
      removeBtn.addEventListener('click', () => {
        const pos = typeof getPos === 'function' ? getPos() : null;
        if (pos == null) return;
        editor.chain().focus().deleteRange({ from: pos, to: pos + node.nodeSize }).run();
      });
      toolbar.appendChild(removeBtn);
      wrapper.appendChild(toolbar);
      syncCaption(node.attrs);

      const handle = document.createElement('span');
      handle.className = 'sp-rt-img-handle';
      handle.contentEditable = 'false';
      wrapper.appendChild(handle);

      let resizing = false;
      let startX = 0;
      let startWidth = 0;

      const onPointerMove = (e: PointerEvent) => {
        if (!resizing) return;
        const newWidth = Math.max(40, Math.round(startWidth + (e.clientX - startX)));
        wrapper.style.width = `${newWidth}px`;
      };
      const onPointerUp = () => {
        if (!resizing) return;
        resizing = false;
        document.removeEventListener('pointermove', onPointerMove);
        document.removeEventListener('pointerup', onPointerUp);
        const pos = typeof getPos === 'function' ? getPos() : null;
        if (pos == null) return;
        editor.view.dispatch(
          editor.view.state.tr.setNodeMarkup(pos, undefined, { ...node.attrs, width: wrapper.style.width }),
        );
      };
      handle.addEventListener('pointerdown', (e: PointerEvent) => {
        e.preventDefault();
        e.stopPropagation();
        resizing = true;
        startX = e.clientX;
        startWidth = wrapper.getBoundingClientRect().width;
        document.addEventListener('pointermove', onPointerMove);
        document.addEventListener('pointerup', onPointerUp);
      });

      return {
        dom: wrapper,
        selectNode: () => wrapper.classList.add('sp-rt-img-node--selected'),
        deselectNode: () => wrapper.classList.remove('sp-rt-img-node--selected'),
        update: (updatedNode: any) => { // eslint-disable-line @typescript-eslint/no-explicit-any
          if (updatedNode.type.name !== 'image') return false;
          img.src = updatedNode.attrs['src'];
          img.alt = updatedNode.attrs['alt'] || '';
          applyBox(updatedNode.attrs);
          syncCaption(updatedNode.attrs);
          return true;
        },
        destroy: () => {
          document.removeEventListener('pointermove', onPointerMove);
          document.removeEventListener('pointerup', onPointerUp);
        },
      };
    };
  },
});

export interface AudioEmbedOptions {
  /** Callback invoked with an embedded audio's `src` when its toolbar's "Edit" button is
   *  clicked — same convention as AtomImageOptions.onEditRequest above. Null (the default) means
   *  no Edit button renders at all. */
  onEditRequest: ((src: string) => void) | null;
}

declare module '@tiptap/core' {
  interface Commands<ReturnType> {
    audioEmbed: {
      setAudio: (options: { src: string }) => ReturnType;
    };
    videoEmbed: {
      setVideo: (options: { src: string }) => ReturnType;
    };
  }
}

export const AudioEmbed = Node.create<AudioEmbedOptions>({
  name: 'audioEmbed',
  group: 'block',
  atom: true,
  // A draggable root would let the browser's native drag-and-drop steal the initial mousedown
  // meant for the toolbar's Edit/Remove buttons below — see AtomImage's identical comment above.
  draggable: false,

  addOptions(): AudioEmbedOptions {
    return { onEditRequest: null };
  },

  addAttributes() {
    return { src: { default: null } };
  },

  parseHTML() {
    // Matches a bare <audio src> too (content saved before this figure-wrapping fix) — the tag
    // selector matches anywhere in the parsed subtree, not just the root, so an already-wrapped
    // <figure><audio/></figure> parses back in exactly the same either way.
    return [{ tag: 'audio[src]' }];
  },

  // 2026-08-17 — wrapped in the same <figure class="lesson-media"> every server-generated audio
  // embed already uses (LessonAiFixService, seed pipeline, gap-fill). Without this, an admin
  // inserting audio here (as opposed to server-side generation) produced a bare <audio> tag
  // LessonBodyParser's figure-only media detection couldn't see — invisible to AI Review, and
  // silently stripped by any Fix-All pass, since SplitBodyForFix's prose/media split also only
  // recognizes a leading <figure> or gap-fill marker comment.
  renderHTML({ HTMLAttributes }) {
    const audio = ['audio', mergeAttributes(HTMLAttributes, { controls: 'controls' })];
    return ['figure', { class: 'lesson-media' }, audio] as any; // eslint-disable-line @typescript-eslint/no-explicit-any
  },

  addCommands() {
    return {
      setAudio:
        options =>
        ({ commands }) =>
          commands.insertContent({ type: this.name, attrs: options }),
    };
  },

  // Mirrors AtomImage's NodeView above (same doc comment applies: only governs the live-editing
  // look/behavior, save/export goes through renderHTML above unaffected). Wraps the <audio> in the
  // same <figure class="lesson-media"> shape renderHTML exports, plus a small hover toolbar with
  // an "Edit" button (opens sp-admin-audio-editor via the host's onEditRequest) and a "remove" button.
  addNodeView() {
    return ({ node, editor, getPos }: any) => { // eslint-disable-line @typescript-eslint/no-explicit-any
      const wrapper = document.createElement('figure');
      wrapper.className = 'lesson-media sp-rt-audio-node';

      const audio = document.createElement('audio');
      audio.src = node.attrs['src'];
      audio.controls = true;
      wrapper.appendChild(audio);

      const toolbar = document.createElement('span');
      toolbar.className = 'sp-rt-img-toolbar';
      toolbar.contentEditable = 'false';

      const onEditRequest = (this as any).options?.onEditRequest as ((src: string) => void) | null; // eslint-disable-line @typescript-eslint/no-explicit-any
      if (onEditRequest) {
        const editBtn = document.createElement('button');
        editBtn.type = 'button';
        editBtn.className = 'sp-rt-img-toolbar-btn';
        editBtn.textContent = '✂️';
        editBtn.title = 'Edit audio';
        editBtn.addEventListener('mousedown', e => e.preventDefault());
        editBtn.addEventListener('click', () => onEditRequest(node.attrs['src']));
        toolbar.appendChild(editBtn);
      }

      const removeBtn = document.createElement('button');
      removeBtn.type = 'button';
      removeBtn.className = 'sp-rt-img-toolbar-btn';
      removeBtn.textContent = '✕';
      removeBtn.title = 'Remove audio';
      removeBtn.addEventListener('mousedown', e => e.preventDefault());
      removeBtn.addEventListener('click', () => {
        const pos = typeof getPos === 'function' ? getPos() : null;
        if (pos == null) return;
        editor.chain().focus().deleteRange({ from: pos, to: pos + node.nodeSize }).run();
      });
      toolbar.appendChild(removeBtn);
      wrapper.appendChild(toolbar);

      return {
        dom: wrapper,
        selectNode: () => wrapper.classList.add('sp-rt-audio-node--selected'),
        deselectNode: () => wrapper.classList.remove('sp-rt-audio-node--selected'),
        update: (updatedNode: any) => { // eslint-disable-line @typescript-eslint/no-explicit-any
          if (updatedNode.type.name !== 'audioEmbed') return false;
          audio.src = updatedNode.attrs['src'];
          return true;
        },
      };
    };
  },
});

declare module '@tiptap/core' {
  interface Commands<ReturnType> {
    collapsible: {
      setCollapsible: () => ReturnType;
    };
  }
}

// Hand-rolled collapsible <details>/<summary> — TipTap's own Details/DetailsSummary/
// DetailsContent extensions are free but still 3.0-beta-only (no stable 3.x release exists
// alongside the rest of our 3.29.x packages yet), so this mirrors that same three-node shape
// ourselves rather than pinning a beta dependency next to stable ones. Summary and body are each
// their own node type so both stay directly, natively editable inside ProseMirror (typing straight
// into the title, not an attribute edited via a side panel).
export const CollapsibleSummary = Node.create({
  name: 'collapsibleSummary',
  content: 'inline*',
  defining: true,
  isolating: true,

  parseHTML() {
    return [{ tag: 'summary' }];
  },

  renderHTML({ HTMLAttributes }) {
    return ['summary', mergeAttributes(HTMLAttributes), 0];
  },
});

export const CollapsibleContent = Node.create({
  name: 'collapsibleContent',
  content: 'block+',
  defining: true,

  parseHTML() {
    return [{ tag: 'div[data-collapsible-content]' }];
  },

  renderHTML({ HTMLAttributes }) {
    return ['div', mergeAttributes(HTMLAttributes, { 'data-collapsible-content': '' }), 0];
  },
});

export const Collapsible = Node.create({
  name: 'collapsible',
  group: 'block',
  content: 'collapsibleSummary collapsibleContent',
  defining: true,
  isolating: true,

  addAttributes() {
    return {
      open: {
        default: true,
        parseHTML: (element: HTMLElement) => element.hasAttribute('open'),
        renderHTML: (attributes: Record<string, unknown>) => (attributes['open'] ? { open: 'open' } : {}),
      },
    };
  },

  parseHTML() {
    return [{ tag: 'details' }];
  },

  renderHTML({ HTMLAttributes }) {
    return ['details', mergeAttributes(HTMLAttributes), 0];
  },

  addCommands() {
    return {
      setCollapsible:
        () =>
        ({ commands }) =>
          commands.insertContent({
            type: this.name,
            content: [
              { type: 'collapsibleSummary', content: [{ type: 'text', text: 'Details' }] },
              { type: 'collapsibleContent', content: [{ type: 'paragraph' }] },
            ],
          }),
    };
  },

  // Only concern here is keeping the native <details>/<summary> click-to-toggle behavior (which
  // works for free, no JS needed) in sync with the node's `open` attribute — otherwise the next
  // ProseMirror redraw elsewhere in the doc can silently snap it back closed/open. Summary/body
  // themselves render normally (no NodeView) straight into `contentDOM`.
  addNodeView() {
    return ({ node, editor, getPos }: any) => { // eslint-disable-line @typescript-eslint/no-explicit-any
      const dom = document.createElement('details');
      dom.className = 'sp-rt-collapsible';
      if (node.attrs['open']) dom.setAttribute('open', 'open');
      const contentDOM = document.createElement('div');
      contentDOM.className = 'sp-rt-collapsible-inner';
      dom.appendChild(contentDOM);

      dom.addEventListener('toggle', () => {
        const pos = typeof getPos === 'function' ? getPos() : null;
        if (pos == null) return;
        const isOpen = dom.hasAttribute('open');
        if (isOpen === !!node.attrs['open']) return;
        editor.view.dispatch(editor.view.state.tr.setNodeMarkup(pos, undefined, { ...node.attrs, open: isOpen }));
      });

      return {
        dom,
        contentDOM,
        update: (updatedNode: any) => { // eslint-disable-line @typescript-eslint/no-explicit-any
          if (updatedNode.type.name !== 'collapsible') return false;
          if (updatedNode.attrs['open']) dom.setAttribute('open', 'open');
          else dom.removeAttribute('open');
          return true;
        },
      };
    };
  },
});

export const VideoEmbed = Node.create({
  name: 'videoEmbed',
  group: 'block',
  atom: true,
  // NodeView below drives its own drag-to-resize handle; a draggable root element would let the
  // browser's native drag-and-drop steal the same initial mousedown/pointerdown instead (see
  // AtomImage's identical comment above for the same class of bug on images).
  draggable: false,

  addAttributes() {
    return {
      src: { default: null },
      // Round-trips as an inline `style="width:…"` on the <video> itself, same convention as
      // AtomImage's `width` attribute — so a resized video keeps its size wherever the saved HTML
      // renders (Lesson body, student preview, exported PDF), not just live in this editor.
      width: {
        default: null,
        parseHTML: (element: HTMLElement) => element.style.width || null,
        renderHTML: (attributes: Record<string, unknown>) =>
          attributes['width'] ? { style: `width: ${attributes['width']}` } : {},
      },
      // Same `align` convention as AtomImage.align above (mergeAttributes concatenates this
      // style fragment with `width`'s own, `; `-joined, since both are attribute-level `style`
      // outputs) — a block-level video with `margin:auto` since `text-align` (the CSS property
      // TipTap's stock TextAlign extension would otherwise write) does nothing on a <video>.
      align: {
        default: null,
        parseHTML: (element: HTMLElement) => {
          if (element.style.marginLeft === 'auto' && element.style.marginRight === 'auto') return 'center';
          if (element.style.marginLeft === 'auto') return 'right';
          return null;
        },
        renderHTML: (attributes: Record<string, unknown>) => {
          if (attributes['align'] === 'center') return { style: 'display: block; margin-left: auto; margin-right: auto;' };
          if (attributes['align'] === 'right') return { style: 'display: block; margin-left: auto; margin-right: 0;' };
          return {};
        },
      },
    };
  },

  parseHTML() {
    // See AudioEmbed's identical parseHTML comment — matches a bare <video src> too.
    return [{ tag: 'video[src]' }];
  },

  // See AudioEmbed's identical renderHTML comment — same figure-wrapping fix, same reason.
  renderHTML({ HTMLAttributes }) {
    const video = ['video', mergeAttributes(HTMLAttributes, { controls: 'controls' })];
    return ['figure', { class: 'lesson-media' }, video] as any; // eslint-disable-line @typescript-eslint/no-explicit-any
  },

  addCommands() {
    return {
      setVideo:
        options =>
        ({ commands }) =>
          commands.insertContent({ type: this.name, attrs: options }),
    };
  },

  // Live-editing-only resize handle, mirroring AtomImage's NodeView above (see its doc comment —
  // save/export goes through renderHTML instead, unaffected by anything built here). The wrapper
  // is a <figure class="lesson-media"> (not a plain <div>) so the live-editing DOM keeps the same
  // shape renderHTML exports — LessonBodyParser's figure-only media detection, and the regression
  // test guarding it, both key off `figure.lesson-media > video`.
  addNodeView() {
    return ({ node, editor, getPos }: any) => { // eslint-disable-line @typescript-eslint/no-explicit-any
      const wrapper = document.createElement('figure');
      wrapper.className = 'lesson-media sp-rt-video-node';
      // Mirrors AtomImage's applyBox above — same reasoning: the wrapper carries box size/
      // alignment live, while the exported HTML sizes/aligns the bare <video> tag itself instead
      // (no wrapper there), via the `width`/`align` attributes' own renderHTML.
      const applyBox = (attrs: Record<string, unknown>) => {
        wrapper.style.width = (attrs['width'] as string) || (attrs['align'] ? 'fit-content' : '');
        if (attrs['align'] === 'center') { wrapper.style.display = 'block'; wrapper.style.marginLeft = 'auto'; wrapper.style.marginRight = 'auto'; }
        else if (attrs['align'] === 'right') { wrapper.style.display = 'block'; wrapper.style.marginLeft = 'auto'; wrapper.style.marginRight = '0'; }
        else { wrapper.style.display = ''; wrapper.style.marginLeft = ''; wrapper.style.marginRight = ''; }
      };
      applyBox(node.attrs);

      const video = document.createElement('video');
      video.src = node.attrs['src'];
      video.controls = true;
      wrapper.appendChild(video);

      const handle = document.createElement('span');
      handle.className = 'sp-rt-img-handle';
      handle.contentEditable = 'false';
      wrapper.appendChild(handle);

      let resizing = false;
      let startX = 0;
      let startWidth = 0;

      const onPointerMove = (e: PointerEvent) => {
        if (!resizing) return;
        const newWidth = Math.max(80, Math.round(startWidth + (e.clientX - startX)));
        wrapper.style.width = `${newWidth}px`;
      };
      const onPointerUp = () => {
        if (!resizing) return;
        resizing = false;
        document.removeEventListener('pointermove', onPointerMove);
        document.removeEventListener('pointerup', onPointerUp);
        const pos = typeof getPos === 'function' ? getPos() : null;
        if (pos == null) return;
        editor.view.dispatch(
          editor.view.state.tr.setNodeMarkup(pos, undefined, { ...node.attrs, width: wrapper.style.width }),
        );
      };
      handle.addEventListener('pointerdown', (e: PointerEvent) => {
        e.preventDefault();
        e.stopPropagation();
        resizing = true;
        startX = e.clientX;
        startWidth = wrapper.getBoundingClientRect().width;
        document.addEventListener('pointermove', onPointerMove);
        document.addEventListener('pointerup', onPointerUp);
      });

      return {
        dom: wrapper,
        selectNode: () => wrapper.classList.add('sp-rt-video-node--selected'),
        deselectNode: () => wrapper.classList.remove('sp-rt-video-node--selected'),
        update: (updatedNode: any) => { // eslint-disable-line @typescript-eslint/no-explicit-any
          if (updatedNode.type.name !== 'videoEmbed') return false;
          video.src = updatedNode.attrs['src'];
          applyBox(updatedNode.attrs);
          return true;
        },
        destroy: () => {
          document.removeEventListener('pointermove', onPointerMove);
          document.removeEventListener('pointerup', onPointerUp);
        },
      };
    };
  },
});
