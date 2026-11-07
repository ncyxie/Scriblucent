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

/** Places an absolutely positioned menu (a child of `host`) beside `anchor` (viewport coordinates).
 * With `opening`, it arrives as the app's popups do (openMenu). */
export function placeMenu(menu: HTMLElement, host: HTMLElement, anchor: { left: number; top: number; bottom: number }, opening = false) {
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
  menu.classList.remove('menu-opening');
  if (noteOptions.reducedMotion) return;
  void menu.offsetWidth;
  menu.classList.add('menu-opening');
  menu.onanimationend = event => { if (event.animationName === 'note-menu-rise') menu.classList.remove('menu-opening'); };
}
