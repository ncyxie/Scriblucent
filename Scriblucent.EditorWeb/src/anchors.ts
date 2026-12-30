import { Extension } from '@tiptap/core';
import type { Editor } from '@tiptap/core';
import { Fragment, Slice, type Node as PMNode } from '@tiptap/pm/model';
import { Plugin, TextSelection } from '@tiptap/pm/state';
import { FormattingStep } from './paragraphs';
import { noteOptions } from './options';
import { revealBlock } from './containers';

export const AnchorTypes = ['paragraph', 'heading', 'blockquote', 'codeBlock', 'horizontalRule', 'bulletList', 'orderedList', 'taskList', 'table', 'callout', 'mathBlock', 'toggle', 'columns', 'attachment', 'noteEmbed'];
export const BlockAnchors = Extension.create({ name: 'blockAnchors', addGlobalAttributes: () => [{ types: AnchorTypes,
  attributes: { blockId: { default: null, parseHTML: e => e.getAttribute('data-block-id'), renderHTML: a => a.blockId ? { 'data-block-id': a.blockId } : {} } } }],
  addProseMirrorPlugins: () => [new Plugin({ appendTransaction(transactions, _old, state) {
    // Splitting an anchored paragraph copies its attributes. Only structural replacements can
    // duplicate identities; ordinary typing and mark changes do not scan the document.
    if (!transactions.some(tr => tr.docChanged && !tr.getMeta('noteLoad') && tr.steps.some(step => {
      const slice = (step as unknown as { slice?: Slice }).slice;
      let structural = false; slice?.content.forEach(n => { structural ||= n.isBlock; }); return structural;
    }))) return null;
    const seen = new Set<string>(), tr = state.tr;
    state.doc.descendants((node, pos) => { const id = node.attrs.blockId; if (id) { if (seen.has(id)) tr.setNodeAttribute(pos, 'blockId', crypto.randomUUID()); else seen.add(id); } });
    return tr.docChanged ? tr : null;
  } })],
});

/** Existing notes remain byte-for-byte unchanged until a link target is explicitly authored. */
export function blockLink(editor: Editor): string | null {
  const { $from } = editor.state.selection;
  let pos = editor.state.selection.from, node = editor.state.doc.nodeAt(pos);
  if (!node?.isBlock || !AnchorTypes.includes(node.type.name)) {
    for (let depth = $from.depth; depth > 0; depth--) if (AnchorTypes.includes($from.node(depth).type.name)) { pos = $from.before(depth); node = $from.node(depth); break; }
  }
  if (!node || !AnchorTypes.includes(node.type.name) || !noteOptions.noteId) return null;
  const id = node.attrs.blockId || crypto.randomUUID();
  if (!node.attrs.blockId) {
    if (!editor.isEditable) return null;
    editor.view.dispatch(editor.state.tr.setNodeAttribute(pos, 'blockId', id).setMeta(FormattingStep, true));
  }
  return `scriblucent-note://${noteOptions.noteId}#${id}`;
}

/** The heading at a place among the note's headings, as the app counts them (ScribDocEmbeds.cs). */
export function goToHeading(editor: Editor, nth: number): boolean {
  let found = -1, seen = 0;
  editor.state.doc.descendants((node, pos) => { if (found < 0 && (node.type.name === 'heading' || node.type.name === 'toggle' && node.attrs.level > 0) && seen++ === nth) found = pos; return found < 0 && !node.isTextblock; });
  if (found < 0) return false;
  goTo(editor, found + 1);
  return true;
}

export function goToBlock(editor: Editor, id: string): boolean {
  let found = -1;
  editor.state.doc.descendants((node, pos) => { if (String(node.attrs.blockId).toLowerCase() === id.toLowerCase()) found = pos; return found < 0; });
  if (found < 0) return false;
  goTo(editor, found + 1);
  return true;
}

/** The caret goes there, a third down the view. By its own line: a paragraph can be taller than the view. */
export function goTo(editor: Editor, pos: number) {
  const { node } = editor.view.domAtPos(pos);
  revealBlock(node instanceof Element ? node : node.parentElement);
  editor.view.dispatch(editor.state.tr.setSelection(TextSelection.near(editor.state.doc.resolve(pos))));
  editor.view.focus();
  const scroller = editor.view.dom.closest('#editor');
  if (scroller) scroller.scrollTop += editor.view.coordsAtPos(editor.state.selection.from).top - scroller.getBoundingClientRect().top - scroller.clientHeight / 3;
}

/** A pasted copy owns its targets; links inside the copy follow the new identities. */
export function freshBlockSlice(slice: Slice): Slice {
  const ids = new Map<string, string>();
  slice.content.descendants(n => { if (n.attrs.blockId) ids.set(String(n.attrs.blockId).toLowerCase(), crypto.randomUUID()); });
  if (!ids.size) return slice;
  function copy(node: PMNode): PMNode {
    const attrs = node.attrs.blockId ? { ...node.attrs, blockId: ids.get(String(node.attrs.blockId).toLowerCase()) } : node.attrs;
    const marks = node.marks.map(m => {
      const href = m.type.name === 'link' ? String(m.attrs.href ?? '') : '';
      const match = /^scriblucent-note:\/\/([^/#]+)#(.+)$/.exec(href);
      return match && noteOptions.noteId && ids.has(match[2].toLowerCase())
        ? m.type.create({ ...m.attrs, href: `scriblucent-note://${noteOptions.noteId}#${ids.get(match[2].toLowerCase())}` }) : m;
    });
    return node.isText ? node.mark(marks) : node.type.create(attrs, Fragment.fromArray(Array.from({ length: node.childCount }, (_, i) => copy(node.child(i)))), marks);
  }
  return new Slice(Fragment.fromArray(Array.from({ length: slice.content.childCount }, (_, i) => copy(slice.content.child(i)))), slice.openStart, slice.openEnd);
}
