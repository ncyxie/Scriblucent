import { noteOptions } from './options';
import type { RestingTextInput } from './textInput';

/**
 * The old editor's wheel scrolling, as the rest of the app scrolls (SmoothScrollBehavior): a notch
 * moves 0.23 of the viewport and the view eases toward the target, settling in about 200 ms;
 * fast flicks speed up but are capped, and the target never runs more than about half a screen
 * ahead. Shift+wheel scrolls sideways; Ctrl+wheel stays zoom. With the app's motion off a notch
 * moves at once.
 */

const ViewportPerNotch = 0.23;
const Smoothing = 0.014979;
const BaseSpeed = 1.7;
const ExtraSpeed = 5.4;
const StopDistance = 0.3;

/** While the wheel moves the note it is a layer of its own (the browser then moves it without
 * painting it again each frame); after it settles the layer goes, so typing is not slowed. */
const LayerHoldMs = 300;

export function smoothWheel(scroller: HTMLElement, input?: RestingTextInput) {
  const target = { x: scroller.scrollLeft, y: scroller.scrollTop };
  let running = false;
  let lastFrame = 0;
  let stillFrames = 0;
  let layerTimer = 0;
  let animationFrame = 0;
  // While the text moves, the mouse meets this instead: after each frame the browser looks for what
  // lies under the mouse, and among the lines of a long note that takes most of a frame.
  const cover = document.createElement('div');
  cover.className = 'wheel-cover';
  cover.style.cssText = 'position: fixed; inset: 0; z-index: 4; pointer-events: none';
  document.body.append(cover);
  const uncover = () => { cover.style.pointerEvents = 'none'; };
  // A press goes to the text: with its target gone, the browser looks again for what was pressed.
  cover.addEventListener('pointerdown', () => { cover.remove(); uncover(); });
  const holdLayer = () => {
    clearTimeout(layerTimer);
    scroller.classList.add('wheel-scrolling');
    input?.rest();
  };
  const releaseLayer = () => {
    clearTimeout(layerTimer);
    layerTimer = window.setTimeout(() => { scroller.classList.remove('wheel-scrolling'); input?.wake(); }, LayerHoldMs);
  };

  const frame = (time: number) => {
    if (!running) return;
    const dt = Math.min(200, Math.max(1000 / 240, lastFrame ? time - lastFrame : 1000 / 60));
    lastFrame = time;
    const step = (current: number, goal: number, size: number) => {
      const remaining = goal - current;
      if (Math.abs(remaining) < StopDistance) return goal;
      const eased = remaining * (1 - Math.exp(-Smoothing * dt));
      const f = Math.min(Math.abs(remaining) / size, 1);
      const cap = size * (BaseSpeed + f * ExtraSpeed) * dt / 1000;
      return current + Math.sign(eased) * Math.min(Math.abs(eased), cap);
    };
    const fromY = scroller.scrollTop;
    const fromX = scroller.scrollLeft;
    const y = step(fromY, target.y, scroller.clientHeight);
    const x = step(fromX, target.x, scroller.clientWidth);
    if (y !== fromY) scroller.scrollTop = y;
    if (x !== fromX) scroller.scrollLeft = x;
    // Done at the target, or where the browser stops it (an edge, or a target between two device
    // pixels it cannot reach): a loop that never ended kept the layer and slowed everything.
    const arrived = Math.abs(target.y - y) < StopDistance && Math.abs(target.x - x) < StopDistance;
    const moved = Math.abs(scroller.scrollTop - fromY) >= 0.01 || Math.abs(scroller.scrollLeft - fromX) >= 0.01;
    stillFrames = moved ? 0 : stillFrames + 1;
    if (arrived || stillFrames >= 3) { running = false; lastFrame = 0; stillFrames = 0; uncover(); releaseLayer(); return; }
    animationFrame = requestAnimationFrame(frame);
  };

  // Anything else that scrolls (the keyboard, the caret, find, the scrollbar) moves the target.
  scroller.addEventListener('scroll', () => {
    if (running) return;
    target.x = scroller.scrollLeft;
    target.y = scroller.scrollTop;
  }, { passive: true });

  const wheel = (event: WheelEvent) => {
    if (event.ctrlKey) return;
    // A menu or a field of the page's own scrolls itself (the / menu, a callout's kinds, a formula's source).
    if (event.target instanceof Element && event.target.closest('.slash-menu, .note-math-source')) return;
    const unit = event.deltaMode === 1 ? 1 / 3 : event.deltaMode === 2 ? 1 / ViewportPerNotch : 1 / 100;
    const sideways = event.shiftKey || Math.abs(event.deltaX) > Math.abs(event.deltaY);
    const notches = (sideways && !event.shiftKey ? event.deltaX : event.deltaY || event.deltaX) * unit;
    const size = sideways ? scroller.clientWidth : scroller.clientHeight;
    const max = sideways ? scroller.scrollWidth - scroller.clientWidth : scroller.scrollHeight - scroller.clientHeight;
    if (max <= 0) return;
    event.preventDefault();
    const axis = sideways ? 'x' : 'y';
    const current = sideways ? scroller.scrollLeft : scroller.scrollTop;
    if (!running) { target.x = scroller.scrollLeft; target.y = scroller.scrollTop; }
    const lead = Math.max(0.6 * size, 240) * (scroller.clientWidth >= 1200 ? 0.8 : 1);
    target[axis] = Math.max(0, Math.min(max, Math.max(current - lead, Math.min(current + lead, target[axis] + notches * ViewportPerNotch * size))));
    if (noteOptions.reducedMotion) {
      scroller.scrollTop = target.y;
      scroller.scrollLeft = target.x;
      return;
    }
    if (!running) {
      running = true;
      lastFrame = 0;
      holdLayer();
      // Not while the mouse is choosing text.
      if (!event.buttons && event.target instanceof Element) {
        const cursor = getComputedStyle(event.target).cursor;
        cover.style.cursor = cursor === 'auto' ? 'text' : cursor;
        if (!cover.isConnected) document.body.append(cover);
        cover.style.pointerEvents = 'auto';
      }
      animationFrame = requestAnimationFrame(frame);
    }
  };
  for (const element of [scroller, cover]) element.addEventListener('wheel', wheel, { passive: false });
  return () => {
    cancelAnimationFrame(animationFrame);
    clearTimeout(layerTimer);
    uncover();
    input?.wake();
    running = false; lastFrame = 0; stillFrames = 0;
    target.x = target.y = 0;
    scroller.scrollLeft = scroller.scrollTop = 0;
    scroller.classList.remove('wheel-scrolling');
  };
}
