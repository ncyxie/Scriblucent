import type { Node as PMNode } from '@tiptap/pm/model';
import { TextSelection } from '@tiptap/pm/state';
import type { EditorView } from '@tiptap/pm/view';
import { noteOptions } from './options';
import { cancelMenuClose, closeMenu, placeMenu } from './menuPlacement';
import { FormattingStep } from './paragraphs';

/** Menu separator matching native WPF MenuItem.SeparatorStyleKey. */
export function menuSeparator(): HTMLDivElement {
  const sep = document.createElement('div');
  sep.className = 'menu-separator';
  sep.setAttribute('role', 'separator');
  return sep;
}

/** Deletes a block node as one undoable step, keeping an empty paragraph if it was the only child. */
export function deleteBlockNode(view: EditorView, pos: number | undefined, node: PMNode): boolean {
  if (pos === undefined || !view.editable) return false;
  const { state } = view;
  const current = state.doc.nodeAt(pos);
  if (!current || current.type !== node.type) return false;
  const $pos = state.doc.resolve(pos);
  const tr = state.tr;
  const to = pos + current.nodeSize;
  const soleBlock = $pos.parent.childCount === 1
    || ($pos.depth === 0 && pos === 0 && to === state.doc.content.size)
    || ($pos.depth === 0 && state.doc.childCount === 2 && state.doc.lastChild?.type.name === 'footnotes' && pos === 0);
  if (soleBlock && state.schema.nodes.paragraph) {
    tr.replaceWith(pos, to, state.schema.nodes.paragraph.create({ lineHeight: noteOptions.lineSpacingMultiplier }));
    tr.setSelection(TextSelection.near(tr.doc.resolve(pos + 1)));
  } else {
    tr.delete(pos, to);
    tr.setSelection(TextSelection.near(tr.doc.resolve(Math.min(pos, tr.doc.content.size))));
  }
  view.dispatch(tr.setMeta(FormattingStep, true).scrollIntoView());
  view.focus();
  return true;
}

/** Structural controls share one quiet gutter button and the editor's existing menu surface. */
export function blockMenu(root: HTMLElement, menu: HTMLElement, view: EditorView, columns = false) {
  const trigger = document.createElement('button'); trigger.type = 'button'; trigger.textContent = '⋯';
  trigger.className = `structural-menu-trigger${columns ? ' column-menu-trigger' : ''}`; trigger.contentEditable = 'false';
  trigger.title = noteOptions.menuStrings?.blockOptions ?? 'Block options'; trigger.setAttribute('aria-label', trigger.title);
  trigger.setAttribute('aria-expanded', 'false'); trigger.setAttribute('aria-haspopup', 'dialog');
  menu.classList.add('slash-menu', 'structural-menu'); menu.setAttribute('role', 'dialog'); menu.tabIndex = -1; menu.hidden = true;
  menu.setAttribute('aria-label', trigger.title); root.append(trigger);
  const refreshLabel = () => { trigger.title = noteOptions.menuStrings?.blockOptions ?? 'Block options'; trigger.setAttribute('aria-label', trigger.title); menu.setAttribute('aria-label', trigger.title); };
  document.addEventListener('note-options', refreshLabel);
  const close = (immediate = false) => {
    document.removeEventListener('mousedown', outside, true);
    document.removeEventListener('keydown', key);
    trigger.setAttribute('aria-expanded', 'false');
    if (menu.hidden) return;
    closeMenu(menu, () => {
      menu.hidden = true;
      if (root.isConnected && menu.parentElement !== root) root.append(menu);
      else if (!root.isConnected) menu.remove();
    }, immediate);
  };
  menu.addEventListener('click', event => { if (event.target instanceof Element && event.target.closest('button')) { close(); view.focus(); } }, true);
  trigger.onmousedown = event => event.preventDefault();
  trigger.onclick = event => {
    if (!menu.hidden && !menu.classList.contains('menu-closing')) { close(); return; }
    cancelMenuClose(menu);
    view.dom.parentElement!.append(menu); menu.hidden = false; trigger.setAttribute('aria-expanded', 'true');
    document.addEventListener('mousedown', outside, true); document.addEventListener('keydown', key);
    placeMenu(menu, view.dom.parentElement!, trigger.getBoundingClientRect(), true);
    if (event.detail === 0) menu.querySelector<HTMLElement>('select,button:not(:disabled)')?.focus();
    else menu.focus({ preventScroll: true });
  };
  const outside = (event: MouseEvent) => { if (!menu.hidden && !menu.contains(event.target as Node) && !trigger.contains(event.target as Node)) close(); };
  const key = (event: KeyboardEvent) => { if (!menu.hidden && event.key === 'Escape') { event.preventDefault(); event.stopPropagation(); close(); trigger.focus(); } };
  return { trigger, close, destroy() { document.removeEventListener('note-options', refreshLabel); document.removeEventListener('mousedown', outside, true); document.removeEventListener('keydown', key); if (!menu.classList.contains('menu-closing')) menu.remove(); } };
}
