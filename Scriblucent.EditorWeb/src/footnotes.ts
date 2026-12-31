import { Extension, Node, type Editor } from '@tiptap/core';
import { Fragment, Slice, type Node as PMNode } from '@tiptap/pm/model';
import { NodeSelection, Plugin, PluginKey, TextSelection, type EditorState, type Transaction } from '@tiptap/pm/state';
import type { EditorView } from '@tiptap/pm/view';
import { goTo } from './anchors';
import { placeMenu } from './menuPlacement';
import { noteOptions } from './options';
import { FormattingStep } from './paragraphs';

/**
 * Footnotes, as in Word: a small number in the text and its words at the note's end, tied by an id.
 * The words are ordinary text of the note, so they are searched, checked, printed and formatted as
 * the rest. The list is always the numbers of the text in their order: a number that goes takes its
 * words along, and a number's place in the list is what it shows.
 */
export const FootnoteRef = Node.create({
  name: 'footnoteRef',
  group: 'inline',
  inline: true,
  atom: true,
  addAttributes: () => ({ id: { default: null, parseHTML: e => e.getAttribute('data-footnote-ref'), renderHTML: a => ({ 'data-footnote-ref': a.id }) } }),
  parseHTML: () => [{ tag: 'sup[data-footnote-ref]', priority: 60 }],
  renderHTML: ({ HTMLAttributes }) => ['sup', HTMLAttributes],
  addNodeView: () => ({ node, view }) => {
    const dom = document.createElement('sup');
    dom.className = 'footnote-ref';
    dom.dataset.footnoteRef = node.attrs.id;
    dom.textContent = numberOf(view.state, node.attrs.id);
    return { dom, ignoreMutation: () => true };
  },
});

export const Footnotes = Node.create({
  name: 'footnotes',
  content: 'footnote+',
  isolating: true,
  selectable: false,
  parseHTML: () => [{ tag: 'section[data-footnotes]' }],
  renderHTML: () => ['section', { 'data-footnotes': '', class: 'note-footnotes' }, 0],
});

export const Footnote = Node.create({
  name: 'footnote',
  content: 'block+',
  isolating: true,
  defining: true,
  selectable: false,
  addAttributes: () => ({ id: { default: null, parseHTML: e => e.getAttribute('data-footnote'), renderHTML: a => ({ 'data-footnote': a.id }) } }),
  parseHTML: () => [{ tag: 'div[data-footnote]' }],
  renderHTML: ({ HTMLAttributes }) => ['div', HTMLAttributes, 0],
  addNodeView: () => ({ node }) => {
    const dom = document.createElement('div'), number = document.createElement('button'), contentDOM = document.createElement('div');
    dom.className = 'note-footnote';
    dom.dataset.footnote = node.attrs.id;
    number.type = 'button'; number.className = 'footnote-number'; number.contentEditable = 'false'; number.tabIndex = -1;
    number.title = noteOptions.menuStrings?.footnoteBack ?? 'Back to the text';
    dom.append(number, contentDOM);
    return { dom, contentDOM };
  },
});

const isList = (node: PMNode | null | undefined) => node?.type.name === 'footnotes';
const list = (doc: PMNode) => (isList(doc.lastChild) ? doc.lastChild : null);
const bodyEnd = (doc: PMNode) => doc.content.size - (list(doc)?.nodeSize ?? 0);

/** The ids of the numbers in the text, each once, in their order. */
function order(content: Fragment, to = content.size): string[] {
  const ids = new Set<string>();
  content.nodesBetween(0, to, node => { if (node.type.name === 'footnoteRef') ids.add(node.attrs.id); });
  return [...ids];
}

interface Numbers { list: PMNode | null; of: Map<string, number> }
const NumbersKey = new PluginKey<Numbers>('footnoteNumbers');
const numbered = (ids: string[]) => new Map(ids.map((id, index) => [id, index + 1]));
const inList = (footnotes: PMNode) => numbered(footnotes.children.map(note => note.attrs.id));
const numberOf = (state: EditorState, id: string) => String(NumbersKey.getState(state)?.of.get(id) ?? '');

/** The words of pasted footnotes on their way in, by their new ids: they go in with their numbers, as one step. */
let arriving = new Map<string, PMNode>();

/** Makes the list what the numbers in the text say. */
export function settleFootnotes(tr: Transaction) {
  const { schema } = tr.doc.type, { footnotes, footnote, paragraph } = schema.nodes;
  // A footnote has none of its own: a number pasted into one goes.
  const inside: number[] = [], start = bodyEnd(tr.doc);
  if (list(tr.doc)) tr.doc.nodesBetween(start, tr.doc.content.size, (node, pos) => { if (node.type.name === 'footnoteRef') inside.push(pos); });
  for (const pos of inside.reverse()) tr.delete(pos, pos + 1);

  const present = list(tr.doc), known = new Map<string, PMNode>();
  present?.forEach(note => { if (!known.has(note.attrs.id)) known.set(note.attrs.id, note); });
  const wanted = order(tr.doc.content, start).map(id => known.get(id) ?? footnote.create({ id }, arriving.get(id)?.content ?? paragraph.create()));
  if (!wanted.length) { if (present) tr.delete(start, tr.doc.content.size); return; }
  if (!present) { tr.insert(start, footnotes.create(null, wanted)); return; }
  // One by one from the start, so the words that stay are not touched and a caret in them keeps its place.
  let pos = start + 1;
  for (const [index, note] of wanted.entries()) {
    const rest = list(tr.doc)!.children.slice(index), ahead = rest.indexOf(note);
    // Those in its way are gone from the text, or come later: then they are put back in their turn.
    if (ahead < 0) tr.insert(pos, note);
    else if (ahead > 0) tr.delete(pos, pos + rest.slice(0, ahead).reduce((size, other) => size + other.nodeSize, 0));
    pos += note.nodeSize;
  }
  const end = tr.doc.content.size - 1;
  if (pos < end) tr.delete(pos, end);
}

const Pieces = new Set(['footnoteRef', 'footnote', 'footnotes']);
/** Whether a stretch of the note holds a number, or where a footnote begins; typing inside one does not count. */
function holds(doc: PMNode, from: number, to: number): boolean {
  let found = false;
  if (from < to) doc.nodesBetween(from, to, (node, pos) => { found ||= pos >= from && Pieces.has(node.type.name); return !found; });
  return found;
}

const changesFootnotes = (tr: Transaction) => tr.docChanged && !tr.getMeta('noteLoad') && tr.steps.some((step, index) => {
  let found = false;
  step.getMap().forEach((oldFrom, oldTo, newFrom, newTo) => {
    found ||= holds(tr.docs[index], oldFrom, oldTo) || holds(tr.docs[index + 1] ?? tr.doc, newFrom, newTo);
  });
  return found;
});

/** The depth of the footnote the caret is in, or 0. */
const footnoteDepth = (state: EditorState) => (state.selection.$from.depth > 1 && state.selection.$from.node(2).type.name === 'footnote' ? 2 : 0);

function numberPosition(doc: PMNode, id: string): number {
  let found = -1;
  doc.nodesBetween(0, bodyEnd(doc), (node, pos) => { if (found < 0 && node.type.name === 'footnoteRef' && node.attrs.id === id) found = pos; return found < 0; });
  return found;
}

function wordsPosition(doc: PMNode, id: string): number {
  let found = -1;
  list(doc)?.forEach((note, offset) => { if (note.attrs.id === id) found = bodyEnd(doc) + 1 + offset; });
  return found;
}

/** A number after the caret's word, and the caret in its words. After "/footnote" the space typed before the / goes too. */
export function insertFootnote(tr: Transaction, typed = false): boolean {
  const { $to } = tr.selection, { footnoteRef } = tr.doc.type.schema.nodes;
  if ($to.pos > bodyEnd(tr.doc) || !$to.parent.inlineContent || !$to.parent.canReplaceWith($to.index(), $to.index(), footnoteRef)) return false;
  let at = $to.pos;
  const before = $to.parent.textBetween(0, $to.parentOffset, undefined, '￼'), after = $to.parent.textBetween($to.parentOffset, $to.parent.content.size, undefined, '￼');
  if (typed && /\S $/.test(before) && !/^[\p{L}\p{N}]/u.test(after)) tr.delete(--at, at + 1);
  const id = crypto.randomUUID();
  tr.insert(at, footnoteRef.create({ id }));
  settleFootnotes(tr);
  tr.setSelection(TextSelection.near(tr.doc.resolve(wordsPosition(tr.doc, id) + 1)));
  return true;
}

/** From a footnote's words back to its number in the text. */
export function leaveFootnote(editor: Editor): boolean {
  const { state } = editor, depth = footnoteDepth(state);
  if (!depth || !editor.isEditable) return false;
  const at = numberPosition(state.doc, state.selection.$from.node(depth).attrs.id);
  if (at < 0) return false;
  goTo(editor, at + 1);
  return true;
}

/** Targets a footnote reference under a right-click, or reports when the pointer is inside a footnote body. */
export function targetFootnoteContext(editor: Editor, target: EventTarget | null): { id: string; location: 'ref' | 'body'; onNumber?: boolean } | null {
  if (!(target instanceof Element) || !editor.view.dom.contains(target)) return null;
  const ref = target.closest<HTMLElement>('.footnote-ref');
  if (ref?.dataset.footnoteRef) {
    const id = ref.dataset.footnoteRef, pos = numberPosition(editor.state.doc, id);
    if (pos >= 0) {
      editor.view.dispatch(editor.state.tr.setSelection(NodeSelection.create(editor.state.doc, pos)));
      return { id, location: 'ref' };
    }
  }
  const body = target.closest<HTMLElement>('.note-footnote[data-footnote]');
  if (body?.dataset.footnote) return { id: body.dataset.footnote, location: 'body', onNumber: !!target.closest('.footnote-number') };
  return null;
}

/** The active footnote context at the selection (selected ref or caret inside a footnote body). */
export function footnoteContext(state: EditorState): { id: string; location: 'ref' | 'body'; onNumber?: boolean } | null {
  const { selection } = state;
  if (selection instanceof NodeSelection && selection.node.type.name === 'footnoteRef' && selection.node.attrs.id)
    return { id: String(selection.node.attrs.id), location: 'ref' };
  const depth = footnoteDepth(state);
  if (depth > 0 && selection.$from.node(depth).attrs.id)
    return { id: String(selection.$from.node(depth).attrs.id), location: 'body' };
  return null;
}

/** Jumps to, returns from, or deletes a footnote as one undoable step. */
export function runFootnoteAction(editor: Editor, action: string, id: string): boolean {
  const { state } = editor;
  if (!id) return false;
  if (action === 'edit') {
    const at = wordsPosition(state.doc, id);
    if (at < 0) return false;
    goTo(editor, TextSelection.near(state.doc.resolve(at + state.doc.nodeAt(at)!.nodeSize - 1), -1).from);
    return true;
  }
  if (action === 'back') {
    const at = numberPosition(state.doc, id);
    if (at < 0) return false;
    goTo(editor, at + 1);
    return true;
  }
  if (action === 'delete') {
    if (!editor.isEditable) return false;
    const at = numberPosition(state.doc, id);
    if (at < 0) return false;
    const tr = state.tr.delete(at, at + 1);
    tr.setSelection(TextSelection.near(tr.doc.resolve(Math.min(at, tr.doc.content.size))));
    editor.view.dispatch(tr.setMeta(FormattingStep, true).scrollIntoView());
    editor.view.focus();
    return true;
  }
  return false;
}

/** The edges of a footnote are not crossed by deleting; an empty one goes, with its number. */
function deleteAtEdge(editor: Editor, forward: boolean): boolean {
  const { state } = editor, { $from, empty } = state.selection;
  if (!empty) return false;
  const depth = footnoteDepth(state);
  if (!depth) return forward && !!list(state.doc) && $from.depth > 0 && $from.end() + $from.depth === bodyEnd(state.doc) && $from.parentOffset === $from.parent.content.size;
  const edge = forward ? $from.end() + ($from.depth - depth) === $from.end(depth) && $from.parentOffset === $from.parent.content.size
    : $from.start() - ($from.depth - depth) === $from.start(depth) && $from.parentOffset === 0;
  if (!edge) return false;
  const note = $from.node(depth);
  if (note.childCount > 1 || note.firstChild!.type.name !== 'paragraph') return forward || note.firstChild!.type.name === 'paragraph';
  if (note.textContent || note.firstChild!.content.size) return true;
  const at = numberPosition(state.doc, note.attrs.id);
  if (at < 0) return true;
  const tr = state.tr.delete(at, at + 1);
  editor.view.dispatch(tr.setSelection(TextSelection.near(tr.doc.resolve(at))).setMeta(FormattingStep, true).scrollIntoView());
  return true;
}

/** Enter on an empty last line is done with the footnote: back to the text. */
function enterOnEmptyLine(editor: Editor): boolean {
  const { state } = editor, { $from, empty } = state.selection, depth = footnoteDepth(state);
  if (!empty || !depth || $from.depth !== depth + 1 || $from.parent.type.name !== 'paragraph' || $from.parent.content.size) return false;
  const note = $from.node(depth);
  if ($from.index(depth) !== note.childCount - 1) return false;
  if (note.childCount > 1) {
    const tr = state.tr.delete($from.before(), $from.after());
    editor.view.dispatch(tr.setSelection(TextSelection.near(tr.doc.resolve($from.before()), -1)));
  }
  return leaveFootnote(editor);
}

/** A copied piece without the list of footnotes, which belongs to the note: words chosen in it are plain text. */
export function withoutFootnoteList(slice: Slice): Slice {
  const { content, openStart, openEnd } = slice, last = content.lastChild;
  if (!isList(last)) return slice;
  if (content.childCount > 1) return new Slice(content.cut(0, content.size - last!.nodeSize), openStart, 0);
  const blocks = last!.children.flatMap(note => note.children);
  return new Slice(Fragment.fromArray(blocks), Math.max(0, openStart - 2), Math.max(0, openEnd - 2));
}

/** The words of the footnotes whose numbers a piece holds, in order. */
export function footnotesOf(content: Fragment, doc: PMNode): PMNode[] {
  const notes = new Map(list(doc)?.children.map(note => [note.attrs.id, note]));
  return order(content).flatMap(id => notes.get(id) ?? []);
}

/** Pasted numbers are footnotes of their own, with a copy of the words that came along or that the note has. */
export function freshFootnotes(slice: Slice, doc: PMNode, came: readonly PMNode[] = []): Slice {
  const words = new Map([...list(doc)?.children ?? [], ...isList(slice.content.lastChild) ? slice.content.lastChild!.children : [], ...came].map(note => [note.attrs.id, note]));
  const plain = withoutFootnoteList(slice), ids = new Map(order(plain.content).map(id => [id, crypto.randomUUID() as string]));
  arriving = new Map([...ids].flatMap(([id, fresh]) => { const note = words.get(id); return note ? [[fresh, note]] : []; }));
  if (!ids.size) return plain;
  const renewed = (node: PMNode): PMNode => node.type.name === 'footnoteRef' ? node.type.create({ id: ids.get(node.attrs.id) }, null, node.marks)
    : node.isLeaf ? node : node.copy(Fragment.fromArray(node.children.map(renewed)));
  return new Slice(Fragment.fromArray(plain.content.content.map(renewed)), plain.openStart, plain.openEnd);
}

const ShowMs = 140, HideMs = 240;

/** A footnote's words in a small card by its number, while it is pointed at or once it is clicked. */
class FootnoteCard {
  private readonly card = document.createElement('div');
  private timer = 0;
  private shown: HTMLElement | null = null;
  private readonly ends = new AbortController();

  constructor(private readonly editor: Editor, private readonly view: EditorView) {
    this.card.className = 'slash-menu footnote-card';
    this.card.hidden = true;
    view.dom.parentElement?.appendChild(this.card);
    const { signal } = this.ends, number = (event: Event) => (event.target as Element | null)?.closest?.<HTMLElement>('.footnote-ref') ?? null;
    view.dom.addEventListener('pointerover', event => { const at = number(event); if (at) this.later(() => this.show(at), at === this.shown ? 0 : ShowMs); }, { signal });
    view.dom.addEventListener('pointerout', event => { if (number(event)) this.later(this.hide, HideMs); }, { signal });
    view.dom.addEventListener('click', event => {
      const at = number(event), back = (event.target as Element).closest<HTMLElement>('.footnote-number');
      if (at) this.show(at);
      if (back) { event.preventDefault(); this.back(back.parentElement!.dataset.footnote!); }
    }, { signal });
    this.card.addEventListener('pointerenter', () => clearTimeout(this.timer), { signal });
    this.card.addEventListener('pointerleave', () => this.later(this.hide, HideMs), { signal });
    this.card.addEventListener('mousedown', event => event.preventDefault(), { signal });
    this.card.addEventListener('click', event => { if (!(event.target as Element).closest('a')) this.open(); }, { signal });
    document.getElementById('editor')?.addEventListener('scroll', this.hide, { signal, passive: true });
    for (const type of ['keydown', 'pointerdown']) window.addEventListener(type, event => { if (!this.card.contains(event.target as globalThis.Node)) this.hide(); }, { signal, capture: true });
    window.addEventListener('blur', this.hide, { signal });
    this.number(view);
  }

  private number(view: EditorView) {
    for (const number of view.dom.querySelectorAll<HTMLElement>('.footnote-ref')) {
      const text = numberOf(view.state, number.dataset.footnoteRef!);
      if (number.textContent !== text) number.textContent = text;
    }
  }

  private later(action: () => void, ms: number) { clearTimeout(this.timer); this.timer = window.setTimeout(action, ms); }

  private show(at: HTMLElement) {
    clearTimeout(this.timer);
    const words = this.view.dom.querySelector<HTMLElement>(`.note-footnote[data-footnote="${CSS.escape(at.dataset.footnoteRef ?? '')}"] > div`);
    if (!words || !at.isConnected) return;
    if (this.shown === at) return;
    this.hide();
    const copy = words.cloneNode(true) as HTMLElement;
    copy.className = 'footnote-words';
    copy.querySelectorAll('.ProseMirror-trailingBreak, .picture-actions, .picture-chrome').forEach(extra => extra.remove());
    if (!copy.textContent!.trim() && !copy.querySelector('img')) { copy.textContent = noteOptions.menuStrings?.footnoteEmpty ?? 'Nothing written yet'; copy.classList.add('empty'); }
    this.card.replaceChildren(copy);
    this.card.classList.toggle('can-open', this.editor.isEditable);
    this.card.title = this.editor.isEditable ? noteOptions.menuStrings?.footnoteEdit ?? 'Click to edit' : '';
    this.card.hidden = false;
    this.shown = at;
    at.classList.add('active');
    const box = at.getBoundingClientRect();
    placeMenu(this.card, this.card.parentElement!, { left: box.left - 18, top: box.top, bottom: box.bottom }, true);
  }

  private open() {
    const id = this.shown?.dataset.footnoteRef;
    if (!id || !this.editor.isEditable) return;
    this.hide();
    const { doc } = this.view.state, at = wordsPosition(doc, id);
    if (at >= 0) goTo(this.editor, TextSelection.near(doc.resolve(at + doc.nodeAt(at)!.nodeSize - 1), -1).from);
  }

  private back(id: string) {
    const at = numberPosition(this.view.state.doc, id);
    if (at >= 0) goTo(this.editor, at + 1);
  }

  readonly hide = () => {
    clearTimeout(this.timer);
    this.shown?.classList.remove('active');
    this.shown = null;
    this.card.hidden = true;
  };

  update(view: EditorView, before: EditorState) {
    if (view.state.doc !== before.doc) this.hide();
    if (NumbersKey.getState(view.state)?.of !== NumbersKey.getState(before)?.of) this.number(view);
  }

  destroy() { this.hide(); this.ends.abort(); this.card.remove(); }
}

export const NoteFootnotes = Extension.create({
  name: 'noteFootnotes',
  priority: 160,
  // Asked which block may come next, the schema would name the list: only a number makes one.
  onBeforeCreate() { this.editor.schema.nodes.footnotes.hasRequiredAttrs = () => true; },
  addKeyboardShortcuts() {
    return {
      Backspace: ({ editor }) => deleteAtEdge(editor, false),
      Delete: ({ editor }) => deleteAtEdge(editor, true),
      Enter: ({ editor }) => enterOnEmptyLine(editor),
    };
  },
  addProseMirrorPlugins() {
    const { editor } = this;
    return [new Plugin<Numbers>({
      key: NumbersKey,
      state: {
        // The start of a long note has no list yet: its numbers are counted.
        init: (_config, { doc }) => { const footnotes = doc && list(doc); return { list: footnotes ?? null, of: footnotes ? inList(footnotes) : numbered(doc ? order(doc.content) : []) }; },
        apply: (tr, old) => {
          const footnotes = tr.docChanged ? list(tr.doc) : old.list;
          if (footnotes === old.list) return old;
          const of = footnotes ? inList(footnotes) : new Map<string, number>();
          const same = of.size === old.of.size && [...of].every(([id, number]) => old.of.get(id) === number);
          return { list: footnotes, of: same ? old.of : of };
        },
      },
      appendTransaction(transactions, _old, state) {
        if (!transactions.some(changesFootnotes)) return null;
        const tr = state.tr;
        settleFootnotes(tr);
        arriving.clear();
        return tr.docChanged ? tr : null;
      },
      view: view => new FootnoteCard(editor, view),
    })];
  },
});
