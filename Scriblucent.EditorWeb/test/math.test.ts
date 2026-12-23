import { afterEach, describe, expect, it } from 'vitest';
import type { Editor, JSONContent } from '@tiptap/core';
import { NodeSelection } from '@tiptap/pm/state';
import { formulaState, switchFormula } from '../src/math';
import { doc, makeEditor, p, t } from './helpers';

const editors: Editor[] = [];
afterEach(() => editors.splice(0).forEach(e => e.destroy()));
const inline: JSONContent = { type: 'mathInline', attrs: { latex: 'x^2' } }, block: JSONContent = { type: 'mathBlock', attrs: { latex: 'x^2' } };
/** A note with its formula selected. */
function make(...content: JSONContent[]) {
  const editor = makeEditor(doc(...content)); editors.push(editor);
  let at = -1;
  editor.state.doc.descendants((n, pos) => { if (n.type.name.startsWith('math')) at = pos; });
  editor.view.dispatch(editor.state.tr.setSelection(NodeSelection.create(editor.state.doc, at)));
  return editor;
}
const change = (editor: Editor) => { const tr = editor.state.tr, done = switchFormula(tr); if (done) editor.view.dispatch(tr); return done; };
const short = (node: JSONContent): string => node.type === 'text' ? node.text! : node.type === 'mathInline' ? '\u27e6x\u27e7' : node.type === 'mathBlock' ? '[x]' : (node.content ?? []).map(short).join('');
const lines = (editor: Editor) => editor.getJSON().content!.map(short);
const F = '\u27e6x\u27e7';

describe('a formula changes its place', () => {
  it('from its own to a line, ready to type after it', () => {
    const editor = make(p(t('above')), block, p(t('below')));
    expect(formulaState(editor.state)).toEqual({ block: true, canChange: true });
    expect(change(editor)).toBe(true);
    expect(lines(editor)).toEqual(['above', F, 'below']);
    editor.commands.insertContent(' holds');
    expect(lines(editor)[1]).toBe(`${F} holds`);
  });
  it.each([
    ['the middle', [t('So '), inline, t(' holds')], ['So', '[x]', 'holds']],
    ['the start', [inline, t(' holds')], ['[x]', 'holds']],
    ['the end', [t('So '), inline], ['So', '[x]']],
    ['a line of its own', [inline], ['[x]']],
  ])('from %s to its own', (_, content, expected) => {
    const editor = make(p(...content));
    expect(formulaState(editor.state)).toEqual({ block: false, canChange: true });
    change(editor);
    expect(lines(editor).filter((l, i, all) => l || i < all.length - 1)).toEqual(expected);
    // Still selected, so the menu can change it back.
    expect(formulaState(editor.state)?.block).toBe(true);
    expect(() => editor.state.doc.check()).not.toThrow();
  });
  it('keeps the formatting of the line it splits', () => {
    const editor = make(p(t('So ', 'bold'), inline, t(' holds', 'italic')));
    change(editor);
    expect(JSON.stringify(editor.getJSON().content![0])).toContain('bold');
    expect(JSON.stringify(editor.getJSON().content![2])).toContain('italic');
  });
  it('stays in a title, which holds only a line', () => {
    const editor = make({ type: 'toggle', content: [{ type: 'toggleTitle', content: [t('So '), inline] }, { type: 'toggleBody', content: [p()] }] });
    expect(formulaState(editor.state)).toEqual({ block: false, canChange: false });
    expect(change(editor)).toBe(false);
  });
});
