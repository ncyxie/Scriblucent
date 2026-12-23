import { AllSelection, TextSelection } from '@tiptap/pm/state';
import type { EditorView } from '@tiptap/pm/view';

/** How many views of chosen text the browser keeps above and below the one shown while it moves. */
const KeptViews = 3;

/**
 * While the caret is in a note, the browser hands the note's whole text to Windows' text input after
 * every frame in which the note moved, and compares it there with the last one: in a very long note
 * more work than a frame has time for, with the wheel's own events waiting behind it. Of chosen text
 * it also measures every line, each frame. So while the note scrolls the browser's caret lies on a
 * spot beside the note (the caret one sees is the note's own, caret.ts), and of chosen text it holds
 * only the part around the view. All is back before a key, a click or a composition reaches the
 * note. The caret is moved, never removed: finding none, the browser puts one at the note's start.
 */
export function restingTextInput(view: () => EditorView | undefined, scroller: HTMLElement) {
  const spot = document.createElement('div');
  spot.className = 'caret-rest';
  spot.setAttribute('aria-hidden', 'true');
  spot.textContent = '\u200b';
  document.body.append(spot);
  let resting = false;
  /** The mouse is choosing text: the browser goes on from the selection it has. */
  let choosing = false;
  let placedAt = 0;
  let placed: Points | undefined;

  const place = (current: EditorView, points: Points) => {
    // The note's own selection is not what changes: its view does not listen, and takes this one as read.
    const { domObserver } = current as unknown as { domObserver: Record<'disconnectSelection' | 'setCurSelection' | 'connectSelection', () => void> };
    domObserver.disconnectSelection();
    getSelection()?.setBaseAndExtent(...points);
    placed = points;
    domObserver.setCurSelection();
    domObserver.connectSelection();
  };
  /** Where the note's selection lies in the page, as its view puts it there. */
  const chosen = (current: EditorView): Points => {
    const { anchor, head } = current.state.selection;
    const from = current.domAtPos(anchor, anchor ? -1 : 1), to = current.domAtPos(head, head ? -1 : 1);
    return [from.node, from.offset, to.node, to.offset];
  };
  const settle = (current: EditorView) => {
    placedAt = scroller.scrollTop;
    const { empty, anchor, head } = current.state.selection;
    const part = empty ? undefined : around(current.dom, scroller, chosen(current), head < anchor);
    place(current, part ?? [spot.firstChild!, 0, spot.firstChild!, 0]);
  };

  const rest = () => {
    const current = view(), selection = current?.state.selection;
    if (resting || choosing || !current?.hasFocus() || current.composing || !current.dom.contains(getSelection()?.anchorNode ?? null)) return;
    if (!selection!.empty && !(selection instanceof TextSelection || selection instanceof AllSelection)) return;
    resting = true;
    settle(current);
  };
  const wake = () => {
    if (!resting) return;
    resting = false;
    const current = view(), selection = getSelection();
    // Elsewhere by now: something else moved the caret meanwhile, and it stays there.
    if (!current?.hasFocus() || !selection || !placed
      || selection.anchorNode !== placed[0] || selection.anchorOffset !== placed[1] || selection.focusNode !== placed[2] || selection.focusOffset !== placed[3]) return;
    place(current, chosen(current));
  };
  scroller.addEventListener('scroll', () => {
    const current = view();
    if (resting && current?.hasFocus() && !current.state.selection.empty && Math.abs(scroller.scrollTop - placedAt) > (KeptViews - 1) * scroller.clientHeight) settle(current);
  }, { passive: true });
  for (const type of ['keydown', 'pointerdown', 'compositionstart', 'beforeinput', 'copy', 'cut', 'paste', 'contextmenu'])
    document.addEventListener(type, wake, true);
  document.addEventListener('pointerdown', event => { choosing = !!view()?.dom.contains(event.target as Node); }, true);
  for (const type of ['pointerup', 'pointercancel', 'dragend']) document.addEventListener(type, () => { choosing = false; }, true);
  return { rest, wake };
}

export type RestingTextInput = ReturnType<typeof restingTextInput>;

type Points = [Node, number, Node, number];

/** The part of a selection a few views around the shown one, or nothing where none of it is there. */
function around(note: HTMLElement, scroller: HTMLElement, [anchorNode, anchorOffset, headNode, headOffset]: Points, backward: boolean): Points | undefined {
  const box = scroller.getBoundingClientRect(), spare = KeptViews * scroller.clientHeight;
  const part = document.createRange(), near = document.createRange();
  if (backward) { part.setStart(headNode, headOffset); part.setEnd(anchorNode, anchorOffset); }
  else { part.setStart(anchorNode, anchorOffset); part.setEnd(headNode, headOffset); }
  near.setStart(...blockAt(note, box.top - spare, false));
  near.setEnd(...blockAt(note, box.bottom + spare, true));
  if (part.compareBoundaryPoints(Range.START_TO_START, near) < 0) part.setStart(near.startContainer, near.startOffset);
  if (part.compareBoundaryPoints(Range.END_TO_END, near) > 0) part.setEnd(near.endContainer, near.endOffset);
  if (part.collapsed) return undefined;
  const start: [Node, number] = [part.startContainer, part.startOffset], end: [Node, number] = [part.endContainer, part.endOffset];
  return backward ? [...end, ...start] : [...start, ...end];
}

/** The place before (or after) the block at a height of the page; in a long list, the item there. */
function blockAt(parent: Element, y: number, after: boolean): [Node, number] {
  const blocks = parent.children;
  let low = 0, high = blocks.length - 1;
  while (low < high) {
    const middle = (low + high) >> 1;
    if (blocks[middle].getBoundingClientRect().bottom < y) low = middle + 1; else high = middle;
  }
  const block = blocks[low];
  if (!block) return [parent, 0];
  if (block.matches('ul, ol') && block.getBoundingClientRect().top < y && block.getBoundingClientRect().bottom > y) return blockAt(block, y, after);
  return [parent, Array.prototype.indexOf.call(parent.childNodes, block) + (after ? 1 : 0)];
}
