import type { Editor } from '@tiptap/core';
import { Fragment, Slice, type Node as PMNode } from '@tiptap/pm/model';
import { TextSelection, type EditorState } from '@tiptap/pm/state';
import { noteOptions } from './options';

/** Paragraph indents never pass this (the old editor's MaximumAppliedIndent). */
export const MaximumIndent = 640;

/** Meta for a transaction that is its own undo step although its step is a replace (a
 * whole-note change built as one step, a whole-document replace): see undoSteps.ts. */
export const FormattingStep = 'noteFormattingStep';

type Change = (block: PMNode, pos: number) => Record<string, unknown> | null;

/**
 * Rebuilds the document with changed attributes on the text blocks between two positions, as
 * one replace step: per-block steps each copy the document's top-level array, which is quadratic
 * on a long note. Unchanged subtrees are reused.
 */
function rebuild(node: PMNode, start: number, from: number, to: number, change: Change): PMNode {
  if (node.isTextblock) {
    const end = start + node.nodeSize;
    if (end <= from || start >= to) return node;
    const attrs = change(node, start);
    return attrs ? node.type.create({ ...node.attrs, ...attrs }, node.content, node.marks) : node;
  }
  if (node.isLeaf || node.childCount === 0) return node;
  let changed = false;
  const children: PMNode[] = [];
  let offset = start + (node.type.name === 'doc' ? 0 : 1);
  node.forEach(child => {
    const next = child.nodeSize + offset <= from || offset >= to ? child : rebuild(child, offset, from, to, change);
    if (next !== child) changed = true;
    children.push(next);
    offset += child.nodeSize;
  });
  return changed ? node.copy(Fragment.fromArray(children)) : node;
}

/**
 * True when two documents differ only in the attributes of nodes outside tables' own structure:
 * every changed node keeps its type and its content (shared, as rebuild and its undo leave it) or
 * children of the same structure. A changed table, row or cell (its spans and widths are
 * attributes) never counts. Pointer comparisons only, stopping at the first difference.
 */
export function sameStructure(a: PMNode, b: PMNode): boolean {
  if (a === b) return true;
  if (a.type !== b.type || a.type.spec.tableRole) return false;
  if (a.isText) return a.text === b.text;
  if (a.content === b.content) return true;
  if (a.childCount !== b.childCount) return false;
  for (let i = 0; i < a.childCount; i++) if (!sameStructure(a.child(i), b.child(i))) return false;
  return true;
}

/** Applies attribute changes to the blocks in a range (or the whole note) in one step, keeping
 * the selection where it was (block sizes do not change). */
export function changeBlocks(editor: Editor, change: Change, range?: { from: number; to: number }): boolean {
  const { state } = editor;
  const from = range?.from ?? 0;
  const to = range?.to ?? state.doc.content.size;
  const doc = rebuild(state.doc, 0, from, to, change);
  if (doc === state.doc) return false;
  const { anchor, head } = state.selection;
  const tr = state.tr.replaceWith(0, state.doc.content.size, doc.content);
  tr.setSelection(TextSelection.create(tr.doc, Math.min(anchor, tr.doc.content.size), Math.min(head, tr.doc.content.size)));
  editor.view.dispatch(tr.setMeta(FormattingStep, true));
  return true;
}

/** The blocks a selection covers completely; empty when any covered block is only partly selected. */
export function wholeBlocksSelected(state: EditorState): boolean {
  const { from, to, empty } = state.selection;
  if (empty) return false;
  let whole = true;
  state.doc.nodesBetween(from, to, (node, pos) => {
    if (!whole) return false;
    if (!node.isTextblock) return true;
    if (from > pos + 1 || to < pos + node.nodeSize - 1) whole = false;
    return false;
  });
  return whole;
}

/** Line spacing for the selected paragraphs, or for the whole note when nothing is selected
 * (which also makes it the note's spacing for paragraphs that have none of their own). */
export function setLineSpacing(editor: Editor, multiplier: number) {
  const value = Math.round(multiplier * 1000) / 1000;
  const { empty, from, to } = editor.state.selection;
  if (empty) {
    noteOptions.lineSpacingMultiplier = value;
    document.documentElement.style.setProperty('--lh', String(value));
    changeBlocks(editor, block => (block.attrs.lineHeight === value ? null : { lineHeight: value }));
    return;
  }
  // The other paragraphs keep the spacing they show: one without its own gets the note's, so
  // the note's spacing, read back from its first paragraph, stays theirs (as every paragraph
  // carried its spacing in the old editor).
  const note = noteOptions.lineSpacingMultiplier;
  changeBlocks(editor, (block, pos) => {
    const selected = pos + block.nodeSize > from && pos < to;
    const next = selected ? value : (block.attrs.lineHeight ?? note);
    return block.attrs.lineHeight === next ? null : { lineHeight: next };
  });
}

/** Next or previous indent level (multiples of the note's indent size), clamped. */
export function steppedIndent(current: number, direction: 1 | -1): number {
  const step = Math.max(1, noteOptions.indentSize);
  const level = (current ?? 0) / step;
  const next = direction > 0 ? (Math.floor(level + 1e-6) + 1) * step : (Math.ceil(level - 1e-6) - 1) * step;
  return Math.min(MaximumIndent, Math.max(0, next));
}

/** Block indent for the selected paragraphs (Tab over whole paragraphs, Shift+Tab, the old
 * editor's AdjustEditorIndent): levels of the indent size, first-line indent reset. */
export function indentBlocks(editor: Editor, direction: 1 | -1): boolean {
  const { from, to } = editor.state.selection;
  return changeBlocks(editor, block => {
    const indent = steppedIndent((block.attrs.indent as number | null) ?? 0, direction);
    return indent === ((block.attrs.indent as number | null) ?? 0) && block.attrs.firstLineIndent == null
      ? null
      : { indent: indent || null, firstLineIndent: null };
  }, { from: Math.max(0, from - 1), to: Math.max(to, from + 1) });
}

/** A new indent size rescales every paragraph indent so it keeps its level (ChangeIndentStep). */
export function rescaleIndents(editor: Editor, previous: number, next: number) {
  if (!(previous > 0) || !(next > 0) || previous === next) return;
  changeBlocks(editor, block => {
    const indent = block.attrs.indent as number | null;
    return indent ? { indent: Math.min(MaximumIndent, Math.round((indent / previous) * next * 100) / 100) } : null;
  });
}

/** Pasted paragraphs take the note's line spacing, as the old editor's paste did. */
export function withNoteLineSpacing(slice: Slice): Slice {
  const value = noteOptions.lineSpacingMultiplier;
  const map = (fragment: Fragment): Fragment => {
    const nodes: PMNode[] = [];
    fragment.forEach(node => {
      if (node.isTextblock && 'lineHeight' in node.attrs) nodes.push(node.type.create({ ...node.attrs, lineHeight: value }, node.content, node.marks));
      else if (!node.isLeaf) nodes.push(node.copy(map(node.content)));
      else nodes.push(node);
    });
    return Fragment.fromArray(nodes);
  };
  return new Slice(map(slice.content), slice.openStart, slice.openEnd);
}

