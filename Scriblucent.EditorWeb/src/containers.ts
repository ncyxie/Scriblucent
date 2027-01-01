import { Node, type Editor } from '@tiptap/core';
import { Fragment, type Node as PMNode } from '@tiptap/pm/model';
import { TextSelection, type Transaction } from '@tiptap/pm/state';
import { FormattingStep } from './paragraphs';
import { noteOptions } from './options';
import { patchingBlockView } from './blockView';
import { blockMenu, deleteBlockNode, menuSeparator } from './blockMenu';
import { followToggleTitle } from './toggleLayout';
import { createElement, ChevronRight } from 'lucide';
import { resizedWidths } from './tables';
import { hasEmptyFontSize, stripFontSize } from './styles';

const label = (key: string, fallback: string) => noteOptions.menuStrings?.[key] ?? fallback;
let layoutFrame = 0;
export function structuralLayout() {
  if (!layoutFrame) layoutFrame = requestAnimationFrame(() => { layoutFrame = 0; document.dispatchEvent(new Event('note-layout')); });
}
const foldKey = (id: string) => `fold:${noteOptions.noteId ?? 'draft'}:${id}`;
const folded = (id: string) => { try { return (localStorage.getItem(foldKey(id)) ?? (noteOptions.closedSections?.includes(id) ? '1' : '0')) === '1'; } catch { return false; } };
function remember(id: string, closed: boolean) { try { localStorage.setItem(foldKey(id), closed ? '1' : '0'); } catch { /* A disabled profile still allows folding for this session. */ } }
function button(text: string, action: () => void) {
  const element = document.createElement('button'); element.type = 'button'; element.textContent = text;
  element.addEventListener('mousedown', e => e.preventDefault()); element.addEventListener('click', action); return element;
}
function unwrap(view: Editor['view'], pos: number, node: PMNode, content: Fragment) {
  if (!view.editable) return;
  const tr = view.state.tr.replaceWith(pos, pos + node.nodeSize, content);
  view.dispatch(tr.setMeta(FormattingStep, true)); view.focus(); structuralLayout();
}

export const ToggleTitle = Node.create({ name: 'toggleTitle', content: 'inline*', defining: true,
  addNodeView: () => patchingBlockView,
  parseHTML: () => [{ tag: '[data-toggle-title]' }], renderHTML: ({ HTMLAttributes }) => ['div', { ...HTMLAttributes, 'data-toggle-title': '' }, 0] });
export const ToggleBody = Node.create({ name: 'toggleBody', content: 'block+',
  parseHTML: () => [{ tag: '[data-toggle-body]' }], renderHTML: () => ['div', { 'data-toggle-body': '' }, 0] });
export const NoteToggle = Node.create({
  name: 'toggle', group: 'block', content: 'toggleTitle toggleBody', defining: true,
  addAttributes: () => ({ level: { default: 0, parseHTML: e => Number(e.dataset.level) || 0, renderHTML: a => ({ 'data-level': a.level }) } }),
  parseHTML: () => [{ tag: 'section[data-note-toggle]' }],
  renderHTML: ({ HTMLAttributes }) => ['section', { ...HTMLAttributes, 'data-note-toggle': '' }, 0],
  addKeyboardShortcuts() { return { 'Mod-Enter': () => exitContainer(this.editor), Backspace: () => {
    const { state, view } = this.editor, { $from, empty } = state.selection;
    if (!empty || $from.parent.type.name !== 'toggleTitle' || $from.parentOffset !== 0) return false;
    const section = $from.node(-1), pos = $from.before($from.depth - 1);
    const title = state.schema.nodes[section.attrs.level ? 'heading' : 'paragraph'].create({ blockId: section.attrs.blockId, ...(section.attrs.level ? { level: section.attrs.level } : {}) }, $from.parent.content);
    unwrap(view, pos, section, Fragment.from(title).append(section.lastChild!.content)); return true;
  }, Enter: () => {
    const { state, view } = this.editor, { $from } = state.selection;
    if ($from.parent.type.name !== 'toggleTitle') {
      if (state.selection.empty && $from.parent.type.name === 'paragraph' && !$from.parent.content.size && $from.depth > 2
        && $from.node(-1).type.name === 'toggleBody' && $from.index($from.depth - 1) === $from.node(-1).childCount - 1) return exitContainer(this.editor);
      return false;
    }
    const dom = view.domAtPos($from.pos).node; revealBlock(dom instanceof Element ? dom : dom.parentElement);
    view.dispatch(state.tr.setSelection(TextSelection.near(state.doc.resolve($from.after() + 1))).scrollIntoView()); return true;
  } }; },
  addNodeView: () => ({ node: initial, view, getPos }) => {
    let node = initial; const dom = document.createElement('section'), contentDOM = document.createElement('div');
    dom.className = 'note-toggle'; contentDOM.className = 'toggle-content';
    const disclosure = button('', () => setClosed(!dom.classList.contains('folded')));
    const chevron = createElement(ChevronRight); chevron.setAttribute('aria-hidden', 'true'); disclosure.append(chevron);
    disclosure.className = 'toggle-disclosure'; disclosure.contentEditable = 'false';
    const actions = document.createElement('div'); actions.className = 'container-actions toggle-menu'; actions.contentEditable = 'false';
    const removeSection = button(label('unwrapSection', 'Remove section'), () => {
      const pos = getPos(); if (pos === undefined || !view.editable) return;
      const title = view.state.schema.nodes[node.attrs.level ? 'heading' : 'paragraph'].create({ ...node.firstChild!.attrs, blockId: node.attrs.blockId, ...(node.attrs.level ? { level: node.attrs.level } : {}) }, node.firstChild!.content);
      unwrap(view, pos, node, Fragment.from(title).append(node.lastChild!.content));
    });
    const deleteSection = button(label('deleteSection', 'Delete section'), () => {
      deleteBlockNode(view, getPos(), node);
      structuralLayout();
    });
    deleteSection.classList.add('menu-danger');
    deleteSection.dataset.sectionAction = 'delete';
    const styleButtons: HTMLButtonElement[] = [];
    for (let i = 0; i <= 6; i++) {
      const item = button(i ? label(`heading${i}`, `Heading ${i}`) : label('text', 'Text'), () => {
        const pos = getPos(); if (pos === undefined || !view.editable) return;
        const current = view.state.doc.nodeAt(pos); if (!current || current.type !== node.type) return;
        const title = current.firstChild!;
        const sized = stripFontSize(title.content);
        const clearEmpty = hasEmptyFontSize(title);
        if (current.attrs.level === i && sized === title.content && !clearEmpty) return;
        const nextTitle = sized !== title.content || clearEmpty
          ? title.type.create({ ...title.attrs, emptyMarks: null }, sized, title.marks) : title;
        const nextToggle = current.type.create({ ...current.attrs, level: i }, Fragment.from([nextTitle, current.lastChild!]), current.marks);
        view.dispatch(view.state.tr.replaceWith(pos, pos + current.nodeSize, nextToggle).setMeta(FormattingStep, true));
      });
      item.className = 'slash-item';
      item.dataset.sectionLevel = String(i);
      item.setAttribute('role', 'menuitemradio');
      styleButtons.push(item);
      actions.append(item);
    }
    actions.append(menuSeparator(), removeSection, menuSeparator(), deleteSection);
    dom.append(disclosure, contentDOM, actions);
    const menu = blockMenu(dom, actions, view);
    const titleLayout = followToggleTitle(dom, contentDOM, disclosure);
    function setClosed(closed: boolean, moveCaret = true) {
      if (closed && dom.contains(document.activeElement) && document.activeElement !== disclosure) disclosure.focus();
      const pos = getPos(), head = view.state.selection.head;
      if (closed && moveCaret && pos !== undefined && head > pos + 1 + node.firstChild!.nodeSize && head < pos + node.nodeSize)
        view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, pos + node.firstChild!.nodeSize)));
      const changed = dom.classList.contains('folded') !== closed;
      dom.classList.toggle('folded', closed); disclosure.setAttribute('aria-expanded', String(!closed));
      disclosure.setAttribute('aria-label', label(closed ? 'expandSection' : 'collapseSection', closed ? 'Expand section' : 'Collapse section'));
      if (node.attrs.blockId) remember(node.attrs.blockId, closed);
      if (changed) structuralLayout();
    }
    let previousKey = '';
    const render = () => { dom.dataset.blockId = node.attrs.blockId ?? ''; dom.dataset.level = String(node.attrs.level); removeSection.disabled = !view.editable; deleteSection.disabled = !view.editable; removeSection.textContent = label('unwrapSection', 'Remove section'); deleteSection.textContent = label('deleteSection', 'Delete section'); styleButtons.forEach((item, i) => { const active = node.attrs.level === i; item.textContent = i ? label(`heading${i}`, `Heading ${i}`) : label('text', 'Text'); item.disabled = !view.editable; item.classList.toggle('active', active); item.setAttribute('aria-checked', String(active)); }); const key = foldKey(node.attrs.blockId); if (previousKey !== key) { previousKey = key; setClosed(folded(node.attrs.blockId), false); } };
    dom.addEventListener('note-reveal', () => setClosed(false)); render();
    const optionsChanged = () => { render(); titleLayout.schedule(); };
    document.addEventListener('note-options', optionsChanged);
    return { dom, contentDOM, update(next: PMNode) { if (next.type !== node.type) return false; const levelChanged = next.attrs.level !== node.attrs.level; const titleChanged = next.firstChild !== node.firstChild || levelChanged; node = next; render(); if (titleChanged) titleLayout.schedule(); if (levelChanged) structuralLayout(); return true; },
      destroy() { titleLayout.destroy(); menu.destroy(); document.removeEventListener('note-options', optionsChanged); },
      stopEvent: (e: Event) => e.target instanceof globalThis.Node && !contentDOM.contains(e.target),
      ignoreMutation: (m: { type: string; target: globalThis.Node }) => m.type !== 'selection' && (m.target === dom || !contentDOM.contains(m.target)) };
  },
});

export const NoteColumn = Node.create({ name: 'column', content: 'block+', defining: true,
  parseHTML: () => [{ tag: 'div[data-note-column]' }], renderHTML: () => ['div', { 'data-note-column': '' }, 0] });
export const NoteColumns = Node.create({
  name: 'columns', group: 'block', content: 'column{2,}', defining: true,
  addAttributes: () => ({
    weights: { default: null, parseHTML: e => { try { return JSON.parse(e.dataset.weights ?? 'null'); } catch { return null; } }, renderHTML: a => ({ 'data-weights': JSON.stringify(a.weights) }) },
    width: { default: null, parseHTML: e => Number(e.dataset.width) || null, renderHTML: a => a.width == null ? {} : { 'data-width': a.width } },
  }),
  parseHTML: () => [{ tag: 'section[data-note-columns]' }], renderHTML: ({ HTMLAttributes }) => ['section', { ...HTMLAttributes, 'data-note-columns': '' }, 0],
  addKeyboardShortcuts: function () { return { 'Mod-Enter': () => exitContainer(this.editor) }; },
  addNodeView: () => ({ node: initial, view, getPos }) => {
    let node = initial; const dom = document.createElement('section'), contentDOM = document.createElement('div');
    dom.className = 'note-columns'; contentDOM.className = 'column-content';
    // Only the first line reveals layout controls; reading or typing further down stays quiet.
    const revealControls = (event: PointerEvent) => {
      if (event.pointerType === 'touch') return;
      const bounds = dom.getBoundingClientRect(), scale = bounds.width / dom.offsetWidth;
      dom.classList.toggle('column-controls-visible', view.editable && event.clientY >= bounds.top && event.clientY <= bounds.top + 36 * scale);
    };
    dom.onpointerenter = dom.onpointermove = revealControls;
    dom.onpointerleave = () => dom.classList.remove('column-controls-visible');
    const actions = document.createElement('div'); actions.className = 'container-actions'; actions.contentEditable = 'false';
    const change = (children: PMNode[], weights?: number[]) => {
      const pos = getPos(); if (pos === undefined || !view.editable) return;
      if (children.length < 2) { unwrap(view, pos, node, children[0].content); return; }
      const old = Array.from({ length: node.childCount }, (_, i) => node.child(i));
      const original = node.attrs.weights ?? Array(node.childCount).fill(1);
      const replacement = node.type.create({ ...node.attrs, weights: weights ?? children.map(c => original[old.indexOf(c)] ?? 1) }, children);
      view.dispatch(view.state.tr.replaceWith(pos, pos + node.nodeSize, replacement).setMeta(FormattingStep, true)); structuralLayout();
    };
    const addColumnBtn = button(label('addColumn', 'Add column'), () => { if (node.childCount < 6) change([...Array.from({ length: node.childCount }, (_, i) => node.child(i)), view.state.schema.nodes.column.createAndFill()!]); });
    const stackBtn = button(label('flattenColumns', 'Stack content'), () => { const pos = getPos(); if (pos !== undefined) { let content = Fragment.empty; node.forEach(c => { content = content.append(c.content); }); unwrap(view, pos, node, content); } });
    const fitBtn = button(label('fitColumns', 'Fit to editor'), () => { const pos = getPos(); if (pos !== undefined && view.editable) view.dispatch(view.state.tr.setNodeAttribute(pos, 'width', null).setMeta(FormattingStep, true)); });
    const distributeBtn = button(label('equalizeColumns', 'Distribute columns evenly'), () => { const pos = getPos(); if (pos !== undefined && view.editable) { view.dispatch(view.state.tr.setNodeAttribute(pos, 'weights', null).setMeta(FormattingStep, true)); structuralLayout(); } });
    distributeBtn.dataset.columnsAction = 'equalize';
    const footerSep = menuSeparator();
    const deleteColumnsBtn = button(label('deleteColumns', 'Delete columns'), () => { deleteBlockNode(view, getPos(), node); structuralLayout(); });
    deleteColumnsBtn.classList.add('menu-danger');
    deleteColumnsBtn.dataset.columnsAction = 'delete';
    actions.append(addColumnBtn, stackBtn, fitBtn, distributeBtn, footerSep, deleteColumnsBtn);
    dom.append(actions, contentDOM);
    const menu = blockMenu(dom, actions, view, true);
    let handles: HTMLElement[] = [], cancelDrag: (() => void) | null = null;
    function render() {
      const focused = document.activeElement instanceof HTMLElement && document.activeElement.parentElement === dom ? document.activeElement.dataset.columnDivider : undefined;
      handles.forEach(h => h.remove()); handles = [];
      const weights: number[] = node.attrs.weights ?? Array(node.childCount).fill(1);
      contentDOM.style.setProperty('--column-count', String(node.childCount));
      contentDOM.style.gridTemplateColumns = weights.map((w: number) => `minmax(0,${w}fr)`).join(' ');
      if (node.attrs.width == null) dom.style.removeProperty('--columns-width'); else dom.style.setProperty('--columns-width', `${node.attrs.width}px`);
      dom.dataset.blockId = node.attrs.blockId ?? '';
      addColumnBtn.textContent = label('addColumn', 'Add column');
      stackBtn.textContent = label('flattenColumns', 'Stack content');
      fitBtn.textContent = label('fitColumns', 'Fit to editor');
      distributeBtn.textContent = label('equalizeColumns', 'Distribute columns evenly');
      deleteColumnsBtn.textContent = label('deleteColumns', 'Delete columns');
      const uneven = Array.isArray(node.attrs.weights) && node.attrs.weights.some((w: number) => Math.abs(w - node.attrs.weights[0]) > 0.01);
      addColumnBtn.disabled = !view.editable || node.childCount >= 6;
      stackBtn.disabled = !view.editable;
      fitBtn.disabled = !view.editable || node.attrs.width == null;
      distributeBtn.disabled = !view.editable || !uneven;
      deleteColumnsBtn.disabled = !view.editable;
      const sum = weights.reduce((a: number, b: number) => a + b, 0); let total = 0;
      for (let i = 0; i < node.childCount; i++) {
        const index = i; const tools = document.createElement('div'); tools.className = 'column-tools'; tools.contentEditable = 'false';
        tools.dataset.column = String(index + 1); total += weights[i];
        const move = (delta: number) => { const list = Array.from({ length: node.childCount }, (_, n) => node.child(n)); const to = index + delta; if (to >= 0 && to < list.length) { [list[index], list[to]] = [list[to], list[index]]; change(list); } };
        const left = button('←', () => move(-1)), right = button('→', () => move(1)), remove = button('×', () => { const list = Array.from({ length: node.childCount }, (_, n) => node.child(n)), sizes = [...weights]; const removed = list.splice(index, 1)[0], to = Math.max(0, index - 1), removedSize = sizes.splice(index, 1)[0]; sizes[to] += removedSize; list[to] = list[to].copy(index === 0 ? removed.content.append(list[to].content) : list[to].content.append(removed.content)); change(list, sizes); });
        left.disabled = !view.editable || index === 0; right.disabled = !view.editable || index === node.childCount - 1; remove.disabled = !view.editable;
        for (const [control, key, fallback] of [[left, 'moveColumnLeft', 'Move column left'], [right, 'moveColumnRight', 'Move column right'], [remove, 'removeColumn', 'Merge column into its neighbor']] as const) { control.title = label(key, fallback); control.setAttribute('aria-label', control.title); }
        tools.append(left, right, remove);
        actions.insertBefore(tools, footerSep); handles.push(tools);
        const edge = i === node.childCount - 1;
        const divider = document.createElement('button'); divider.type = 'button'; divider.className = `column-divider${edge ? ' column-edge' : ''}`; divider.contentEditable = 'false';
        divider.dataset.columnDivider = String(index);
        const fraction = total / sum;
        divider.style.left = edge ? 'calc(100% - 1px)' : `calc(${fraction * 100}% + ${24 * (1 - fraction) + 24 * (i + .5) - fraction * 24 * (node.childCount - 1)}px)`;
        divider.setAttribute('aria-label', edge ? label('resizeColumnLayout', 'Resize column layout') : label('resizeColumns', 'Resize columns'));
        const geometry = () => {
          const fixed = 24 * node.childCount, space = Math.max(1, dom.clientWidth - fixed);
          const parent = dom.parentElement!, style = getComputedStyle(parent);
          const maximum = parent.clientWidth - parseFloat(style.paddingLeft || '0') - parseFloat(style.paddingRight || '0');
          return { fixed, widths: weights.map((w: number) => w / sum * space), maximum: Math.max(1, maximum - fixed) };
        };
        const commitSize = (next: number[], original: number[], fixed: number) => {
          const pos = getPos(); if (pos === undefined || !next.some((w, n) => Math.abs(w - original[n]) > .01)) { render(); return; }
          const attrs = edge ? { ...node.attrs, width: Math.round(next.reduce((a, b) => a + b, fixed)) }
            : { ...node.attrs, weights: next.map(w => w / original.reduce((a, b) => a + b, 0) * sum) };
          view.dispatch(view.state.tr.setNodeMarkup(pos, undefined, attrs).setMeta(FormattingStep, true));
        };
        divider.onkeydown = e => {
          if (!view.editable || !['ArrowLeft', 'ArrowRight'].includes(e.key)) return;
          e.preventDefault(); const g = geometry(), delta = (e.key === 'ArrowLeft' ? -1 : 1) * (e.shiftKey ? 40 : 16);
          commitSize(resizedWidths(g.widths, index + 1, delta, g.maximum, 160), g.widths, g.fixed);
        };
        divider.onpointerdown = event => {
          if (!view.editable || event.button !== 0) return; event.preventDefault(); cancelDrag?.();
          try { divider.setPointerCapture(event.pointerId); } catch { /* Synthetic input has no active pointer. */ }
          document.body.classList.add('columns-resizing');
          dom.classList.add('resizing-columns');
          divider.classList.add('resizing-divider');
          const scale = dom.getBoundingClientRect().width / dom.offsetWidth;
          const g = geometry(), start = event.clientX, original = g.widths; let preview = original;
          const movePointer = (e: PointerEvent) => {
            preview = resizedWidths(original, index + 1, (e.clientX - start) / scale, g.maximum, 160);
            if (edge) dom.style.setProperty('--columns-width', `${preview.reduce((a, b) => a + b, g.fixed)}px`);
            else {
              contentDOM.style.gridTemplateColumns = preview.map(w => `minmax(0,${w}fr)`).join(' ');
              divider.style.left = `${24 + preview.slice(0, index + 1).reduce((a, b) => a + b, 0) + 24 * (index + .5)}px`;
            }
          };
          const finish = (commit: boolean) => {
            window.removeEventListener('pointermove', movePointer); window.removeEventListener('pointerup', up); window.removeEventListener('pointercancel', cancel); window.removeEventListener('keydown', key, true); window.removeEventListener('blur', cancel); divider.removeEventListener('lostpointercapture', cancel);
            if (divider.hasPointerCapture(event.pointerId)) divider.releasePointerCapture(event.pointerId);
            document.body.classList.remove('columns-resizing'); dom.classList.remove('resizing-columns'); divider.classList.remove('resizing-divider'); cancelDrag = null;
            if (commit) commitSize(preview, original, g.fixed); else render(); structuralLayout();
          };
          const up = () => finish(true), cancel = () => finish(false), key = (e: KeyboardEvent) => { if (e.key === 'Escape') { e.preventDefault(); e.stopImmediatePropagation(); cancel(); } };
          cancelDrag = cancel; divider.addEventListener('lostpointercapture', cancel); window.addEventListener('pointermove', movePointer); window.addEventListener('pointerup', up); window.addEventListener('pointercancel', cancel); window.addEventListener('keydown', key, true); window.addEventListener('blur', cancel);
        };
        dom.append(divider); handles.push(divider);
      }
      if (focused !== undefined) handles.find(h => h.dataset.columnDivider === focused)?.focus({ preventScroll: true });
    }
    const observer = typeof ResizeObserver === 'undefined' ? null : new ResizeObserver(entries => {
      const stacked = entries[0].contentRect.width < node.childCount * 160;
      if (dom.classList.contains('stacked-columns') !== stacked) { dom.classList.toggle('stacked-columns', stacked); structuralLayout(); }
    }); observer?.observe(dom); render();
    const optionsChanged = () => { menu.close(); cancelDrag?.(); render(); };
    document.addEventListener('note-options', optionsChanged);
    return { dom, contentDOM, update(next: PMNode) { if (next.type !== node.type) return false; const changed = next.childCount !== node.childCount || JSON.stringify(next.attrs) !== JSON.stringify(node.attrs); node = next; if (changed) { cancelDrag?.(); render(); structuralLayout(); } return true; }, destroy() { menu.destroy(); document.removeEventListener('note-options', optionsChanged); cancelDrag?.(); observer?.disconnect(); },
      stopEvent: (e: Event) => e.target instanceof globalThis.Node && !contentDOM.contains(e.target),
      ignoreMutation: (m: { type: string; target: globalThis.Node }) => m.type !== 'selection' && (m.type === 'attributes' && m.target === contentDOM || !contentDOM.contains(m.target)) };
  },
});

export function insertContainer(tr: Transaction, type: 'toggle' | 'columns', level = 0): boolean {
  const { $from, $to } = tr.selection; const range = $from.blockRange($to); if (!range) return false;
  const content = tr.doc.slice(range.start, range.end).content, schema = tr.doc.type.schema;
  const singleText = range.startIndex + 1 === range.endIndex && $from.parent.isTextblock;
  const node = type === 'toggle'
    ? schema.nodes.toggle.create({ blockId: singleText && $from.parent.attrs.blockId || crypto.randomUUID(), level }, [schema.nodes.toggleTitle.create(singleText ? $from.parent.attrs : null, singleText ? $from.parent.content : null), schema.nodes.toggleBody.create(null, singleText ? schema.nodes.paragraph.create() : content)])
    : schema.nodes.columns.create({ blockId: crypto.randomUUID() }, [schema.nodes.column.create(null, content), schema.nodes.column.createAndFill()!]);
  if (!node.type.validContent(node.content) || !range.parent.canReplace(range.startIndex, range.endIndex, Fragment.from(node))) return false;
  tr.replaceWith(range.start, range.end, node); tr.setSelection(TextSelection.near(tr.doc.resolve(range.start + (type === 'toggle' ? 2 : 3))));
  tr.setMeta(FormattingStep, true); return true;
}

export function revealBlock(element: Element | null) {
  for (let node = element; node; node = node.parentElement) if (node.classList.contains('note-toggle')) node.dispatchEvent(new Event('note-reveal'));
}

function exitContainer(editor: Editor): boolean {
  const { $from } = editor.state.selection;
  for (let depth = $from.depth; depth > 0; depth--) if (['toggle', 'columns'].includes($from.node(depth).type.name)) {
    const pos = $from.after(depth), tr = editor.state.tr.insert(pos, editor.schema.nodes.paragraph.create());
    editor.view.dispatch(tr.setSelection(TextSelection.create(tr.doc, pos + 1)).scrollIntoView()); return true;
  }
  return false;
}
