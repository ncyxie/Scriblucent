import type { Editor } from '@tiptap/core';
import { Fragment, type Node as PMNode } from '@tiptap/pm/model';
import { TextSelection } from '@tiptap/pm/state';
import { Transform } from '@tiptap/pm/transform';
import { FormattingStep } from './paragraphs';
import { blockText } from './text';
import { visiblePositions } from './viewport';

/**
 * Find and replace with the old editor's rules (PerformFind, PerformReplace, PerformReplaceAll):
 * plain ordinal matching, case-sensitive or not, not overlapping, whole words bounded by
 * anything but letters, digits and '_'. A match never crosses a paragraph or a line break.
 * Matches are highlighted with the CSS Custom Highlight API near the viewport only, so a common
 * word on a long note costs no document change and little drawing.
 */

export interface FindQuery { query: string; matchCase: boolean; wholeWord: boolean }
export interface Match { from: number; to: number }

const WordChar = /[\p{L}\p{N}_]/u;

/** Case folding that keeps every character in place (ordinal ignore-case, no length change). */
function fold(text: string): string {
  let result = '';
  for (const char of text) {
    const lower = char.toLowerCase();
    result += lower.length === char.length ? lower : char;
  }
  return result;
}

const folded = new WeakMap<PMNode, string>();
function foldedText(block: PMNode): string {
  let text = folded.get(block);
  if (text === undefined) { text = fold(blockText(block)); folded.set(block, text); }
  return text;
}

export function findMatches(doc: PMNode, { query, matchCase, wholeWord }: FindQuery): Match[] {
  const matches: Match[] = [];
  if (!query) return matches;
  const needle = matchCase ? query : fold(query);
  doc.descendants((node, pos) => {
    if (!node.isTextblock) return true;
    const text = matchCase ? blockText(node) : foldedText(node);
    for (let index = text.indexOf(needle); index >= 0; index = text.indexOf(needle, index + needle.length)) {
      if (wholeWord && (WordChar.test(text[index - 1] ?? '') || WordChar.test(text[index + needle.length] ?? ''))) continue;
      // Every inline leaf is one character, so offsets are positions in the block.
      matches.push({ from: pos + 1 + index, to: pos + 1 + index + needle.length });
    }
    return false;
  });
  return matches;
}

interface FindState { query: FindQuery; doc: PMNode; matches: Match[]; active: number }

let state: FindState | null = null;
let paintQueued = false;
let scrollListening = false;
/** The positions the current highlights cover; scrolling within them repaints nothing. */
let painted: { from: number; to: number; state: FindState; active: number } | null = null;
let paintedEditor: Editor | null = null;

function current(editor: Editor, query?: FindQuery): FindState | null {
  const wanted = query ?? state?.query;
  if (!wanted) return null;
  const doc = editor.state.doc;
  if (!state || state.doc !== doc || (query && (query.query !== state.query.query || query.matchCase !== state.query.matchCase || query.wholeWord !== state.query.wholeWord))) {
    state = { query: wanted, doc, matches: findMatches(doc, wanted), active: -1 };
  }
  return state;
}

/** Counts and highlights the matches (the bar's live search). */
export function find(editor: Editor, query: FindQuery): number {
  const found = current(editor, query)!;
  found.active = -1;
  paint(editor);
  return found.matches.length;
}

/** Next or previous match from the selection, wrapping when asked; selects and shows it. */
export function findStep(editor: Editor, query: FindQuery, direction: 1 | -1, wrap: boolean, highlight: boolean) {
  const found = current(editor, query)!;
  const { from, to } = editor.state.selection;
  const { matches } = found;
  let index = direction > 0 ? matches.findIndex(match => match.from >= to) : findLastIndex(matches, match => match.from < from);
  let wrapped = false;
  if (index < 0 && wrap && matches.length) {
    index = direction > 0 ? 0 : matches.length - 1;
    wrapped = true;
  }
  if (index >= 0) {
    const match = matches[index];
    editor.view.dispatch(editor.state.tr.setSelection(TextSelection.create(editor.state.doc, match.from, match.to)).scrollIntoView());
    found.doc = editor.state.doc;
  }
  found.active = highlight ? index : -1;
  if (highlight) paint(editor);
  return { found: index >= 0, index, count: matches.length, wrapped };
}

/** Replaces the selection when it is exactly a match; the selection does not move on. */
export function replaceMatch(editor: Editor, query: FindQuery, text: string): boolean {
  const found = current(editor, query)!;
  const { from, to } = editor.state.selection;
  if (!found.matches.some(match => match.from === from && match.to === to)) return false;
  const tr = editor.state.tr;
  if (text) tr.insertText(text, from, to); else tr.delete(from, to);
  tr.setSelection(TextSelection.create(tr.doc, from + text.length));
  editor.view.dispatch(tr.setMeta(FormattingStep, true).scrollIntoView());
  return true;
}

/**
 * Replaces every match as one undo step. Each changed paragraph is rebuilt on its own and the
 * note is replaced once: one step per match would copy the note's block list each time, which
 * is quadratic on a long note with a common word.
 */
export function replaceAll(editor: Editor, query: FindQuery, text: string): number {
  const found = current(editor, query)!;
  const { matches } = found;
  if (!matches.length) return 0;
  const { doc, schema } = editor.state;
  const byBlock = new Map<number, Match[]>();
  for (const match of matches) {
    const start = doc.resolve(match.from).before();
    const list = byBlock.get(start);
    if (list) list.push(match); else byBlock.set(start, [match]);
  }
  const rebuilt = new Map<number, PMNode>();
  for (const [start, list] of byBlock) {
    const block = doc.nodeAt(start)!;
    const transform = new Transform(schema.topNodeType.create(null, block));
    for (let i = list.length - 1; i >= 0; i--) {
      const from = list[i].from - start;
      const to = list[i].to - start;
      // The replacement takes the formatting where the match started, as TextRange.Text did.
      const marks = transform.doc.resolve(from + 1).marks();
      transform.replaceWith(from, to, text ? schema.text(text, marks) : Fragment.empty);
    }
    rebuilt.set(start, transform.doc.firstChild!);
  }
  const replace = (node: PMNode, offset: number): PMNode => {
    let changed = false;
    const children: PMNode[] = [];
    node.forEach((child, childOffset) => {
      const pos = offset + childOffset;
      let next = child;
      if (rebuilt.has(pos)) next = rebuilt.get(pos)!;
      else if (!child.isTextblock && !child.isLeaf && [...rebuilt.keys()].some(key => key > pos && key < pos + child.nodeSize)) next = replace(child, pos + 1);
      if (next !== child) changed = true;
      children.push(next);
    });
    return changed ? node.copy(Fragment.fromArray(children)) : node;
  };
  const next = replace(doc, 0);
  const { anchor } = editor.state.selection;
  const tr = editor.state.tr.replaceWith(0, doc.content.size, next.content);
  tr.setSelection(TextSelection.near(tr.doc.resolve(Math.min(anchor, tr.doc.content.size))));
  editor.view.dispatch(tr.setMeta(FormattingStep, true));
  return matches.length;
}

export function clearFind() {
  state = null;
  painted = null;
  const highlights = (globalThis as { CSS?: { highlights?: Map<string, unknown> } }).CSS?.highlights;
  highlights?.delete('find');
  highlights?.delete('find-active');
}

function findLastIndex<T>(items: T[], test: (item: T) => boolean): number {
  for (let i = items.length - 1; i >= 0; i--) if (test(items[i])) return i;
  return -1;
}

/** Repaints after the document or the scroll position changes, while a search is shown. */
export function refreshFindHighlights(editor: Editor) {
  if (!state) return;
  // Edits move the matches; the bar re-runs the search shortly after (150 ms), as before.
  if (state.doc !== editor.state.doc) {
    clearFind();
    return;
  }
  paint(editor, false);
}

function paint(editor: Editor, force = true) {
  if (force) painted = null;
  paintedEditor = editor;
  if (paintQueued) return;
  paintQueued = true;
  if (!scrollListening) {
    scrollListening = true;
    // The viewport is looked up (a hit test) only once the text has moved half a screen; the
    // highlights reach well past the screen, so they are there as the text scrolls in.
    let checkedAt = Number.NaN;
    window.addEventListener('scroll', event => {
      if (!paintedEditor || paintedEditor.isDestroyed || !state) return;
      const scroller = event.target instanceof Element ? event.target : document.scrollingElement;
      const top = scroller?.scrollTop ?? 0;
      if (Math.abs(top - checkedAt) < window.innerHeight / 2) return;
      checkedAt = top;
      refreshFindHighlights(paintedEditor);
    }, { passive: true, capture: true });
  }
  requestAnimationFrame(() => {
    paintQueued = false;
    const css = (globalThis as { CSS?: { highlights?: Map<string, unknown> } }).CSS;
    const HighlightType = (globalThis as { Highlight?: new (...ranges: Range[]) => unknown }).Highlight;
    if (!state || !css?.highlights || !HighlightType) return;
    const { view } = editor;
    // The visible text and about a screen either side of it.
    const { from: first, to: last } = visiblePositions(view);
    if (painted && painted.state === state && painted.active === state.active && first >= painted.from && last <= painted.to) return;
    const from = first - 3000;
    const to = last + 3000;
    painted = { from: from + 1500, to: to - 1500, state, active: state.active };
    const ranges: Range[] = [];
    let activeRange: Range | null = null;
    const { matches, active } = state;
    let lo = 0;
    let hi = matches.length;
    while (lo < hi) { const mid = (lo + hi) >> 1; if (matches[mid].to < from) lo = mid + 1; else hi = mid; }
    for (let i = lo; i < matches.length && matches[i].from <= to; i++) {
      const start = view.domAtPos(matches[i].from);
      const end = view.domAtPos(matches[i].to);
      const range = document.createRange();
      try {
        range.setStart(start.node, start.offset);
        range.setEnd(end.node, end.offset);
      } catch {
        continue;
      }
      if (i === active) activeRange = range; else ranges.push(range);
    }
    css.highlights.set('find', new HighlightType(...ranges));
    if (activeRange) css.highlights.set('find-active', new HighlightType(activeRange));
    else css.highlights.delete('find-active');
  });
}
