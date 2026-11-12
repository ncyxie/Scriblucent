import { noteOptions } from './options';

const pending = new Set<() => (() => void) | undefined>();
let frame = 0;
function queue(measure: () => (() => void) | undefined) {
  pending.add(measure);
  if (!frame) frame = requestAnimationFrame(() => {
    frame = 0;
    const work = [...pending]; pending.clear();
    // A whole-note font change measures all affected titles before writing any gutters.
    const writes = work.map(read => read());
    for (const write of writes) write?.();
  });
}

/** Keep controls beside the first visible line, including inline font sizes, indentation and
 * heading styles. Only the title is observed; editing the section's body does no layout work. */
export function followToggleTitle(root: HTMLElement, content: HTMLElement, arrow: HTMLButtonElement) {
  let title: HTMLElement | null = null, destroyed = false;
  const set = (element: HTMLElement, property: string, value: string) => { if (element.style.getPropertyValue(property) !== value) element.style.setProperty(property, value); };
  const observer = typeof ResizeObserver === 'undefined' ? null : new ResizeObserver(() => schedule());
  function align() {
    if (destroyed || !root.isConnected) return;
    const next = content.querySelector<HTMLElement>(':scope > [data-toggle-title]');
    if (!next) return;
    if (next !== title) { observer?.disconnect(); title = next; observer?.observe(title); }
    const box = root.getBoundingClientRect();
    if (!box.width) return;
    const scale = noteOptions.zoom || 1, style = getComputedStyle(title);
    const walker = document.createTreeWalker(title, NodeFilter.SHOW_TEXT);
    let line: DOMRect | null = null;
    for (let text = walker.nextNode(); text; text = walker.nextNode()) {
      if (text.parentElement?.closest('[contenteditable="false"]')) continue;
      const at = text.textContent?.search(/\S/) ?? -1; if (at < 0) continue;
      const range = document.createRange(); range.setStart(text, at); range.setEnd(text, at + 1);
      const rect = range.getBoundingClientRect(); if (rect.height) { line = rect; break; }
    }
    const titleBox = title.getBoundingClientRect();
    const lineHeight = line ? line.height / scale : parseFloat(style.lineHeight) || parseFloat(style.fontSize) * 1.2;
    const icon = Math.max(14, Math.min(36, Math.round(lineHeight * .6)));
    const size = Math.max(24, icon + 8), gutter = size + 4;
    const top = ((line?.top ?? titleBox.top) - box.top) / scale + lineHeight / 2 - size / 2;
    const left = Math.max(0, ((line?.left ?? titleBox.left) - box.left) / scale - gutter);
    const options = root.querySelector<HTMLElement>(':scope > .structural-menu-trigger');
    return () => {
      if (destroyed) return;
      set(root, '--toggle-gutter', `${gutter}px`);
      set(arrow, 'width', `${size}px`); set(arrow, 'height', `${size}px`);
      set(arrow, 'left', `${Math.round(left * 2) / 2}px`); set(arrow, 'top', `${Math.round(top * 2) / 2}px`);
      set(arrow, '--disclosure-size', `${icon}px`);
      if (options) set(options, 'top', `${top + size / 2 - 12}px`);
    };
  }
  function schedule() { if (!destroyed) queue(align); }
  schedule();
  return { schedule, destroy() { destroyed = true; pending.delete(align); observer?.disconnect(); } };
}
