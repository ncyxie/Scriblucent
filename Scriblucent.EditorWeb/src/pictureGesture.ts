import type { Editor } from '@tiptap/core';
import type { Node as PMNode } from '@tiptap/pm/model';
import { NodeSelection } from '@tiptap/pm/state';
import { FormattingStep } from './paragraphs';
import { refreshImageWrap } from './imageWrap';
import { imageCommand } from './pictures';
import { noteOptions } from './options';
import { DropLine, placeDragCard } from './dropLine';
import { TextBlockSelector } from './textBlocks';
import { relayoutSpelling } from './spell';

/** Dragging a picture to move it, and its eight handles to resize it. */

/** What a gesture needs from the picture's view. */
export interface GestureHost {
  readonly editor: Editor;
  /** The picture's element and the box that holds the image and its caption. */
  readonly dom: HTMLElement;
  readonly box: HTMLElement;
  readonly caption: HTMLElement;
  node(): PMNode;
  getPos(): number | undefined;
  isDestroyed(): boolean;
  /** Shows a resize in progress without changing the document. */
  preview(node: PMNode): void;
  /** The gesture ended: show the document's picture again. */
  ended(): void;
  hideActions(): void;
  /** Wrap layout reads the positions from before the gesture until it ends. */
  freezeLayout(): void;
  releaseLayout(): void;
}

const DragThreshold = 4;
const EdgeScrollZone = 64;

/** The old editor's corner rule: the opposite corner stays fixed and the smaller axis wins. */
export function resizeImage(width: number, height: number, dx: number, dy: number, handle: string, locked: boolean, minimum: number) {
  let w = width + (handle.includes('L') ? -dx : handle.includes('R') ? dx : 0);
  let h = height + (handle.includes('T') ? -dy : handle.includes('B') ? dy : 0);
  if (locked) {
    let scale = handle.length === 2 ? Math.min(w / width, h / height) : handle === 'L' || handle === 'R' ? w / width : h / height;
    if (scale <= 0) scale = handle.length === 2 ? 1 : minimum / Math.min(width, height);
    scale = Math.max(minimum / Math.min(width, height), Math.min(2000 / Math.max(width, height), scale));
    w = width * scale;
    h = height * scale;
  } else {
    w = Math.max(minimum, Math.min(2000, w));
    h = Math.max(minimum, Math.min(2000, h));
  }
  return {
    width: w,
    height: h,
    dx: handle.includes('L') ? width - w : locked && ['T', 'B'].includes(handle) ? (width - w) / 2 : 0,
    dy: handle.includes('T') ? height - h : locked && ['L', 'R'].includes(handle) ? (height - h) / 2 : 0,
  };
}

/** Auto-scroll speed near an edge of the viewport, in pixels per 16 ms frame. */
function edgeScroll(distance: number) {
  const depth = Math.max(0, EdgeScrollZone - distance);
  return depth > 0 ? 4 + 44 * Math.min(1, depth / EdgeScrollZone) : 0;
}

/**
 * Moves the picture (handle '') or resizes it from a handle. The document changes once, when the
 * pointer is released; Escape, a lost pointer or a document change cancels. Returns the cancel.
 */
export function startPictureGesture(host: GestureHost, event: PointerEvent, handle = ''): (() => void) | null {
  if (!host.editor.isEditable || event.button !== 0 || event.target instanceof Element && event.target.closest('button')) return null;
  event.preventDefault();
  event.stopPropagation();
  const { editor, dom, box, caption } = host;
  const pos = host.getPos();
  if (pos === undefined) return null;
  editor.view.dispatch(editor.state.tr.setSelection(NodeSelection.create(editor.state.doc, pos)));

  const zoom = () => noteOptions.zoom;
  const initialDoc = editor.state.doc, startX = event.clientX, startY = event.clientY;
  const startRect = box.getBoundingClientRect();
  const grabX = (startX - startRect.left) / zoom(), grabY = (startY - startRect.top) / zoom();
  const start: Record<string, any> = { ...host.node().attrs, width: startRect.width / zoom(), height: startRect.height / zoom() };
  const target = event.currentTarget as HTMLElement;
  const viewport = editor.view.dom.parentElement!;
  const scrollStartY = viewport.scrollTop, scrollStartX = viewport.scrollLeft;
  let x = startX, y = startY, active = false, frame = 0, lastTime = 0;
  let size = { width: Number(start.width), height: Number(start.height), dx: 0, dy: 0 };
  let drop = pos;
  let ghost: HTMLElement | null = null;
  host.freezeLayout();

  // An inline picture moves as a compact lifted thumbnail beside the pointer, keeping the text and drop line clear.
  const showGhost = () => {
    if (!ghost) {
      ghost = document.createElement('span');
      ghost.className = 'drag-card picture-drag-ghost';
      const scale = Math.min(1, 76 / Math.max(1, start.width), 58 / Math.max(1, start.height));
      const w = Math.max(24, Math.round(start.width * scale));
      const h = Math.max(24, Math.round(start.height * scale));
      const copy = box.cloneNode(true) as HTMLElement;
      copy.querySelector('.picture-chrome')?.remove();
      copy.querySelector('.picture-caption')?.remove();
      copy.style.cssText = `display:block;position:relative;left:0;top:0;width:${w}px;height:${h}px;border-radius:10px;overflow:hidden;`;
      ghost.append(copy);
      document.body.append(ghost);
      box.style.opacity = '.25';
    }
    placeDragCard(ghost, x, y);
  };

  // A floating picture moves itself, relative to its paragraph.
  const project = () => {
    if (start.wrap === 'inline') return;
    const parent = dom.closest(TextBlockSelector)!.getBoundingClientRect();
    const left = handle ? startRect.left + size.dx * zoom() - (viewport.scrollLeft - scrollStartX) : x - grabX * zoom();
    const top = handle ? startRect.top + size.dy * zoom() - (viewport.scrollTop - scrollStartY) : y - grabY * zoom();
    box.style.left = `${(left - parent.left) / zoom()}px`;
    box.style.top = `${(top - parent.top) / zoom()}px`;
  };

  const marker = start.wrap === 'inline' && !handle ? new DropLine('picture-drop-marker') : null;
  try { target.setPointerCapture(event.pointerId); } catch { /* Synthetic probe events have no capture. */ }

  const tick = (time: number) => {
    if (host.isDestroyed() || editor.isDestroyed || editor.state.doc !== initialDoc) { finish(false); return; }
    const dt = Math.min(32, lastTime ? time - lastTime : 16);
    lastTime = time;
    const r = viewport.getBoundingClientRect();
    if (active) {
      const vertical = edgeScroll(Math.min(Math.max(0, y - r.top), Math.max(0, r.bottom - y)));
      if (vertical) viewport.scrollTop += (y < (r.top + r.bottom) / 2 ? -1 : 1) * vertical * dt / 16;
      const dx = (x - startX + viewport.scrollLeft - scrollStartX) / zoom(), dy = (y - startY + viewport.scrollTop - scrollStartY) / zoom();
      if (handle) {
        size = resizeImage(start.width, start.height, dx, dy, handle, start.lockAspect !== false, start.wrap === 'inline' ? 16 : 80);
        host.preview(host.node().type.create({ ...start, width: size.width, height: size.height,
          offsetX: (start.offsetX ?? 0) + size.dx, offsetY: (start.offsetY ?? 0) + size.dy }));
      } else {
        if (start.wrap === 'inline') showGhost();
        else project();
        // Find the text under the pointer, not the picture itself.
        const visibility = box.style.visibility;
        box.style.visibility = 'hidden';
        const hit = editor.view.posAtCoords({ left: Math.max(r.left + 1, Math.min(r.right - 2, x)), top: Math.max(r.top + 1, Math.min(r.bottom - 2, y)) });
        box.style.visibility = visibility;
        if (hit) {
          drop = start.wrap === 'inline' ? hit.pos : editor.state.doc.resolve(hit.pos).start();
          if (marker) {
            const rect = editor.view.coordsAtPos(drop);
            const h = Math.max(16, rect.bottom - rect.top);
            marker.show(drop, rect.left, rect.top + h / 2, h, false);
          }
        }
      }
      project();
      refreshImageWrap(editor.view, true);
      project();
    }
    frame = requestAnimationFrame(tick);
  };

  const move = (e: PointerEvent) => {
    x = e.clientX;
    y = e.clientY;
    if (!active && Math.hypot(x - startX, y - startY) >= DragThreshold) {
      active = true;
      dom.dataset.gesture = handle ? 'resize' : 'move';
      if (handle) dom.dataset.activeHandle = handle;
      document.body.classList.add('picture-gesture');
      host.hideActions();
    }
  };
  const key = (e: KeyboardEvent) => {
    if (e.key !== 'Escape') return;
    e.preventDefault();
    e.stopImmediatePropagation();
    finish(false);
  };
  const up = () => finish(true), abort = () => finish(false);

  /** A floating picture anchors to the paragraph its top edge (less the wrap gap) lands beside. */
  const floatingAnchor = () => {
    const hit = editor.view.domAtPos(Math.max(1, Math.min(drop, editor.state.doc.content.size - 1))).node;
    const scope = (hit instanceof Element ? hit : hit.parentElement)?.closest('td,th') ?? editor.view.dom;
    const paragraphs = Array.from(scope.querySelectorAll<HTMLElement>(TextBlockSelector)).filter(p => (p.closest('td,th') ?? editor.view.dom) === scope);
    if (!paragraphs.length) return drop;
    const above = start.caption?.position === 1 ? caption.getBoundingClientRect().height + 8 * zoom() : 0;
    const top = y - grabY * zoom() - (start.wrap === 'inFront' ? 0 : 24 * zoom()) - above;
    let lo = 0, hi = paragraphs.length;
    while (lo < hi) {
      const mid = (lo + hi) >>> 1;
      if (paragraphs[mid].getBoundingClientRect().top <= top) lo = mid + 1;
      else hi = mid;
    }
    return editor.view.posAtDOM(paragraphs[Math.max(0, lo - 1)], 0);
  };

  const commitMove = () => {
    if (start.wrap !== 'inline') drop = floatingAnchor();
    const tr = editor.state.tr;
    const $drop = tr.doc.resolve(drop);
    if (!$drop.parent.isTextblock || $drop.parent.type.name === 'codeBlock') return;
    const paragraph = editor.view.nodeDOM($drop.before()) as HTMLElement | null;
    const rect = paragraph?.getBoundingClientRect();
    const left = rect ? (x - rect.left) / zoom() - grabX : (start.offsetX ?? 0) + (x - startX) / zoom();
    const top = rect ? (y - rect.top) / zoom() - grabY : (start.offsetY ?? 0) + (y - startY + viewport.scrollTop - scrollStartY) / zoom();
    const side = left + start.width / 2 > (paragraph?.clientWidth ?? 600) / 2 ? 'right' : 'left';
    tr.delete(pos, pos + 1);
    const at = tr.mapping.map(drop);
    tr.insert(at, editor.schema.nodes.image.create({ ...start, offsetX: left, offsetY: top, side }, null, host.node().marks));
    tr.setSelection(NodeSelection.create(tr.doc, at));
    editor.view.dispatch(tr.setMeta(FormattingStep, true));
  };

  const finish = (commit: boolean) => {
    cancelAnimationFrame(frame);
    marker?.hide(true);
    ghost?.remove();
    box.style.opacity = '';
    host.releaseLayout();
    delete dom.dataset.gesture;
    delete dom.dataset.activeHandle;
    window.removeEventListener('pointermove', move, true);
    window.removeEventListener('pointerup', up, true);
    window.removeEventListener('pointercancel', abort, true);
    window.removeEventListener('blur', abort);
    window.removeEventListener('keydown', key, true);
    target.removeEventListener('lostpointercapture', abort);
    try { target.releasePointerCapture(event.pointerId); } catch { /* Already released. */ }
    box.style.transform = '';
    if (commit && active && !editor.isDestroyed && editor.state.doc === initialDoc) {
      if (handle) imageCommand(editor, 'update', { id: start.mediaId, attrs: { width: size.width, height: size.height,
        offsetX: (start.offsetX ?? 0) + size.dx, offsetY: (start.offsetY ?? 0) + size.dy } });
      else commitMove();
      relayoutSpelling(editor);
    }
    document.body.classList.remove('picture-gesture');
    host.ended();
  };

  window.addEventListener('pointermove', move, true);
  window.addEventListener('pointerup', up, true);
  window.addEventListener('pointercancel', abort, true);
  window.addEventListener('blur', abort);
  window.addEventListener('keydown', key, true);
  target.addEventListener('lostpointercapture', abort);
  frame = requestAnimationFrame(tick);
  return abort;
}
