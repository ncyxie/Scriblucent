import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import type { Editor } from '@tiptap/core';
import katex from 'katex';
import { compact } from '../src/compact';
import { loadDocument } from '../src/documentLoad';
import { setFontSize, setNoteFont } from '../src/keymap';
import { insertFormula, measureFormula } from '../src/math';
import { noteFontOf, showNoteFont } from '../src/noteFont';
import { noteOptions } from '../src/options';
import { toolbarState } from '../src/state';
import { doc, makeEditor, p, press, t } from './helpers';

const sized = (text: string, fontSize: string, fontFamily?: string) => t(text, { type: 'textStyle', attrs: { fontSize, fontFamily: fontFamily ?? null } });
const all = (editor: Editor) => editor.commands.selectAll();

describe("the note's own letters", () => {
  let editor: Editor;
  const open = (...content: Parameters<typeof doc>) => { editor = makeEditor(doc(p())); loadDocument(editor, doc(...content), () => showNoteFont({ fontSize: 36, fontFamily: 'Calibri' })); };
  beforeEach(() => showNoteFont({ fontSize: 14, fontFamily: 'Calibri' }));
  afterEach(() => { editor.destroy(); showNoteFont({ fontSize: 14, fontFamily: 'Calibri' }); });

  it('follow when all the text gets another size, and come back with undo', () => {
    open(p(t('one')), p(), p(t('two')));
    all(editor); setFontSize(editor, 20);
    expect(noteFontOf(editor.state)).toEqual({ fontSize: 20, fontFamily: 'Calibri' });
    editor.commands.undo();
    expect(noteFontOf(editor.state).fontSize).toBe(36);
    expect(compact(editor.state.doc)).toEqual(doc(p(t('one')), p(), p(t('two'))));
    editor.commands.redo();
    expect(noteFontOf(editor.state).fontSize).toBe(20);
  });
  it('stay while some words still show them', () => {
    open(p(t('one')), p(t('two')));
    editor.commands.setTextSelection({ from: 1, to: 4 }); setFontSize(editor, 20);
    expect(noteFontOf(editor.state).fontSize).toBe(36);
    editor.commands.setTextSelection({ from: 6, to: 9 }); setFontSize(editor, 20);
    expect(noteFontOf(editor.state).fontSize).toBe(20);
  });
  it('are chosen for a note without text, whose first words then need none of their own', () => {
    open(p());
    editor.commands.setColor('#ff0000');
    setFontSize(editor, 20); setNoteFont(editor, { fontFamily: 'Arial' });
    expect(noteFontOf(editor.state)).toEqual({ fontSize: 20, fontFamily: 'Arial' });
    showNoteFont(noteFontOf(editor.state));
    expect(toolbarState(editor)).toMatchObject({ fontSize: '20px', fontFamily: 'Arial', color: '#ff0000' });
    editor.commands.insertContent('x');
    expect(editor.state.doc.firstChild!.firstChild!.marks[0].attrs).toMatchObject({ color: '#ff0000', fontSize: null });
  });
  it('are put right when a note opens whose text left them behind', () => {
    open(p(sized('most of the text', '20px', 'Arial')), p(), p(sized('less', '12px', 'Arial')));
    expect([noteOptions.fontSize, noteOptions.fontFamily]).toEqual([20, 'Arial']);
    expect(noteFontOf(editor.state)).toEqual({ fontSize: 20, fontFamily: 'Arial' });
  });
  it('show one size in the toolbar for words that have it and words that take it from the note', () => {
    open(p(sized('one', '36px'), t('two')));
    all(editor);
    expect(toolbarState(editor)).toMatchObject({ fontSize: '36px', mixedFontSize: false });
  });
  it('do not set the height of a line none of whose words show them', () => {
    open(p(t('big')), p(sized('small', '20px', 'Arial'), sized('er', '16px', 'Arial')), p(sized('part', '20px'), t('big')), p(sized('bigger', '48px')));
    const lines = [...editor.view.dom.querySelectorAll('p')].map(line => [line.style.fontSize, line.style.fontFamily]);
    expect(lines).toEqual([['', ''], ['16px', 'Arial'], ['20px', ''], ['', '']]);
    // The big words between small ones keep their size.
    const big = editor.view.dom.querySelectorAll('p')[2].querySelectorAll('span');
    expect([...big].map(span => [span.textContent, span.getAttribute('style')])).toEqual([['part', 'font-size: 20px;'], ['big', 'font-size: calc(1 * var(--note-size));']]);
    editor.commands.setTextSelection({ from: 6, to: 13 }); editor.commands.unsetFontSize();
    expect(editor.view.dom.querySelectorAll('p')[1].style.fontSize).toBe('');
  });
  it('do not keep an empty line high among smaller words', () => {
    open(p(t('big')), p(t('one')), p(), p(t('two')));
    editor.commands.setTextSelection({ from: 6, to: 16 }); setFontSize(editor, 20);
    const heights = () => [...editor.view.dom.querySelectorAll('p')].map(line => line.style.fontSize);
    expect(heights()).toEqual(['', '20px', '20px', '20px']);
    editor.commands.undo();
    expect(heights()).toEqual(['', '', '', '']);
    editor.commands.redo(); editor.commands.setTextSelection(editor.state.doc.content.size - 1);
    press(editor, 'Enter');
    expect(heights()).toEqual(['', '20px', '20px', '20px', '20px']);
    editor.view.dispatch(editor.state.tr.insertText('three'));
    expect(compact(editor.state.doc.lastChild!)).toEqual({ type: 'paragraph', content: [sized('three', '20px')].map(({ text, type }) => ({ type, text, marks: [{ type: 'textStyle', attrs: { fontSize: '20px' } }] })) });
    editor.commands.undo();
  });
  it('are measured anew when undo brings them back', () => {
    open(p(t('big')), p(sized('small', '20px')));
    all(editor); setFontSize(editor, 20); editor.commands.undo();
    expect([...editor.view.dom.querySelectorAll('p')].map(line => line.style.fontSize)).toEqual(['', '20px']);
  });
  it('are not what a new formula beside other words takes', () => {
    open(p(t('big')), p(sized('small', '20px')));
    editor.commands.setTextSelection(11);
    const tr = editor.state.tr; insertFormula(tr, false); editor.view.dispatch(tr);
    expect(editor.state.doc.child(1).lastChild!.marks[0].attrs.fontSize).toBe('20px');
  });
});

it('a formula in a line knows how far it reaches above and below it', () => {
  const drawn = document.createElement('span');
  drawn.innerHTML = katex.renderToString('\\frac{a^2}{\\sqrt{b}} + x', { output: 'html' });
  measureFormula(drawn);
  // More than the line's own 0.903em and 0.272em (editor.css).
  expect(parseFloat(drawn.style.getPropertyValue('--above'))).toBeGreaterThan(0.95);
  expect(parseFloat(drawn.style.getPropertyValue('--below'))).toBeGreaterThan(0.45);
});
