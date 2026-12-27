import type { Editor } from '@tiptap/core';
import { Fragment, type Node as PMNode } from '@tiptap/pm/model';
import { TextSelection } from '@tiptap/pm/state';
import { Transform } from '@tiptap/pm/transform';
import { FormattingStep } from './paragraphs';
import { blockText } from './text';
import { visiblePositions } from './viewport';
import { revealBlock } from './containers';

/**
 * Find and replace with the old editor's rules (PerformFind, PerformReplace, PerformReplaceAll):
 * plain ordinal matching, case-sensitive or not, not overlapping, whole words bounded by
 * anything but letters, digits and '_'. A match never crosses a paragraph or a line break.
 * Matches are drawn as tiles on a layer behind the text, near the viewport only, so a common word
 * on a long note costs no document change and scrolling repaints nothing.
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

interface FindState { query: FindQuery; doc: PMNode; matches: Match[]; active: number; place?: 'piece' | 'section' }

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
    const dom = editor.view.domAtPos(match.from).node;
    revealBlock(dom instanceof Element ? dom : dom.parentElement);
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
  const inBlock = (block: PMNode, start: number, list: Match[]): PMNode => {
    const transform = new Transform(schema.topNodeType.create(null, block));
    for (let i = list.length - 1; i >= 0; i--) {
      const from = list[i].from - start;
      const to = list[i].to - start;
      // The replacement takes the formatting where the match started, as TextRange.Text did.
      const marks = transform.doc.resolve(from + 1).marks();
      transform.replaceWith(from, to, text ? schema.text(text, marks) : Fragment.empty);
    }
    return transform.doc.firstChild!;
  };
  // The matches are in the note's order, so one walk of the note meets them all.
  let next = 0;
  const replace = (node: PMNode, contentStart: number): PMNode => {
    let changed = false;
    const children: PMNode[] = [];
    node.forEach((child, offset) => {
      const pos = contentStart + offset;
      let replaced = child;
      if (child.isTextblock) {
        const first = next;
        while (next < matches.length && matches[next].from < pos + child.nodeSize) next++;
        if (next > first) replaced = inBlock(child, pos, matches.slice(first, next));
      } else if (!child.isLeaf) replaced = replace(child, pos + 1);
      if (replaced !== child) changed = true;
      children.push(replaced);
    });
    return changed ? node.copy(Fragment.fromArray(children)) : node;
  };
  const rebuilt = replace(doc, 0);
  const { anchor } = editor.state.selection;
  const tr = editor.state.tr.replaceWith(0, doc.content.size, rebuilt.content);
  tr.setSelection(TextSelection.near(tr.doc.resolve(Math.min(anchor, tr.doc.content.size))));
  editor.view.dispatch(tr.setMeta(FormattingStep, true));
  return matches.length;
}

/** Marks one place of the note; a whole section as one field behind its lines. Returns what takes the mark away. */
export function showMatch(editor: Editor, match: Match | null, section: boolean): () => void {
  clearFind();
  if (!match) return () => {};
  state = { query: { query: '', matchCase: false, wholeWord: false }, doc: editor.state.doc, matches: [match], active: 0, place: section ? 'section' : 'piece' };
  paint(editor);
  const own = state;
  return () => { if (state === own) clearFind(); };
}

export function clearFind() {
  state = null;
  painted = null;
  findLayer?.replaceChildren();
}

/**
 * The matches are drawn on a layer of their own behind the text, as the old editor's find tiles
 * were: painting them as part of the text made every frame of a scroll repaint the note.
 */
let findLayer: HTMLDivElement | null = null;
function layerFor(editor: Editor): HTMLDivElement | null {
  const host = editor.view.dom.parentElement;
  if (!host) return null;
  if (!findLayer || findLayer.parentElement !== host) {
    findLayer?.remove();
    findLayer = document.createElement('div');
    findLayer.className = 'find-layer';
    findLayer.setAttribute('aria-hidden', 'true');
    host.insertBefore(findLayer, editor.view.dom);
    // Rewrapping (a resize, zoom or font change) moves the text under the tiles.
    if (typeof ResizeObserver !== 'undefined') {
      new ResizeObserver(() => { if (state && !editor.isDestroyed) paint(editor); }).observe(editor.view.dom);
    }
  }
  return findLayer;
}

function findLastIndex<T>(items: T[], test: (item: T) => boolean): number {
  for (let i = items.length - 1; i >= 0; i--) if (test(items[i])) return i;
  return -1;
}

/** The table row whose words these all are: it is marked as one, not cell by cell. */
function wholeRow(view: Editor['view'], { from, to }: Match): Element | null {
  const $from = view.state.doc.resolve(from);
  for (let depth = $from.depth; depth > 0; depth--) {
    if ($from.node(depth).type.name !== 'tableRow') continue;
    const start = $from.start(depth), end = $from.end(depth), row = view.nodeDOM($from.before(depth));
    const isEmpty = (a: number, b: number) => !/[\p{L}\p{N}]/u.test(view.state.doc.textBetween(a, b, ' '));
    return to <= end && isEmpty(start, from) && isEmpty(to, end) && row instanceof Element ? row : null;
  }
  return null;
}

/** How far down the page a position reaches; in a folded section, as far as what shows of that. */
export function bottomAt(view: Editor['view'], pos: number): number {
  const { node } = view.domAtPos(pos);
  let shown: Element | null = null;
  for (let at = node instanceof Element ? node : node.parentElement; at && at !== view.dom; at = at.parentElement) if (at.matches('.note-toggle.folded')) shown = at;
  return shown ? shown.getBoundingClientRect().bottom : view.coordsAtPos(pos).bottom;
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
    // Drawn again once scrolling settles: the highlights reach a few screens past the view, and
    // drawing them during a scroll repainted the note under it.
    let settle = 0;
    window.addEventListener('scroll', () => {
      if (!paintedEditor || paintedEditor.isDestroyed || !state) return;
      clearTimeout(settle);
      settle = window.setTimeout(() => { if (paintedEditor && !paintedEditor.isDestroyed) refreshFindHighlights(paintedEditor); }, 150);
    }, { passive: true, capture: true });
  }
  requestAnimationFrame(() => {
    paintQueued = false;
    const layer = layerFor(editor);
    if (!state || !layer || editor.isDestroyed) return;
    const { view } = editor;
    // The visible text and a few screens either side of it.
    const { from: first, to: last } = visiblePositions(view);
    if (painted && painted.state === state && painted.active === state.active && first >= painted.from && last <= painted.to) return;
    const from = first - 3000;
    const to = last + 3000;
    painted = { from: from + 1500, to: to - 1500, state, active: state.active };
    const host = layer.parentElement!;
    const box = host.getBoundingClientRect();
    const left = host.scrollLeft - box.left;
    const top = host.scrollTop - box.top;
    const fragment = document.createDocumentFragment();
    const { matches, active, place } = state;
    if (place === 'section') {
      const text = view.dom.getBoundingClientRect();
      const start = view.coordsAtPos(matches[0].from).top + top;
      const tile = document.createElement('div');
      tile.className = 'active place section';
      tile.style.cssText = `left:${text.left + left}px;top:${start}px;width:${text.width}px;height:${bottomAt(view, matches[0].to) + top - start}px`;
      layer.replaceChildren(tile);
      return;
    }
    const row = place && wholeRow(view, matches[0]);
    if (row) {
      const rect = row.getBoundingClientRect(), tile = document.createElement('div');
      tile.className = 'active place row';
      tile.style.cssText = `left:${rect.left + left}px;top:${rect.top + top}px;width:${rect.width}px;height:${rect.height}px`;
      layer.replaceChildren(tile);
      return;
    }
    let lo = 0;
    let hi = matches.length;
    while (lo < hi) { const mid = (lo + hi) >> 1; if (matches[mid].to < from) lo = mid + 1; else hi = mid; }
    for (let i = lo; i < matches.length && matches[i].from <= to; i++) {
      const range = document.createRange();
      try {
        const start = view.domAtPos(matches[i].from);
        const end = view.domAtPos(matches[i].to);
        range.setStart(start.node, start.offset);
        range.setEnd(end.node, end.offset);
      } catch {
        continue;
      }
      for (const rect of range.getClientRects()) {
        if (rect.width < 0.5) continue;
        const tile = document.createElement('div');
        if (i === active) tile.className = place ? 'active place' : 'active';
        tile.style.cssText = `left:${rect.left + left}px;top:${rect.top + top}px;width:${rect.width}px;height:${rect.height}px`;
        fragment.appendChild(tile);
      }
    }
    layer.replaceChildren(fragment);
  });
}
