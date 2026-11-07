import { Node, mergeAttributes, type Editor } from '@tiptap/core';
import type { Node as PMNode } from '@tiptap/pm/model';
import { TextSelection, type Transaction } from '@tiptap/pm/state';
import { findWrapping, liftTarget } from '@tiptap/pm/transform';
import type { EditorView, NodeView } from '@tiptap/pm/view';
import {
  Bug, Check, CircleCheck, CircleQuestionMark, ClipboardList, Flame, Info, List, Pencil, Quote, TriangleAlert, X, Zap,
  createElement, type IconNode,
} from 'lucide';
import { noteOptions } from './options';
import { FormattingStep } from './paragraphs';
import { placeMenu } from './menuPlacement';

/**
 * Callouts (as in Obsidian): a tinted box led by its kind's icon and a title, holding any blocks.
 * The icon picks the kind; the title is typed in place (the kind's name shows when it is empty).
 * Obsidian's kinds and their other names are kept, so a vault's callouts come over as they were.
 */

export const CalloutKinds = ['note', 'abstract', 'info', 'todo', 'tip', 'success', 'question', 'warning', 'failure', 'danger', 'bug', 'example', 'quote'] as const;
export type CalloutKind = typeof CalloutKinds[number];

const Aliases: Record<string, CalloutKind> = {
  summary: 'abstract', tldr: 'abstract', hint: 'tip', important: 'tip', check: 'success', done: 'success',
  help: 'question', faq: 'question', caution: 'warning', attention: 'warning', fail: 'failure', missing: 'failure',
  error: 'danger', cite: 'quote',
};

export function calloutKind(value: unknown): CalloutKind {
  const name = String(value ?? '').toLowerCase();
  return (CalloutKinds as readonly string[]).includes(name) ? name as CalloutKind : Aliases[name] ?? 'note';
}

const Icons: Record<CalloutKind, IconNode> = {
  note: Pencil, abstract: ClipboardList, info: Info, todo: CircleCheck, tip: Flame, success: Check, question: CircleQuestionMark,
  warning: TriangleAlert, failure: X, danger: Zap, bug: Bug, example: List, quote: Quote,
};

const Fallback: Record<CalloutKind, string> = {
  note: 'Note', abstract: 'Abstract', info: 'Info', todo: 'Todo', tip: 'Tip', success: 'Success', question: 'Question',
  warning: 'Warning', failure: 'Failure', danger: 'Danger', bug: 'Bug', example: 'Example', quote: 'Quote',
};

export const kindLabel = (kind: CalloutKind) => noteOptions.menuStrings?.[`callout_${kind}`] ?? Fallback[kind];

function icon(kind: CalloutKind): SVGElement {
  const svg = createElement(Icons[kind]);
  svg.setAttribute('aria-hidden', 'true');
  return svg;
}

export const NoteCallout = Node.create({
  name: 'callout',
  group: 'block',
  content: 'block+',
  defining: true,

  addAttributes() {
    return {
      kind: {
        default: 'note',
        parseHTML: element => calloutKind(element.getAttribute('data-callout')),
        renderHTML: attributes => ({ 'data-callout': attributes.kind }),
      },
      title: {
        default: null,
        parseHTML: element => element.getAttribute('data-title') || null,
        renderHTML: attributes => (attributes.title ? { 'data-title': attributes.title } : {}),
      },
    };
  },

  parseHTML() {
    return [{ tag: 'div[data-callout]', contentElement: '.note-callout-body' }];
  },

  // Copied HTML keeps the header as text, so a callout pasted elsewhere still reads as one.
  renderHTML({ node, HTMLAttributes }) {
    const kind = calloutKind(node.attrs.kind);
    return ['div', mergeAttributes(HTMLAttributes, { class: 'note-callout' }),
      ['div', { class: 'note-callout-title', contenteditable: 'false' }, node.attrs.title || kindLabel(kind)],
      ['div', { class: 'note-callout-body' }, 0]];
  },

  addNodeView() {
    return ({ node, view, getPos }) => new CalloutView(node, view, getPos as () => number | undefined);
  },

  addKeyboardShortcuts() {
    return {
      // Backspace at the start of a callout's first line takes its content out of the callout.
      Backspace: ({ editor }) => liftAtStart(editor),
      // Enter on an empty last line leaves the callout, as in a list.
      Enter: ({ editor }) => leaveFromEmptyLine(editor),
    };
  },
});

function calloutDepth(editor: Editor): number {
  const { $from } = editor.state.selection;
  for (let depth = $from.depth; depth > 0; depth--) if ($from.node(depth).type.name === 'callout') return depth;
  return -1;
}

function liftAtStart(editor: Editor): boolean {
  const { state } = editor;
  const { $from, empty } = state.selection;
  const depth = calloutDepth(editor);
  if (!empty || depth < 0 || $from.parentOffset !== 0 || $from.index(depth) !== 0 || $from.depth !== depth + 1) return false;
  const callout = $from.node(depth);
  const range = state.doc.resolve($from.before(depth) + 1).blockRange(state.doc.resolve($from.before(depth) + callout.nodeSize - 1));
  const target = range && liftTarget(range);
  if (!range || target === null || target === undefined) return false;
  editor.view.dispatch(state.tr.lift(range, target).setMeta(FormattingStep, true).scrollIntoView());
  return true;
}

function leaveFromEmptyLine(editor: Editor): boolean {
  const { state } = editor;
  const { $from, empty } = state.selection;
  const depth = calloutDepth(editor);
  if (!empty || depth < 0 || $from.depth !== depth + 1 || $from.parent.content.size !== 0 || $from.parent.type.name !== 'paragraph') return false;
  const callout = $from.node(depth);
  if ($from.index(depth) !== callout.childCount - 1 || callout.childCount < 2) return false;
  const after = $from.after(depth);
  const tr = state.tr.delete($from.before(), $from.after());
  const at = tr.mapping.map(after);
  tr.insert(at, state.schema.nodes.paragraph.create());
  tr.setSelection(TextSelection.create(tr.doc, at + 1));
  editor.view.dispatch(tr.scrollIntoView());
  return true;
}

/** The selection's blocks inside a new callout (the / menu's "Callout"). */
export function wrapInCallout(tr: Transaction, kind: CalloutKind = 'note'): boolean {
  const { $from, $to } = tr.selection;
  const range = $from.blockRange($to);
  const type = tr.doc.type.schema.nodes.callout;
  const wrapping = range && type && findWrapping(range, type, { kind });
  if (!range || !wrapping) return false;
  tr.wrap(range, wrapping);
  return true;
}

class CalloutView implements NodeView {
  dom: HTMLElement;
  contentDOM: HTMLElement;
  private readonly iconButton: HTMLButtonElement;
  private readonly titleInput: HTMLInputElement;
  private menu: HTMLElement | null = null;

  constructor(private node: PMNode, private readonly view: EditorView, private readonly getPos: () => number | undefined) {
    this.dom = document.createElement('div');
    this.dom.className = 'note-callout';
    const header = document.createElement('div');
    header.className = 'note-callout-title';
    header.contentEditable = 'false';
    this.iconButton = document.createElement('button');
    this.iconButton.type = 'button';
    this.iconButton.className = 'note-callout-icon';
    this.iconButton.addEventListener('mousedown', event => { event.preventDefault(); this.toggleMenu(); });
    this.titleInput = document.createElement('input');
    this.titleInput.className = 'note-callout-heading';
    this.titleInput.spellcheck = false;
    this.titleInput.addEventListener('change', () => this.setTitle());
    this.titleInput.addEventListener('keydown', event => {
      if (event.key === 'Enter' || event.key === 'ArrowDown') { event.preventDefault(); this.setTitle(); this.focusBody(); }
      if (event.key === 'Escape') { event.preventDefault(); this.titleInput.value = this.node.attrs.title ?? ''; this.focusBody(); }
    });
    header.append(this.iconButton, this.titleInput);
    this.contentDOM = document.createElement('div');
    this.contentDOM.className = 'note-callout-body';
    this.dom.append(header, this.contentDOM);
    this.render();
  }

  private render() {
    const kind = calloutKind(this.node.attrs.kind);
    this.dom.dataset.callout = kind;
    this.iconButton.replaceChildren(icon(kind));
    this.iconButton.title = noteOptions.menuStrings?.calloutKind ?? 'Callout type';
    this.titleInput.placeholder = kindLabel(kind);
    if (document.activeElement !== this.titleInput) this.titleInput.value = this.node.attrs.title ?? '';
    this.titleInput.readOnly = !this.view.editable;
  }

  private setAttrs(attrs: Record<string, unknown>) {
    const pos = this.getPos();
    if (pos === undefined || !this.view.editable) return;
    const tr = this.view.state.tr.setNodeMarkup(pos, undefined, { ...this.node.attrs, ...attrs });
    this.view.dispatch(tr.setMeta(FormattingStep, true));
  }

  private setTitle() {
    const title = this.titleInput.value.trim() || null;
    if (title !== (this.node.attrs.title ?? null)) this.setAttrs({ title });
  }

  private focusBody() {
    const pos = this.getPos();
    if (pos === undefined) return;
    this.view.dispatch(this.view.state.tr.setSelection(TextSelection.near(this.view.state.doc.resolve(pos + 1))));
    this.view.focus();
  }

  private toggleMenu() {
    if (this.menu) { this.closeMenu(); return; }
    if (!this.view.editable) return;
    const menu = document.createElement('div');
    menu.className = 'slash-menu note-callout-menu';
    menu.setAttribute('role', 'listbox');
    const current = calloutKind(this.node.attrs.kind);
    for (const kind of CalloutKinds) {
      const row = document.createElement('div');
      row.className = kind === current ? 'slash-item active' : 'slash-item';
      row.dataset.callout = kind;
      const swatch = document.createElement('span');
      swatch.className = 'note-callout-swatch';
      swatch.append(icon(kind));
      row.append(swatch, document.createTextNode(kindLabel(kind)));
      row.addEventListener('mousedown', event => { event.preventDefault(); this.closeMenu(); if (kind !== current) this.setAttrs({ kind }); });
      menu.append(row);
    }
    const host = this.view.dom.parentElement!;
    host.append(menu);
    placeMenu(menu, host, this.iconButton.getBoundingClientRect(), true);
    menu.querySelector('.active')?.scrollIntoView({ block: 'nearest' });
    this.menu = menu;
    setTimeout(() => document.addEventListener('mousedown', this.outside, true));
  }

  private readonly outside = (event: MouseEvent) => {
    if (this.menu?.contains(event.target as globalThis.Node) || this.iconButton.contains(event.target as globalThis.Node)) return;
    this.closeMenu();
  };

  private closeMenu() {
    this.menu?.remove();
    this.menu = null;
    document.removeEventListener('mousedown', this.outside, true);
  }

  update(node: PMNode): boolean {
    if (node.type !== this.node.type) return false;
    this.node = node;
    this.render();
    return true;
  }

  // The header is the view's own: ProseMirror leaves its typing, clicks and changes alone.
  stopEvent(event: Event): boolean {
    return !!(event.target instanceof globalThis.Node && !this.contentDOM.contains(event.target) && this.dom.contains(event.target));
  }

  ignoreMutation(mutation: MutationRecord | { type: 'selection'; target: globalThis.Node }): boolean {
    return !this.contentDOM.contains(mutation.target);
  }

  destroy() { this.closeMenu(); }
}
