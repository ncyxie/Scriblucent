import { Extension } from '@tiptap/core';
import type { Node as PMNode, Schema } from '@tiptap/pm/model';
import { Plugin, PluginKey, type EditorState, type Transaction } from '@tiptap/pm/state';
import { Step, StepResult } from '@tiptap/pm/transform';
import { fontLineVariable, fontLines, noteOptions } from './options';

/** The note's own letters: what a blank line, a list mark, a formula and words without a size or
 * font of their own show. A change of them is a step like any other, so undo brings them back
 * together with the text; the app keeps them beside the stored content. */
export interface NoteFont { fontSize?: number; fontFamily?: string }

const most = (found: Map<string, number>) => [...found].sort((a, b) => b[1] - a[1])[0]?.[0];

/** The size and the font most of the text has, where no word shows the note's own any more. */
export function givenFont(doc: PMNode): NoteFont {
  const sizes = new Map<string, number>(), families = new Map<string, number>();
  let plainSize = false, plainFamily = false;
  const visit = (node: PMNode) => {
    // Code takes no size or font of its own: it goes along with the note.
    if (plainSize && plainFamily || node.type.spec.code) return;
    if (!node.isText) { node.forEach(visit); return; }
    const style = node.marks.find(mark => mark.type.name === 'textStyle')?.attrs;
    if (style?.fontSize) sizes.set(style.fontSize, (sizes.get(style.fontSize) ?? 0) + node.nodeSize); else plainSize = true;
    if (style?.fontFamily) families.set(style.fontFamily, (families.get(style.fontFamily) ?? 0) + node.nodeSize);
    else if (!node.marks.some(mark => mark.type.name === 'code')) plainFamily = true;
  };
  visit(doc);
  const size = plainSize ? NaN : parseFloat(most(sizes) ?? '');
  return { ...(size > 0 && { fontSize: size }), ...(!plainFamily && families.size && { fontFamily: most(families) }) };
}

/** The note's own letters change; its text does not, so nothing of it is drawn again. */
export class NoteFontStep extends Step {
  constructor(readonly before: NoteFont, readonly after: NoteFont) { super(); }
  apply(doc: PMNode) { return StepResult.ok(doc); }
  invert() { return new NoteFontStep(this.after, this.before); }
  map() { return this; }
  toJSON() { return { stepType: 'noteFont', before: this.before, after: this.after }; }
  static fromJSON(_schema: Schema, json: { before: NoteFont; after: NoteFont }) { return new NoteFontStep(json.before, json.after); }
}
Step.jsonID('noteFont', NoteFontStep);

const FontKey = new PluginKey<NoteFont>('noteFont');
export const noteFontOf = (state: EditorState): NoteFont => FontKey.getState(state) ?? {};

export const OwnLetters = Extension.create({
  name: 'noteFont',
  // The page has them before the text is drawn anew, which measures its lines by them.
  dispatchTransaction({ transaction, next }) {
    const change = transaction.steps.filter(step => step instanceof NoteFontStep).pop();
    if (change) showNoteFont(change.after);
    next(transaction);
  },
  addProseMirrorPlugins: () => [new Plugin<NoteFont>({
    key: FontKey,
    state: {
      // A note opens in the letters the page already shows (documentLoad.ts).
      init: () => ({ fontSize: noteOptions.fontSize, fontFamily: noteOptions.fontFamily }),
      apply: (tr, font) => tr.steps.reduce((now, step) => step instanceof NoteFontStep ? step.after : now, font),
    },
  })],
});

/** Once all the text has another size or font, it is the note's own too: nothing keeps the old one unseen. */
export function followText(state: EditorState, tr: Transaction, asked: NoteFont = {}) {
  const now = noteFontOf(state), next = { ...now, ...asked, ...givenFont(tr.doc) };
  if (next.fontSize !== now.fontSize || next.fontFamily !== now.fontFamily) tr.step(new NoteFontStep(now, next));
}

/** Shows the page in these letters, where they are given; true when they changed. */
export function showNoteFont({ fontSize = noteOptions.fontSize, fontFamily = noteOptions.fontFamily }: NoteFont = {}): boolean {
  const changed = fontSize !== noteOptions.fontSize || fontFamily !== noteOptions.fontFamily;
  if (fontFamily !== noteOptions.fontFamily) noteOptions.lineSpacing = fontLines.get(fontFamily) ?? noteOptions.lineSpacing;
  Object.assign(noteOptions, { fontSize, fontFamily });
  const root = document.documentElement.style;
  root.setProperty('--note-font', `"${fontFamily}", "Note emoji", "Segoe UI Symbol", sans-serif`);
  root.setProperty('--note-size', `${fontSize}px`);
  root.setProperty('--note-line', `var(${fontLineVariable(fontFamily)}, ${noteOptions.lineSpacing})`);
  return changed;
}

/** A note without a word in it: a size or font chosen now is the note's own. */
export const isBlank = (doc: PMNode) => doc.childCount === 1 && doc.firstChild!.isTextblock && doc.firstChild!.content.size === 0;
