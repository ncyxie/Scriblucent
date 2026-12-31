import type { EditorView } from '@tiptap/pm/view';
import { noteOptions } from './options';
import { placeMenu } from './menuPlacement';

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
  const close = () => { document.removeEventListener('mousedown', outside, true); document.removeEventListener('keydown', key); menu.classList.remove('menu-opening'); menu.hidden = true; trigger.setAttribute('aria-expanded', 'false'); if (menu.parentElement !== root) root.append(menu); };
  menu.addEventListener('click', event => { if (event.target instanceof Element && event.target.closest('button')) { close(); view.focus(); } }, true);
  trigger.onmousedown = event => event.preventDefault();
  trigger.onclick = event => {
    if (!menu.hidden) { close(); return; }
    view.dom.parentElement!.append(menu); menu.hidden = false; trigger.setAttribute('aria-expanded', 'true');
    menu.classList.remove('menu-opening'); void menu.offsetWidth; menu.classList.add('menu-opening');
    document.addEventListener('mousedown', outside, true); document.addEventListener('keydown', key);
    placeMenu(menu, view.dom.parentElement!, trigger.getBoundingClientRect(), true);
    if (event.detail === 0) menu.querySelector<HTMLElement>('select,button:not(:disabled)')?.focus();
    else menu.focus({ preventScroll: true });
  };
  const outside = (event: MouseEvent) => { if (!menu.hidden && !menu.contains(event.target as Node) && !trigger.contains(event.target as Node)) close(); };
  const key = (event: KeyboardEvent) => { if (!menu.hidden && event.key === 'Escape') { event.preventDefault(); event.stopPropagation(); close(); trigger.focus(); } };
  return { trigger, close, destroy() { document.removeEventListener('note-options', refreshLabel); document.removeEventListener('mousedown', outside, true); document.removeEventListener('keydown', key); menu.remove(); } };
}
