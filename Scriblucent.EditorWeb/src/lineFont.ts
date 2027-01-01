import { Extension } from '@tiptap/core';
import type { Node as PMNode } from '@tiptap/pm/model';
import { Plugin, type Transaction } from '@tiptap/pm/state';
import { Decoration, DecorationSet } from '@tiptap/pm/view';
import { NoteFontStep } from './noteFont';
import { noteOptions, sizeOf } from './options';
import { defaultHeadingScale } from './textBlocks';

const styleOf = (node: PMNode) => node.marks.find(mark => mark.type.name === 'textStyle')?.attrs;
/** Drawn in a size of their own, relative to the words around them. */
const Relative = ['code', 'subscript', 'superscript'];

/** The letters a block's lines are measured in. In the note's they would keep the height of a size that is
 * not on them: small words on lines still made for big ones. Words that do show the note's size then say so
 * themselves (plain: their places in the block). */
export function lineFont(block: PMNode): { fontSize?: string; fontFamily?: string; plain: [number, number][] } | null {
  const plain: [number, number][] = [];
  let size = Infinity, family: string | null | undefined, unsized = false;
  block.forEach((child, offset) => {
    const own = styleOf(child);
    if (!child.isText) { unsized ||= child.type.name === 'mathInline' && !own?.fontSize; return; }
    family = family === undefined || family === own?.fontFamily ? own?.fontFamily ?? null : null;
    const px = parseFloat(own?.fontSize ?? '');
    if (px > 0) { size = Math.min(size, px); return; }
    plain.push([offset, offset + child.nodeSize]);
    unsized ||= child.marks.some(mark => Relative.includes(mark.type.name));
  });
  // Heading sizes can change without a document transaction. Keep mixed runs relative
  // to the live heading scale even if today's explicit size is larger than the heading.
  const smaller = size < (block.type.name === 'heading' ? Infinity : noteOptions.fontSize) && !(plain.length && unsized);
  if (!smaller && !family) return null;
  return { ...(smaller && { fontSize: `${size}px` }), ...(family && { fontFamily: family }), plain: smaller ? plain : [] };
}

/** The places of such plain words among the note's blocks from first to last. */
function plainWords(doc: PMNode, first = 0, last = doc.childCount - 1): Decoration[] {
  const found: Decoration[] = [];
  const look = (node: PMNode, at: number) => {
    if (!node.isTextblock) node.forEach((child, offset) => look(child, at + offset + 1));
    else for (const [from, to] of lineFont(node)?.plain ?? []) {
      const scale = node.type.name === 'heading' ? `var(--heading-scale, ${defaultHeadingScale(node.attrs.level)})` : '1';
      found.push(Decoration.inline(at + 1 + from, at + 1 + to, { style: `font-size: calc(${scale} * var(--note-size))` }));
    }
  };
  doc.forEach((block, at, index) => { if (index >= first && index <= last) look(block, at); });
  return found;
}

/** After an edit only the blocks it touched are looked at again. */
function followEdit(tr: Transaction, shown: DecorationSet): DecorationSet {
  if (tr.steps.some(step => step instanceof NoteFontStep)) return DecorationSet.create(tr.doc, plainWords(tr.doc));
  const { before, doc } = tr;
  let first = 0, last = doc.childCount - 1, start = 0, end = doc.content.size, old = before.childCount - 1;
  while (first <= last && first <= old && before.child(first) === doc.child(first)) start += doc.child(first++).nodeSize;
  while (last >= first && old >= first && before.child(old) === doc.child(last)) { end -= doc.child(last--).nodeSize; old--; }
  const mapped = shown.map(tr.mapping, doc), gone = mapped.find(start, end).filter(mark => mark.from >= start && mark.to <= end), now = plainWords(doc, first, last);
  return gone.length || now.length ? mapped.remove(gone).add(doc, now) : mapped;
}

export const LineFont = Extension.create({
  name: 'lineFont',
  addProseMirrorPlugins() {
    return [new Plugin<DecorationSet>({
      state: {
        init: (_config, { doc }) => DecorationSet.create(doc, plainWords(doc)),
        apply: (tr, shown) => tr.docChanged ? followEdit(tr, shown) : shown,
      },
      props: { decorations(state) { return this.getState(state); } },
      // A line begun with Enter among words of another size is as high as they are, before the first is typed.
      appendTransaction: (transactions, _old, { selection: { $from, empty }, storedMarks, tr }) => {
        const block = $from.parent, font = storedMarks?.find(mark => mark.type.name === 'textStyle')?.attrs;
        if (!font || !empty || block.content.size || block.attrs.emptyMarks !== null || !transactions.some(change => change.docChanged)) return null;
        if (sizeOf(font.fontSize) === noteOptions.fontSize && (font.fontFamily ?? noteOptions.fontFamily) === noteOptions.fontFamily) return null;
        return tr.setNodeAttribute($from.before(), 'emptyMarks', storedMarks!.map(mark => mark.toJSON())).setStoredMarks(storedMarks);
      },
    })];
  },
});
