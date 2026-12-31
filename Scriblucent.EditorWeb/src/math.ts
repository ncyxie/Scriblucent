import { Node, type Editor } from '@tiptap/core';
import { Fragment, type Node as PMNode } from '@tiptap/pm/model';
import { NodeSelection, Plugin, TextSelection, type EditorState, type Transaction } from '@tiptap/pm/state';
import type { EditorView, NodeView } from '@tiptap/pm/view';
import { noteOptions } from './options';
import { FormattingStep } from './paragraphs';
import { DropLine, GripIcon, blockDropTarget, placeDragCard, type BlockDropTarget } from './dropLine';
import { latexFromClipboard, withPastedFormulas } from './mathPaste';

/**
 * Formulas written in LaTeX, drawn with KaTeX: inline ($x^2$) and as their own block ($$...$$).
 * KaTeX (and its fonts) loads the first time a note shows a formula, so notes without math pay
 * nothing. A formula is edited in place: double-click it, or select it and press Enter; Enter (or
 * Ctrl+Enter in a block) keeps the change, Esc leaves it. A formula left empty is removed.
 */

interface Katex { render(latex: string, element: HTMLElement, options: Record<string, unknown>): void }
declare global { interface Window { katex?: Katex } }

let katexLoad: Promise<Katex | null> | null = null;

/** KaTeX, loaded once from the page's own folder (katex/), or null if it cannot load. */
export function loadKatex(): Promise<Katex | null> {
  katexLoad ??= new Promise(resolve => {
    if (window.katex) { resolve(window.katex); return; }
    const style = document.createElement('link');
    style.rel = 'stylesheet';
    style.href = 'katex/katex.min.css';
    document.head.append(style);
    const script = document.createElement('script');
    script.src = 'katex/katex.min.js';
    script.onload = () => {
      // The stylesheet's fonts are ready before the first formula is measured.
      const sheet = new Promise<void>(done => (style.sheet ? done() : style.addEventListener('load', () => done(), { once: true })));
      void sheet.then(() => resolve(window.katex ?? null));
    };
    script.onerror = () => resolve(null);
    document.head.append(script);
  });
  return katexLoad;
}

/** Whether the document holds a formula (so the page can load KaTeX before it is shown). */
export function hasMath(doc: PMNode): boolean {
  let found = false;
  doc.descendants(node => { if (found) return false; if (node.type.name === 'mathInline' || node.type.name === 'mathBlock') found = true; return !found; });
  return found;
}

/** Every formula on the page drawn (for output and the first paint). */
export async function mathReady(doc: PMNode): Promise<void> {
  if (!hasMath(doc)) return;
  await loadKatex();
  await new Promise(done => requestAnimationFrame(() => done(null)));
}

const latexAttribute = {
  latex: {
    default: '',
    parseHTML: (element: HTMLElement) => element.getAttribute('data-latex') ?? element.textContent?.replace(/^\$+|\$+$/g, '') ?? '',
    renderHTML: (attributes: Record<string, unknown>) => ({ 'data-latex': String(attributes.latex ?? '') }),
  },
};

const blockAttributes = {
  ...latexAttribute,
  fontSize: {
    default: null,
    parseHTML: (element: HTMLElement) => element.style.fontSize || element.getAttribute('data-font-size') || null,
    renderHTML: (attributes: Record<string, unknown>) => attributes.fontSize
      ? { 'data-font-size': String(attributes.fontSize), style: `font-size: ${attributes.fontSize}` }
      : {},
  },
};

export const MathInline = Node.create({
  name: 'mathInline',
  group: 'inline',
  inline: true,
  atom: true,
  selectable: true,
  addAttributes: () => latexAttribute,
  parseHTML: () => [{ tag: 'span[data-math-inline]' }],
  // Copied as its source, so it reads as LaTeX wherever it is pasted.
  renderHTML: ({ node, HTMLAttributes }) => ['span', { ...HTMLAttributes, 'data-math-inline': '' }, `$${node.attrs.latex}$`],
  addNodeView: () => ({ node, view, getPos }) => new MathView(node, view, getPos as () => number | undefined, false),
  addProseMirrorPlugins() {
    return [new Plugin({
      view(view) {
        let frame = 0;
        const schedule = () => {
          if (frame || !view.dom.querySelector('.note-math-inline')) return;
          frame = requestAnimationFrame(() => { frame = 0; if (!view.isDestroyed) refreshFormulas(view.dom); });
        };
        const observer = typeof ResizeObserver === 'undefined' ? null : new ResizeObserver(schedule);
        observer?.observe(view.dom);
        return {
          update(nextView, prevState) { if (prevState.doc !== nextView.state.doc) schedule(); },
          destroy() { cancelAnimationFrame(frame); observer?.disconnect(); },
        };
      },
    })];
  },
});

export const MathBlock = Node.create({
  name: 'mathBlock',
  group: 'block',
  atom: true,
  selectable: true,
  addAttributes: () => blockAttributes,
  parseHTML: () => [{ tag: 'div[data-math-block]' }],
  renderHTML: ({ node, HTMLAttributes }) => ['div', { ...HTMLAttributes, 'data-math-block': '' }, `$$${node.attrs.latex}$$`],
  addNodeView: () => ({ node, view, getPos }) => new MathView(node, view, getPos as () => number | undefined, true),
  addKeyboardShortcuts() {
    return { Enter: ({ editor }) => editSelected(editor) };
  },
  // Formulas in pasted HTML (KaTeX, MathJax, Wikipedia) become formulas (mathPaste.ts).
  addProseMirrorPlugins() {
    return [new Plugin({ props: { transformPastedHTML: html => withPastedFormulas(html, noteOptions.markdownShortcuts) } })];
  },
});

/** Enter on a selected formula (or Edit from its context menu) opens it for editing. */
export function editSelected(editor: Editor): boolean {
  const selection = editor.state.selection;
  if (!(selection instanceof NodeSelection) || !['mathInline', 'mathBlock'].includes(selection.node.type.name)) return false;
  const view = MathView.at(editor.view, selection.from);
  if (!view) return false;
  view.edit();
  return true;
}

/** Selects the formula under a right-click, so the context menu acts on it. */
export function targetFormulaContext(editor: Editor, target: EventTarget | null): boolean {
  const dom = target instanceof Element && !target.closest('.note-math-source') ? target.closest<HTMLElement>('.note-math') : null;
  if (!dom || !editor.view.dom.contains(dom)) return false;
  const pos = MathView.posOf(dom) ?? editor.view.posAtDOM(dom, 0);
  if (editor.view.nodeDOM(pos) !== dom) return false;
  editor.view.dispatch(editor.state.tr.setSelection(NodeSelection.create(editor.state.doc, pos)));
  return true;
}

/** The selected formula, and whether it can change between standing in a line and on its own. */
export function formulaState(state: EditorState) {
  const { selection } = state;
  if (!(selection instanceof NodeSelection) || !['mathInline', 'mathBlock'].includes(selection.node.type.name)) return null;
  return { block: selection.node.type.name === 'mathBlock', canChange: switchFormula(state.tr) };
}

/** A formula of its own becomes a line holding it; one in a line gets its own place, between what stood before and after it. */
export function switchFormula(tr: Transaction): boolean {
  const { selection } = tr, { schema } = tr.doc.type;
  if (!(selection instanceof NodeSelection)) return false;
  const { node, $from } = selection, { latex } = node.attrs;
  if (node.type.name === 'mathBlock') {
    const marks = node.attrs.fontSize && schema.marks.textStyle ? [schema.marks.textStyle.create({ fontSize: node.attrs.fontSize })] : undefined;
    const line = schema.nodes.paragraph.create(null, schema.nodes.mathInline.create({ latex }, undefined, marks));
    if (!$from.parent.canReplaceWith($from.index(), $from.index() + 1, line.type)) return false;
    tr.replaceWith(selection.from, selection.to, line);
    tr.setSelection(TextSelection.create(tr.doc, selection.from + 2));
    return true;
  }
  if (node.type.name !== 'mathInline' || $from.depth < 1) return false;
  const fontSize = (node.marks.find(mark => mark.type.name === 'textStyle')?.attrs.fontSize as string | null | undefined) ?? null;
  const line = $from.parent, at = $from.parentOffset, block = schema.nodes.mathBlock.create({ latex, ...(fontSize && { fontSize }) });
  // The space beside the formula goes with it; a line left empty is not kept.
  const part = (content: Fragment) => { const text = content.textBetween(0, content.size, '', '\ufffc'); return text.trim() ? line.copy(content.cut(text.length - text.trimStart().length, text.trimEnd().length)) : null; };
  const before = part(line.content.cut(0, at)), after = part(line.content.cut(at + 1));
  const blocks = Fragment.fromArray([before, block, after && before && 'blockId' in after.attrs ? after.type.create({ ...after.attrs, blockId: null }, after.content) : after].filter(b => !!b));
  const parent = $from.node(-1), index = $from.index(-1), start = $from.before();
  if (!parent.canReplace(index, index + 1, blocks)) return false;
  tr.replaceWith(start, $from.after(), blocks);
  tr.setSelection(NodeSelection.create(tr.doc, start + (before?.nodeSize ?? 0)));
  return true;
}

// A formula just inserted opens for editing as soon as its view exists.
let pendingEdit: number | null = null;

/** A new formula at the selection: a block in place of an empty line (or after the line), or inline at the caret. */
export function insertFormula(tr: Transaction, block: boolean): boolean {
  const schema = tr.doc.type.schema;
  const type = schema.nodes[block ? 'mathBlock' : 'mathInline'];
  if (!type) return false;
  const activeSize = block ? ((tr.storedMarks ?? tr.selection.$from.marks()).find(mark => mark.type.name === 'textStyle')?.attrs.fontSize as string | undefined) : undefined;
  const fontSize = activeSize && activeSize !== `${noteOptions.fontSize}px` ? activeSize : null;
  const node = type.create(block && fontSize ? { latex: '', fontSize } : { latex: '' });
  if (!block) {
    const at = tr.selection.from;
    tr.replaceSelectionWith(node);
    tr.setSelection(NodeSelection.create(tr.doc, at));
    pendingEdit = at;
    return true;
  }
  const { $from } = tr.selection;
  if ($from.depth < 1) return false;
  const parent = $from.node(-1), index = $from.index(-1);
  let at: number;
  if ($from.parent.isTextblock && $from.parent.content.size === 0 && parent.canReplaceWith(index, index + 1, type)) {
    at = $from.before();
    tr.replaceWith(at, $from.after(), node);
  } else {
    at = $from.after();
    if (!parent.canReplaceWith(index + 1, index + 1, type)) return false;
    tr.insert(at, node);
  }
  tr.setSelection(NodeSelection.create(tr.doc, at));
  pendingEdit = at;
  return true;
}

/** How far a formula in a line reaches above and below it, as KaTeX worked it out: its frame goes round all
 * of it (editor.css), while the text's own line, which is all an inline element covers, is lower than a fraction. */
export function measureFormula(rendered: HTMLElement) {
  let above = 0, below = 0;
  for (const strut of rendered.querySelectorAll<HTMLElement>('.katex-base > .katex-strut')) {
    const depth = -(parseFloat(strut.style.verticalAlign) || 0);
    above = Math.max(above, (parseFloat(strut.style.height) || 0) - depth);
    below = Math.max(below, depth);
  }
  rendered.style.setProperty('--above', `${above}em`);
  rendered.style.setProperty('--below', `${below}em`);
}

/** An inline formula wider than its column scrolls horizontally inside it instead of escaping past the margin,
 * and its drag handle stays clear of the left viewport edge (e.g. at the start of a line in Full width mode). */
export function fitInlineFormula(dom: HTMLElement) {
  const katex = dom.querySelector<HTMLElement>('.katex');
  const host = dom.closest<HTMLElement>('p, h1, h2, h3, h4, h5, h6, li, td, th, [data-toggle-title]');
  if (!katex || !host || dom.classList.contains('editing')) {
    dom.classList.remove('math-wide', 'math-handle-tight', 'math-handle-inside');
    return;
  }
  const available = host.clientWidth;
  const natural = dom.classList.contains('math-wide') ? dom.scrollWidth : katex.getBoundingClientRect().width / noteOptions.zoom;
  const wide = available > 0 && natural > available - 2;
  dom.classList.toggle('math-wide', wide);
  if (wide) {
    dom.classList.remove('math-handle-tight', 'math-handle-inside');
    return;
  }
  const clip = dom.closest<HTMLElement>('.tableWrapper, #editor');
  const clipLeft = clip ? clip.getBoundingClientRect().left : 0;
  const roomLeft = (dom.getBoundingClientRect().left - clipLeft) / noteOptions.zoom;
  dom.classList.toggle('math-handle-tight', roomLeft < 24 && roomLeft >= 16);
  dom.classList.toggle('math-handle-inside', roomLeft < 16);
}

export function refreshFormulas(root: ParentNode = document) {
  for (const el of root.querySelectorAll<HTMLElement>('.note-math-inline')) fitInlineFormula(el);
}

/** Finds the nearest valid inline position under (x, y) for moving an inline formula. */
function inlineFormulaDropTarget(view: EditorView, x: number, y: number): BlockDropTarget | null {
  const { doc, schema } = view.state, mathInline = schema.nodes.mathInline;
  if (!mathInline) return null;
  const page = view.dom.getBoundingClientRect(), side = parseFloat(getComputedStyle(view.dom).paddingLeft) * noteOptions.zoom + 1;
  const probeX = Math.min(page.right - side, Math.max(page.left + side, x));
  const hit = view.posAtCoords({ left: probeX, top: y });
  if (!hit) return null;
  const resolved = doc.resolve(hit.pos);
  const $at = resolved.parent.inlineContent ? resolved : TextSelection.near(resolved).$from;
  if (!$at.parent.inlineContent || !$at.parent.canReplaceWith($at.index(), $at.index(), mathInline)) return null;
  const rect = view.coordsAtPos($at.pos);
  return { pos: $at.pos, left: rect.left - 1, width: 3, top: rect.top, height: Math.max(16, rect.bottom - rect.top) };
}

class MathView implements NodeView {
  dom: HTMLElement;
  private readonly rendered: HTMLElement;
  private readonly handle: HTMLButtonElement | null = null;
  private editor: HTMLInputElement | HTMLTextAreaElement | null = null;
  private opened = '';
  private cancelDrag: (() => void) | null = null;
  private static readonly views = new WeakMap<HTMLElement, MathView>();

  static at(view: EditorView, pos: number): MathView | undefined {
    const dom = view.nodeDOM(pos);
    return dom instanceof HTMLElement ? MathView.views.get(dom) : undefined;
  }

  static posOf(dom: HTMLElement): number | undefined {
    return MathView.views.get(dom)?.getPos();
  }

  constructor(private node: PMNode, private readonly view: EditorView, private readonly getPos: () => number | undefined, private readonly block: boolean) {
    this.dom = document.createElement(block ? 'div' : 'span');
    this.dom.className = block ? 'note-math note-math-block' : 'note-math note-math-inline';
    this.dom.contentEditable = 'false';
    this.rendered = document.createElement(block ? 'div' : 'span');
    this.rendered.className = 'note-math-rendered';
    const handle = document.createElement('button');
    handle.type = 'button';
    handle.tabIndex = -1;
    handle.className = 'math-drag-handle';
    handle.contentEditable = 'false';
    handle.title = noteOptions.menuStrings?.dragFormula ?? 'Drag to move';
    handle.setAttribute('aria-label', handle.title);
    handle.innerHTML = GripIcon;
    handle.addEventListener('pointerdown', event => this.startDrag(event));
    this.handle = handle;
    this.dom.append(handle, this.rendered);
    this.dom.addEventListener('dblclick', event => { if (event.target instanceof Element && event.target.closest('.math-drag-handle')) return; event.preventDefault(); this.edit(); });
    if (!block) this.dom.addEventListener('mouseenter', () => fitInlineFormula(this.dom));
    MathView.views.set(this.dom, this);
    this.applyFontSize();
    this.draw();
    if (pendingEdit !== null && pendingEdit === this.getPos()) { pendingEdit = null; queueMicrotask(() => this.edit()); }
  }

  private startDrag(event: PointerEvent) {
    if (!this.view.editable || event.button !== 0 || this.editor) return;
    const pos = this.getPos();
    if (pos === undefined) return;
    event.preventDefault();
    event.stopPropagation();
    this.cancelDrag?.();
    this.view.dispatch(this.view.state.tr.setSelection(NodeSelection.create(this.view.state.doc, pos)));
    this.view.focus();
    const initialDoc = this.view.state.doc, startX = event.clientX, startY = event.clientY;
    const viewport = this.view.dom.parentElement!;
    let x = startX, y = startY, active = false, frame = 0, lastTime = 0;
    let target: BlockDropTarget | null = null;
    let marker: DropLine | null = null;
    let ghost: HTMLElement | null = null;
    try { this.handle?.setPointerCapture(event.pointerId); } catch { /* Synthetic probe events have no capture. */ }

    const showGhost = () => {
      if (!ghost) {
        ghost = document.createElement('span');
        ghost.className = 'drag-card math-drag-ghost';
        const src = this.rendered.querySelector<HTMLElement>('.katex') ?? this.rendered;
        const inner = document.createElement('span');
        inner.className = 'math-drag-ghost-inner';
        const copy = src.cloneNode(true) as HTMLElement;
        copy.style.margin = '0';
        inner.append(copy);
        ghost.append(inner);
        // Pause the enter animation (starts at scale 0.95) while measuring true ink bounds.
        ghost.style.animation = 'none';
        document.body.append(ghost);
        const base = copy.getBoundingClientRect();
        let minL = base.left, minT = base.top, maxR = base.right, maxB = base.bottom;
        for (const el of copy.querySelectorAll<HTMLElement>('.katex-html, .fbox, .mord, .mop, .mfrac, .sqrt, .mtable')) {
          const r = el.getBoundingClientRect();
          if (r.width <= 0 && r.height <= 0) continue;
          if (r.left < minL) minL = r.left;
          if (r.top < minT) minT = r.top;
          if (r.right > maxR) maxR = r.right;
          if (r.bottom > maxB) maxB = r.bottom;
        }
        const padL = Math.max(0, Math.ceil(base.left - minL)) + 2;
        const padT = Math.max(0, Math.ceil(base.top - minT)) + 2;
        const rw = Math.max(1, maxR - minL) + 4;
        const rh = Math.max(1, maxB - minT) + 4;
        const maxW = 264, maxH = 84, minScale = 0.58;
        const scale = Math.max(minScale, Math.min(1, maxW / rw, maxH / rh));
        const scaledW = rw * scale, scaledH = rh * scale;
        inner.style.width = `${Math.min(maxW, Math.ceil(scaledW))}px`;
        inner.style.height = `${Math.min(maxH, Math.ceil(scaledH))}px`;
        copy.style.transformOrigin = 'top left';
        copy.style.transform = `scale(${scale}) translate(${padL}px, ${padT}px)`;
        // Very tall or very wide formulas stay legible at the floor scale and softly fade well before the card edge.
        inner.classList.toggle('fade-bottom', scaledH > maxH + 1);
        inner.classList.toggle('fade-right', scaledW > maxW + 1);
        ghost.style.animation = '';
        void ghost.offsetWidth;
      }
      placeDragCard(ghost, x, y);
    };

    const updateTarget = () => {
      const r = viewport.getBoundingClientRect();
      const clampedY = Math.min(r.bottom - 2, Math.max(r.top + 2, y));
      target = this.block ? blockDropTarget(this.view, 'mathBlock', x, clampedY) : inlineFormulaDropTarget(this.view, x, clampedY);
      if (target && marker) {
        if (this.block) marker.show(target.pos, target.left + target.width / 2, target.top + 2, target.width, true);
        else marker.show(target.pos, target.left + 1.5, target.top + target.height / 2, target.height, false);
      } else {
        marker?.hide();
      }
    };

    const tick = (time: number) => {
      if (this.view.isDestroyed || this.view.state.doc !== initialDoc) { finish(false); return; }
      const dt = Math.min(32, lastTime ? time - lastTime : 16);
      lastTime = time;
      const r = viewport.getBoundingClientRect();
      if (active) {
        const edge = Math.min(Math.max(0, y - r.top), Math.max(0, r.bottom - y));
        if (edge < 64) {
          const speed = 4 + 44 * Math.min(1, (64 - edge) / 64);
          viewport.scrollTop += (y < (r.top + r.bottom) / 2 ? -1 : 1) * speed * dt / 16;
        }
        updateTarget();
      }
      frame = requestAnimationFrame(tick);
    };

    const onMove = (e: PointerEvent) => {
      x = e.clientX; y = e.clientY;
      if (!active && Math.hypot(x - startX, y - startY) >= 4) {
        active = true;
        this.dom.classList.add('dragging');
        document.body.classList.add('formula-dragging');
        marker = new DropLine(this.block ? 'math-drop-marker' : 'math-drop-marker inline-drop');
        showGhost();
        updateTarget();
        frame = requestAnimationFrame(tick);
      } else if (active) {
        showGhost();
        updateTarget();
      }
    };
    const onUp = () => finish(true);
    const onCancel = () => finish(false);
    const onKey = (e: KeyboardEvent) => { if (e.key === 'Escape') { e.preventDefault(); finish(false); } };

    const finish = (commit: boolean) => {
      cancelAnimationFrame(frame);
      this.cancelDrag = null;
      this.dom.classList.remove('dragging');
      document.body.classList.remove('formula-dragging');
      marker?.hide(true);
      ghost?.remove();
      document.removeEventListener('pointermove', onMove, true);
      document.removeEventListener('pointerup', onUp, true);
      document.removeEventListener('pointercancel', onCancel, true);
      window.removeEventListener('blur', onCancel);
      document.removeEventListener('keydown', onKey, true);
      if (!commit || !active || !target || this.view.isDestroyed || this.view.state.doc !== initialDoc) return;
      const from = this.getPos();
      if (from === undefined) return;
      const current = this.view.state.doc.nodeAt(from);
      const expected = this.block ? 'mathBlock' : 'mathInline';
      if (!current || current.type.name !== expected) return;
      const to = target.pos;
      if (to === from || to === from + current.nodeSize) return;
      const tr = this.view.state.tr;
      if (to > from) {
        tr.insert(to, current);
        tr.delete(from, from + current.nodeSize);
        tr.setSelection(NodeSelection.create(tr.doc, to - current.nodeSize));
      } else {
        tr.delete(from, from + current.nodeSize);
        tr.insert(to, current);
        tr.setSelection(NodeSelection.create(tr.doc, to));
      }
      this.view.dispatch(tr.setMeta(FormattingStep, true).scrollIntoView());
      this.view.focus();
    };

    this.cancelDrag = () => finish(false);
    document.addEventListener('pointermove', onMove, true);
    document.addEventListener('pointerup', onUp, true);
    document.addEventListener('pointercancel', onCancel, true);
    window.addEventListener('blur', onCancel);
    document.addEventListener('keydown', onKey, true);
  }

  private applyFontSize() {
    this.dom.style.fontSize = this.block && this.node.attrs.fontSize ? String(this.node.attrs.fontSize) : '';
  }

  private draw() {
    const latex = String(this.node.attrs.latex ?? '');
    this.dom.dataset.latex = latex;
    if (!latex.trim()) {
      this.rendered.textContent = noteOptions.menuStrings?.formulaEmpty ?? 'Formula';
      this.rendered.classList.add('empty');
      return;
    }
    this.rendered.classList.remove('empty');
    // The source shows until KaTeX has loaded, then the drawn formula replaces it.
    this.rendered.textContent = latex;
    void loadKatex().then(katex => {
      if (!katex || String(this.node.attrs.latex ?? '') !== latex) return;
      try {
        katex.render(latex, this.rendered, { displayMode: this.block, throwOnError: false, output: 'html', strict: 'ignore', trust: false });
        if (!this.block) { measureFormula(this.rendered); fitInlineFormula(this.dom); }
        this.rendered.classList.remove('error');
      } catch {
        this.rendered.textContent = latex;
        this.rendered.classList.add('error');
      }
    });
  }

  /** Opens the formula's source for editing, in place. */
  edit() {
    if (this.editor || !this.view.editable) return;
    const input = this.block ? document.createElement('textarea') : document.createElement('input');
    input.className = 'note-math-source';
    input.value = this.opened = String(this.node.attrs.latex ?? '');
    input.spellcheck = false;
    input.placeholder = noteOptions.menuStrings?.formulaPlaceholder ?? 'LaTeX, e.g. x^2 + y^2 = z^2';
    input.addEventListener('input', () => { if (this.block) { this.node = this.node.type.create({ ...this.node.attrs, latex: input.value }); this.draw(); } });
    input.addEventListener('keydown', (event: Event) => {
      if (!(event instanceof KeyboardEvent)) return;
      if (event.key === 'Escape') { event.preventDefault(); this.close(false); }
      else if (event.key === 'Enter' && (!this.block || event.ctrlKey)) { event.preventDefault(); this.close(true); }
    });
    // A formula copied from a page (KaTeX, MathJax, Wikipedia) or with its $ signs pastes as its LaTeX.
    input.addEventListener('paste', (event: Event) => {
      if (!(event instanceof ClipboardEvent)) return;
      const latex = latexFromClipboard(event.clipboardData);
      if (latex === null) return;
      event.preventDefault();
      input.setRangeText(latex, input.selectionStart ?? input.value.length, input.selectionEnd ?? input.value.length, 'end');
      input.dispatchEvent(new Event('input'));
    });
    // When only the window or a menu takes the keyboard, the field stays, its words kept in the note.
    input.addEventListener('blur', () => document.activeElement === input ? this.store() : this.close(true));
    this.editor = input;
    this.dom.classList.add('editing');
    this.dom.classList.remove('math-wide');
    if (this.block) this.dom.prepend(input); else { this.rendered.hidden = true; this.dom.append(input); }
    input.focus();
    // The caret goes to the end, as when clicking into text; nothing is selected.
    input.setSelectionRange(input.value.length, input.value.length);
  }

  private store() {
    const pos = this.getPos(), latex = this.editor?.value.trim();
    if (pos !== undefined && latex && latex !== this.view.state.doc.nodeAt(pos)?.attrs.latex)
      this.view.dispatch(this.view.state.tr.setNodeAttribute(pos, 'latex', latex).setMeta(FormattingStep, true));
  }

  private close(keep: boolean) {
    const input = this.editor;
    if (!input) return;
    this.editor = null;
    input.remove();
    this.rendered.hidden = false;
    this.dom.classList.remove('editing');
    if (!this.block) fitInlineFormula(this.dom);
    const pos = this.getPos();
    if (pos === undefined) return;
    const original = this.view.state.doc.nodeAt(pos);
    if (!original || original.type.name !== this.node.type.name) return;
    const latex = keep ? input.value.trim() : this.opened;
    let tr = this.view.state.tr;
    if (!latex) {
      tr = tr.delete(pos, pos + original.nodeSize);
      tr.setSelection(TextSelection.near(tr.doc.resolve(Math.min(pos, tr.doc.content.size))));
    } else if (latex !== original.attrs.latex) {
      tr = tr.setNodeMarkup(pos, undefined, { ...original.attrs, latex });
      tr.setSelection(TextSelection.near(tr.doc.resolve(pos + tr.doc.nodeAt(pos)!.nodeSize)));
    } else {
      this.node = original;
      this.draw();
      tr.setSelection(TextSelection.near(tr.doc.resolve(pos + original.nodeSize)));
    }
    this.view.dispatch(tr.setMeta(FormattingStep, true));
    this.view.focus();
  }

  update(node: PMNode): boolean {
    if (node.type !== this.node.type) return false;
    const sizeChanged = node.attrs.fontSize !== this.node.attrs.fontSize;
    if (this.editor) {
      this.node = node;
      if (sizeChanged) this.applyFontSize();
      return true;
    }
    const changed = node.attrs.latex !== this.node.attrs.latex;
    this.node = node;
    if (sizeChanged) this.applyFontSize();
    if (changed) this.draw();
    return true;
  }

  selectNode() { this.dom.classList.add('selected'); if (!this.block) fitInlineFormula(this.dom); }
  deselectNode() { this.dom.classList.remove('selected'); }
  stopEvent(event: Event): boolean {
    if (this.editor && event.target === this.editor) return true;
    return !!(this.handle && event.target instanceof Element && this.handle.contains(event.target));
  }
  ignoreMutation(): boolean { return true; }
  destroy() { this.cancelDrag?.(); MathView.views.delete(this.dom); }
}
