import type { Editor } from '@tiptap/core';
import type { Node as PMNode } from '@tiptap/pm/model';
import { goTo } from './anchors';
import { revealBlock } from './containers';
import { bottomAt, showMatch, type Match } from './find';

/**
 * A place in the note as the app knows it from the note's Markdown. Only letters and digits are
 * compared, so bold words, table cells and the marks of a list never stand in the way.
 */
export interface Place {
  /** What stands before it: the same words can stand in a note twice. */
  before: string;
  start: string;
  /** Where it ends, at or after its start. */
  end: string;
  /** A section with its heading, not one piece. */
  section: boolean;
  /** These very words, without the marks around them. */
  exact?: boolean;
}

const NoLetter = /[^\p{L}\p{N}]/gu;

/** The note's letters in one text, with where each stands. */
function letters(doc: PMNode) {
  let text = '';
  const from: number[] = [], to: number[] = [];
  const add = (letter: string, start: number, end: number) => {
    const lower = letter.toLowerCase();
    text += lower.length === 1 ? lower : letter;
    from.push(start); to.push(end);
  };
  doc.descendants((node, pos) => {
    if (node.isText) for (const found of node.text!.matchAll(/[\p{L}\p{N}]/gu)) { if (found[0].length === 1) add(found[0], pos + found.index, pos + found.index + 1); }
    // A formula and a callout's title are told by their letters too, and marked whole.
    else for (const letter of String(node.attrs.latex ?? node.attrs.title ?? '').replace(NoLetter, '')) if (letter.length === 1) add(letter, pos, pos + (node.isAtom ? node.nodeSize : 1));
  });
  return { text, from, to };
}

/** With the marks that open and close it: quotes, brackets, the full stop. */
function withEdges(doc: PMNode, { from, to }: Match): Match {
  const $from = doc.resolve(from), $to = doc.resolve(to);
  const words = (at: typeof $from, start: number, end: number) => at.parent.isTextblock
    ? at.parent.textBetween(start, end, undefined, node => node.type.name === 'hardBreak' ? '\n' : '\ufffc') : '';
  const lead = words($from, 0, $from.parentOffset), tail = words($to, $to.parentOffset, $to.parent.content.size);
  // Joined to the word before or after without a space, only what opens or closes is its own.
  const opening = /(?:(?<=^|\s)[^\s\p{L}\p{N}\ufffc]+|[\p{Ps}\p{Pi}¿¡]+)$/u.exec(lead)?.[0].length ?? 0;
  const closing = /^(?:[^\s\p{L}\p{N}\ufffc]+(?=\s|$)|[\p{Pe}\p{Pf}\p{Po}“]+)/u.exec(tail)?.[0].length ?? 0;
  return { from: from - opening, to: to + closing };
}

export function findPlace(doc: PMNode, { before, start, end, exact }: Place): Match | null {
  if (!start) return null;
  const { text, from, to } = letters(doc);
  let at = -1, fits = -1;
  // Of the same words more than once, those that what stands before them fits longest.
  for (let next = text.indexOf(start); next >= 0 && fits < before.length; next = text.indexOf(start, next + 1)) {
    let same = 0;
    while (same < before.length && same < next && text[next - 1 - same] === before[before.length - 1 - same]) same++;
    if (same > fits) { at = next; fits = same; }
  }
  if (at < 0) return null;
  const last = text.indexOf(end, end === start ? at : at + start.length);
  const words = { from: from[at], to: to[last < 0 ? at + start.length - 1 : last + end.length - 1] };
  return exact ? words : withEdges(doc, words);
}

/** So many letters tell where a long piece begins and ends. */
const Enough = 60;

/** The words chosen when they are what is pointed at, else the word there: for the same note open elsewhere. */
export function placeAt(doc: PMNode, pos: number, chosen: { from: number; to: number }): Place | null {
  const { text, from, to } = letters(doc);
  const isChosen = chosen.from < chosen.to && pos >= chosen.from && pos <= chosen.to;
  let at = to.findIndex(end => end > (isChosen ? chosen.from : pos));
  if (at < 0) return null;
  let end = at + 1;
  if (isChosen) while (end < text.length && from[end] < chosen.to) end++;
  else {
    while (at > 0 && to[at - 1] === from[at]) at--;
    while (end < text.length && to[end - 1] === from[end]) end++;
  }
  const words = text.slice(at, end), long = words.length > 2 * Enough;
  return { before: text.slice(Math.max(0, at - Enough), at), start: long ? words.slice(0, Enough) : words, end: long ? words.slice(-Enough) : words, section: false, exact: true };
}

/** Opens the place to be written in: the caret at its start, and marked until one goes on from there. */
export function goToPlace(editor: Editor, place: Place) {
  const match = findPlace(editor.state.doc, place);
  if (!match) return;
  goTo(editor, match.from);
  unmark = showMatch(editor, match, place.section);
}
let unmark: (() => void) | null = null;
for (const type of ['pointerdown', 'keydown']) window.addEventListener(type, () => { unmark?.(); unmark = null; }, { passive: true, capture: true });

/** The place shown last: it stays in sight as the page changes its size, until one reads on. */
let held: (() => void) | null = null;
window.addEventListener('resize', () => held?.());
for (const type of ['wheel', 'pointerdown', 'keydown']) window.addEventListener(type, () => { held = null; }, { passive: true, capture: true });

/** Marks the place and brings it into view; without one the note is shown from its start. */
export function showPlace(editor: Editor, scroller: HTMLElement, place: Place): boolean {
  const match = findPlace(editor.state.doc, place);
  showMatch(editor, match, place.section);
  held = null;
  if (!match) { scroller.scrollTop = 0; return !place.start; }
  const { node } = editor.view.domAtPos(match.from);
  revealBlock(node instanceof Element ? node : node.parentElement);
  held = () => {
    const view = scroller.getBoundingClientRect();
    // Clear of the veils at the ends (editor.css).
    const clear = Math.min(48, Math.max(12, view.height / 10));
    const top = editor.view.coordsAtPos(match.from).top - view.top;
    const bottom = bottomAt(editor.view, match.to) - view.top;
    // What is in sight already stays where it is; the rest comes a third down, to read what is around it.
    if (top < clear || bottom > view.height - clear) scroller.scrollTop += top - (place.section ? clear : view.height / 3);
  };
  held();
  return true;
}
