/**
 * Where the page's own menus (the / menu, a callout's kinds) open: they are drawn inside the
 * note's view, so they never reach past it. A menu opens below what it belongs to, or above when
 * there is more room there; it is no taller than the room it has (it scrolls instead) and stays
 * within the view's sides.
 */

const Gap = 4;
const Edge = 6;
const Tallest = 320;
const Shortest = 120;

import { noteOptions } from './options';

const litMenus = new WeakSet<HTMLElement>();
const activeMenus = new Set<() => void>();
const closingMenus = new WeakMap<HTMLElement, () => void>();
let globalClearWired = false;
const MenuItemSelector = '.slash-item, :scope > button:not(:disabled), .column-tools button:not(:disabled)';

/**
 * Mirrors native WPF CommandSurfaceLight (CommandLightRole.Item) across every in-page menu:
 * updates pointer coordinates and footprint radii on the hovered row and spills soft wash onto
 * adjacent rows within reach without lighting their rims.
 */
function attachMenuLight(menu: HTMLElement) {
  if (litMenus.has(menu) || menu.classList.contains('footnote-card')) return;
  litMenus.add(menu);
  if (!globalClearWired) {
    globalClearWired = true;
    const clearAll = () => { for (const fn of activeMenus) fn(); };
    window.addEventListener('blur', clearAll);
    document.addEventListener('pointerleave', clearAll);
  }
  let frame = 0, lastX = 0, lastY = 0, inside = false;
  const clear = () => {
    inside = false;
    if (frame) { cancelAnimationFrame(frame); frame = 0; }
    for (const item of menu.querySelectorAll<HTMLElement>('[data-light]')) delete item.dataset.light;
    activeMenus.delete(clear);
  };
  const paint = () => {
    frame = 0;
    if (!inside || menu.hidden || !menu.isConnected || noteOptions.reducedMotion || !noteOptions.pointerLight) { clear(); return; }
    for (const item of menu.querySelectorAll<HTMLElement>(MenuItemSelector)) {
      const r = item.getBoundingClientRect();
      if (r.width <= 0 || r.height <= 0) { delete item.dataset.light; continue; }
      const rx = Math.max(18, Math.min(170, r.width * 0.65 + r.height * 0.35));
      const ry = Math.max(18, Math.min(120, r.height * 0.85 + Math.min(r.width, r.height * 2) * 0.12));
      const hit = lastX >= r.left && lastX <= r.right && lastY >= r.top && lastY <= r.bottom;
      const reaches = lastX + rx >= r.left && lastX - rx <= r.right && lastY + ry >= r.top && lastY - ry <= r.bottom;
      if (!reaches) { delete item.dataset.light; continue; }
      item.style.setProperty('--px', `${lastX - r.left}px`);
      item.style.setProperty('--py', `${lastY - r.top}px`);
      item.style.setProperty('--rx', `${rx}px`);
      item.style.setProperty('--ry', `${ry}px`);
      item.dataset.light = hit ? 'own' : 'spill';
    }
  };
  menu.addEventListener('pointermove', event => {
    lastX = event.clientX; lastY = event.clientY; inside = true;
    activeMenus.add(clear);
    if (!frame) frame = requestAnimationFrame(paint);
  });
  menu.addEventListener('scroll', () => {
    if (inside && !frame) frame = requestAnimationFrame(paint);
  }, { passive: true });
  menu.addEventListener('pointerleave', clear);
}

/** Places an absolutely positioned menu (a child of `host`) beside `anchor` (viewport coordinates).
 * With `opening`, it arrives as the app's popups do (openMenu). */
export function placeMenu(menu: HTMLElement, host: HTMLElement, anchor: { left: number; top: number; bottom: number }, opening = false) {
  cancelMenuClose(menu);
  attachMenuLight(menu);
  for (const item of menu.querySelectorAll<HTMLElement>('[data-light]')) delete item.dataset.light;
  const viewHeight = document.documentElement.clientHeight || window.innerHeight;
  const viewWidth = document.documentElement.clientWidth || window.innerWidth;
  const below = viewHeight - anchor.bottom - Gap - Edge;
  const above = anchor.top - Gap - Edge;
  menu.style.maxHeight = '';
  const natural = Math.min(menu.offsetHeight, Tallest);
  const downward = below >= natural || below >= above;
  const room = Math.max(Shortest, Math.min(Tallest, downward ? below : above));
  // The limit is the whole menu's (border and padding included), and its height is read as drawn.
  menu.style.boxSizing = 'border-box';
  menu.style.maxHeight = `${room}px`;
  const height = menu.offsetHeight;
  const box = host.getBoundingClientRect();
  const width = menu.offsetWidth;
  const left = Math.max(Edge, Math.min(anchor.left, viewWidth - width - Edge));
  let top = downward ? anchor.bottom + Gap : anchor.top - Gap - height;
  top = Math.max(Edge, Math.min(top, viewHeight - height - Edge));
  menu.style.left = `${left - box.left + host.scrollLeft}px`;
  menu.style.top = `${top - box.top + host.scrollTop}px`;
  // It grows from the side nearest what opened it.
  menu.style.transformOrigin = `${Math.max(0, Math.min(width, anchor.left - left))}px ${downward ? '0' : '100%'}`;
  if (opening) openMenu(menu);
}

/**
 * A menu arriving as the app's popups do (UiMotion.AnimatePopupOpen): it fades in over 120 ms
 * while rising 6 px and growing from 96% over 180 ms. It closes at once, as they do; with motion
 * turned off it simply appears.
 */
export function openMenu(menu: HTMLElement) {
  cancelMenuClose(menu);
  menu.classList.remove('menu-opening');
  if (noteOptions.reducedMotion) return;
  void menu.offsetWidth;
  menu.classList.add('menu-opening');
  menu.onanimationend = event => { if (event.animationName === 'note-menu-rise') menu.classList.remove('menu-opening'); };
}

/** Cancels an in-flight menu close animation (e.g. when the menu is reopened before finishing). */
export function cancelMenuClose(menu: HTMLElement) {
  closingMenus.get(menu)?.();
  closingMenus.delete(menu);
  menu.classList.remove('menu-closing');
}

/**
 * Dismisses an in-page menu with the mirror of its arrival motion (110 ms fade + 130 ms settle).
 * Finishes synchronously when reduced motion is enabled, `immediate` is set, or no CSS animation applies.
 */
export function closeMenu(menu: HTMLElement, finish: () => void, immediate = false) {
  cancelMenuClose(menu);
  menu.classList.remove('menu-opening');
  menu.onanimationend = null;
  for (const item of menu.querySelectorAll<HTMLElement>('[data-light]')) delete item.dataset.light;
  if (immediate || noteOptions.reducedMotion) { finish(); return; }
  menu.classList.add('menu-closing');
  const anim = typeof getComputedStyle === 'function' ? getComputedStyle(menu).animationName : 'none';
  if (!anim || anim === 'none') {
    menu.classList.remove('menu-closing');
    finish();
    return;
  }
  let done = false;
  const cleanup = () => {
    menu.removeEventListener('animationend', onEnd);
    clearTimeout(timer);
    closingMenus.delete(menu);
    menu.classList.remove('menu-closing');
  };
  const complete = () => {
    if (done) return;
    done = true;
    cleanup();
    finish();
  };
  const onEnd = (event: AnimationEvent) => { if (event.animationName === 'note-menu-close-fall') complete(); };
  const timer = window.setTimeout(complete, 170);
  closingMenus.set(menu, () => { done = true; cleanup(); });
  menu.addEventListener('animationend', onEnd);
}
