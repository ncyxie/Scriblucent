import { Extension, type Editor } from '@tiptap/core';
import { Fragment, type Mark, type Node as PMNode, type Schema } from '@tiptap/pm/model';
import { Plugin, TextSelection, type EditorState, type Transaction } from '@tiptap/pm/state';
import { findWrapping, liftTarget } from '@tiptap/pm/transform';
import { markAutoFormat } from './lists';
import { noteOptions } from './options';
import { FormattingStep } from './paragraphs';

/**
 * Named styles (Word's Normal, Heading 1-6 and Quote; Notion's code block and divider) and the
 * Markdown a user types to get them: "# " to "###### ", "> ", ``` and --- with Enter, and
 * **bold**, *italic*, _italic_, ~~strike~~ and `code` as the closing mark is typed. Typed
 * Markdown follows the app's setting, and the first undo (or Backspace) leaves the typed text.
 */

export type BlockType = 'paragraph' | 'heading1' | 'heading2' | 'heading3' | 'heading4' | 'heading5' | 'heading6' | 'quote' | 'codeBlock';

const isQuote = (node: PMNode) => node.type.name === 'blockquote';
const isCell = (node: PMNode) => node.type.spec.tableRole === 'cell' || node.type.spec.tableRole === 'header_cell';

function typeOf(node: PMNode, inQuote: boolean, parent?: PMNode): BlockType {
  if (node.type.name === 'toggleTitle' && parent && parent.attrs.level > 0) return `heading${parent.attrs.level}` as BlockType;
  if (node.type.name === 'heading') return `heading${Math.min(6, Math.max(1, Number(node.attrs.level) || 1))}` as BlockType;
  if (node.type.name === 'codeBlock') return 'codeBlock';
  return inQuote ? 'quote' : 'paragraph';
}

/** The selection's style when every text block in it has the same one (one walk of the note). */
export function blockTypeOf(state: EditorState, limit = 5000): BlockType | null {
  const { from, to } = state.selection;
  let found: BlockType | null | undefined;
  let seen = 0;
  const walk = (node: PMNode, contentStart: number, inQuote: boolean) => {
    node.forEach((child, offset) => {
      if (found === null || seen >= limit) return;
      const pos = contentStart + offset;
      if (!(pos < to && pos + child.nodeSize > from)) return;
      if (child.isTextblock) {
        seen++;
        const type = typeOf(child, inQuote, node);
        found = found === undefined ? type : found === type ? found : null;
      } else if (!child.isLeaf) {
        walk(child, pos + 1, isCell(child) ? false : inQuote || isQuote(child));
      }
    });
  };
  walk(state.doc, 0, false);
  if (found === undefined) {
    const $from = state.selection.$from;
    let inQuote = false;
    for (let depth = $from.depth; depth > 0; depth--) if (isQuote($from.node(depth))) inQuote = true;
    found = $from.parent.isTextblock ? typeOf($from.parent, inQuote, $from.depth > 1 ? $from.node(-1) : undefined) : null;
  }
  return found ?? null;
}

/** Drops explicit inline fontSize overrides so a heading's own scale takes effect while keeping color, font family, etc. */
function withoutFontSize(marks: readonly Mark[]): readonly Mark[] {
  let changed = false;
  const next: Mark[] = [];
  for (const mark of marks) {
    if (mark.type.name === 'textStyle' && mark.attrs.fontSize != null) {
      changed = true;
      const attrs = { ...mark.attrs, fontSize: null };
      if (Object.values(attrs).some(v => v != null)) next.push(mark.type.create(attrs));
    } else {
      next.push(mark);
    }
  }
  return changed ? next : marks;
}

export function stripFontSize(content: Fragment): Fragment {
  let changed = false;
  const children: PMNode[] = [];
  content.forEach(child => {
    if (!child.isText) { children.push(child); return; }
    const marks = withoutFontSize(child.marks);
    if (marks !== child.marks) { changed = true; children.push(child.mark(marks)); }
    else children.push(child);
  });
  return changed ? Fragment.fromArray(children) : content;
}

export function hasEmptyFontSize(node: PMNode): boolean {
  const empty = node.attrs.emptyMarks;
  return Array.isArray(empty) && empty.some((m: { type?: string; attrs?: { fontSize?: unknown } }) => m.type === 'textStyle' && m.attrs?.fontSize != null);
}

/** A text block's content as another kind of text block: a code block holds plain text only. */
function convert(schema: Schema, node: PMNode, target: BlockType): PMNode {
  const keep = { blockId: node.attrs.blockId ?? null, lineHeight: node.attrs.lineHeight ?? null, indent: node.attrs.indent ?? null, textAlign: node.attrs.textAlign ?? null };
  if (target === 'codeBlock') {
    if (node.type.name === 'codeBlock') return node;
    let text = '';
    node.forEach(child => { text += child.isText ? child.text : child.type.name === 'hardBreak' ? '\n' : ''; });
    return schema.nodes.codeBlock.create({ blockId: node.attrs.blockId }, text ? schema.text(text) : null);
  }
  let content = node.content;
  if (node.type.name === 'codeBlock') {
    // Lines of code become lines of one paragraph.
    const parts: PMNode[] = [];
    node.textContent.split('\n').forEach((line, i) => {
      if (i) parts.push(schema.nodes.hardBreak.create());
      if (line) parts.push(schema.text(line));
    });
    content = Fragment.fromArray(parts);
  }
  if (target.startsWith('heading')) {
    const level = Number(target.slice(-1));
    const sized = stripFontSize(content);
    if (node.type.name === 'heading' && node.attrs.level === level && sized === content && !hasEmptyFontSize(node)) return node;
    return schema.nodes.heading.create({ ...keep, level }, sized, node.marks);
  }
  const sized = stripFontSize(content);
  if (node.type.name === 'paragraph' && sized === content && !hasEmptyFontSize(node)) return node;
  return schema.nodes.paragraph.create(keep, sized, node.marks);
}

/**
 * The selection's text blocks become one style, as one step (a whole note too): one replace of
 * the rebuilt text, then wrapping in or lifting out of a quote. A change a container does not
 * allow (a list item must start with a paragraph) is left out.
 */
export function applyBlockType(tr: Transaction, type: BlockType): boolean {
  const schema = tr.doc.type.schema;
  const { from, to } = tr.selection;
  const textType: BlockType = type === 'quote' ? 'paragraph' : type;
  const rebuild = (node: PMNode, contentStart: number): PMNode => {
    let changed = false;
    let attrs = node.attrs;
    const children: PMNode[] = [];
    node.forEach((child, offset) => {
      const pos = contentStart + offset;
      let next = child;
      if (pos < to && pos + child.nodeSize > from) {
        if (child.type.name === 'toggleTitle') {
          if (type.startsWith('heading') || type === 'paragraph') {
            attrs = { ...node.attrs, level: type === 'paragraph' ? 0 : Number(type.slice(-1)) };
            changed ||= attrs.level !== node.attrs.level;
            const sized = stripFontSize(child.content);
            if (sized !== child.content || hasEmptyFontSize(child)) next = child.type.create({ ...child.attrs, emptyMarks: null }, sized, child.marks);
          }
        }
        else if (child.isTextblock) next = type === 'quote' && child.type.name !== 'codeBlock' ? child : convert(schema, child, textType);
        else if (!child.isLeaf) next = rebuild(child, pos + 1);
      }
      if (next !== child) changed = true;
      children.push(next);
    });
    if (!changed) return node;
    const content = Fragment.fromArray(children);
    return node.type.validContent(content) ? node.type.create(attrs, content, node.marks) : node;
  };
  const before = tr.doc;
  const rebuilt = rebuild(before, 0);
  if (rebuilt !== before) {
    const { anchor, head } = tr.selection;
    tr.replaceWith(0, before.content.size, rebuilt.content);
    tr.setSelection(TextSelection.create(tr.doc, Math.min(anchor, tr.doc.content.size), Math.min(head, tr.doc.content.size)));
  }
  // Quote: wrap the blocks in one (or take them out of it when every one already is).
  const { $from, $to } = tr.selection;
  const quoted = (() => { for (let d = $from.depth; d > 0; d--) if (isQuote($from.node(d))) return true; return false; })();
  if (type === 'quote' && !quoted) {
    const range = $from.blockRange($to);
    const wrapping = range && findWrapping(range, schema.nodes.blockquote);
    if (range && wrapping) tr.wrap(range, wrapping);
  } else if (type !== 'quote' && quoted) {
    const range = $from.blockRange($to, node => isQuote(node));
    const target = range && liftTarget(range);
    if (range && target !== null && target !== undefined) tr.lift(range, target);
  }
  return tr.docChanged;
}

export function runStyleEdit(editor: Editor, edit: (tr: Transaction) => boolean): boolean {
  const tr = editor.state.tr;
  if (!edit(tr) || !tr.docChanged) return false;
  editor.view.dispatch(tr.setMeta(FormattingStep, true).scrollIntoView());
  return true;
}

// ---------------------------------------------------------------------------------------------
// Typed Markdown

const BlockStarts: [RegExp, BlockType][] = [
  [/^#$/, 'heading1'],
  [/^##$/, 'heading2'],
  [/^###$/, 'heading3'],
  [/^####$/, 'heading4'],
  [/^#####$/, 'heading5'],
  [/^######$/, 'heading6'],
  [/^>$/, 'quote'],
];

const InlineMarks: { pattern: RegExp; mark: string; size: number; close: string }[] = [
  // Each pattern ends at the caret, with the closing marker just typed.
  { pattern: /\*\*([^*\s](?:[^*]*[^*\s])?)\*\*$/, mark: 'bold', size: 2, close: '*' },
  { pattern: /~~([^~\s](?:[^~]*[^~\s])?)~~$/, mark: 'strike', size: 2, close: '~' },
  { pattern: /(?:^|[^*\p{L}\p{N}])\*([^*\s](?:[^*]*[^*\s])?)\*$/u, mark: 'italic', size: 1, close: '*' },
  { pattern: /(?:^|[^_\p{L}\p{N}])_([^_\s](?:[^_]*[^_\s])?)_$/u, mark: 'italic', size: 1, close: '_' },
  { pattern: /`([^`]+)`$/, mark: 'code', size: 1, close: '`' },
];

const markdownOn = (state: EditorState) =>
  noteOptions.markdownShortcuts && !state.selection.$from.parent.type.spec.code;

/** The typed character goes in first, as typed; the conversion is a step of its own after it. */
function typeThenConvert(editor: Editor, from: number, to: number, text: string, convert: (tr: Transaction) => boolean): boolean {
  editor.view.dispatch(editor.state.tr.insertText(text, from, to));
  const tr = editor.state.tr;
  if (!convert(tr) || !tr.docChanged) return true;
  editor.view.dispatch(markAutoFormat(tr.setMeta(FormattingStep, true)));
  return true;
}

function typedMarkdown(editor: Editor, from: number, to: number, text: string): boolean {
  const { state } = editor;
  if (from !== to || !markdownOn(state)) return false;
  const $from = state.doc.resolve(from);
  if (!$from.parent.isTextblock) return false;
  const before = $from.parent.textBetween(0, $from.parentOffset, undefined, '￼');

  if (text === ' ' && $from.parent.type.name === 'paragraph') {
    const start = BlockStarts.find(([pattern]) => pattern.test(before));
    if (start) {
      return typeThenConvert(editor, from, to, text, tr => {
        const blockStart = $from.start();
        tr.delete(blockStart, blockStart + before.length + 1);
        return applyBlockType(tr, start[1]);
      });
    }
  }

  const typed = before + text;
  // $formula$: the closing $ makes it a formula (not after a space, so prices stay text).
  if (text === '$' && state.schema.nodes.mathInline) {
    const formula = /(?:^|[^$\\\p{L}\p{N}])\$([^$\s](?:[^$]*[^$\s])?)\$$/u.exec(typed);
    if (formula) {
      const latex = formula[1];
      return typeThenConvert(editor, from, to, text, tr => {
        const end = from + 1;
        const start = end - latex.length - 2;
        if (start < $from.start()) return false;
        tr.replaceWith(start, end, state.schema.nodes.mathInline.create({ latex }));
        return true;
      });
    }
  }

  for (const { pattern, mark: markName, size, close } of InlineMarks) {
    if (text !== close) continue;
    const match = pattern.exec(typed);
    if (!match) continue;
    const mark = state.schema.marks[markName];
    if (!mark) continue;
    const inner = match[1];
    return typeThenConvert(editor, from, to, text, tr => {
      // Positions after the typed character: the match ends at the caret.
      const end = from + 1;
      const innerEnd = end - size;
      const innerStart = innerEnd - inner.length;
      const openStart = innerStart - size;
      if (openStart < $from.start()) return false;
      tr.delete(innerEnd, end);
      tr.addMark(innerStart, innerEnd, mark.create());
      tr.delete(openStart, innerStart);
      tr.removeStoredMark(mark);
      return true;
    });
  }
  return false;
}

/** Enter on a paragraph that is exactly ``` or --- makes a code block or a divider. */
function enterMarkdown(editor: Editor): boolean {
  const { state } = editor;
  const { $from, empty } = state.selection;
  if (!empty || !markdownOn(state) || $from.parent.type.name !== 'paragraph' || $from.parentOffset !== $from.parent.content.size) return false;
  const text = $from.parent.textContent;
  if (text === '```') {
    const tr = state.tr;
    const start = $from.start();
    tr.delete(start, start + 3);
    if (!applyBlockType(tr, 'codeBlock')) return false;
    editor.view.dispatch(markAutoFormat(tr.setMeta(FormattingStep, true)));
    return true;
  }
  if (text === '---') {
    const blockStart = $from.before();
    const blockEnd = $from.after();
    const parent = $from.node(-1);
    const index = $from.index(-1);
    const nodes = [state.schema.nodes.horizontalRule.create(), state.schema.nodes.paragraph.create()];
    if (!parent.canReplace(index, index + 1, Fragment.fromArray(nodes))) return false;
    const tr = state.tr.replaceWith(blockStart, blockEnd, nodes);
    tr.setSelection(TextSelection.create(tr.doc, blockStart + nodes[0].nodeSize + 1));
    editor.view.dispatch(markAutoFormat(tr.setMeta(FormattingStep, true)).scrollIntoView());
    return true;
  }
  return false;
}

export const NoteStyles = Extension.create({
  name: 'noteStyles',
  priority: 210,
  addProseMirrorPlugins() {
    const editor = this.editor;
    return [new Plugin({ props: { handleTextInput: (_view, from, to, text) => typedMarkdown(editor, from, to, text) } })];
  },
  addKeyboardShortcuts() {
    return { Enter: () => enterMarkdown(this.editor) };
  },
});
