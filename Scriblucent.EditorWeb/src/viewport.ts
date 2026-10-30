import type { EditorView } from '@tiptap/pm/view';

/**
 * The document positions on screen: the text at the top and bottom of the window, looked up
 * inside the text column (a point at the window's edge can be in the scrollbar's gutter, which
 * has no position and would make "everything" visible).
 */
export function visiblePositions(view: EditorView): { from: number; to: number } {
  const size = view.state.doc.content.size;
  try {
    const box = view.dom.getBoundingClientRect();
    const x = Math.max(box.left + 2, Math.min(box.right - 2, box.left + 24));
    const top = Math.max(0, box.top) + 1;
    const bottom = Math.min(window.innerHeight, box.bottom) - 1;
    const from = view.posAtCoords({ left: x, top })?.pos ?? 0;
    const to = bottom > top ? view.posAtCoords({ left: x, top: bottom })?.pos ?? size : from;
    return { from: Math.min(from, to), to: Math.max(from, to) };
  } catch {
    return { from: 0, to: size };
  }
}
