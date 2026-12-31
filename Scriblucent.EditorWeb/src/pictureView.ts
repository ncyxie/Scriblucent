import type { Editor } from '@tiptap/core';
import type { Node as PMNode } from '@tiptap/pm/model';
import type { NodeView } from '@tiptap/pm/view';
import { refreshImageWrap } from './imageWrap';
import { noteOptions } from './options';
import { startPictureGesture } from './pictureGesture';
import { MediaOrigin, captionText, imageCommand, anchorFloatingPictures, type ImageCaption } from './pictures';
import { TextBlockSelector } from './textBlocks';
import { editHandleSvg } from './editHandles';

/** How a picture looks in the note: the image, its caption, handles and action buttons. */

type Bounds = { left: number; top: number; right: number; bottom: number };
type Layout = { id: string | undefined; x: number; y: number }[];

/** The live pictures of each editor, so work for pictures is skipped in notes without any. */
const renderers = new WeakMap<Editor, Set<() => void>>();
type PictureViewState = { needsConversion: () => boolean; caption: () => [string, ImageCaption] | null };
const pictureViews = new WeakMap<Editor, Set<PictureViewState>>();
/** The selected picture's button placement, which follows scrolling. */
const selectedPlacers = new WeakMap<Editor, () => void>();
const gestureCancels = new WeakMap<Editor, Set<() => void>>();
const gestureLayouts = new WeakMap<Editor, Layout>();
const pendingRefresh = new WeakSet<Editor>();

const Handles = ['TL', 'T', 'TR', 'R', 'BR', 'B', 'BL', 'L'] as const;
// Pure-integer 24x24 concentric corner arcs (3 px outer track, R = 7 px around 4 px image corner); edge rails are DropLine CSS pills on the exact same 3 px track.
const CornerPaths: Partial<Record<(typeof Handles)[number], string>> = {
  TL: 'M9 20V16A7 7 0 0 1 16 9H20',
  TR: 'M4 9H8A7 7 0 0 1 15 16V20',
  BR: 'M15 4V8A7 7 0 0 1 8 15H4',
  BL: 'M20 15H16A7 7 0 0 1 9 8V4',
};
const PlaceholderIcon = '<svg viewBox="0 0 24 24" aria-hidden="true"><rect x="2" y="4" width="20" height="16" rx="3"/><circle cx="8" cy="9" r="2"/><path d="m3 18 6-6 4 4 3-3 5 5"/></svg><span></span>';
const DeleteIcon = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M4 7h16M9 7V4h6v3M6 7l1 13h10l1-13M10 10v7M14 10v7"/></svg>';
const lockIcon = (locked: boolean) => `<svg viewBox="0 0 24 24" aria-hidden="true"><rect x="5" y="10" width="14" height="11" rx="2"/><path d="${locked ? 'M8 10V6a4 4 0 0 1 8 0v4' : 'M8 10V6a4 4 0 0 1 8 0'}M12 14v3"/></svg>`;

export const pictureCount = (editor: Editor) => renderers.get(editor)?.size ?? 0;

/** Ends any move or resize, as a new document loads. */
export function resetPictureInteractions(editor: Editor) {
  gestureCancels.get(editor)?.forEach(cancel => cancel());
  gestureLayouts.delete(editor);
}

/** Redraws every picture on the next frame (after zoom, theme or option changes). */
export function refreshPictures(editor: Editor) {
  if (pendingRefresh.has(editor)) return;
  pendingRefresh.add(editor);
  requestAnimationFrame(() => {
    pendingRefresh.delete(editor);
    if (!editor.isDestroyed) renderers.get(editor)?.forEach(render => render());
  });
}

/** Numbers the captions in reading order (by position on the page), and keeps the selected
 * picture's buttons beside it. Scrolling only moves the buttons. */
export function refreshPictureChrome(editor: Editor, renumber = true) {
  if (!pictureCount(editor)) return;
  if (!renumber) { selectedPlacers.get(editor)?.(); return; }
  const views = [...pictureViews.get(editor) ?? []];
  if (views.some(view => view.needsConversion())) anchorFloatingPictures(editor);
  const captions = new Map<string, ImageCaption>();
  for (const view of views) { const caption = view.caption(); if (caption) captions.set(...caption); }
  const top = (picture: HTMLElement) => picture.querySelector('.picture-box')!.getBoundingClientRect().top;
  const pictures = Array.from(editor.view.dom.querySelectorAll<HTMLElement>('.note-picture')).sort((a, b) => top(a) - top(b));
  const counts = new Map<string, number>();
  for (const picture of pictures) {
    const caption = captions.get(picture.dataset.pictureId!);
    if (!caption) continue;
    const number = (counts.get(caption.label) ?? 0) + 1;
    counts.set(caption.label, number);
    const text = captionText(caption, number), label = picture.querySelector<HTMLElement>('.picture-caption')!;
    if (label.textContent !== text) label.textContent = text;
  }
  selectedPlacers.get(editor)?.();
}

/** Where the picture's positions are on the page, or were when a gesture began. */
export function pictureLayout(editor: Editor): Layout {
  const frozen = gestureLayouts.get(editor);
  if (frozen) return frozen;
  const pictures = editor.view.dom.querySelectorAll<HTMLElement>('.note-picture');
  // Asking where anything is lays out the whole note; a note without pictures needs no answer.
  if (!pictures.length) return [];
  const root = editor.view.dom.getBoundingClientRect(), style = getComputedStyle(editor.view.dom);
  return Array.from(pictures, dom => {
    const rect = dom.querySelector<HTMLElement>('.picture-box')!.getBoundingClientRect();
    return { id: dom.dataset.pictureId, x: (rect.left - root.left) / noteOptions.zoom - parseFloat(style.paddingLeft),
      y: (rect.top - root.top) / noteOptions.zoom - parseFloat(style.paddingTop) };
  });
}

/** The action buttons go in free space around the picture, never over it. */
export function placePictureActions(picture: Bounds, viewport: Bounds, width: number, height: number, gap = 12) {
  const inset = 8;
  const area = { left: viewport.left + inset, top: viewport.top + inset, right: viewport.right - inset, bottom: viewport.bottom - inset };
  if (picture.bottom <= viewport.top || picture.top >= viewport.bottom || picture.right <= viewport.left || picture.left >= viewport.right) return null;
  const clamp = (n: number, min: number, max: number) => Math.max(min, Math.min(max, n));
  const x = clamp(picture.right - width, area.left, area.right - width), y = clamp(picture.top, area.top, area.bottom - height);
  const candidates = [{ left: x, top: picture.top - gap - height }, { left: picture.right + gap, top: y },
    { left: picture.left - gap - width, top: y }, { left: x, top: picture.bottom + gap }];
  for (const at of candidates) {
    const inside = at.left >= area.left && at.top >= area.top && at.left + width <= area.right && at.top + height <= area.bottom;
    const clear = at.left + width <= picture.left || at.left >= picture.right || at.top + height <= picture.top || at.top >= picture.bottom;
    if (inside && clear) return at;
  }
  // A zoomed picture can fill the viewport; its context menu still offers every action.
  return null;
}

function register<T>(map: WeakMap<Editor, Set<T>>, editor: Editor, item: T) {
  if (!map.has(editor)) map.set(editor, new Set());
  map.get(editor)!.add(item);
}

function element<K extends keyof HTMLElementTagNameMap>(tag: K, className = '') {
  const created = document.createElement(tag);
  if (className) created.className = className;
  return created;
}

export function pictureView(editor: Editor, initial: PMNode, getPos: () => number | undefined): NodeView {
  let node = initial, selected = false, destroyed = false;
  let cancelGesture: (() => void) | null = null;
  const text = (key: string, fallback: string) => noteOptions.menuStrings[key] ?? fallback;

  const dom = element('span', 'note-picture'), box = element('span', 'picture-box'), img = element('img', 'picture-content');
  const caption = element('span', 'picture-caption'), chrome = element('span', 'picture-chrome'), missing = element('span', 'picture-placeholder');
  dom.contentEditable = 'false';
  dom.setAttribute('role', 'figure');
  img.draggable = false;
  img.decoding = 'async';
  img.loading = 'lazy';
  missing.innerHTML = PlaceholderIcon;
  box.append(img, caption, chrome, missing);
  dom.append(box);
  img.addEventListener('error', () => {
    box.classList.add('picture-missing');
    img.alt = text('imageMissing', 'Picture unavailable');
    missing.lastElementChild!.textContent = img.alt;
  });
  img.addEventListener('load', () => box.classList.remove('picture-missing'));

  // Lock and delete, shown beside the selected picture.
  const buttons = element('span', 'picture-actions');
  buttons.contentEditable = 'false';
  buttons.setAttribute('role', 'toolbar');
  buttons.hidden = true;
  for (const action of ['lock', 'delete'] as const) {
    const button = element('button');
    button.type = 'button';
    button.dataset.action = action;
    if (action === 'delete') button.innerHTML = DeleteIcon;
    button.addEventListener('pointerdown', e => { e.preventDefault(); e.stopPropagation(); });
    button.addEventListener('click', e => { e.stopPropagation(); imageCommand(editor, action, { id: node.attrs.mediaId }); });
    buttons.append(button);
  }
  const lock = buttons.firstElementChild as HTMLElement;
  let lightFrame = 0, pointer: PointerEvent | null = null;
  buttons.addEventListener('pointermove', event => {
    if (noteOptions.reducedMotion || !noteOptions.pointerLight) return;
    pointer = event;
    if (lightFrame) return;
    lightFrame = requestAnimationFrame(() => {
      lightFrame = 0;
      const button = (pointer?.target as Element | null)?.closest<HTMLElement>('button');
      if (!pointer || !button?.isConnected) return;
      const rect = button.getBoundingClientRect();
      button.style.setProperty('--pointer-x', `${pointer.clientX - rect.left}px`);
      button.style.setProperty('--pointer-y', `${pointer.clientY - rect.top}px`);
    });
  });
  // The buttons sit outside the note; the wheel still scrolls it.
  buttons.addEventListener('wheel', event => {
    if (!editor.view.dom.parentElement!.dispatchEvent(new WheelEvent('wheel', event))) event.preventDefault();
    event.stopPropagation();
  }, { passive: false });

  for (const handle of Handles) {
    const grip = element('span', `picture-handle handle-${handle}`);
    grip.dataset.handle = handle;
    const corner = CornerPaths[handle];
    if (corner) grip.innerHTML = editHandleSvg(corner);
    grip.addEventListener('pointerdown', event => startGesture(event, handle));
    chrome.append(grip);
  }

  function placeActions() {
    if (!selected || !dom.isConnected || destroyed || dom.dataset.gesture) { buttons.remove(); return; }
    if (!buttons.isConnected) document.body.append(buttons);
    buttons.hidden = false;
    const rect = box.getBoundingClientRect(), label = caption.hidden ? rect : caption.getBoundingClientRect();
    const bounds = { left: Math.min(rect.left, label.left), right: Math.max(rect.right, label.right), top: Math.min(rect.top, label.top), bottom: Math.max(rect.bottom, label.bottom) };
    const viewport = editor.view.dom.parentElement!.getBoundingClientRect();
    const gap = Math.round(12 + Math.max(0, noteOptions.zoom - 1) * 5);
    const at = placePictureActions(bounds, { left: viewport.left, top: viewport.top, right: viewport.right - 8, bottom: viewport.bottom - 8 }, buttons.offsetWidth, buttons.offsetHeight, gap);
    buttons.hidden = !at;
    if (at) { buttons.style.left = `${at.left}px`; buttons.style.top = `${at.top}px`; }
  }

  function render() {
    const a = node.attrs;
    dom.dataset.pictureId = a.mediaId;
    dom.dataset.wrap = a.wrap;
    dom.dataset.positioning = a.positioning ?? '';
    dom.dataset.side = a.side ?? 'left';
    // Pictures shrink to fit the note's text column (or their table cell).
    const scope = dom.closest<HTMLElement>('td,th,[data-note-column],.note-callout-body,[data-toggle-body]') ?? editor.view.dom;
    const style = getComputedStyle(scope), available = scope.clientWidth - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight);
    const fitWidth = a.wrap === 'inline' ? dom.closest<HTMLElement>(TextBlockSelector)?.clientWidth || available : available;
    const fit = Math.min(1, Math.max(16, fitWidth) / a.width);
    const w = a.width * fit, h = a.height * fit;
    box.style.width = `${w}px`;
    box.style.height = `${h}px`;
    box.style.zIndex = a.wrap === 'inline' ? 'auto' : String(100 + Math.max(0, Number(a.zIndex ?? 0)));
    dom.dataset.lockAspect = String(a.lockAspect !== false);
    dom.dataset.tiny = w < 44 || h < 44 ? '1' : '0';
    dom.dataset.railX = h >= 56 ? '1' : '0';
    dom.dataset.railY = w >= 56 ? '1' : '0';

    // The image is fetched at the size it is shown, in 128-pixel steps.
    const density = noteOptions.imageDpi > 96 ? noteOptions.imageDpi / 96 : noteOptions.zoom * (window.devicePixelRatio || 1) * 1.5;
    const pixels = Math.min(8192, Math.max(128, Math.ceil(a.width * fit * density / 128) * 128));
    const src = MediaOrigin + encodeURIComponent(a.src) + '?' + pixels;
    if (!cancelGesture && img.getAttribute('src') !== src) { box.classList.remove('picture-missing'); img.src = src; }
    img.alt = box.classList.contains('picture-missing') ? text('imageMissing', 'Picture unavailable') : a.caption?.text ?? '';
    missing.lastElementChild!.textContent = text('imageMissing', 'Picture unavailable');

    buttons.setAttribute('aria-label', text('pictureActions', 'Picture actions'));
    for (const button of buttons.querySelectorAll<HTMLButtonElement>('button')) {
      button.title = button.dataset.action === 'delete' ? text('DeleteImage', 'Delete picture') : text('LockAspectRatio', 'Lock aspect ratio');
      button.setAttribute('aria-label', button.title);
    }
    if (lock.dataset.locked !== String(a.lockAspect)) {
      lock.dataset.locked = String(a.lockAspect);
      lock.setAttribute('aria-pressed', String(a.lockAspect));
      lock.innerHTML = lockIcon(a.lockAspect);
    }

    caption.hidden = !a.caption;
    box.dataset.captionPosition = a.caption?.position === 1 ? 'above' : 'below';
    if (a.caption) {
      const signature = JSON.stringify(a.caption);
      if (caption.dataset.signature !== signature) { caption.textContent = captionText(a.caption, 1); caption.dataset.signature = signature; }
    }

    // A floating picture stays inside the note horizontally and below its paragraph's top.
    let x = Number(a.offsetX ?? 0), y = Number(a.offsetY ?? 0);
    if (dom.isConnected && a.wrap !== 'inline') {
      const parent = dom.closest(TextBlockSelector)!.getBoundingClientRect(), root = scope.getBoundingClientRect();
      const left = (parent.left - root.left) / noteOptions.zoom - parseFloat(style.paddingLeft);
      const top = (parent.top - root.top) / noteOptions.zoom - parseFloat(style.paddingTop);
      x = Math.max(-left, Math.min(x, available - a.width * fit - left));
      const captionAbove = a.caption?.position === 1 ? caption.getBoundingClientRect().height / noteOptions.zoom + 8 : 0;
      y = Math.max(-top + captionAbove, y);
    }
    dom.style.cssText = '';
    box.style.left = box.style.top = '';
    if (a.wrap === 'inline' && a.caption) {
      // An inline caption takes room in the line, above or below the picture.
      const h = Math.max(20, caption.getBoundingClientRect().height / noteOptions.zoom) + 8;
      dom.style.paddingBlock = a.caption.position === 1 ? `${h}px 0` : `0 ${h}px`;
    }
    if (a.wrap !== 'inline') { box.style.left = `${x}px`; box.style.top = `${y}px`; }
    dom.classList.toggle('picture-selected', selected);
    if (dom.isConnected) {
      placeActions();
      refreshImageWrap(editor.view);
    }
  }

  function startGesture(event: PointerEvent, handle = '') {
    const cancel = startPictureGesture({
      editor, dom, box, caption,
      node: () => node,
      getPos,
      isDestroyed: () => destroyed,
      preview: next => { node = next; render(); },
      ended: () => {
        cancelGesture = null;
        const pos = destroyed || editor.isDestroyed ? undefined : getPos();
        const current = pos === undefined ? null : editor.state.doc.nodeAt(pos);
        if (current?.type.name === 'image') node = current;
        if (!destroyed) render();
      },
      hideActions: () => buttons.remove(),
      freezeLayout: () => gestureLayouts.set(editor, pictureLayout(editor)),
      releaseLayout: () => gestureLayouts.delete(editor),
    }, event, handle);
    if (cancel) cancelGesture = cancel;
  }
  box.addEventListener('pointerdown', event => startGesture(event));

  const cancelForLoad = () => cancelGesture?.();
  const pictureState: PictureViewState = {
    needsConversion: () => node.attrs.wrap !== 'inline' && node.attrs.positioning === 'canvas' && !!box.getClientRects().length,
    caption: () => node.attrs.caption ? [node.attrs.mediaId, node.attrs.caption] : null,
  };
  register(pictureViews, editor, pictureState);
  register(gestureCancels, editor, cancelForLoad);
  register(renderers, editor, render);

  // Re-render when the space for the picture or its caption's height changes.
  let observedWidth = -1, captionHeight = -1;
  const observer = new ResizeObserver(() => {
    if (destroyed || editor.isDestroyed) return;
    const container = node.attrs.wrap === 'inline' ? dom.closest<HTMLElement>(TextBlockSelector) : dom.closest<HTMLElement>('td,th,[data-note-column],.note-callout-body,[data-toggle-body]') ?? editor.view.dom;
    const width = container?.clientWidth ?? 0, height = caption.getBoundingClientRect().height;
    if (width === observedWidth && height === captionHeight) return;
    observedWidth = width;
    captionHeight = height;
    if (!cancelGesture) render();
  });
  queueMicrotask(() => {
    if (destroyed) return;
    observer.observe(editor.view.dom);
    observer.observe(dom.parentElement!);
    observer.observe(dom.closest<HTMLElement>('td,th') ?? editor.view.dom);
    observer.observe(caption);
    render();
  });

  return {
    dom,
    update(next) {
      if (next.type !== node.type) return false;
      if (next !== node) { node = next; render(); }
      return true;
    },
    selectNode() { selected = true; selectedPlacers.set(editor, placeActions); render(); },
    deselectNode() {
      selected = false;
      if (selectedPlacers.get(editor) === placeActions) selectedPlacers.delete(editor);
      render();
    },
    stopEvent: event => event.type.startsWith('pointer') || event.type === 'mousedown' || event.type === 'click',
    ignoreMutation: () => true,
    destroy() {
      destroyed = true;
      cancelGesture?.();
      gestureCancels.get(editor)?.delete(cancelForLoad);
      renderers.get(editor)?.delete(render);
      pictureViews.get(editor)?.delete(pictureState);
      if (selectedPlacers.get(editor) === placeActions) selectedPlacers.delete(editor);
      cancelAnimationFrame(lightFrame);
      buttons.remove();
      observer.disconnect();
    },
  };
}
