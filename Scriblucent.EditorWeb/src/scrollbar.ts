import type { RestingTextInput } from './textInput';

/**
 * The editor's scrollbar as the old editor drew it (its mirror bar): 8 px, 6 from the edge and the foot as on every page, no track
 * and thumb colours with hover and pressed shades, shown while the mouse is over the note or it
 * scrolls, and faded out (120 ms) 1.2 s later unless the note has the keyboard focus or the bar
 * is hovered or dragged. It shows when there is something to scroll; words always wrap, so
 * there is nothing to scroll sideways.
 */

const HideDelayMs = 1200;

export function noteScrollbar(scroller: HTMLElement, hasFocus: () => boolean, input: RestingTextInput) {
  const track = document.createElement('div'), thumb = document.createElement('div');
  track.className = 'note-scrollbar';
  thumb.className = 'note-scrollbar-thumb';
  track.appendChild(thumb);
  document.body.appendChild(track);
  let hideTimer = 0;
  let hovered = false;
  let dragging = false;
  let queued = false;

  const range = () => scroller.scrollHeight - scroller.clientHeight;

  // The thumb moves by transform: a changed top or left lays the page out again, and after every
  // layout the browser collects the whole note's text for Windows' text input (10 ms at a million characters).
  const layout = () => {
    queued = false;
    const max = range(), size = scroller.clientHeight, room = size - 6;
    track.hidden = max <= 0.5;
    if (track.hidden) return;
    const box = scroller.getBoundingClientRect(), length = Math.max(16, room * size / (size + max));
    Object.assign(track.style, { top: `${box.top}px`, left: `${box.right - 14}px`, height: `${room}px` });
    Object.assign(thumb.style, { transform: `translateY(${scroller.scrollTop / max * (room - length)}px)`, height: `${length}px` });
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

  track.addEventListener('mouseenter', () => { hovered = true; show(); });
  track.addEventListener('mouseleave', () => { hovered = false; show(); });
  // A click on the track pages toward it; dragging the thumb scrolls with it.
  track.addEventListener('mousedown', event => {
    if (event.target !== track) return;
    event.preventDefault();
    scroller.scrollTop += scroller.clientHeight * (event.clientY < thumb.getBoundingClientRect().top ? -1 : 1);
  });
  thumb.addEventListener('pointerdown', event => {
    event.preventDefault();
    thumb.setPointerCapture(event.pointerId);
    dragging = true;
    thumb.classList.add('pressed');
    input.rest();
    const start = event.clientY, origin = scroller.scrollTop;
    const perPixel = range() / Math.max(1, track.offsetHeight - thumb.offsetHeight);
    const move = (moved: PointerEvent) => { scroller.scrollTop = origin + (moved.clientY - start) * perPixel; };
    const up = () => {
      dragging = false;
      thumb.classList.remove('pressed');
      input.wake();
      thumb.removeEventListener('pointermove', move);
      thumb.removeEventListener('pointerup', up);
      show();
    };
    thumb.addEventListener('pointermove', move);
    thumb.addEventListener('pointerup', up);
  });
  track.addEventListener('wheel', event => scroller.dispatchEvent(new WheelEvent('wheel', event)), { passive: true });

  queueLayout();
  return { refresh: queueLayout, show };
}
