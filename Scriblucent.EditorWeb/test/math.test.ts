import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import type { Editor, JSONContent } from '@tiptap/core';
import { NodeSelection } from '@tiptap/pm/state';
import { compact } from '../src/compact';
import { clearFormatting, currentFontSize, setFontSize } from '../src/keymap';
import { formulaState, switchFormula, targetFormulaContext } from '../src/math';
import { showNoteFont } from '../src/noteFont';
import { toolbarState } from '../src/state';
import { doc, makeEditor, p, t } from './helpers';

const editors: Editor[] = [];
beforeEach(() => showNoteFont({ fontSize: 14, fontFamily: 'Calibri' }));
afterEach(() => { editors.splice(0).forEach(e => e.destroy()); showNoteFont({ fontSize: 14, fontFamily: 'Calibri' }); });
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
  it('keeps its font size when switching between display and inline', () => {
    const editor = make(p(t('above')), { type: 'mathBlock', attrs: { latex: 'x^2', fontSize: '24px' } }, p(t('below')));
    expect(change(editor)).toBe(true);
    const inLine = editor.state.doc.child(1).firstChild!;
    expect(inLine.type.name).toBe('mathInline');
    expect(inLine.marks.find(m => m.type.name === 'textStyle')?.attrs.fontSize).toBe('24px');
    editor.view.dispatch(editor.state.tr.setSelection(NodeSelection.create(editor.state.doc, editor.state.doc.child(0).nodeSize + 1)));
    expect(change(editor)).toBe(true);
    expect(editor.state.doc.child(1).type.name).toBe('mathBlock');
    expect(editor.state.doc.child(1).attrs.fontSize).toBe('24px');
  });
});

describe('a display formula changes its size', () => {
  it('takes a font size when chosen alone, shows it in the toolbar, and undoes cleanly', () => {
    const editor = make(p(t('above')), block, p(t('below')));
    expect(toolbarState(editor)).toMatchObject({ fontSize: '14px', mixedFontSize: false, formulaOnly: true });
    expect(currentFontSize(editor)).toBe(14);
    expect(setFontSize(editor, 24)).toBe(true);
    expect(editor.state.doc.child(1).attrs.fontSize).toBe('24px');
    expect(toolbarState(editor)).toMatchObject({ fontSize: '24px', mixedFontSize: false, formulaOnly: true });
    expect(currentFontSize(editor)).toBe(24);
    expect(editor.view.dom.querySelector<HTMLElement>('.note-math-block')!.style.fontSize).toBe('24px');
    editor.commands.undo();
    expect(editor.state.doc.child(1).attrs.fontSize).toBeNull();
    expect(toolbarState(editor)).toMatchObject({ fontSize: '14px', formulaOnly: true });
    expect(compact(editor.state.doc.child(1))).toEqual({ type: 'mathBlock', attrs: { latex: 'x^2' } });
  });
  it('changes with words in a larger selection and reports mixed sizes', () => {
    const editor = make(p(t('above')), block, p(t('below')));
    setFontSize(editor, 24);
    editor.commands.selectAll();
    expect(toolbarState(editor)).toMatchObject({ mixedFontSize: true, formulaOnly: false });
    setFontSize(editor, 20);
    // Whole note moved to 20px, so the display formula drops its redundant fontSize attribute.
    expect(editor.state.doc.child(1).attrs.fontSize).toBeNull();
    expect(toolbarState(editor)).toMatchObject({ fontSize: '20px', mixedFontSize: false, formulaOnly: false });
    editor.commands.undo();
    expect(editor.state.doc.child(1).attrs.fontSize).toBe('24px');
  });
  it('clears its size on clearFormatting and reports formulaOnly / blockFormulaOnly accurately', () => {
    const editor = make(p(t('above')), { type: 'mathBlock', attrs: { latex: 'x^2', fontSize: '28px' } }, p(t('below')));
    expect(toolbarState(editor)).toMatchObject({ formulaOnly: true, blockFormulaOnly: true });
    clearFormatting(editor);
    expect(editor.state.doc.child(1).attrs.fontSize).toBeNull();
    editor.commands.setTextSelection({ from: 1, to: 4 });
    expect(toolbarState(editor)).toMatchObject({ formulaOnly: false, blockFormulaOnly: false });
    const inlineEditor = make(p(t('a '), inline, t(' b')));
    expect(toolbarState(inlineEditor)).toMatchObject({ formulaOnly: true, blockFormulaOnly: false });
  });
  it('targets a formula on right-click even right between words, and returns false outside it', () => {
    const editor = make(p(t('mispeled'), inline, t('wrod')));
    editor.commands.setTextSelection(3);
    const rendered = editor.view.dom.querySelector<HTMLElement>('.note-math-inline .note-math-rendered')!;
    expect(targetFormulaContext(editor, rendered)).toBe(true);
    expect(formulaState(editor.state)).toEqual({ block: false, canChange: true });
    expect(targetFormulaContext(editor, editor.view.dom.querySelector('p')!)).toBe(false);
  });
});
