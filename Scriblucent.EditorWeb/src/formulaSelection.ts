import { Extension } from '@tiptap/core';
import type { Node as PMNode } from '@tiptap/pm/model';
import { NodeSelection, Plugin, Selection, TextSelection } from '@tiptap/pm/state';
import type { EditorView } from '@tiptap/pm/view';
import { noteOptions } from './options';

interface Formula { pos: number; end: number; box: DOMRect; block: boolean }

function formulaAt(view: EditorView, target: EventTarget | null): Formula | null {
  const dom = target instanceof Element ? target.closest<HTMLElement>('.note-math:not(.editing)') : null;
  if (!dom || !view.dom.contains(dom)) return null;
  const pos = view.posAtDOM(dom, 0), node = view.state.doc.nodeAt(pos);
  // A formula in a note shown inside this one is not this note's.
  if (!node || view.nodeDOM(pos) !== dom) return null;
  return { pos, end: pos + node.nodeSize, box: (node.isBlock || dom.classList.contains('math-wide') ? dom : dom.querySelector('.katex') ?? dom).getBoundingClientRect(), block: node.isBlock };
}

/** The formula at a point; one on lines of its own also from beside it and from the gap over or under it. */
function formulaNear(view: EditorView, x: number, y: number): Formula | null {
  const hit = document.elementFromPoint(x, y);
  if (hit !== view.dom) return formulaAt(view, hit);
  const box = view.dom.getBoundingClientRect(), gap = 0.45 * noteOptions.fontSize * noteOptions.zoom;
  for (const step of [0, gap, -gap]) {
    const near = formulaAt(view, document.elementFromPoint(box.left + box.width / 2, y + step));
    if (near?.block) return near;
  }
  return null;
}

/** A place words can be chosen from: this one, or beside a formula on lines of its own the nearest that way.
 * With none that way (it is the first or the last of the note), the formula's own edge. */
function inText(doc: PMNode, pos: number, way: number) {
  const place = doc.resolve(pos);
  return place.parent.inlineContent ? place : Selection.findFrom(place, way, true)?.$head ?? place;
}

/** Chrome carries a selection through the hundreds of pieces a formula is drawn with, and loses it there. From
 * the first formula a drag meets, it is followed here: a formula is one letter, taken once its middle is passed,
 * and one on lines of its own as soon as it is touched. */
function followDrag(view: EditorView, down: MouseEvent, start: Formula | null) {
  const scroller = view.dom.parentElement!, cell = (target: EventTarget | null) => target instanceof Element ? target.closest('td, th') : null;
  const from = { x: down.clientX, y: down.clientY, cell: cell(down.target) };
  let at: { x: number; y: number } = from, anchor: number | null = null, top = 0, frame = 0;

  const extend = () => {
    const { doc, selection, tr } = view.state, edge = scroller.getBoundingClientRect();
    top = scroller.scrollTop;
    const y = Math.min(edge.bottom - 1, Math.max(edge.top, at.y));
    let x = Math.min(edge.right - 1, Math.max(edge.left, at.x));
    // The space beside the text belongs to the line it is beside.
    if (document.elementFromPoint(x, y) === view.dom) {
      const page = view.dom.getBoundingClientRect(), side = parseFloat(getComputedStyle(view.dom).paddingLeft) * noteOptions.zoom + 1;
      x = Math.min(page.right - side, Math.max(page.left + side, x));
    }
    const over = formulaNear(view, x, y);
    const past = over && (!over.block ? x > over.box.left + over.box.width / 2 : over.pos >= (start?.pos ?? anchor!) ? y > over.box.top : y > over.box.bottom);
    const head = over ? past ? over.end : over.pos : view.posAtCoords({ left: x, top: y })?.pos;
    if (head === undefined) return;
    const tail = start ? head > start.pos ? start.pos : start.end : anchor!, on = head >= tail ? 1 : -1;
    const fromPos = inText(doc, tail, -on), toPos = inText(doc, head, over ? past ? 1 : -1 : on);
    const next = start && over?.pos === start.pos ? NodeSelection.create(doc, start.pos)
      : !fromPos.parent.inlineContent && !toPos.parent.inlineContent && Math.abs(fromPos.pos - toPos.pos) === 1
        ? NodeSelection.create(doc, Math.min(fromPos.pos, toPos.pos))
        : new TextSelection(fromPos, toPos);
    if (!next.eq(selection)) view.dispatch(tr.setSelection(next));
  };
  // Chrome sets its own end anew in every frame of a drag that began in words: before the frame is drawn, ours stands again.
  const hold = () => {
    const { selection } = view.state, shown = getSelection();
    if (!(selection instanceof TextSelection) || !shown) return;
    const tail = view.domAtPos(selection.anchor), head = view.domAtPos(selection.head);
    if (shown.anchorNode !== tail.node || shown.anchorOffset !== tail.offset || shown.focusNode !== head.node || shown.focusOffset !== head.offset)
      shown.setBaseAndExtent(tail.node, tail.offset, head.node, head.offset);
  };
  const eachFrame = () => {
    if (view.isDestroyed) { stop(); return; }
    frame = requestAnimationFrame(eachFrame);
    // The page goes on under a pointer held above or below it; Chrome sees to that in a drag it began.
    const edge = scroller.getBoundingClientRect(), beyond = at.y < edge.top ? at.y - edge.top : Math.max(0, at.y - edge.bottom);
    if (start && beyond) scroller.scrollTop += Math.sign(beyond) * Math.min(40, 2 + Math.abs(beyond) / 5);
    if (scroller.scrollTop !== top) extend();
    hold();
  };
  const move = (event: MouseEvent) => {
    if (!(event.buttons & 1) || view.isDestroyed) { stop(); return; }
    // From one table cell into another, whole cells are chosen (the table's own part).
    if (from.cell && cell(event.target) !== from.cell) return;
    at = { x: event.clientX, y: event.clientY };
    if (anchor === null) {
      if (Math.hypot(at.x - from.x, at.y - from.y) < 4 || !start && !formulaNear(view, at.x, at.y)) return;
      // Where Chrome put the caret as the button went down.
      const caret = getSelection();
      if (!start && !view.dom.contains(caret?.anchorNode ?? null)) return;
      anchor = start?.pos ?? view.posAtDOM(caret!.anchorNode!, caret!.anchorOffset);
      document.addEventListener('selectionchange', ours, true);
      frame = requestAnimationFrame(eachFrame);
    }
    event.preventDefault();
    extend();
  };
  const ours = (event: Event) => event.stopImmediatePropagation();
  const blockDrag = (event: Event) => event.preventDefault();
  const stop = () => {
    if (anchor !== null && !view.isDestroyed) hold();
    cancelAnimationFrame(frame);
    document.removeEventListener('mousemove', move, true);
    document.removeEventListener('mouseup', stop, true);
    document.removeEventListener('selectionchange', ours, true);
    document.removeEventListener('dragstart', blockDrag, true);
  };
  document.addEventListener('mousemove', move, true);
  document.addEventListener('mouseup', stop, true);
  document.addEventListener('dragstart', blockDrag, true);
}

export const FormulaSelection = Extension.create({
  name: 'formulaSelection',
  // After the tables, which take a press in a cell first.
  priority: 1,
  addProseMirrorPlugins: () => [new Plugin({ props: { handleDOMEvents: {
    mousedown: (view, event) => {
      if (event.button || event.shiftKey || event.detail > 1 || view.dom.closest('.embed-frame')) return false;
      if (event.target instanceof Element && event.target.closest('.math-drag-handle')) return false;
      const start = formulaAt(view, event.target), { selection, tr, doc } = view.state;
      // Chosen words are carried away by a press on them, formulas among them too; a formula alone is chosen anew.
      const under = start?.pos ?? view.posAtCoords({ left: event.clientX, top: event.clientY })?.pos ?? -1;
      if (!selection.empty && !(start && selection instanceof NodeSelection) && under >= selection.from && under < selection.to) return false;
      followDrag(view, event, start);
      if (!start) return false;
      event.preventDefault();
      view.dispatch(tr.setSelection(NodeSelection.create(doc, start.pos)));
      view.focus();
      return true;
    },
  } } })],
});
