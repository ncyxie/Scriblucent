import { NodeSelection } from '@tiptap/pm/state';
import type { EditorView } from '@tiptap/pm/view';
import { noteOptions } from './options';
import { FormattingStep } from './paragraphs';

/**
 * The one line that shows where something carried will land in a note, matching the dashboard's
 * DropLine (Scriblucent/Controls/DropLine.cs): a 4 px rounded accent bar with a soft 3 px edge
 * that grows in from 40%, glides to the next gap, and fades out. Moved by transforms and opacity alone.
 */

const Thickness = 4;
const GrowFrom = 0.4;
const InMs = 160;
const ExitMs = 120;
const Ease = 'cubic-bezier(0.215, 0.61, 0.355, 1)';

const reduced = () => document.body.classList.contains('reduced-motion');

/** Shared 6-dot Lucide GripVertical icon used on draggable blocks (formulas, attachments, embedded notes). */
export const GripIcon = '<svg viewBox="0 0 24 24" aria-hidden="true"><circle cx="9" cy="5" r="1.5" fill="currentColor" stroke="none"/><circle cx="15" cy="5" r="1.5" fill="currentColor" stroke="none"/><circle cx="9" cy="12" r="1.5" fill="currentColor" stroke="none"/><circle cx="15" cy="12" r="1.5" fill="currentColor" stroke="none"/><circle cx="9" cy="19" r="1.5" fill="currentColor" stroke="none"/><circle cx="15" cy="19" r="1.5" fill="currentColor" stroke="none"/></svg>';

export interface BlockDropTarget { pos: number; left: number; width: number; top: number; height: number }

const BlockDropContainers = new Set(['doc', 'callout', 'toggleBody', 'column', 'blockquote', 'listItem', 'taskItem', 'tableCell', 'tableHeader']);

export class DropLine {
  readonly element: HTMLDivElement;
  private readonly extraClasses: string[];
  private place: string | number | null = null;
  private shown = false;
  private horizontal = true;
  private cx = 0;
  private cy = 0;
  private length = 0;
  private anim: Animation | null = null;

  constructor(extraClass = '') {
    this.extraClasses = extraClass.split(/\s+/).filter(Boolean);
    const el = document.createElement('div');
    el.className = ['drop-line', ...this.extraClasses].join(' ');
    el.hidden = true;
    document.body.append(el);
    this.element = el;
  }

  /** Shows the line centred at (cx, cy) with the given length, or glides it there. */
  show(place: string | number, cx: number, cy: number, length: number, horizontal: boolean) {
    if (length <= 0) { this.hide(); return; }
    const same = this.place === place;
    if (this.shown && same && Math.abs(cx - this.cx) < 0.5 && Math.abs(cy - this.cy) < 0.5 && Math.abs(length - this.length) < 0.5 && horizontal === this.horizontal) return;
    // Glides along its row or between blocks; jumping to another text line grows in fresh instead of flying across words.
    const glides = this.shown && horizontal === this.horizontal && (same || horizontal || Math.abs(cy - this.cy) < 1);
    const prev = this.currentState();
    this.anim?.cancel();
    this.anim = null;

    this.place = place;
    this.shown = true;
    this.cx = cx;
    this.cy = cy;
    this.length = length;
    this.horizontal = horizontal;

    const el = this.element;
    el.hidden = false;
    el.classList.toggle('horizontal', horizontal);
    el.classList.toggle('vertical', !horizontal);
    const w = horizontal ? length : Thickness;
    const h = horizontal ? Thickness : length;
    el.style.width = `${w}px`;
    el.style.height = `${h}px`;

    const toTransform = this.transform(cx, cy, 1);
    if (reduced() || (glides && same)) {
      el.style.transform = toTransform;
      el.style.opacity = '1';
      return;
    }

    const fromTransform = glides && prev
      ? this.transform(prev.cx, prev.cy, Math.max(0.1, prev.length / length))
      : this.transform(cx, cy, GrowFrom);
    const fromOpacity = glides && prev ? prev.opacity : 0;

    el.style.transform = toTransform;
    el.style.opacity = '1';
    if (typeof el.animate === 'function') {
      this.anim = el.animate(
        [{ transform: fromTransform, opacity: fromOpacity }, { transform: toTransform, opacity: 1 }],
        { duration: InMs, easing: Ease },
      );
      this.anim.onfinish = () => { this.anim = null; };
    }
  }

  /** Fades out and optionally removes the element from the DOM. */
  hide(remove = false) {
    const el = this.element;
    if (remove && this.extraClasses.length) el.classList.remove(...this.extraClasses);
    if (!this.shown) {
      if (remove) this.destroy();
      return;
    }
    this.shown = false;
    this.place = null;
    const prev = this.currentState();
    this.anim?.cancel();
    this.anim = null;
    if (reduced() || typeof el.animate !== 'function') {
      el.hidden = true;
      if (remove) el.remove();
      return;
    }
    const startOpacity = prev ? prev.opacity : 1;
    el.style.opacity = '0';
    const anim = el.animate([{ opacity: startOpacity }, { opacity: 0 }], { duration: ExitMs, easing: Ease });
    this.anim = anim;
    anim.onfinish = () => {
      if (this.anim === anim) this.anim = null;
      if (!this.shown) {
        el.hidden = true;
        if (remove) el.remove();
      }
    };
  }

  destroy() {
    this.shown = false;
    this.place = null;
    this.anim?.cancel();
    this.anim = null;
    this.element.remove();
  }

  private transform(cx: number, cy: number, scale: number) {
    const x = cx - (this.horizontal ? this.length : Thickness) / 2;
    const y = cy - (this.horizontal ? Thickness : this.length) / 2;
    return this.horizontal
      ? `translate3d(${x}px, ${y}px, 0) scaleX(${scale})`
      : `translate3d(${x}px, ${y}px, 0) scaleY(${scale})`;
  }

  private currentState(): { cx: number; cy: number; length: number; opacity: number } | null {
    if (!this.shown || this.element.hidden) return null;
    const style = getComputedStyle(this.element);
    const opacity = parseFloat(style.opacity);
    const rect = this.element.getBoundingClientRect();
    const cx = rect.width || rect.height ? rect.left + rect.width / 2 : this.cx;
    const cy = rect.width || rect.height ? rect.top + rect.height / 2 : this.cy;
    const length = (this.horizontal ? rect.width : rect.height) || this.length;
    return { cx, cy, length, opacity: Number.isFinite(opacity) ? opacity : 1 };
  }
}

/** Positions a lifted floating drag card beside the pointer while keeping it inside the viewport. */
export function placeDragCard(card: HTMLElement, x: number, y: number) {
  const pad = 14;
  const maxX = Math.max(8, window.innerWidth - card.offsetWidth - 8);
  const maxY = Math.max(8, window.innerHeight - card.offsetHeight - 8);
  card.style.left = `${Math.min(maxX, x + pad)}px`;
  card.style.top = `${Math.min(maxY, y + pad)}px`;
}

/** Builds a lifted drag preview card matching the dashboard's ItemReorderPreview: Raised card material,
 * 14 px corners, AccentRimBrush border, 20 px icon, SemiBold title, and optional secondary subtitle. */
export function createDragCard(icon: Element, title: string, subtitle?: string): HTMLDivElement {
  const card = document.createElement('div');
  card.className = 'drag-card';
  const glyph = icon.cloneNode(true) as Element;
  glyph.classList.add('drag-card-icon');
  const text = document.createElement('div');
  text.className = 'drag-card-text';
  const heading = document.createElement('div');
  heading.className = 'drag-card-title';
  heading.textContent = title;
  text.append(heading);
  if (subtitle) {
    const sub = document.createElement('div');
    sub.className = 'drag-card-sub';
    sub.textContent = subtitle;
    text.append(sub);
  }
  card.append(glyph, text);
  return card;
}

/** Creates the quiet 6-dot drag handle button shared by attachments and embedded notes. */
export function createBlockDragHandle(): HTMLButtonElement {
  const handle = document.createElement('button');
  handle.type = 'button';
  handle.tabIndex = -1;
  handle.className = 'block-drag-handle';
  handle.contentEditable = 'false';
  const label = noteOptions.menuStrings?.dragFormula ?? 'Drag to move';
  handle.title = label;
  handle.setAttribute('aria-label', label);
  handle.innerHTML = GripIcon;
  return handle;
}

/** Finds the nearest valid block boundary under (x, y) for moving a block atom node. */
export function blockDropTarget(view: EditorView, nodeTypeName: string, x: number, y: number): BlockDropTarget | null {
  const { doc, schema } = view.state, blockType = schema.nodes[nodeTypeName];
  if (!blockType) return null;
  const page = view.dom.getBoundingClientRect(), side = parseFloat(getComputedStyle(view.dom).paddingLeft) * noteOptions.zoom + 1;
  const probeX = Math.min(page.right - side, Math.max(page.left + side, x));
  const hit = view.posAtCoords({ left: probeX, top: y });
  let depth = 0, parent = doc, contentStart = 0;
  if (hit) {
    const $pos = doc.resolve(hit.pos);
    for (let d = $pos.depth; d > 0; d--) {
      if (BlockDropContainers.has($pos.node(d).type.name)) { depth = d; parent = $pos.node(d); contentStart = $pos.start(d); break; }
    }
  }
  let best: BlockDropTarget | null = null, bestDistance = Infinity;
  let offset = 0;
  for (let i = 0; i < parent.childCount; i++) {
    const child = parent.child(i), childPos = contentStart + offset;
    offset += child.nodeSize;
    if (child.type.name === 'footnotes') continue;
    const dom = view.nodeDOM(childPos);
    if (!(dom instanceof HTMLElement)) continue;
    const rect = dom.getBoundingClientRect();
    const mid = (rect.top + rect.bottom) / 2;
    const before = y < mid;
    const index = before ? i : i + 1;
    if (!parent.canReplaceWith(index, index, blockType)) continue;
    const lineY = before ? rect.top - 2 : rect.bottom + 2;
    const dist = Math.abs(y - mid);
    if (dist < bestDistance) {
      bestDistance = dist;
      best = { pos: before ? childPos : childPos + child.nodeSize, left: rect.left, width: rect.width, top: lineY, height: 4 };
    }
  }
  if (!best && depth === 0 && doc.canReplaceWith(0, 0, blockType))
    return { pos: 0, left: page.left + side, width: Math.max(40, page.width - side * 2), top: page.top + 8, height: 4 };
  return best;
}

/** Smooth pointer-driven reorder for block cards (attachments, embedded notes): dims the source,
 * carries a dashboard-style lifted preview card, glides DropLine between blocks, and auto-scrolls. */
export function startBlockDrag(
  view: EditorView,
  dom: HTMLElement,
  nodeTypeName: string,
  getPos: () => number | undefined,
  event: PointerEvent,
  buildCard: () => HTMLElement,
): (() => void) | null {
  if (!view.editable || event.button !== 0) return null;
  const pos = getPos();
  if (pos === undefined) return null;
  event.preventDefault();
  event.stopPropagation();
  view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, pos)));
  view.focus();
  const initialDoc = view.state.doc, startX = event.clientX, startY = event.clientY;
  const viewport = view.dom.parentElement!;
  let x = startX, y = startY, active = false, frame = 0, lastTime = 0;
  let target: BlockDropTarget | null = null;
  let marker: DropLine | null = null;
  let ghost: HTMLElement | null = null;

  const updateTarget = () => {
    const r = viewport.getBoundingClientRect();
    const clampedY = Math.min(r.bottom - 2, Math.max(r.top + 2, y));
    target = blockDropTarget(view, nodeTypeName, x, clampedY);
    if (target && marker) marker.show(target.pos, target.left + target.width / 2, target.top + 2, target.width, true);
    else marker?.hide();
  };

  const tick = (time: number) => {
    if (view.isDestroyed || view.state.doc !== initialDoc) { finish(false); return; }
    const dt = Math.min(32, lastTime ? time - lastTime : 16);
    lastTime = time;
    const r = viewport.getBoundingClientRect();
    if (active) {
      const edge = Math.min(Math.max(0, y - r.top), Math.max(0, r.bottom - y));
      if (edge < 64) {
        const speed = 4 + 44 * Math.min(1, (64 - edge) / 64);
        viewport.scrollTop += (y < (r.top + r.bottom) / 2 ? -1 : 1) * speed * dt / 16;
      }
      updateTarget();
    }
    frame = requestAnimationFrame(tick);
  };

  const onMove = (e: PointerEvent) => {
    x = e.clientX; y = e.clientY;
    if (!active && Math.hypot(x - startX, y - startY) >= 5) {
      active = true;
      dom.classList.add('dragging');
      document.body.classList.add('formula-dragging');
      marker = new DropLine('block-drop-marker');
      ghost = buildCard();
      document.body.append(ghost);
      placeDragCard(ghost, x, y);
      updateTarget();
      frame = requestAnimationFrame(tick);
    } else if (active) {
      if (ghost) placeDragCard(ghost, x, y);
      updateTarget();
    }
  };
  const onUp = () => finish(true);
  const onCancel = () => finish(false);
  const onKey = (e: KeyboardEvent) => { if (e.key === 'Escape') { e.preventDefault(); finish(false); } };

  const finish = (commit: boolean) => {
    cancelAnimationFrame(frame);
    dom.classList.remove('dragging');
    document.body.classList.remove('formula-dragging');
    marker?.hide(true);
    ghost?.remove();
    document.removeEventListener('pointermove', onMove, true);
    document.removeEventListener('pointerup', onUp, true);
    document.removeEventListener('pointercancel', onCancel, true);
    window.removeEventListener('blur', onCancel);
    document.removeEventListener('keydown', onKey, true);
    if (!commit || !active || !target || view.isDestroyed || view.state.doc !== initialDoc) return;
    const from = getPos();
    if (from === undefined) return;
    const current = view.state.doc.nodeAt(from);
    if (!current || current.type.name !== nodeTypeName) return;
    const to = target.pos;
    if (to === from || to === from + current.nodeSize) return;
    const tr = view.state.tr;
    if (to > from) {
      tr.insert(to, current);
      tr.delete(from, from + current.nodeSize);
      tr.setSelection(NodeSelection.create(tr.doc, to - current.nodeSize));
    } else {
      tr.delete(from, from + current.nodeSize);
      tr.insert(to, current);
      tr.setSelection(NodeSelection.create(tr.doc, to));
    }
    view.dispatch(tr.setMeta(FormattingStep, true).scrollIntoView());
    view.focus();
  };

  document.addEventListener('pointermove', onMove, true);
  document.addEventListener('pointerup', onUp, true);
  document.addEventListener('pointercancel', onCancel, true);
  window.addEventListener('blur', onCancel);
  document.addEventListener('keydown', onKey, true);
  return () => finish(false);
}
