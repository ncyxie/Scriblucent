import { noteOptions } from './options';
import type { RestingTextInput } from './textInput';

/**
 * The editor's scrollbars as the old editor drew them (its mirror bars): 8 px, the theme's track
 * and thumb colours with hover and pressed shades, shown while the mouse is over the note or it
 * scrolls, and faded out (120 ms) 1.2 s later unless the note has the keyboard focus or the bar
 * is hovered or dragged. The vertical bar shows when there is something to scroll; the
 * horizontal one only without word wrap. The app's scrollbar settings can turn them off.
 */

const HideDelayMs = 1200;

interface Bar { track: HTMLDivElement; thumb: HTMLDivElement; vertical: boolean }

export function noteScrollbars(scroller: HTMLElement, hasFocus: () => boolean, input: RestingTextInput) {
  const make = (vertical: boolean): Bar => {
    const track = document.createElement('div');
    track.className = `note-scrollbar ${vertical ? 'vertical' : 'horizontal'}`;
    const thumb = document.createElement('div');
    thumb.className = 'note-scrollbar-thumb';
    track.appendChild(thumb);
    document.body.appendChild(track);
    return { track, thumb, vertical };
  };
  const bars = [make(true), make(false)];
  let hideTimer = 0;
  let hovered = false;
  let dragging = false;
  let queued = false;

  const range = (bar: Bar) => (bar.vertical ? scroller.scrollHeight - scroller.clientHeight : scroller.scrollWidth - scroller.clientWidth);
  const allowed = (bar: Bar) => (bar.vertical ? noteOptions.verticalScrollbar !== false : noteOptions.horizontalScrollbar !== false && noteOptions.wordWrap === false);

  // The thumbs move by transform: a changed top or left lays the page out again, and after every
  // layout the browser collects the whole note's text for Windows' text input (10 ms at a million characters).
  const layout = () => {
    queued = false;
    const box = scroller.getBoundingClientRect();
    for (const bar of bars) {
      const max = range(bar);
      const shown = allowed(bar) && max > 0.5;
      bar.track.hidden = !shown;
      if (!shown) continue;
      const size = bar.vertical ? scroller.clientHeight : scroller.clientWidth;
      const total = size + max;
      const thumb = Math.max(16, size * size / total);
      const offset = (bar.vertical ? scroller.scrollTop : scroller.scrollLeft) / max * (size - thumb);
      if (bar.vertical) {
        Object.assign(bar.track.style, { top: `${box.top}px`, left: `${box.right - 8}px`, height: `${scroller.clientHeight}px` });
        Object.assign(bar.thumb.style, { transform: `translateY(${offset}px)`, height: `${thumb}px` });
      } else {
        Object.assign(bar.track.style, { left: `${box.left}px`, top: `${box.bottom - 8}px`, width: `${scroller.clientWidth}px` });
        Object.assign(bar.thumb.style, { transform: `translateX(${offset}px)`, width: `${thumb}px` });
      }
    }
  };
  const queueLayout = () => { if (!queued) { queued = true; requestAnimationFrame(layout); } };

  const show = () => {
    document.body.classList.add('scrollbars-shown');
    clearTimeout(hideTimer);
    hideTimer = window.setTimeout(hide, HideDelayMs);
  };
  const hide = () => {
    // The old bars never hid while the note had the keyboard focus or the mouse was on them.
    if (hovered || dragging || hasFocus()) { hideTimer = window.setTimeout(hide, HideDelayMs); return; }
    document.body.classList.remove('scrollbars-shown');
  };

  scroller.addEventListener('scroll', () => { queueLayout(); show(); }, { passive: true });
  for (const type of ['mousemove', 'wheel', 'mousedown', 'keydown', 'mouseenter']) scroller.addEventListener(type, show, { passive: true });
  window.addEventListener('resize', queueLayout);
  new ResizeObserver(queueLayout).observe(scroller.firstElementChild ?? scroller);

  for (const bar of bars) {
    bar.track.addEventListener('mouseenter', () => { hovered = true; show(); });
    bar.track.addEventListener('mouseleave', () => { hovered = false; show(); });
    // A click on the track pages toward it; dragging the thumb scrolls with it.
    bar.track.addEventListener('mousedown', event => {
      if (event.target !== bar.track) return;
      event.preventDefault();
      const rect = bar.thumb.getBoundingClientRect();
      const before = bar.vertical ? event.clientY < rect.top : event.clientX < rect.left;
      const page = (bar.vertical ? scroller.clientHeight : scroller.clientWidth) * (before ? -1 : 1);
      if (bar.vertical) scroller.scrollTop += page; else scroller.scrollLeft += page;
    });
    bar.thumb.addEventListener('pointerdown', event => {
      event.preventDefault();
      bar.thumb.setPointerCapture(event.pointerId);
      dragging = true;
      bar.thumb.classList.add('pressed');
      input.rest();
      const start = bar.vertical ? event.clientY : event.clientX;
      const origin = bar.vertical ? scroller.scrollTop : scroller.scrollLeft;
      const size = bar.vertical ? scroller.clientHeight : scroller.clientWidth;
      const thumb = bar.vertical ? bar.thumb.offsetHeight : bar.thumb.offsetWidth;
      const perPixel = range(bar) / Math.max(1, size - thumb);
      const move = (moved: PointerEvent) => {
        const value = origin + ((bar.vertical ? moved.clientY : moved.clientX) - start) * perPixel;
        if (bar.vertical) scroller.scrollTop = value; else scroller.scrollLeft = value;
      };
      const up = () => {
        dragging = false;
        bar.thumb.classList.remove('pressed');
        input.wake();
        bar.thumb.removeEventListener('pointermove', move);
        bar.thumb.removeEventListener('pointerup', up);
        show();
      };
      bar.thumb.addEventListener('pointermove', move);
      bar.thumb.addEventListener('pointerup', up);
    });
    bar.track.addEventListener('wheel', event => scroller.dispatchEvent(new WheelEvent('wheel', event)), { passive: true });
  }

  queueLayout();
  return { refresh: queueLayout, show };
}
