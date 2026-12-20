import { Extension, type Editor, type NodeViewRenderer } from '@tiptap/core';
import { Fragment, NodeRange, Slice, type Node as PMNode, type NodeType, type ResolvedPos, type Schema } from '@tiptap/pm/model';
import { Plugin, PluginKey, TextSelection, type EditorState, type Transaction } from '@tiptap/pm/state';
import { AddMarkStep, RemoveMarkStep, ReplaceAroundStep, ReplaceStep, canJoin, findWrapping, liftTarget, type Step } from '@tiptap/pm/transform';
import { splitListItemKeepMarks } from '@tiptap/pm/schema-list';
import { undo } from '@tiptap/pm/history';
import { patchingView } from './blockView';
import { FormatStep } from './bulkFormat';
import { noteOptions } from './options';
import { listMarker } from './text';
import { FormattingStep } from './paragraphs';

/**
 * Lists and checklists preserve the legacy editor's behavior: toggling
 * by family, splitting out only the selected items, merging with a neighbour of the same style,
 * levels up to 8 (nesting or, for a first item, a margin), numbering that continues an earlier
 * list, moving items with their children, and the old keys and typed list starts.
 */

export const ListNames = ['bulletList', 'orderedList', 'taskList'];
export type ListKind = 'bullet' | 'number' | 'check';
export const MaxListLevel = 8;
const BulletCycle = ['disc', 'circle', 'square'];
const NumberCycle = ['decimal', 'lowerAlpha', 'lowerRoman'];
const MaxStart = 2147483647;

export const isList = (node: PMNode | null | undefined) => !!node && ListNames.includes(node.type.name);
export const isItem = (node: PMNode | null | undefined) => !!node && (node.type.name === 'listItem' || node.type.name === 'taskItem');
const isCell = (node: PMNode) => node.type.spec.tableRole === 'cell' || node.type.spec.tableRole === 'header_cell';
const listNameOf = (kind: ListKind) => (kind === 'bullet' ? 'bulletList' : kind === 'number' ? 'orderedList' : 'taskList');
const itemNameOf = (listName: string) => (listName === 'taskList' ? 'taskItem' : 'listItem');
const indentStep = () => Math.max(24, noteOptions.indentSize);
const levelsOf = (list: PMNode) => (list.attrs.indent as number | null) ?? 0;
const startOf = (list: PMNode) => (list.attrs.start as number | null) ?? 1;
export const newListId = () => Math.random().toString(36).slice(2, 10);

/** The automatic style of a list at a level: bullets and numbers cycle every three levels. */
export function autoStyle(listName: string, level: number): string | null {
  if (listName === 'bulletList') return BulletCycle[level % 3];
  if (listName === 'orderedList') return NumberCycle[level % 3];
  return null;
}

/** A list's level: its own margin levels, plus one and the margin levels of every list around it. */
export function listLevel(doc: PMNode, listPos: number): number {
  const list = doc.nodeAt(listPos)!;
  const $pos = doc.resolve(listPos);
  let level = levelsOf(list);
  for (let depth = $pos.depth; depth > 0; depth--) {
    const node = $pos.node(depth);
    if (isList(node)) level += 1 + levelsOf(node);
  }
  return Math.min(MaxListLevel, level);
}

/** The cell a list sits in (numbering only continues within one), or -1 for the note itself. */
function containerOf(doc: PMNode, pos: number): number {
  const $pos = doc.resolve(pos);
  for (let depth = $pos.depth; depth > 0; depth--) if (isCell($pos.node(depth))) return $pos.before(depth);
  return -1;
}

export interface ItemRef { listPos: number; list: PMNode; index: number; itemPos: number; item: PMNode; depth: number }

/** The innermost list item around a position (not looking past a table cell). */
export function itemAt($pos: ResolvedPos): ItemRef | null {
  for (let depth = $pos.depth; depth > 0; depth--) {
    const node = $pos.node(depth);
    if (isCell(node)) return null;
    if (isItem(node)) {
      return { listPos: $pos.before(depth - 1), list: $pos.node(depth - 1), index: $pos.index(depth - 1), itemPos: $pos.before(depth), item: node, depth: depth - 1 };
    }
  }
  return null;
}

interface Block { pos: number; node: PMNode; ref: ItemRef | null }

/**
 * The text blocks of the selection (or the caret's), each with its innermost list item. One walk
 * carrying the list context down: resolving every block's position on its own scans the note's
 * block list each time, which made a select-all on a long note slow.
 */
function selectedBlocks(state: { doc: PMNode; selection: EditorState['selection'] }, limit = Infinity): Block[] {
  const { doc, selection } = state;
  const { from, to } = selection;
  const blocks: Block[] = [];
  const walk = (node: PMNode, contentStart: number, ref: ItemRef | null) => {
    node.forEach((child, offset) => {
      if (blocks.length >= limit) return;
      const pos = contentStart + offset;
      if (!(pos < to && pos + child.nodeSize > from)) return;
      if (child.isTextblock) blocks.push({ pos, node: child, ref });
      else if (isCell(child)) walk(child, pos + 1, null);
      else if (isList(child)) {
        child.forEach((item, itemOffset, index) => {
          const itemPos = pos + 1 + itemOffset;
          if (!(itemPos < to && itemPos + item.nodeSize > from)) return;
          walk(item, itemPos + 1, { listPos: pos, list: child, index, itemPos, item, depth: -1 });
        });
      } else if (!child.isLeaf) walk(child, pos + 1, ref);
    });
  };
  walk(doc, 0, null);
  if (!blocks.length) {
    const $from = selection.$from;
    const depth = $from.depth;
    if ($from.parent.isTextblock) blocks.push({ pos: $from.before(depth), node: $from.parent, ref: itemAt($from) });
  }
  return blocks;
}

interface Group { listPos: number; list: PMNode; from: number; to: number }

/** Selected items grouped by list, as the contiguous range of item indexes each list has. */
function groupsOf(blocks: Block[], rootsOnly = false): Group[] {
  const groups = new Map<number, Group>();
  const refs = blocks.flatMap(block => block.ref ?? []).sort((a, b) => a.itemPos - b.itemPos);
  let rootEnd = 0, root = -1;
  for (const ref of refs) {
    // An item inside another selected item travels with it.
    if (rootsOnly && ref.itemPos < rootEnd && ref.itemPos !== root) continue;
    [root, rootEnd] = [ref.itemPos, ref.itemPos + ref.item.nodeSize];
    const group = groups.get(ref.listPos);
    if (group) { group.from = Math.min(group.from, ref.index); group.to = Math.max(group.to, ref.index); }
    else groups.set(ref.listPos, { listPos: ref.listPos, list: ref.list, from: ref.index, to: ref.index });
  }
  return [...groups.values()].sort((a, b) => b.listPos - a.listPos);
}

const itemOffset = (list: PMNode, index: number) => {
  let offset = 0;
  for (let i = 0; i < index; i++) offset += list.child(i).nodeSize;
  return offset;
};

function ensureListId(tr: Transaction, pos: number): string {
  const list = tr.doc.nodeAt(pos)!;
  const id = list.attrs.listId as string | null;
  if (id) return id;
  const created = newListId();
  tr.setNodeMarkup(pos, undefined, { ...list.attrs, listId: created });
  return created;
}

/**
 * Splits items from..to of a list into a list of their own and returns its position. Numbered
 * parts keep their numbers and are linked, so later edits of the first part renumber the rest.
 */
function isolate(tr: Transaction, listPos: number, from: number, to: number): number {
  let list = tr.doc.nodeAt(listPos)!;
  const ordered = list.type.name === 'orderedList';
  const start = startOf(list);
  const hasSuffix = to < list.childCount - 1;
  if (hasSuffix) {
    const at = listPos + 1 + itemOffset(list, to + 1);
    tr.split(at, 1, [{ type: list.type, attrs: { ...list.attrs, listId: null, continuesFrom: null, ...(ordered ? { start: start + to + 1 } : {}) } }]);
  }
  let groupPos = listPos;
  if (from > 0) {
    list = tr.doc.nodeAt(listPos)!;
    const at = listPos + 1 + itemOffset(list, from);
    tr.split(at, 1, [{ type: list.type, attrs: { ...list.attrs, listId: null, continuesFrom: null, ...(ordered ? { start: start + from } : {}) } }]);
    groupPos = at + 1;
  }
  if (ordered) {
    // Link the parts so the numbering looks unchanged and keeps following the first part.
    if (from > 0) {
      const sourceId = ensureListId(tr, listPos);
      const group = tr.doc.nodeAt(groupPos)!;
      tr.setNodeMarkup(groupPos, undefined, { ...group.attrs, continuesFrom: sourceId });
    }
    if (hasSuffix) {
      const groupId = ensureListId(tr, groupPos);
      const suffixPos = groupPos + tr.doc.nodeAt(groupPos)!.nodeSize;
      const suffix = tr.doc.nodeAt(suffixPos)!;
      tr.setNodeMarkup(suffixPos, undefined, { ...suffix.attrs, continuesFrom: groupId });
    }
  }
  return groupPos;
}

function convertList(schema: Schema, list: PMNode, listName: string, attrs: Record<string, unknown>): PMNode {
  const listType = schema.nodes[listName];
  const itemType = schema.nodes[itemNameOf(listName)];
  if (list.type === listType) return listType.create({ ...list.attrs, ...attrs }, list.content, list.marks);
  const items: PMNode[] = [];
  list.forEach(item => items.push(itemType.create(itemType.name === 'taskItem' ? { checked: false } : null, item.content, item.marks)));
  return listType.create(attrs, Fragment.fromArray(items), list.marks);
}

/** Boundaries to check for merging, mapped through the rest of the transaction. */
class Boundaries {
  private points: { pos: number; steps: number }[] = [];
  constructor(private tr: Transaction) {}
  add(pos: number) { this.points.push({ pos, steps: this.tr.steps.length }); }
  addList(pos: number) {
    const list = this.tr.doc.nodeAt(pos);
    this.add(pos);
    if (list) this.add(pos + list.nodeSize);
  }
  /** Joins neighbouring lists of the same kind, style and margin (the old MergeAdjacent). */
  merge() {
    const positions = [...new Set(this.points.map(point => this.tr.mapping.slice(point.steps).map(point.pos)))].sort((a, b) => b - a);
    for (const pos of positions) {
      if (pos <= 0 || pos >= this.tr.doc.content.size) continue;
      const $pos = this.tr.doc.resolve(pos);
      const before = $pos.nodeBefore;
      const after = $pos.nodeAfter;
      if (!before || !after || !mergeable(before, after) || !canJoin(this.tr.doc, pos)) continue;
      this.tr.join(pos);
    }
  }
}

function mergeable(before: PMNode, after: PMNode): boolean {
  if (!isList(before) || before.type !== after.type) return false;
  if ((before.attrs.listStyle ?? null) !== (after.attrs.listStyle ?? null) || levelsOf(before) !== levelsOf(after)) return false;
  return after.type.name !== 'orderedList' || (!after.attrs.continuesFrom && startOf(after) === 1);
}

/**
 * Neighbouring paragraphs become one list, each its own item, and their margin moves to the list. One
 * replace of them all: the library's command splits the list once for every paragraph, and each split
 * copies it, which took minutes in a note of 17,000 lines.
 */
function wrapInList(tr: Transaction, range: NodeRange, listType: NodeType, attrs: Record<string, unknown>): boolean {
  if (!findWrapping(range, listType, attrs)) return false;
  const itemType = listType.schema.nodes[itemNameOf(listType.name)];
  const items: PMNode[] = [];
  let content: PMNode[] = [];
  const close = () => { if (content.length) items.push(itemType.create(null, content)); content = []; };
  const moved = [tr.selection.anchor, tr.selection.head];
  const { anchor, head } = tr.selection;
  let pos = range.start;
  for (let i = range.startIndex; i < range.endIndex; i++) {
    const block = range.parent.child(i);
    // What cannot start an item (a heading) stays with the one before it.
    if (itemType.contentMatch.matchType(block.type)) close();
    content.push(block.attrs.indent || block.attrs.firstLineIndent
      ? block.type.create({ ...block.attrs, indent: null, firstLineIndent: null }, block.content, block.marks) : block);
    const shift = 2 * (items.length + 1);
    [anchor, head].forEach((at, end) => { if (at > pos && at < pos + block.nodeSize) moved[end] = at + shift; });
    pos += block.nodeSize;
  }
  close();
  const text = tr.selection instanceof TextSelection;
  tr.replaceWith(range.start, range.end, listType.create(attrs, items)).setMeta('preventAutolink', true);
  const map = tr.mapping.maps[tr.mapping.maps.length - 1];
  const [from, to] = [anchor, head].map((at, end) => (at > range.start && at < range.end ? moved[end] : map.map(at)));
  if (text) tr.setSelection(TextSelection.create(tr.doc, from, to));
  return true;
}

export interface ListOptions { toggle: boolean; explicit: boolean }

/**
 * Bullets, numbering or a checklist for the selection (ApplyStyle). A toggle removes the list
 * when every selected paragraph is already in one of that kind; otherwise only the selected
 * items change, other paragraphs become a list, and neighbours of the same style merge.
 */
export function applyList(tr: Transaction, kind: ListKind, style: string | null, options: ListOptions): boolean {
  const listName = listNameOf(kind);
  const blocks = selectedBlocks(tr);
  if (!blocks.length) return false;
  if (options.toggle && blocks.every(block => block.ref && block.ref.list.type.name === listName)) return removeLists(tr);
  const schema = tr.doc.type.schema;
  const boundaries = new Boundaries(tr);
  type Op = { pos: number; group?: Group; run?: Block[] };
  const ops: Op[] = groupsOf(blocks).map(group => ({ pos: group.listPos, group }));
  // Paragraphs outside lists, in runs of neighbouring siblings.
  let run: Block[] = [];
  const flush = () => { if (run.length) ops.push({ pos: run[0].pos, run }); run = []; };
  for (const block of blocks) {
    if (block.ref) { flush(); continue; }
    const last = run[run.length - 1];
    if (last && last.pos + last.node.nodeSize !== block.pos) flush();
    run.push(block);
  }
  flush();
  ops.sort((a, b) => b.pos - a.pos);

  for (const op of ops) {
    if (op.group) {
      const { group } = op;
      const listPos = tr.mapping.map(group.listPos);
      const current = tr.doc.nodeAt(listPos)!;
      const targetStyle = (level: number) => (listName === 'taskList' ? null : style ?? autoStyle(listName, level));
      if (current.type.name === listName && (style === null || current.attrs.listStyle === style) && !options.explicit) continue;
      const groupPos = isolate(tr, listPos, group.from, group.to);
      const list = tr.doc.nodeAt(groupPos)!;
      const level = listLevel(tr.doc, groupPos);
      const sameKind = list.type.name === listName;
      const attrs: Record<string, unknown> = {
        listStyle: targetStyle(level), explicitStyle: options.explicit, indent: list.attrs.indent ?? null,
        ...(listName === 'orderedList' ? { start: sameKind ? startOf(list) : 1, continuesFrom: sameKind && list.attrs.listStyle === targetStyle(level) ? list.attrs.continuesFrom : null } : {}),
      };
      tr.replaceWith(groupPos, groupPos + list.nodeSize, convertList(schema, list, listName, attrs));
      boundaries.addList(groupPos);
    } else if (op.run) {
      const first = op.run[0];
      const last = op.run[op.run.length - 1];
      const from = tr.mapping.map(first.pos);
      const to = tr.mapping.map(last.pos + last.node.nodeSize);
      const levels = Math.min(MaxListLevel, Math.round(((first.node.attrs.indent as number | null) ?? 0) / indentStep()));
      const $from = tr.doc.resolve(from);
      const range = new NodeRange($from, tr.doc.resolve(to), $from.depth);
      let outer = 0;
      for (let depth = $from.depth; depth > 0; depth--) if (isList($from.node(depth))) outer += 1 + levelsOf($from.node(depth));
      const level = Math.min(MaxListLevel, outer + levels);
      const attrs = { listStyle: listName === 'taskList' ? null : style ?? autoStyle(listName, level), explicitStyle: options.explicit, indent: levels || null };
      if (!wrapInList(tr, range, schema.nodes[listName], attrs)) continue;
      boundaries.addList(from);
    }
  }
  boundaries.merge();
  return tr.docChanged;
}

/** Removes the selected items from their lists (Remove): their paragraphs stay where they were,
 * child lists move out with one more level, and a numbered rest keeps its numbers. */
export function removeLists(tr: Transaction): boolean {
  const groups = groupsOf(selectedBlocks(tr));
  if (!groups.length) return false;
  for (const group of groups) {
    const groupPos = isolate(tr, tr.mapping.map(group.listPos), group.from, group.to);
    unwrap(tr, groupPos);
  }
  return true;
}

function unwrap(tr: Transaction, listPos: number) {
  const list = tr.doc.nodeAt(listPos)!;
  const levels = levelsOf(list);
  const children: PMNode[] = [];
  list.forEach(item => item.forEach(child => {
    if (isList(child)) children.push(child.type.create({ ...child.attrs, indent: levelsOf(child) + 1 + levels }, child.content, child.marks));
    else if (child.isTextblock && levels > 0 && 'indent' in child.attrs) children.push(child.type.create({ ...child.attrs, indent: levels * indentStep() }, child.content, child.marks));
    else children.push(child);
  }));
  tr.replaceWith(listPos, listPos + list.nodeSize, Fragment.fromArray(children));
}

/** One list level in or out for the selected items (Indent / Outdent). */
export function changeListLevel(tr: Transaction, direction: 1 | -1): boolean {
  const blocks = selectedBlocks(tr);
  const groups = groupsOf(blocks, true);
  if (!groups.length) return false;
  const boundaries = new Boundaries(tr);
  for (const group of groups) {
    const listPos = tr.mapping.map(group.listPos);
    if (direction > 0) indentGroup(tr, listPos, group.from, group.to, boundaries);
    else outdentGroup(tr, listPos, group.from, group.to, boundaries);
  }
  boundaries.merge();
  return tr.docChanged;
}

function nestedAttrs(list: PMNode, level: number): Record<string, unknown> {
  const explicit = !!list.attrs.explicitStyle;
  return {
    listStyle: explicit ? list.attrs.listStyle : autoStyle(list.type.name, level),
    explicitStyle: explicit,
  };
}

function indentGroup(tr: Transaction, listPos: number, from: number, to: number, boundaries: Boundaries) {
  const list = tr.doc.nodeAt(listPos)!;
  const level = listLevel(tr.doc, listPos);
  if (level >= MaxListLevel) return;
  const itemType = list.child(from).type;
  if (from > 0 && list.child(from - 1).type === itemType) {
    // Nest under the previous item, joining its own nested list when it ends with one.
    const before = listPos + 1 + itemOffset(list, from);
    const after = listPos + 1 + itemOffset(list, to + 1);
    const previous = list.child(from - 1);
    const nestedBefore = previous.lastChild?.type === list.type;
    const inner = Fragment.from(nestedBefore ? itemType.create() : null);
    const nested = list.type.create(nestedAttrs(list, level + 1), inner);
    const slice = new Slice(Fragment.from(itemType.create(null, Fragment.from(nested))), nestedBefore ? 3 : 1, 0);
    tr.step(new ReplaceAroundStep(before - (nestedBefore ? 3 : 1), after, before, after, slice, 1, true));
    return;
  }
  // A first item has nothing to nest under: its list takes a margin level instead.
  const originalStart = startOf(list);
  const groupPos = isolate(tr, listPos, from, to);
  const group = tr.doc.nodeAt(groupPos)!;
  const suffixPos = groupPos + group.nodeSize;
  const suffix = tr.doc.resolve(suffixPos).nodeAfter;
  if (suffix && suffix.type.name === 'orderedList' && suffix.attrs.continuesFrom && suffix.attrs.continuesFrom === group.attrs.listId) {
    tr.setNodeMarkup(suffixPos, undefined, { ...suffix.attrs, continuesFrom: null, start: originalStart });
  }
  tr.setNodeMarkup(groupPos, undefined, { ...group.attrs, ...nestedAttrs(group, level + 1), indent: levelsOf(group) + 1 });
  boundaries.addList(groupPos);
}

function outdentGroup(tr: Transaction, listPos: number, from: number, to: number, boundaries: Boundaries) {
  const list = tr.doc.nodeAt(listPos)!;
  const level = listLevel(tr.doc, listPos);
  if (levelsOf(list) > 0) {
    const groupPos = isolate(tr, listPos, from, to);
    const group = tr.doc.nodeAt(groupPos)!;
    tr.setNodeMarkup(groupPos, undefined, { ...group.attrs, ...nestedAttrs(group, level - 1), indent: levelsOf(group) - 1 || null, continuesFrom: null });
    boundaries.addList(groupPos);
    return;
  }
  const $list = tr.doc.resolve(listPos);
  const owner = $list.parent;
  if (!isItem(owner)) {
    unwrap(tr, isolate(tr, listPos, from, to));
    return;
  }
  // Nested: the items move into the outer list after their parent item, adopting the items
  // that followed them (liftToOuterList).
  const outerList = $list.node($list.depth - 1);
  let currentPos = listPos;
  if (outerList.type.name !== list.type.name) {
    // Items change kind to fit the outer list (a checklist inside bullets).
    currentPos = isolate(tr, listPos, from, to);
    const isolated = tr.doc.nodeAt(currentPos)!;
    tr.replaceWith(currentPos, currentPos + isolated.nodeSize, convertList(tr.doc.type.schema, isolated, outerList.type.name, { ...outerList.attrs, listId: null, continuesFrom: null, start: 1 }));
    from = 0; to = tr.doc.nodeAt(currentPos)!.childCount - 1;
  }
  const current = tr.doc.nodeAt(currentPos)!;
  const itemType = current.child(from).type;
  const start = currentPos + 1 + itemOffset(current, from);
  let end = currentPos + 1 + itemOffset(current, to + 1);
  const endOfList = currentPos + current.nodeSize - 1;
  if (end < endOfList) {
    tr.step(new ReplaceAroundStep(end - 1, endOfList, end, endOfList, new Slice(Fragment.from(itemType.create(null, current.copy())), 1, 0), 1, true));
    end = endOfList;
  }
  const range = new NodeRange(tr.doc.resolve(start), tr.doc.resolve(end), tr.doc.resolve(start).depth);
  const target = liftTarget(range);
  if (target === null) return;
  tr.lift(range, target);
  const $after = tr.doc.resolve(tr.mapping.map(end, -1) - 1);
  if (canJoin(tr.doc, $after.pos) && $after.nodeBefore?.type === $after.nodeAfter?.type) tr.join($after.pos);
}

/** Alt+Shift+Up/Down: the selected items, with their children, swap with their neighbour. */
export function moveListItems(tr: Transaction, direction: 1 | -1): boolean {
  const groups = groupsOf(selectedBlocks(tr), true);
  if (groups.length !== 1) return false;
  const { listPos, list, from, to } = groups[0];
  if (direction < 0 ? from === 0 : to === list.childCount - 1) return true;
  const { anchor, head } = tr.selection;
  const items: PMNode[] = [];
  for (let i = from; i <= to; i++) items.push(list.child(i));
  const neighbour = list.child(direction < 0 ? from - 1 : to + 1);
  const start = listPos + 1 + itemOffset(list, direction < 0 ? from - 1 : from);
  const end = listPos + 1 + itemOffset(list, direction < 0 ? to + 1 : to + 2);
  tr.replaceWith(start, end, direction < 0 ? [...items, neighbour] : [neighbour, ...items]);
  const shift = direction < 0 ? -neighbour.nodeSize : neighbour.nodeSize;
  tr.setSelection(TextSelection.create(tr.doc, anchor + shift, head + shift));
  return true;
}

/** Ticks or clears the checkbox of the caret's checklist item. */
export function toggleCheckbox(tr: Transaction, itemPos?: number): boolean {
  const pos = itemPos ?? (() => {
    const ref = itemAt(tr.selection.$from);
    return ref?.item.type.name === 'taskItem' ? ref.itemPos : -1;
  })();
  const item = pos >= 0 ? tr.doc.nodeAt(pos) : null;
  if (!item || item.type.name !== 'taskItem') return false;
  tr.setNodeMarkup(pos, undefined, { ...item.attrs, checked: !item.attrs.checked });
  return true;
}

export interface Numbering { listPos: number; list: PMNode; index: number; current: number; canRestart: boolean; canContinue: boolean; candidate: number | null }

/** The numbered list of the selection and what the numbering menu can do with it. */
export function numberingOf(state: { doc: PMNode; selection: EditorState['selection'] }): Numbering | null {
  const blocks = selectedBlocks(state, 200);
  const first = blocks[0]?.ref;
  if (!first || first.list.type.name !== 'orderedList' || blocks.some(block => block.ref?.listPos !== first.listPos)) return null;
  const { doc } = state;
  const current = startOf(first.list) + first.index;
  const candidate = continuationCandidate(doc, first.listPos);
  const source = candidate === null ? null : doc.nodeAt(candidate)!;
  const linked = first.list.attrs.continuesFrom as string | null;
  return {
    listPos: first.listPos, list: first.list, index: first.index, current,
    canRestart: current !== 1 || !!linked,
    canContinue: !!source && startOf(source) + source.childCount <= MaxStart
      && !(first.index === 0 && linked && linked === source.attrs.listId),
    candidate,
  };
}

/** The last earlier numbered list of the same style, level and cell (ContinuationCandidate). */
function continuationCandidate(doc: PMNode, listPos: number): number | null {
  const list = doc.nodeAt(listPos)!;
  const level = listLevel(doc, listPos);
  const container = containerOf(doc, listPos);
  let found: number | null = null;
  doc.nodesBetween(0, listPos, (node, pos) => {
    if (node.isTextblock) return false;
    if (pos < listPos && node.type.name === 'orderedList' && node.attrs.listStyle === list.attrs.listStyle
      && listLevel(doc, pos) === level && containerOf(doc, pos) === container && pos + node.nodeSize <= listPos) found = pos;
    return true;
  });
  return found;
}

/** Restart at a number, or continue the earlier list (null), from the selected item on. */
export function setNumbering(tr: Transaction, value: number | null): boolean {
  const numbering = numberingOf(tr);
  if (!numbering) return false;
  if (value !== null && value === numbering.current && !numbering.list.attrs.continuesFrom) return false;
  if (value === null && !numbering.canContinue) return false;
  const tailPos = isolate(tr, numbering.listPos, numbering.index, numbering.list.childCount - 1);
  if (value !== null) {
    const tail = tr.doc.nodeAt(tailPos)!;
    tr.setNodeMarkup(tailPos, undefined, { ...tail.attrs, start: value, continuesFrom: null });
    return true;
  }
  const candidate = continuationCandidate(tr.doc, tailPos);
  if (candidate === null) return false;
  const sourceId = ensureListId(tr, candidate);
  const tail = tr.doc.nodeAt(tailPos)!;
  const source = tr.doc.nodeAt(candidate)!;
  tr.setNodeMarkup(tailPos, undefined, { ...tail.attrs, continuesFrom: sourceId, start: startOf(source) + source.childCount });
  return true;
}

/** What the toolbar shows for the selection's lists. */
export function listState(state: EditorState) {
  const blocks = selectedBlocks(state, 5000);
  const refs = blocks.map(block => block.ref);
  const inList = refs.filter((ref): ref is ItemRef => !!ref);
  const styles = new Set(inList.map(ref => (ref.list.type.name === 'taskList' ? 'check' : (ref.list.attrs.listStyle as string | null) ?? autoStyle(ref.list.type.name, 0))));
  const numbering = numberingOf(state);
  return {
    hasList: inList.length > 0,
    listStyle: styles.size === 1 && inList.length === refs.length ? [...styles][0] : null,
    mixedList: styles.size > 1,
    allChecklist: inList.length > 0 && inList.length === refs.length && inList.every(ref => ref.list.type.name === 'taskList'),
    canIndent: inList.some(ref => listLevel(state.doc, ref.listPos) < MaxListLevel),
    numbered: inList.some(ref => ref.list.type.name === 'orderedList'),
    canRestart: numbering?.canRestart ?? false,
    canContinue: numbering?.canContinue ?? false,
    currentNumber: numbering?.current ?? null,
  };
}

/** Runs a list edit as its own undo step. */
export function runListEdit(editor: Editor, edit: (tr: Transaction) => boolean): boolean {
  const tr = editor.state.tr;
  if (!edit(tr) || !tr.docChanged) return false;
  editor.view.dispatch(tr.setMeta(FormattingStep, true).scrollIntoView());
  return true;
}

// ---------------------------------------------------------------------------------------------
// Numbering links and automatic styles

/** True when a step stays inside one text block (typing, marks): lists cannot change shape. */
function insideTextblock(step: Step, doc: PMNode): boolean {
  if (step instanceof FormatStep || step instanceof AddMarkStep || step instanceof RemoveMarkStep) return true;
  if (!(step instanceof ReplaceStep)) return false;
  const { slice } = step;
  if (slice.openStart || slice.openEnd) return false;
  let inline = true;
  slice.content.forEach(node => { if (!node.isInline) inline = false; });
  if (!inline) return false;
  const $from = doc.resolve(step.from);
  return $from.parent.isTextblock && $from.sameParent(doc.resolve(step.to));
}

/**
 * Fills the automatic style of lists that have none (pasted or loaded lists) and keeps linked
 * numbering continuing its source: start = source start + source items, or the link is dropped
 * (keeping the current number) when the source is gone or no longer matches (RefreshNumbering).
 */
export function normalizeLists(doc: PMNode, tr: Transaction): void {
  const sources = new Map<string, { style: unknown; level: number; container: number; start: number; count: number }>();
  const visit = (node: PMNode, contentStart: number, outer: number, container: number) => {
    node.forEach((child, offset) => {
      if (child.isTextblock || child.isLeaf) return;
      const pos = contentStart + offset;
      if (isList(child)) {
        const level = Math.min(MaxListLevel, outer + levelsOf(child));
        const attrs = child.attrs;
        const patch: Record<string, unknown> = {};
        if (child.type.name !== 'taskList' && !attrs.listStyle) patch.listStyle = autoStyle(child.type.name, level);
        if (child.type.name === 'orderedList') {
          const style = patch.listStyle ?? attrs.listStyle;
          let id = attrs.listId as string | null;
          if (id && sources.has(id)) { id = newListId(); patch.listId = id; }
          let start = startOf(child);
          if (attrs.continuesFrom) {
            const source = sources.get(attrs.continuesFrom as string);
            if (source && source.style === style && source.level === level && source.container === container) {
              const next = Math.min(MaxStart, source.start + source.count);
              if (next !== start) { patch.start = next; start = next; }
            } else {
              patch.continuesFrom = null;
            }
          }
          if (id) sources.set(id, { style, level, container, start, count: child.childCount });
        }
        if (Object.keys(patch).length) tr.setNodeMarkup(pos, undefined, { ...attrs, ...patch });
        child.forEach((item, itemOffset) => visit(item, pos + 1 + itemOffset + 1, level + 1, container));
      } else {
        visit(child, pos + 1, outer, isCell(child) ? pos : container);
      }
    });
  };
  visit(doc, 0, 0, -1);
}

const AutoListKey = new PluginKey<{ active: boolean }>('noteAutoList');

/** Marks a conversion of typed text (a list start, Markdown): Backspace right after it takes it
 * back to the typed text. */
export const markAutoFormat = (tr: Transaction) => tr.setMeta(AutoListKey, { active: true });

/** The plugin that keeps numbering and styles right after every change of list structure. */
function listNormalizer() {
  return new Plugin({
    appendTransaction(transactions, _old, state) {
      const changed = transactions.some(tr => tr.docChanged && tr.steps.some((step, i) => !insideTextblock(step, tr.docs[i])));
      if (!changed) return null;
      const tr = state.tr;
      normalizeLists(state.doc, tr);
      return tr.docChanged ? tr : null;
    },
  });
}

// ---------------------------------------------------------------------------------------------
// Typed list starts: "* ", "- ", "1. ", "[] " and "[ ] " at the start of a paragraph

const TypedStarts: [RegExp, ListKind, string | null][] = [
  [/^[*-]$/, 'bullet', 'disc'],
  [/^1\.$/, 'number', 'decimal'],
  [/^\[ ?\]$/, 'check', null],
];

function typedListStart(editor: Editor, from: number, to: number, text: string): boolean {
  if (text !== ' ' || from !== to || !noteOptions.autoFormat) return false;
  const { state } = editor;
  const $from = state.doc.resolve(from);
  if (!$from.parent.isTextblock || $from.parent.type.name !== 'paragraph' || itemAt($from)) return false;
  const before = $from.parent.textBetween(0, $from.parentOffset, undefined, '￼');
  const match = TypedStarts.find(([pattern]) => pattern.test(before));
  if (!match) return false;
  // The space first, as typed: the first Ctrl+Z takes back only the list and leaves "* ".
  editor.view.dispatch(state.tr.insertText(' ', from, to));
  const tr = editor.state.tr;
  const blockStart = $from.start();
  tr.delete(blockStart, blockStart + before.length + 1);
  applyList(tr, match[1], match[2], { toggle: false, explicit: false });
  editor.view.dispatch(tr.setMeta(FormattingStep, true).setMeta(AutoListKey, { active: true }));
  return true;
}

// ---------------------------------------------------------------------------------------------
// Keys

/** Enter in an item: the selection goes, then the item splits; a new checklist item is never
 * ticked, even when split from a ticked one. */
function splitItem(editor: Editor, itemType: NodeType): boolean {
  return editor.chain().command(({ state, dispatch, tr }) => {
    if (!state.selection.empty) tr.deleteSelection();
    if (!splitListItemKeepMarks(itemType)(state, dispatch)) return false;
    const after = itemAt(tr.selection.$from);
    if (after?.item.attrs.checked) tr.setNodeMarkup(after.itemPos, undefined, { ...after.item.attrs, checked: false });
    return true;
  }).run();
}

const atItemTextStart = (state: EditorState) => {
  const { $from, empty } = state.selection;
  const ref = itemAt($from);
  return !!ref && empty && $from.parentOffset === 0 && $from.index($from.depth - 1) === 0 && $from.node($from.depth - 1) === ref.item;
};

const spansSeveralItems = (state: EditorState) => {
  if (state.selection.empty) return false;
  const items = new Set(selectedBlocks(state, 100).map(block => block.ref?.itemPos ?? -1));
  return items.size > 1 && !items.has(-1) ? true : items.size > 1;
};

/** Tab and Shift+Tab in a list: a level when at the text start or across items. */
export function listTab(editor: Editor, direction: 1 | -1): boolean | null {
  const { state } = editor;
  if (!itemAt(state.selection.$from)) return null;
  if (atItemTextStart(state) || spansSeveralItems(state)) {
    runListEdit(editor, tr => changeListLevel(tr, direction));
    return true;
  }
  return null;
}

export const NoteListKeymap = Extension.create({
  name: 'noteListKeymap',
  priority: 200,
  addProseMirrorPlugins() {
    const editor = this.editor;
    return [
      listNormalizer(),
      new Plugin<{ active: boolean }>({
        key: AutoListKey,
        state: {
          init: () => ({ active: false }),
          apply: (tr, value) => (tr.getMeta(AutoListKey) ? { active: true }
            : tr.getMeta('appendedTransaction') || !(tr.docChanged || tr.selectionSet) ? value : { active: false }),
        },
        props: { handleTextInput: (_view, from, to, text) => typedListStart(editor, from, to, text) },
      }),
    ];
  },
  addKeyboardShortcuts() {
    const editor = this.editor;
    const level = (direction: 1 | -1) => () => (itemAt(editor.state.selection.$from) ? (runListEdit(editor, tr => changeListLevel(tr, direction)), true) : false);
    return {
      Enter: () => {
        const { state } = editor;
        const ref = itemAt(state.selection.$from);
        if (!ref) return false;
        // An empty item leaves its level: up one, or out of the list at the top.
        if (state.selection.empty && ref.item.childCount === 1 && !ref.item.textContent.trim() && state.selection.$from.parent === ref.item.firstChild) {
          return runListEdit(editor, tr => changeListLevel(tr, -1)) || true;
        }
        return splitItem(editor, ref.item.type);
      },
      Backspace: () => {
        const { state } = editor;
        if (AutoListKey.getState(state)?.active) return undo(state, editor.view.dispatch);
        if (!atItemTextStart(state)) return false;
        return runListEdit(editor, tr => changeListLevel(tr, -1)) || true;
      },
      'Mod-Shift-l': () => runListEdit(editor, tr => applyList(tr, 'bullet', 'disc', { toggle: true, explicit: false })) || true,
      'Mod-Shift-L': () => runListEdit(editor, tr => applyList(tr, 'bullet', 'disc', { toggle: true, explicit: false })) || true,
      'Mod-Shift-n': () => runListEdit(editor, tr => applyList(tr, 'number', noteOptions.lastNumberStyle, { toggle: true, explicit: false })) || true,
      'Mod-Shift-N': () => runListEdit(editor, tr => applyList(tr, 'number', noteOptions.lastNumberStyle, { toggle: true, explicit: false })) || true,
      'Mod-m': level(1),
      'Mod-Shift-m': level(-1),
      'Mod-Shift-M': level(-1),
      'Mod-t': level(1),
      'Mod-Shift-t': level(-1),
      'Mod-Shift-T': level(-1),
      'Alt-Shift-ArrowUp': () => runListEdit(editor, tr => moveListItems(tr, -1)) || !!itemAt(editor.state.selection.$from),
      'Alt-Shift-ArrowDown': () => runListEdit(editor, tr => moveListItems(tr, 1)) || !!itemAt(editor.state.selection.$from),
    };
  },
});

// ---------------------------------------------------------------------------------------------
// Rendering

const measureCanvas = typeof document !== 'undefined' ? document.createElement('canvas') : null;
const widths = new Map<string, number>();
function textWidth(text: string, size: number, family: string): number {
  const key = `${size}|${family}|${text}`;
  let width = widths.get(key);
  if (width === undefined) {
    const context = measureCanvas?.getContext('2d');
    if (context) {
      context.font = `${size}px "${family}", "Segoe UI Symbol"`;
      width = context.measureText(text).width;
    } else {
      width = text.length * size * 0.55;
    }
    widths.set(key, width);
  }
  return width;
}

/** The marker takes the font and size of the item's first character, as the old editor's did. */
export function markerFont(item: PMNode): { size: number; family: string } {
  let size = noteOptions.fontSize;
  let family = noteOptions.fontFamily;
  let found = false;
  item.descendants(node => {
    if (found) return false;
    if (node.isText) {
      const style = node.marks.find(mark => mark.type.name === 'textStyle')?.attrs;
      const px = parseFloat(String(style?.fontSize ?? ''));
      if (px > 0) size = px;
      if (style?.fontFamily) family = String(style.fontFamily);
      found = true;
      return false;
    }
    return !isList(node);
  });
  return { size, family };
}

const markerOffset = (size: number) => (size * noteOptions.lineSpacing) / 2;

const markerText = (list: PMNode, index: number) => listMarker(list, index, list.child(index)).trimEnd();

/** The gutter: the indent size at least, wide enough for the widest marker (and its gap). */
function gutterOf(list: PMNode): number {
  let widest = 0;
  list.forEach((item, _offset, index) => {
    const { size, family } = markerFont(item);
    let width: number;
    if (list.type.name === 'taskList') width = Math.max(textWidth('☐ ', size, family), textWidth('☑ ', size, family)) + 2;
    else if (list.type.name === 'orderedList') width = textWidth(markerText(list, index), size, family) + markerOffset(size) + 2;
    else width = size + markerOffset(size) + 2;
    widest = Math.max(widest, width);
  });
  return Math.max(indentStep(), Math.ceil(widest));
}

const liveLists = new Set<{ refresh: () => void }>();

/** Re-lays out every list gutter (the note's font, size or indent size changed). */
export function refreshListLayout() {
  for (const view of liveLists) view.refresh();
}

const listDecorate = (node: PMNode, element: HTMLElement) => {
  element.style.setProperty('--gutter', `${gutterOf(node)}px`);
  element.style.setProperty('--levels', String(levelsOf(node)));
  if (node.type.name === 'orderedList') element.style.setProperty('--start0', String(startOf(node) - 1));
};

/** Lists keep their element and re-measure their gutter when their items change. */
export const listView: NodeViewRenderer = props => {
  const view = patchingView(listDecorate)(props) as { dom: HTMLElement; update: (node: PMNode) => boolean; destroy?: () => void };
  let node = props.node;
  const update = view.update;
  const entry = { refresh: () => listDecorate(node, view.dom) };
  liveLists.add(entry);
  return {
    ...view,
    update: (next: PMNode) => {
      if (!update(next)) return false;
      node = next;
      return true;
    },
    destroy: () => liveLists.delete(entry),
  };
};

const itemDecorate = (node: PMNode, element: HTMLElement) => {
  if (node.attrs.margin) element.style.margin = [node.attrs.margin[1], node.attrs.margin[2], node.attrs.margin[3], node.attrs.margin[0]].map(v => `${v}px`).join(' ');
  else element.style.removeProperty('margin');
  const { size, family } = markerFont(node);
  element.style.setProperty('--marker-size', `${size}px`);
  element.style.setProperty('--marker-font', `"${family}", "Segoe UI Symbol"`);
  element.style.setProperty('--marker-offset', `${markerOffset(size)}px`);
};

export const listItemView = patchingView(itemDecorate);

/**
 * A checklist item: the ☐/☑ glyph hangs in the gutter in the item's first-character font, so
 * checklist text lines up with bullet text and ticking never moves it. Clicking the glyph (not
 * the text) toggles it, as its own undo step.
 */
export const taskItemView: NodeViewRenderer = ({ node: initial, editor, getPos }) => {
  let node = initial;
  const item = document.createElement('li');
  item.dataset.type = 'taskItem';
  const box = document.createElement('span');
  box.className = 'note-check';
  box.contentEditable = 'false';
  const content = document.createElement('div');
  item.append(box, content);
  const render = () => {
    // A no-break space: a plain trailing space would collapse and move the glyph.
    box.textContent = node.attrs.checked ? '☑ ' : '☐ ';
    item.dataset.checked = String(!!node.attrs.checked);
    itemDecorate(node, item);
  };
  render();
  box.addEventListener('mousedown', event => {
    event.preventDefault();
    if (!editor.isEditable || typeof getPos !== 'function') return;
    const pos = getPos();
    if (typeof pos === 'number') runListEdit(editor, tr => toggleCheckbox(tr, pos));
  });
  return {
    dom: item,
    contentDOM: content,
    update: next => {
      if (next.type !== node.type) return false;
      node = next;
      render();
      return true;
    },
    ignoreMutation: mutation => mutation.target === box || box.contains(mutation.target as Node),
  };
};


// ---------------------------------------------------------------------------------------------
// Pasting

/** Pasted lists start their own numbering: links and ids from elsewhere do not carry over. */
export function withFreshListIds(slice: Slice): Slice {
  const map = (fragment: Fragment): Fragment => {
    const nodes: PMNode[] = [];
    let changed = false;
    fragment.forEach(node => {
      let next = node;
      if (!node.isLeaf && !node.isTextblock) {
        const content = map(node.content);
        const attrs = node.type.name === 'orderedList' && (node.attrs.listId || node.attrs.continuesFrom)
          ? { ...node.attrs, listId: null, continuesFrom: null } : node.attrs;
        if (content !== node.content || attrs !== node.attrs) next = node.type.create(attrs, content, node.marks);
      }
      if (next !== node) changed = true;
      nodes.push(next);
    });
    return changed ? Fragment.fromArray(nodes) : fragment;
  };
  const content = map(slice.content);
  return content === slice.content ? slice : new Slice(content, slice.openStart, slice.openEnd);
}

interface PastedLine { column: number; kind: 'bullet' | 'check' | 'number'; checked?: boolean; text: string }

const PastedMarker = /^([ \t]*)(?:([•◦○▪■●*-])|([☐☑])|(\[ \]|\[x\]|\[X\]|\[\])|(?:(\d+|[ivxlcdm]+|[IVXLCDM]+|[A-Za-z]{1,3})[.)])|\((\d+|[ivxlcdm]+|[IVXLCDM]+|[A-Za-z]{1,3})\))(?:[ \t]+|$)(.*)$/;

/** One pasted line's indent column (a tab reaches the next multiple of 4) and list marker. */
function parsePastedLine(line: string): PastedLine | null {
  const match = PastedMarker.exec(line);
  if (!match) return null;
  let column = 0;
  for (const char of match[1]) column = char === '\t' ? column + 4 - (column % 4) : column + 1;
  const text = match[7] ?? '';
  if (match[2]) return { column, kind: 'bullet', text };
  if (match[3]) return { column, kind: 'check', checked: match[3] === '☑', text };
  if (match[4]) return { column, kind: 'check', checked: /x/i.test(match[4]), text };
  return { column, kind: 'number', text };
}

/**
 * Plain text pasted into a list (PasteText): every line becomes an item, blank lines too. When
 * every non-blank line starts with a list marker, the markers are dropped for the list's own and
 * their indentation becomes nesting (relative, up to level 8); a checklist takes their ticks. One
 * line with a number or letter stays as it is outside numbered lists. One undo step.
 */
export function pasteListText(editor: Editor, text: string): boolean {
  const { state } = editor;
  const { $from, from, to } = state.selection;
  const ref = itemAt($from);
  if (!ref) return false;
  let normalized = text.replace(/\r\n?/g, '\n');
  if (normalized.endsWith('\n')) normalized = normalized.slice(0, -1);
  const lines = normalized.split('\n');
  const parsed = lines.map(line => (line.trim() ? parsePastedLine(line) : null));
  const nonBlank = lines.filter(line => line.trim());
  let structured = nonBlank.length > 0 && lines.every((line, i) => !line.trim() || parsed[i]);
  const list = ref.list;
  if (structured && nonBlank.length === 1 && list.type.name !== 'orderedList' && parsed.find(Boolean)!.kind === 'number') structured = false;
  if (lines.length === 1 && !structured) return false;

  const schema = state.schema;
  const baseLevel = listLevel(state.doc, ref.listPos);
  const maxRelative = Math.max(0, MaxListLevel - baseLevel);
  const columns: number[] = [];
  let previous = 0;
  const items = lines.map((line, i) => {
    const info = parsed[i];
    if (!structured || !info) return { depth: structured ? previous : 0, text: structured ? '' : line, checked: undefined as boolean | undefined };
    while (columns.length && columns[columns.length - 1] > info.column) columns.pop();
    if (!columns.length || columns[columns.length - 1] < info.column) columns.push(info.column);
    const depth = i === 0 ? 0 : Math.min(maxRelative, previous + 1, columns.length - 1);
    previous = depth;
    return { depth, text: info.text, checked: list.type.name === 'taskList' ? info.checked : undefined };
  });

  const marks = $from.marks().filter(mark => mark.type.name !== 'link');
  const itemType = ref.item.type;
  const paragraph = (value: string) => schema.nodes.paragraph.create(null, value ? schema.text(value, marks) : null);
  const nestedAttrs = { ...(list.attrs.explicitStyle ? { listStyle: list.attrs.listStyle, explicitStyle: true } : {}) };
  interface Tree { line: typeof items[number]; children: Tree[] }
  const roots: Tree[] = [];
  const stack: Tree[] = [];
  for (const line of items) {
    const node: Tree = { line, children: [] };
    while (stack.length > line.depth) stack.pop();
    (stack.length ? stack[stack.length - 1].children : roots).push(node);
    stack.push(node);
  }
  const build = (tree: Tree): PMNode => itemType.create(
    itemType.name === 'taskItem' ? { checked: tree.line.checked ?? false } : null,
    [paragraph(tree.line.text), ...(tree.children.length ? [list.type.create(nestedAttrs, tree.children.map(build))] : [])],
  );
  const lastDepth = items[items.length - 1].depth;
  const slice = new Slice(Fragment.fromArray(roots.map(build)), 2, 2 + 2 * lastDepth);
  const atTextStart = $from.parentOffset === 0 && $from.index($from.depth - 1) === 0;
  const tr = state.tr.replace(from, to, slice);
  // The first line joins the caret's item; its tick only counts when pasted at the text start.
  if (items[0].checked !== undefined && atTextStart && ref.item.type.name === 'taskItem') {
    const item = tr.doc.nodeAt(ref.itemPos);
    if (item?.type.name === 'taskItem') tr.setNodeMarkup(ref.itemPos, undefined, { ...item.attrs, checked: items[0].checked });
  }
  editor.view.dispatch(tr.setMeta(FormattingStep, true).setMeta('uiEvent', 'paste').scrollIntoView());
  return true;
}
