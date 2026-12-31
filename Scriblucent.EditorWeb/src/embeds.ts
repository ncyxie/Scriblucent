import { Editor, Extension, Node, type AnyExtension, type JSONContent } from '@tiptap/core';
import { DOMSerializer, type Node as PMNode, type Schema } from '@tiptap/pm/model';
import { EditorState, NodeSelection, Plugin, TextSelection } from '@tiptap/pm/state';
import type { EditorView, NodeView } from '@tiptap/pm/view';
import { createElement, ExternalLink, FileText } from 'lucide';
import { noteAction } from './attachments';
import { blockMenu, deleteBlockNode, menuSeparator } from './blockMenu';
import { createBlockDragHandle, createDragCard, startBlockDrag } from './dropLine';
import { validatedDocument } from './documentValidation';
import { refreshImageWrap } from './imageWrap';
import { normalizeLists } from './lists';
import { hasMath, loadKatex } from './math';
import { noteOptions } from './options';
import { FormattingStep } from './paragraphs';
import type { PageMessage } from './protocol';

/**
 * A note shown inside another: a quiet box with the other note's name and its text as it is now, whole
 * or only the part under one of its headings. The text is not in this note: the app sends it
 * (EmbeddedNotes.cs), and again when it changes. It is drawn by a second, read-only editor behind a
 * shadow root, so nothing that looks through this note's page finds or touches what is not in it.
 * A note shown inside a shown note is its name alone: so two notes can show each other.
 */

/** Which part: a block by its id, or a heading by its words and its place among the headings. */
interface Part { block: string | null; heading: string | null; nth: number | null; of: number | null }
interface Heading extends Part { level: number }
/** What the app knows of a note that is shown. */
interface Shown { key: string; have: string; title?: string; content?: JSONContent[]; why?: 'missing' | 'part' | 'self' | 'unreadable' | 'empty'; rest?: boolean; headings?: Heading[] }

const PartNames = ['block', 'heading', 'nth', 'of'] as const;
const Whole: Part = { block: null, heading: null, nth: null, of: null };
const label = (key: string, fallback: string) => noteOptions.menuStrings?.[key] ?? fallback;
const keyOf = (node: PMNode) => JSON.stringify([node.attrs.note, ...PartNames.map(name => node.attrs[name])]);

const known = new Map<string, Shown>();
const views = new Set<EmbedView>();
const embedPositions = new WeakMap<HTMLElement, () => number | undefined>();
let send: (message: PageMessage) => void = () => {};
export const onEmbeds = (handler: typeof send) => { send = handler; };

/** Selects the embedded note under a right-click so the native context menu acts on it. */
export function targetEmbedContext(editor: Editor, target: EventTarget | null): boolean {
  const dom = target instanceof Element && !target.closest('.structural-menu') ? target.closest<HTMLElement>('.note-embed:not(.name-only)') : null;
  if (!dom || !editor.view.dom.contains(dom)) return false;
  const pos = embedPositions.get(dom)?.();
  if (pos === undefined || editor.state.doc.nodeAt(pos)?.type.name !== 'noteEmbed') return false;
  editor.view.dispatch(editor.state.tr.setSelection(NodeSelection.create(editor.state.doc, pos)));
  return true;
}

/** The selected embedded note, for the native right-click menu. */
export function embedState(state: EditorState) {
  const { selection } = state;
  if (!(selection instanceof NodeSelection) || selection.node.type.name !== 'noteEmbed') return null;
  const { node } = selection;
  const shown = known.get(keyOf(node));
  return {
    note: String(node.attrs.note ?? ''),
    title: String(shown?.title || node.attrs.title || ''),
    missing: shown?.why === 'missing',
    ...Object.fromEntries(PartNames.map(name => [name, node.attrs[name]])),
  };
}

let asking = false, asked = '';
/** Tells the app which notes are shown, when that changed. */
function ask() {
  if (asking) return;
  asking = true;
  queueMicrotask(() => {
    asking = false;
    const wanted = [...new Map([...views].map(view => [view.key, view.node])).entries()]
      .map(([key, { attrs }]) => ({ key, note: attrs.note, have: known.get(key)?.have, ...Object.fromEntries(PartNames.map(name => [name, attrs[name]])) }));
    const keys = wanted.map(one => one.key).join();
    if (keys === asked) return;
    asked = keys;
    send({ type: 'embeds', wanted });
  });
}

export function showEmbeds(notes: Shown[]) {
  for (const note of notes) known.set(note.key, note);
  const changed = new Set(notes.map(note => note.key));
  for (const view of views) if (changed.has(view.key)) view.render();
}

// One sheet for every box: the page's own styles, and KaTeX's once a formula has brought them.
let sheet: CSSStyleSheet | null = null;
const styles = () => [...document.styleSheets].map(own => [...own.cssRules].map(rule => rule.cssText).join('\n')).join('\n');
function pageStyles(): CSSStyleSheet {
  if (!sheet) { sheet = new CSSStyleSheet(); sheet.replaceSync(styles()); }
  return sheet;
}

/** The parts of the editor that act on what is typed or chosen; a note shown here has none of that. */
const Acting = new Set(['noteSmoothCaret', 'noteSlashMenu', 'noteSpelling', 'noteKeymap', 'noteListKeymap', 'noteStyles', 'undoRedo', 'dropCursor', 'gapCursor', 'bulkFormatting', 'formattingUndoSteps', 'partialNote', 'noteEmbed']);
const Still = Extension.create({ name: 'still', addProseMirrorPlugins: () => [new Plugin({ filterTransaction: tr => !tr.docChanged })] });
export const shownExtensions = (all: AnyExtension[]): AnyExtension[] => [...all.filter(extension => !Acting.has(extension.name)), NoteEmbed.configure({ inside: null }), Still];

/** The note's document, as this page draws it, pictures no wider than the box. */
function shownDocument(schema: Schema, content: JSONContent[], width: number): PMNode {
  const { tr } = EditorState.create({ schema, doc: validatedDocument(schema, { type: 'doc', content }) });
  normalizeLists(tr.doc, tr);
  if (width > 0) tr.doc.descendants((node, pos) => {
    if (node.type.name !== 'image' || node.attrs.width <= width) return;
    const factor = width / node.attrs.width;
    tr.setNodeMarkup(pos, undefined, { ...node.attrs, width, height: node.attrs.height * factor });
  });
  return tr.doc;
}

class EmbedView implements NodeView {
  readonly dom = document.createElement('div');
  key: string;
  shown: Editor | null = null;
  readonly page = document.createElement('div');
  private readonly head = document.createElement('div');
  private readonly title = document.createElement('span');
  private readonly open = document.createElement('button');
  private readonly frame = document.createElement('div');
  private readonly note = document.createElement('div');
  private readonly rest = document.createElement('button');
  private readonly parts = document.createElement('div');
  private readonly menu: ReturnType<typeof blockMenu> | null;
  private readonly size: ResizeObserver | null;
  private cancelDrag: (() => void) | null = null;
  private drawn = '';

  constructor(public node: PMNode, private readonly view: EditorView, private readonly getPos: () => number | undefined, private readonly inside: (() => AnyExtension[]) | null) {
    this.key = keyOf(node);
    const { dom, head, page, frame, note, rest, open } = this;
    dom.className = `note-embed${inside ? '' : ' name-only'}`;
    dom.contentEditable = 'false';
    if (inside) embedPositions.set(dom, getPos);
    head.className = 'embed-head';
    const dragHandle = inside ? createBlockDragHandle() : null;
    const icon = createElement(FileText);
    icon.setAttribute('aria-hidden', 'true');
    this.title.className = 'embed-title';
    open.type = 'button';
    open.className = 'embed-open';
    const arrow = createElement(ExternalLink);
    arrow.setAttribute('aria-hidden', 'true');
    open.append(arrow);
    if (dragHandle) head.append(dragHandle);
    head.append(icon, this.title);
    page.className = 'embed-page';
    note.className = 'embed-why';
    rest.type = 'button';
    rest.className = 'embed-rest';
    dom.append(head, page, note, rest);
    for (const button of [open, rest]) {
      button.addEventListener('mousedown', event => event.preventDefault());
      button.addEventListener('click', () => this.openNote());
    }
    this.parts.className = 'embed-parts';
    this.menu = inside ? blockMenu(dom, this.parts, view) : null;
    if (this.menu) head.append(this.menu.trigger);
    head.append(open);
    dom.addEventListener('click', event => {
      const at = event.composedPath()[0] as Element, link = at.closest?.('a[href]');
      if (link) { event.preventDefault(); event.stopPropagation(); send({ type: 'link', href: link.getAttribute('href') }); return; }
      const pos = getPos();
      if (!at.closest?.('button') && pos !== undefined && view.editable) view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, pos)));
    });
    dom.addEventListener('dblclick', event => { if (!(event.composedPath()[0] as Element).closest?.('button, a')) { event.preventDefault(); event.stopPropagation(); this.openNote(); } });
    if (dragHandle) {
      const beginDrag = (event: PointerEvent) => {
        this.cancelDrag?.();
        const heading = this.node.attrs.heading ? String(this.node.attrs.heading) : undefined;
        this.cancelDrag = startBlockDrag(view, dom, 'noteEmbed', getPos, event, () => createDragCard(icon, this.title.textContent || label('embedUntitled', 'Untitled'), heading));
      };
      dragHandle.addEventListener('pointerdown', beginDrag);
      head.addEventListener('pointerdown', event => { if (!(event.composedPath()[0] as Element).closest?.('button, a')) beginDrag(event); });
    }
    document.addEventListener('note-options', this.render);
    if (inside) {
      const root = page.attachShadow({ mode: 'open', clonable: true });
      root.adoptedStyleSheets = [pageStyles()];
      frame.className = 'embed-frame read-only';
      root.append(frame);
      views.add(this);
      ask();
    }
    let width = 0;
    this.size = inside && typeof ResizeObserver !== 'undefined' ? new ResizeObserver(([entry]) => {
      const next = entry.contentRect.width;
      if (next === width) return;
      const first = width === 0;
      width = next;
      // Drawn before it had its place: pictures are fitted once its width is known.
      if (first) this.redraw(); else this.fit();
    }) : null;
    this.size?.observe(page);
    this.render();
  }

  readonly render = () => {
    const { node, dom, title, note, rest, open } = this, shown = this.inside ? known.get(this.key) : undefined;
    title.textContent = shown?.title || node.attrs.title || label('embedUntitled', 'Untitled');
    title.title = title.textContent!;
    open.title = label('embedOpen', 'Open the note');
    open.setAttribute('aria-label', open.title);
    if (!this.inside) { this.page.hidden = note.hidden = rest.hidden = true; return; }
    note.textContent = !shown?.why ? '' : {
      missing: label('embedMissing', 'This note is not in your notes any more.'),
      part: label('embedPart', 'This part is not in the note any more.'),
      self: label('embedSelf', 'A note cannot show all of itself. Choose a part of it.'),
      unreadable: label('embedUnreadable', 'This note cannot be shown here.'),
      empty: label('embedEmpty', 'Nothing written yet'),
    }[shown.why];
    note.hidden = !note.textContent;
    open.hidden = shown?.why === 'missing';
    rest.textContent = label('embedRest', 'The rest is in the note');
    rest.hidden = !shown?.rest;
    dom.classList.toggle('waiting', !shown);
    this.page.hidden = !shown?.content;
    if (shown && shown.have !== this.drawn) {
      this.drawn = shown.have;
      this.draw(shown.content);
    }
    this.listParts(shown?.headings ?? [], shown?.why === 'missing');
  };

  redraw() { this.drawn = ''; this.render(); }

  private draw(content?: JSONContent[]) {
    this.shown?.destroy();
    this.shown = null;
    this.frame.replaceChildren();
    if (!content) return;
    this.frame.classList.toggle('output-mode', document.body.classList.contains('output-mode'));
    const doc = shownDocument(this.view.state.schema, content, this.page.clientWidth);
    this.shown = new Editor({ element: this.frame, content: doc.toJSON(), editable: false, injectCSS: false, enableInputRules: false, enablePasteRules: false, extensions: this.inside!(),
      editorProps: { attributes: { class: 'note-surface', tabindex: '-1' } } });
    if (hasMath(doc)) void loadKatex().then(() => { sheet?.replaceSync(styles()); this.fit(); });
    this.fit();
  }

  /** A picture that lies free in the text can reach below its last line: the box holds it too. */
  private fit() {
    requestAnimationFrame(() => {
      const top = this.frame.getBoundingClientRect().top, scale = this.frame.offsetWidth ? this.frame.getBoundingClientRect().width / this.frame.offsetWidth : 1;
      const lowest = Math.max(0, ...[...this.frame.querySelectorAll('.picture-box')].map(box => box.getBoundingClientRect().bottom - top));
      this.frame.style.minHeight = lowest ? `${lowest / scale}px` : '';
    });
  }

  private listParts(headings: Heading[], missing = false) {
    if (!this.menu) return;
    const { parts, node } = this;
    const row = (text: string, part: Part, level: number) => {
      const button = document.createElement('button');
      button.type = 'button';
      button.className = 'slash-item';
      button.textContent = text;
      button.style.paddingLeft = `${10 + 14 * level}px`;
      const chosen = part.block ? part.block === node.attrs.block : part.heading ? part.heading === node.attrs.heading && part.nth === node.attrs.nth : !node.attrs.block && !node.attrs.heading;
      button.classList.toggle('active', chosen);
      button.addEventListener('click', () => {
        const pos = this.getPos();
        if (pos === undefined || !this.view.editable || chosen) return;
        this.view.dispatch(this.view.state.tr.setNodeMarkup(pos, undefined, { ...this.node.attrs, ...part }).setMeta(FormattingStep, true));
      });
      parts.append(button);
    };
    parts.replaceChildren();
    const hasParts = headings.length > 0 || !!node.attrs.block || !!node.attrs.heading;
    if (hasParts) {
      const top = headings.length ? Math.min(...headings.map(heading => heading.level)) : 1;
      row(label('embedWhole', 'The whole note'), Whole, 0);
      for (const { level, ...part } of headings) row(part.heading!, part.block ? { ...Whole, block: part.block } : part, level - top);
      parts.append(menuSeparator());
    }
    if (!missing) {
      const openRow = document.createElement('button');
      openRow.type = 'button';
      openRow.className = 'slash-item';
      openRow.dataset.embedAction = 'open';
      openRow.textContent = label('embedOpen', 'Open the note');
      openRow.addEventListener('click', () => this.openNote());
      parts.append(openRow);
    }
    const delRow = document.createElement('button');
    delRow.type = 'button';
    delRow.className = 'slash-item menu-danger';
    delRow.dataset.embedAction = 'delete';
    delRow.textContent = label('delete', 'Delete');
    delRow.disabled = !this.view.editable;
    delRow.addEventListener('click', () => deleteBlockNode(this.view, this.getPos(), this.node));
    parts.append(delRow);
    this.menu.trigger.hidden = !this.view.editable;
  }

  private openNote() {
    noteAction('openNote', { note: this.node.attrs.note, ...Object.fromEntries(PartNames.map(name => [name, this.node.attrs[name]])) });
  }

  update(node: PMNode) {
    if (node.type !== this.node.type) return false;
    const key = keyOf(node);
    this.node = node;
    if (key !== this.key) { this.key = key; this.drawn = ''; if (this.inside) ask(); this.render(); }
    return true;
  }

  selectNode() { this.dom.classList.add('ProseMirror-selectednode'); }
  deselectNode() { this.dom.classList.remove('ProseMirror-selectednode'); }
  stopEvent(event: Event) { return !!(event.composedPath()[0] as Element | undefined)?.closest?.('button, a, .structural-menu'); }
  ignoreMutation() { return true; }
  destroy() {
    embedPositions.delete(this.dom);
    this.cancelDrag?.();
    document.removeEventListener('note-options', this.render);
    this.size?.disconnect();
    this.menu?.destroy();
    this.shown?.destroy();
    if (views.delete(this)) ask();
  }
}

export const NoteEmbed = Node.create<{ inside: (() => AnyExtension[]) | null }>({
  name: 'noteEmbed', group: 'block', atom: true, draggable: false,
  addOptions: () => ({ inside: null }),
  addAttributes: () => Object.fromEntries(['note', 'title', ...PartNames].map(name => [name, { default: name === 'title' ? '' : null,
    parseHTML: (element: HTMLElement) => { const value = element.getAttribute(`data-${name}`); return value !== null && (name === 'nth' || name === 'of') ? Number(value) : value ?? (name === 'title' ? '' : null); },
    renderHTML: (attrs: Record<string, unknown>) => attrs[name] === null ? {} : { [`data-${name}`]: attrs[name] } }])),
  parseHTML: () => [{ tag: 'div[data-note-embed]' }],
  renderHTML: ({ node, HTMLAttributes }) => ['div', { ...HTMLAttributes, 'data-note-embed': '' }, node.attrs.title],
  addNodeView() { const { inside } = this.options; return ({ node, view, getPos }) => new EmbedView(node, view, getPos as () => number | undefined, inside); },
});

export function insertEmbed(editor: Editor, attrs: Record<string, unknown>) {
  const { state } = editor, { $from, empty } = state.selection, node = state.schema.nodes.noteEmbed.create(attrs), tr = state.tr;
  // An empty line becomes the note; a line to go on writing in follows it.
  if (empty && $from.parent.isTextblock && !$from.parent.content.size && $from.node(-1).canReplaceWith($from.index(-1), $from.indexAfter(-1), node.type)) tr.replaceWith($from.before(), $from.after(), node);
  else tr.replaceSelectionWith(node);
  let at = -1;
  tr.doc.descendants((found, pos) => { if (found === node) at = pos + node.nodeSize; return at < 0; });
  if (at >= 0) {
    const $after = tr.doc.resolve(at);
    if (!$after.nodeAfter?.isTextblock) tr.insert(at, state.schema.nodes.paragraph.create());
    tr.setSelection(TextSelection.create(tr.doc, at + 1));
  }
  editor.view.dispatch(tr.setMeta(FormattingStep, true).scrollIntoView());
  editor.view.focus();
}

export const shownTitle = (node: PMNode): string => known.get(keyOf(node))?.title || node.attrs.title;

/** What a shown note says, as a document of its own; null while it is not here. */
export function shownNote(node: PMNode): PMNode | null {
  const content = known.get(keyOf(node))?.content;
  return content ? shownDocument(node.type.schema, content, 0) : null;
}

/** Copied for other programs: the note's name and its words. */
export function writeEmbeds(wrapper: HTMLElement, schema: Schema) {
  for (const box of wrapper.querySelectorAll<HTMLElement>('div[data-note-embed]')) {
    const node = schema.nodes.noteEmbed.create(Object.fromEntries(['note', 'title', ...PartNames].map(name => { const value = box.getAttribute(`data-${name}`); return [name, value !== null && (name === 'nth' || name === 'of') ? Number(value) : value]; })));
    const doc = shownNote(node), name = document.createElement('p'), bold = document.createElement('strong');
    bold.textContent = shownTitle(node);
    name.append(bold);
    box.replaceWith(name, ...doc ? [DOMSerializer.fromSchema(schema).serializeFragment(doc.content)] : []);
  }
}

/** For the output page: the drawn notes, with every formula in place. */
export async function shownForOutput(): Promise<{ roots: ShadowRoot[]; settle: () => void }> {
  for (const view of views) view.redraw();
  const inside = [...views].filter(view => view.shown);
  if (inside.some(view => hasMath(view.shown!.state.doc))) await loadKatex();
  return { roots: inside.map(view => view.page.shadowRoot!), settle: () => { for (const view of inside) refreshImageWrap(view.shown!.view, true); } };
}

/** A copy of the page for printing has the boxes' content; the styles must be given to it again. */
export function styleCopies(copy: HTMLElement) {
  for (const page of copy.querySelectorAll('.embed-page')) if (page.shadowRoot) page.shadowRoot.adoptedStyleSheets = [pageStyles()];
}
