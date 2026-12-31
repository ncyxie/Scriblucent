import { afterEach, describe, expect, it } from 'vitest';
import { Editor, type JSONContent } from '@tiptap/core';
import { AllSelection, TextSelection } from '@tiptap/pm/state';
import { CellSelection } from '@tiptap/pm/tables';
import { Step } from '@tiptap/pm/transform';
import { noteExtensions } from '../src/extensions';
import { clearFormatting, setFontSize } from '../src/keymap';
import { NoteFontStep } from '../src/noteFont';
import { doc, makeEditor, p, t } from './helpers';

const editors: Editor[] = [];
afterEach(() => { editors.splice(0).forEach(editor => editor.destroy()); document.body.replaceChildren(); });
const ours = (content: JSONContent) => { const editor = makeEditor(content); editors.push(editor); return editor; };
/** The same editor with the library's own commands. */
const theirs = (content: JSONContent) => {
  const editor = new Editor({ element: document.createElement('div'), content, extensions: noteExtensions().filter(e => e.name !== 'bulkFormatting'), enableInputRules: false, enablePasteRules: false });
  editors.push(editor); return editor;
};

let seed = 7;
const random = (n: number) => { seed = (seed * 1103515245 + 12345) & 0x7fffffff; return seed % n; };
const some = <T,>(...items: T[]) => items[random(items.length)];
function run(): JSONContent {
  const marks = ['bold', 'italic', 'underline', 'strike'].filter(() => random(4) === 0).map(type => ({ type } as { type: string; attrs?: Record<string, unknown> }));
  if (random(2)) marks.push({ type: 'textStyle', attrs: { fontFamily: some('Calibri', 'Arial', null), fontSize: some('14px', '20px', null), color: some('#ff0000', null) } });
  if (random(5) === 0) marks.push({ type: 'highlight', attrs: { color: '#ffff00' } });
  if (random(6) === 0) marks.push({ type: 'link', attrs: { href: 'https://example.com/' } });
  return { type: 'text', text: some('word', 'two words', 'ąčę 😀 ', 'x'), marks: random(12) === 0 ? [{ type: 'code' }] : marks };
}
const line = (): JSONContent => {
  const content = Array.from({ length: random(4) }, run);
  if (random(5) === 0) content.push({ type: 'hardBreak' }, run());
  return random(5) === 0 ? { type: 'heading', attrs: { level: 2, textAlign: some('center', null) }, content } : { type: 'paragraph', attrs: { textAlign: some('right', null), lineHeight: some(1.5, null) }, content };
};
const block = (): JSONContent => some<() => JSONContent>(line, line, line,
  () => ({ type: 'bulletList', content: [{ type: 'listItem', content: [p(run()), p()] }, { type: 'listItem', content: [p(run())] }] }),
  () => ({ type: 'blockquote', content: [line(), line()] }),
  () => ({ type: 'codeBlock', content: [t('code here')] }),
  () => ({ type: 'horizontalRule' }),
  () => ({ type: 'table', content: [0, 1].map(() => ({ type: 'tableRow', content: [0, 1].map(() => ({ type: 'tableCell', content: [p(run())] })) })) }))();

const actions: Record<string, (editor: Editor) => unknown> = {
  size: e => setFontSize(e, 22),
  family: e => e.chain().focus().setFontFamily('Georgia').run(),
  noFamily: e => e.chain().focus().unsetFontFamily().run(),
  noSize: e => e.chain().focus().unsetFontSize().run(),
  color: e => e.chain().focus().setColor('#00ff00').run(),
  noColor: e => e.chain().focus().unsetColor().run(),
  highlight: e => e.chain().focus().setHighlight({ color: '#abcdef' }).run(),
  noHighlight: e => e.chain().focus().unsetHighlight().run(),
  bold: e => e.chain().focus().toggleBold().run(),
  italic: e => e.chain().focus().toggleItalic().run(),
  underline: e => e.chain().focus().toggleUnderline().run(),
  strike: e => e.chain().focus().toggleStrike().run(),
  code: e => e.chain().focus().toggleCode().run(),
  allMarks: e => e.chain().focus().unsetAllMarks().run(),
  center: e => e.chain().focus().setTextAlign('center').run(),
  noAlign: e => e.chain().focus().unsetTextAlign().run(),
};

const withoutEmptyMarks = (json: unknown) => JSON.parse(JSON.stringify(json, (key, value) => key === 'emptyMarks' ? undefined : value));

describe('formatting any amount of text in one step', () => {
  it('does to the note exactly what the library does, and undo takes it back', () => {
    for (let round = 0; round < 60; round++) {
      const content = doc(...Array.from({ length: 1 + random(7) }, block), p(run()));
      const a = ours(content), b = theirs(content), size = a.state.doc.content.size;
      const from = random(size), to = from + random(size - from + 1);
      for (const [name, action] of Object.entries(actions)) {
        for (const editor of [a, b]) editor.view.dispatch(editor.state.tr.setSelection(round % 5 === 0 ? new AllSelection(editor.state.doc) : TextSelection.between(editor.state.doc.resolve(from), editor.state.doc.resolve(to))));
        const before = a.state.doc, selection = a.state.selection.toJSON();
        expect([name, action(a)]).toEqual([name, action(b)]);
        a.state.doc.check();
        // Empty lines take the letters too, which the library leaves out.
        expect([name, round, withoutEmptyMarks(a.getJSON())]).toEqual([name, round, withoutEmptyMarks(b.getJSON())]);
        expect([name, a.state.selection.toJSON()]).toEqual([name, selection]);
        expect([name, JSON.stringify(a.state.storedMarks)]).toEqual([name, JSON.stringify(b.state.storedMarks)]);
        if (!a.state.doc.eq(before)) {
          const after = a.state.doc;
          a.commands.undo();
          expect([name, a.state.doc.eq(before)]).toEqual([name, true]);
          a.commands.redo();
          expect([name, a.state.doc.eq(after)]).toEqual([name, true]);
        }
      }
      editors.splice(0).forEach(editor => editor.destroy());
    }
    // Sixty notes in every format, twice: right, not quick, is what is checked.
  }, 30_000);

  it('formats only the chosen cells of a table', () => {
    const cell = (text: string) => ({ type: 'tableCell', content: [p(t(text))] });
    const content = doc({ type: 'table', content: [0, 1, 2].map(i => ({ type: 'tableRow', content: [cell(`a${i}`), cell(`b${i}`)] })) }, p(t('after')));
    for (const action of [actions.size, actions.center, actions.bold]) {
      const results = [ours(content), theirs(content)].map(editor => {
        const cells: number[] = [];
        editor.state.doc.descendants((node, pos) => { if (node.type.name === 'tableCell') cells.push(pos); });
        editor.view.dispatch(editor.state.tr.setSelection(CellSelection.create(editor.state.doc, cells[1], cells[5])));
        action(editor);
        return editor.getJSON();
      });
      expect(results[0]).toEqual(results[1]);
    }
  });

  it('is one step for a long note, and takes no time that grows with every line twice', () => {
    const editor = ours(doc(...Array.from({ length: 6000 }, (_, i) => p(t(`line ${i}`, { type: 'textStyle', attrs: { fontFamily: i % 2 ? 'Arial' : 'Calibri' } })))));
    const steps: number[] = [];
    editor.on('transaction', ({ transaction }) => { if (transaction.docChanged) steps.push(transaction.steps.filter(step => !(step instanceof NoteFontStep)).length); });
    editor.commands.selectAll();
    for (const action of [actions.size, actions.bold, actions.center, actions.allMarks]) action(editor);
    expect(steps).toEqual([1, 1, 1, 1]);
    clearFormatting(editor);
    expect(editor.state.doc.firstChild?.toJSON()).toEqual(editor.schema.nodeFromJSON(p(t('line 0'))).toJSON());
    // One step a change is what keeps it quick; the seconds depend on the machine.
  }, 30_000);

  it('keeps bookmarks and does not turn old text into links', () => {
    const editor = ours(doc(p(t('see www.example.com ')), p(t('second'))));
    const bookmark = TextSelection.create(editor.state.doc, 4, 8).getBookmark();
    let mapped = bookmark;
    editor.on('transaction', ({ transaction }) => { mapped = mapped.map(transaction.mapping) as typeof bookmark; });
    editor.commands.selectAll();
    actions.size(editor);
    editor.commands.undo();
    expect(mapped).toEqual(bookmark);
    expect(JSON.stringify(editor.getJSON())).not.toContain('"link"');
  });

  it('survives being written out and read back, and gives way when its text has changed', () => {
    const editor = ours(doc(p(t('one')), p(t('two'))));
    editor.commands.selectAll();
    const tr = editor.state.tr;
    editor.once('transaction', ({ transaction }) => {
      const step = Step.fromJSON(editor.schema, JSON.parse(JSON.stringify(transaction.steps[0].toJSON())));
      expect(step.apply(transaction.before).doc!.eq(transaction.doc)).toBe(true);
      expect(step.map(tr.insertText('new ', 2).mapping)).toBeNull();
    });
    actions.size(editor);
  });
});
