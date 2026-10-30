import { Extension } from '@tiptap/core';
import { Plugin } from '@tiptap/pm/state';
import type { EditorView } from '@tiptap/pm/view';
import { noteOptions } from './options';

/**
 * The old editor's smooth caret (SmoothCaretBehavior): short moves along a line glide for 85 ms
 * (ease-out) instead of jumping: Left/Right, Backspace, Delete and typing. Any other key, the
 * mouse, scrolling, a selection, IME composition or a move to another line shows the caret where
 * it is at once. While it glides the browser's caret is hidden, so the blink stays native. Off
 * when the app's motion is off or Windows is in high contrast.
 */

const GlideMs = 85;
const Easing = 'cubic-bezier(0.25, 0.46, 0.45, 0.94)';
const GlideKeys = new Set(['ArrowLeft', 'ArrowRight', 'Backspace', 'Delete']);

interface Caret { left: number; top: number; height: number }

class SmoothCaret {
  private readonly element: HTMLDivElement;
  private last: Caret | null = null;
  private pending = false;
  private animation: Animation | null = null;
  private target: Caret | null = null;
  private hiddenIn: HTMLElement | null = null;
  private readonly highContrast = typeof matchMedia === 'function' ? matchMedia('(forced-colors: active)') : null;

  constructor(private readonly view: EditorView) {
    this.element = document.createElement('div');
    this.element.className = 'note-caret';
    this.element.hidden = true;
    view.dom.parentElement?.appendChild(this.element);
  }

  destroy() { this.cancel(); this.element.remove(); }

  private get enabled() { return !noteOptions.reducedMotion && !this.highContrast?.matches; }

  /** A key is about to change the text or move the caret: may it glide? */
  keyDown(event: KeyboardEvent) {
    const plain = !event.ctrlKey && !event.altKey && !event.metaKey;
    const typed = plain && event.key.length === 1;
    this.pending = !event.isComposing && plain && !event.shiftKey && GlideKeys.has(event.key) || typed && !event.isComposing;
    if (!this.pending) this.cancel();
  }

  /** Where the caret is now, relative to the scrolling content. */
  private measure(): Caret | null {
    const { state } = this.view;
    if (!state.selection.empty) return null;
    try {
      const at = this.view.coordsAtPos(state.selection.head);
      const host = this.element.parentElement!;
      const box = host.getBoundingClientRect();
      return { left: at.left - box.left + host.scrollLeft, top: at.top - box.top + host.scrollTop, height: at.bottom - at.top };
    } catch {
      return null;
    }
  }

  /** After the document or selection changed. */
  update() {
    const glide = this.pending;
    this.pending = false;
    const from = this.animation ? this.current() : this.last;
    const to = this.measure();
    this.last = to;
    const parent = this.view.state.selection.$head.parent.type.name;
    if (!glide || !to || !from || !this.enabled || this.view.composing || !this.view.hasFocus() || (parent !== 'paragraph' && parent !== 'heading')) { this.cancel(); return; }
    const dx = to.left - from.left;
    const sameLine = Math.abs(to.top - from.top) < 0.75 && Math.abs(to.height - from.height) < 0.75;
    const host = this.element.parentElement!;
    const visible = to.top + to.height / 2 >= host.scrollTop && to.top + to.height / 2 <= host.scrollTop + host.clientHeight;
    if (!sameLine || Math.abs(dx) <= 0.1 || Math.abs(dx) > Math.max(40, 3 * to.height) || !visible) { this.cancel(); return; }
    this.start(from, to);
  }

  /** The glide's position right now, when it is under way. */
  private current(): Caret | null {
    if (!this.animation || !this.target) return this.last;
    const box = this.element.getBoundingClientRect();
    const host = this.element.parentElement!;
    const hostBox = host.getBoundingClientRect();
    return { left: box.left - hostBox.left + host.scrollLeft, top: this.target.top, height: this.target.height };
  }

  private start(from: Caret, to: Caret) {
    this.animation?.cancel();
    this.target = to;
    const style = this.element.style;
    style.left = `${to.left}px`;
    style.top = `${to.top}px`;
    style.height = `${to.height}px`;
    this.element.hidden = false;
    // The browser's caret is hidden on its paragraph only (one element to restyle, not the note).
    const $head = this.view.state.selection.$head;
    const block = $head.parent.isTextblock && $head.depth > 0 ? this.view.nodeDOM($head.before()) : null;
    if (block instanceof HTMLElement) { block.setAttribute('data-caret-hidden', ''); this.hiddenIn = block; }
    this.animation = this.element.animate(
      [{ transform: `translateX(${from.left - to.left}px)` }, { transform: 'translateX(0)' }],
      { duration: GlideMs, easing: Easing },
    );
    const animation = this.animation;
    animation.onfinish = () => { if (this.animation === animation) this.cancel(); };
  }

  /** Shows the browser's caret where it is (it blinks on from there). */
  cancel() {
    this.animation?.cancel();
    this.animation = null;
    this.target = null;
    this.element.hidden = true;
    this.hiddenIn?.removeAttribute('data-caret-hidden');
    this.hiddenIn = null;
  }
}

export const NoteSmoothCaret = Extension.create({
  name: 'noteSmoothCaret',
  addProseMirrorPlugins() {
    let caret: SmoothCaret | null = null;
    const cancel = () => caret?.cancel();
    return [
      new Plugin({
        view: view => {
          caret = new SmoothCaret(view);
          const host = view.dom.parentElement;
          host?.addEventListener('scroll', cancel, { passive: true });
          window.addEventListener('resize', cancel);
          return {
            update: (_view, previous) => {
              if (_view.state.doc !== previous.doc || !_view.state.selection.eq(previous.selection)) caret?.update();
            },
            destroy: () => {
              host?.removeEventListener('scroll', cancel);
              window.removeEventListener('resize', cancel);
              caret?.destroy();
              caret = null;
            },
          };
        },
        props: {
          handleDOMEvents: {
            keydown: (_view, event) => { caret?.keyDown(event); return false; },
            mousedown: () => { cancel(); return false; },
            wheel: () => { cancel(); return false; },
            blur: () => { cancel(); return false; },
            compositionstart: () => { cancel(); return false; },
          },
        },
      }),
    ];
  },
});
