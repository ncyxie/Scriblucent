import { Extension } from '@tiptap/core';
import { Fragment } from '@tiptap/pm/model';
import { Plugin, PluginKey, TextSelection, type EditorState, type Transaction } from '@tiptap/pm/state';
import type { EditorView } from '@tiptap/pm/view';
import { applyList } from './lists';
import { noteOptions } from './options';
import { FormattingStep } from './paragraphs';
import { applyBlockType, type BlockType } from './styles';
import { cancelMenuClose, closeMenu, placeMenu } from './menuPlacement';
import { wrapInCallout } from './callout';
import { insertFormula } from './math';
import { insertContainer } from './containers';
import { noteAction } from './attachments';
import { insertFootnote } from './footnotes';

/**
 * The / menu (as in Notion): "/" typed at the start of a line or after a space opens a list of
 * block styles at the caret; typing on filters it, arrows and Enter/Tab choose, Esc or a click
 * elsewhere closes it, and the typed "/query" goes when an item is chosen (one undo step). It
 * follows the Markdown setting. Styled like the app's menus, with a static shadow.
 */

interface SlashState { open: boolean; from: number; query: string; index: number; pointer?: boolean }
const Closed: SlashState = { open: false, from: 0, query: '', index: 0 };
const SlashKey = new PluginKey<SlashState>('noteSlashMenu');

interface Item { id: string; fallback: string; keywords: string; apply: (tr: Transaction) => boolean }

const block = (type: BlockType) => (tr: Transaction) => applyBlockType(tr, type);

const Items: Item[] = [
  { id: 'text', fallback: 'Text', keywords: 'paragraph normal plain', apply: block('paragraph') },
  { id: 'heading1', fallback: 'Heading 1', keywords: 'h1 title', apply: block('heading1') },
  { id: 'heading2', fallback: 'Heading 2', keywords: 'h2 subtitle', apply: block('heading2') },
  { id: 'heading3', fallback: 'Heading 3', keywords: 'h3', apply: block('heading3') },
  { id: 'heading4', fallback: 'Heading 4', keywords: 'h4', apply: block('heading4') },
  { id: 'heading5', fallback: 'Heading 5', keywords: 'h5', apply: block('heading5') },
  { id: 'heading6', fallback: 'Heading 6', keywords: 'h6', apply: block('heading6') },
  { id: 'bullet', fallback: 'Bulleted list', keywords: 'bullets unordered ul', apply: tr => applyList(tr, 'bullet', noteOptions.lastBulletStyle, { toggle: false, explicit: false }) },
  { id: 'number', fallback: 'Numbered list', keywords: 'numbers ordered ol', apply: tr => applyList(tr, 'number', noteOptions.lastNumberStyle, { toggle: false, explicit: false }) },
  { id: 'check', fallback: 'Checklist', keywords: 'todo task checkbox', apply: tr => applyList(tr, 'check', null, { toggle: false, explicit: true }) },
  { id: 'quote', fallback: 'Quote', keywords: 'blockquote citation', apply: block('quote') },
  { id: 'callout', fallback: 'Callout', keywords: 'admonition note tip warning info box', apply: tr => wrapInCallout(tr) },
  { id: 'toggle', fallback: 'Collapsible section', keywords: 'toggle fold collapse details', apply: tr => insertContainer(tr, 'toggle') },
  ...[1, 2, 3].map(level => ({ id: `toggleHeading${level}`, fallback: `Collapsible heading ${level}`, keywords: `toggle fold heading h${level}`, apply: (tr: Transaction) => insertContainer(tr, 'toggle', level) })),
  { id: 'columns', fallback: 'Two columns', keywords: 'layout columns side by side', apply: tr => insertContainer(tr, 'columns') },
  { id: 'embed', fallback: 'Another note', keywords: 'embed note page part transclude include show inside', apply: () => true },
  { id: 'attachment', fallback: 'Attach a file', keywords: 'file audio pdf video document attachment', apply: () => true },
  { id: 'formula', fallback: 'Formula', keywords: 'math equation latex katex block', apply: tr => insertFormula(tr, true) },
  { id: 'inlineFormula', fallback: 'Inline formula', keywords: 'math equation latex katex inline', apply: tr => insertFormula(tr, false) },
  { id: 'footnote', fallback: 'Footnote', keywords: 'reference source citation note', apply: tr => insertFootnote(tr, true) },
  { id: 'code', fallback: 'Code block', keywords: 'code pre monospace', apply: block('codeBlock') },
  { id: 'divider', fallback: 'Divider', keywords: 'rule line hr separator', apply: insertDivider },
  { id: 'link', fallback: 'Link', keywords: 'url hyperlink web note', apply: () => true },
];

function insertDivider(tr: Transaction): boolean {
  const { $from } = tr.selection;
  const schema = tr.doc.type.schema;
  const parent = $from.node(-1);
  const index = $from.index(-1);
  const rule = schema.nodes.horizontalRule.create();
  // An empty line becomes the divider (and a line after it); otherwise it goes below the line.
  if ($from.parent.content.size === 0) {
    const nodes = [rule, schema.nodes.paragraph.create()];
    if (!parent.canReplace(index, index + 1, Fragment.fromArray(nodes))) return false;
    tr.replaceWith($from.before(), $from.after(), nodes);
    tr.setSelection(TextSelection.create(tr.doc, $from.before() + rule.nodeSize + 1));
    return true;
  }
  if (!parent.canReplace(index + 1, index + 1, Fragment.from(rule))) return false;
  tr.insert($from.after(), rule);
  return true;
}

const label = (item: Item) => noteOptions.menuStrings?.[item.id] ?? item.fallback;

function matches(query: string): Item[] {
  const q = query.trim().toLocaleLowerCase();
  if (!q) return Items;
  return Items.filter(item => label(item).toLocaleLowerCase().includes(q) || item.fallback.toLowerCase().includes(q) || item.keywords.includes(q));
}

let sendLinkRequest: () => void = () => {};
export const onSlashLink = (handler: () => void) => { sendLinkRequest = handler; };

let openMenu: SlashState = Closed;
/** Whether the menu is open (Escape then closes it instead of reaching the app). */
export const isSlashMenuOpen = () => openMenu.open;

function choose(view: EditorView, state: SlashState, item: Item) {
  const tr = view.state.tr.setMeta(SlashKey, Closed);
  // A formula takes the size of the words it stands among, also where it is first on its line.
  const { storedMarks, selection } = view.state, marks = storedMarks ?? selection.$from.marks();
  tr.delete(state.from, selection.head).setStoredMarks(marks);
  if (item.id === 'link') {
    view.dispatch(tr);
    sendLinkRequest();
    return;
  }
  if (item.id === 'attachment' || item.id === 'embed') { view.dispatch(tr); noteAction(item.id === 'embed' ? 'insertNote' : 'insertFile'); return; }
  item.apply(tr);
  view.dispatch(tr.setMeta(FormattingStep, true).scrollIntoView());
  view.focus();
}

const renderedKey = new WeakMap<HTMLElement, string>();

function render(menu: HTMLElement, view: EditorView, state: SlashState) {
  if (!state.open) {
    renderedKey.delete(menu);
    if (!menu.hidden && !menu.classList.contains('menu-closing')) closeMenu(menu, () => { menu.hidden = true; });
    return;
  }
  const items = matches(state.query);
  if (!items.length) {
    renderedKey.delete(menu);
    if (!menu.hidden && !menu.classList.contains('menu-closing')) closeMenu(menu, () => { menu.hidden = true; });
    return;
  }
  const active = ((state.index % items.length) + items.length) % items.length;
  const key = `${state.from}:${state.query}:${items.map(i => i.id).join(',')}`;
  const opening = menu.hidden === true || menu.classList.contains('menu-closing');
  cancelMenuClose(menu);
  if (renderedKey.get(menu) === key && !opening) {
    const rows = menu.querySelectorAll<HTMLElement>('.slash-item');
    rows.forEach((row, i) => {
      row.classList.toggle('active', i === active);
      if (!state.pointer) delete row.dataset.light;
    });
    if (!state.pointer) rows[active]?.scrollIntoView({ block: 'nearest' });
    return;
  }
  renderedKey.set(menu, key);
  menu.replaceChildren(...items.map((item, i) => {
    const row = document.createElement('div');
    row.className = i === active ? 'slash-item active' : 'slash-item';
    row.dataset.index = String(i);
    row.textContent = label(item);
    row.addEventListener('mousedown', event => { event.preventDefault(); choose(view, state, item); });
    return row;
  }));
  menu.hidden = false;
  placeMenu(menu, menu.parentElement!, view.coordsAtPos(state.from), opening);
  if (!state.pointer) menu.querySelector('.active')?.scrollIntoView({ block: 'nearest' });
}

export const NoteSlashMenu = Extension.create({
  name: 'noteSlashMenu',
  priority: 220,
  addProseMirrorPlugins() {
    return [
      new Plugin<SlashState>({
        key: SlashKey,
        state: {
          init: () => Closed,
          apply(tr, value, _old, state): SlashState {
            const meta = tr.getMeta(SlashKey) as SlashState | undefined;
            let next = meta ?? value;
            if (!next.open) return Closed;
            if (!meta && tr.docChanged) next = { ...next, from: tr.mapping.map(next.from) };
            const { from, head, empty } = state.selection;
            const $slash = state.doc.resolve(next.from);
            // Closes when the caret leaves the "/query", or the "/" is gone.
            if (!empty || head <= next.from || state.doc.textBetween(next.from, next.from + 1) !== '/' || !$slash.sameParent(state.doc.resolve(from))) return Closed;
            const query = state.doc.textBetween(next.from + 1, head);
            if (/\s/.test(query) && !matches(query).length) return Closed;
            return { ...next, query, index: query === next.query ? next.index : 0 };
          },
        },
        props: {
          handleTextInput(view, from, to, text) {
            if (text !== '/' || from !== to || !noteOptions.markdownShortcuts) return false;
            const $from = view.state.doc.resolve(from);
            if (!$from.parent.isTextblock || $from.parent.type.spec.code) return false;
            const before = $from.parent.textBetween(0, $from.parentOffset, undefined, '￼');
            if (before && !/\s$/.test(before)) return false;
            view.dispatch(view.state.tr.insertText('/', from, to).setMeta(SlashKey, { open: true, from, query: '', index: 0 }));
            return true;
          },
          handleKeyDown(view, event) {
            const state = SlashKey.getState(view.state);
            if (!state?.open) return false;
            const items = matches(state.query);
            if (!items.length) return false;
            const move = (by: number) => view.dispatch(view.state.tr.setMeta(SlashKey, { ...state, index: (state.index + by + items.length) % items.length, pointer: false }));
            switch (event.key) {
              case 'ArrowDown': move(1); return true;
              case 'ArrowUp': move(-1); return true;
              case 'Enter':
              case 'Tab': choose(view, state, items[state.index % items.length]); return true;
              case 'Escape': view.dispatch(view.state.tr.setMeta(SlashKey, Closed)); return true;
              default: return false;
            }
          },
          handleDOMEvents: {
            blur(view) {
              if (SlashKey.getState(view.state)?.open) view.dispatch(view.state.tr.setMeta(SlashKey, Closed));
              return false;
            },
          },
        },
        view(view) {
          const menu = document.createElement('div');
          menu.className = 'slash-menu';
          menu.hidden = true;
          menu.setAttribute('role', 'listbox');
          menu.addEventListener('pointermove', event => {
            const row = (event.target as Element | null)?.closest<HTMLElement>('.slash-item');
            const state = SlashKey.getState(view.state);
            if (!row || !state?.open) return;
            const index = Number(row.dataset.index);
            if (!Number.isInteger(index) || index === state.index) return;
            view.dispatch(view.state.tr.setMeta(SlashKey, { ...state, index, pointer: true }));
          });
          view.dom.parentElement?.appendChild(menu);
          return {
            update(updated: EditorView, previous: EditorState) {
              const state = SlashKey.getState(updated.state)!;
              openMenu = state;
              if (state !== SlashKey.getState(previous)) render(menu, updated, state);
            },
            destroy() { menu.remove(); openMenu = Closed; },
          };
        },
      }),
    ];
  },
});

