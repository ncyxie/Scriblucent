import { Node, type Editor } from '@tiptap/core';
import { Fragment, type Node as PMNode } from '@tiptap/pm/model';
import { NodeSelection, Plugin, TextSelection, type EditorState, type Transaction } from '@tiptap/pm/state';
import type { EditorView, NodeView } from '@tiptap/pm/view';
import { noteOptions } from './options';
import { FormattingStep } from './paragraphs';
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
});

export const MathBlock = Node.create({
  name: 'mathBlock',
  group: 'block',
  atom: true,
  selectable: true,
  addAttributes: () => latexAttribute,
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

/** Enter on a selected formula opens it for editing. */
function editSelected(editor: Editor): boolean {
  const selection = editor.state.selection;
  if (!(selection instanceof NodeSelection) || !['mathInline', 'mathBlock'].includes(selection.node.type.name)) return false;
  const view = MathView.at(editor.view, selection.from);
  if (!view) return false;
  view.edit();
  return true;
}

/** Selects the formula under a right-click, so the context menu acts on it. */
export function targetFormulaContext(editor: Editor, target: EventTarget | null) {
  const dom = target instanceof Element && !target.closest('.note-math-source') ? target.closest<HTMLElement>('.note-math') : null;
  const pos = dom ? editor.view.posAtDOM(dom, 0) : -1;
  if (dom && editor.view.nodeDOM(pos) === dom) editor.view.dispatch(editor.state.tr.setSelection(NodeSelection.create(editor.state.doc, pos)));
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
    const line = schema.nodes.paragraph.create(null, schema.nodes.mathInline.create({ latex }));
    if (!$from.parent.canReplaceWith($from.index(), $from.index() + 1, line.type)) return false;
    tr.replaceWith(selection.from, selection.to, line);
    tr.setSelection(TextSelection.create(tr.doc, selection.from + 2));
    return true;
  }
  if (node.type.name !== 'mathInline' || $from.depth < 1) return false;
  const line = $from.parent, at = $from.parentOffset, block = schema.nodes.mathBlock.create({ latex });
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
  const node = type.create({ latex: '' });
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

class MathView implements NodeView {
  dom: HTMLElement;
  private readonly rendered: HTMLElement;
  private editor: HTMLInputElement | HTMLTextAreaElement | null = null;
  private opened = '';
  private static readonly views = new WeakMap<HTMLElement, MathView>();

  static at(view: EditorView, pos: number): MathView | undefined {
    const dom = view.nodeDOM(pos);
    return dom instanceof HTMLElement ? MathView.views.get(dom) : undefined;
  }

  constructor(private node: PMNode, private readonly view: EditorView, private readonly getPos: () => number | undefined, private readonly block: boolean) {
    this.dom = document.createElement(block ? 'div' : 'span');
    this.dom.className = block ? 'note-math note-math-block' : 'note-math note-math-inline';
    this.dom.contentEditable = 'false';
    this.rendered = document.createElement(block ? 'div' : 'span');
    this.rendered.className = 'note-math-rendered';
    this.dom.append(this.rendered);
    this.dom.addEventListener('dblclick', event => { event.preventDefault(); this.edit(); });
    MathView.views.set(this.dom, this);
    this.draw();
    if (pendingEdit !== null && pendingEdit === this.getPos()) { pendingEdit = null; queueMicrotask(() => this.edit()); }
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
        if (!this.block) measureFormula(this.rendered);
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
    input.addEventListener('input', () => { if (this.block) { this.node = this.node.type.create({ latex: input.value }); this.draw(); } });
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
    if (this.editor) return true;
    const changed = node.attrs.latex !== this.node.attrs.latex;
    this.node = node;
    if (changed) this.draw();
    return true;
  }

  selectNode() { this.dom.classList.add('selected'); }
  deselectNode() { this.dom.classList.remove('selected'); }
  stopEvent(event: Event): boolean { return !!this.editor && event.target === this.editor; }
  ignoreMutation(): boolean { return true; }
  destroy() { MathView.views.delete(this.dom); }
}
