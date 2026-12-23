import { afterEach, describe, expect, it } from 'vitest';
import type { Editor, JSONContent } from '@tiptap/core';
import { fragmentSlice, insertPasted, parseClipboardHtml, pastedBlocks, selectionFragment } from '../src/clipboard';
import { validatedDocument } from '../src/documentValidation';
import { excelCell, excelRange, webKatex, webMathjax, webTable, wordDisplay, wordInline, wordTable, wordTableformula } from './pasteSamples';
import { doc, makeEditor, p, t } from './helpers';

const editors: Editor[] = [];
const make = (...content: JSONContent[]) => { const editor = makeEditor(doc(...content)); editors.push(editor); return editor; };
afterEach(() => { editors.splice(0).forEach(e => e.destroy()); document.body.innerHTML = ''; });

/** Pastes as the app does: read, checked, inserted at the selection. */
function paste(editor: Editor, html: string) {
  const read = validatedDocument(editor.schema, parseClipboardHtml(editor, html).doc);
  insertPasted(editor, pastedBlocks(read.content, editor.state.selection), editor.state.selection);
}
const page = (part: string, style = '') => `<html><head>${style && `<style>${style}</style>`}</head><body><!--StartFragment-->${part}<!--EndFragment--></body></html>`;
/** A note in short: |cells|, ⟦formulas⟧, ⟦⟦formulas of their own⟧⟧. */
const short = (node: JSONContent): string => node.type === 'text' ? node.text! : node.type === 'mathInline' ? `⟦${node.attrs!.latex}⟧` : node.type === 'mathBlock' ? `⟦⟦${node.attrs!.latex}⟧⟧`
  : node.type === 'image' ? '<picture>' : node.type === 'hardBreak' ? '⏎' : node.type === 'tableRow' ? `|${node.content!.map(short).join('|')}|` : (node.content ?? []).map(short).join(node.type === 'paragraph' ? '' : '/');
const lines = (editor: Editor) => (editor.getJSON().content ?? []).map(short);
const cells = (editor: Editor) => { const found: JSONContent[] = []; editor.state.doc.descendants(n => { if (/^table(?:Cell|Header)$/.test(n.type.name)) found.push(n.toJSON()); }); return found; };

const quadratic = '⟦x = \\frac{-b\\pm\\sqrt{b^2-4ac}}{2a}⟧';
describe('formulas pasted with formatting', () => {
  it.each([
    ['Word, in a line', wordInline, [`The root is ${quadratic}\u00a0for all a.`]],
    ['Word, on its own', wordDisplay, ['⟦⟦\\sum_{i = 1}^n i^2 = \\frac{n(n+1)(2n+1)}{6}⟧⟧']],
    ['Word, in a table', wordTableformula, ['|Name|Formula|/|Circle|⟦A = \\pi r^2⟧|']],
    ['KaTeX as a browser copies it', webKatex, [`The root is ${quadratic} for all a.`, '⟦⟦\\sum_{i = 1}^n i^2 = \\begin{pmatrix}1 & 2 \\\\ 3 & 4\\end{pmatrix}\\hat{\\alpha} \\le \\mathbb{R}⟧⟧', '|Name|Formula|/|Circle|⟦A = \\pi r^2⟧|']],
    ['MathJax as a browser copies it', webMathjax, [`So ${quadratic} holds.`]],
    ['an element that names its LaTeX', page('<p>So <span class="math-inline" data-math="a^2"><span class="katex">a2</span></span></p>'), ['So ⟦a^2⟧']],
    ['dollar signs written in pieces', page('<p>So $x_1<!-- -->+y$ holds</p>'), ['So ⟦x_1+y⟧ holds']],
  ])('%s', (_, html, expected) => {
    const editor = make(p());
    paste(editor, html);
    expect(lines(editor)).toEqual(expected);
  });
});

describe('tables pasted with formatting', () => {
  it('keeps what Excel says in its styles', () => {
    const editor = make(p());
    paste(editor, excelRange);
    expect(lines(editor)[0]).toBe('|Sales 2026|/|Item|Count|Price|/|Two⏎lines|1 2.35|2469|/|<b> & "q"|\u00a0|25%|');
    const [title, item, , , , count] = cells(editor);
    expect(title.attrs).toMatchObject({ colspan: 3, shading: '#00b0f0', align: 'center', padding: null });
    expect(title.attrs!.colwidth[0]).toBe(150);
    expect(JSON.stringify(title)).toContain('"bold"');
    expect(JSON.stringify(item)).toContain('"bold"');
    expect(count.attrs).toMatchObject({ align: 'right' });
    // Automatic black is the note's own text colour; red stays red.
    expect(JSON.stringify(editor.getJSON())).not.toMatch(/windowtext|"color":"black"/);
    expect(JSON.stringify(cells(editor).at(-1))).toContain('"color":"red"');
  });
  it('pastes one Excel cell as its value', () => {
    const editor = make(p(t('Total  now')));
    editor.commands.setTextSelection(7);
    paste(editor, excelCell);
    expect(lines(editor)).toEqual(['Total 1 2.35 now']);
  });
  it('keeps shading, joined cells and colours from Word', () => {
    const editor = make(p());
    paste(editor, wordTable);
    expect(lines(editor)[0]).toBe('|r1 c1|r1 c2|r1 c3|/|r2 c1/r3 c1|r2 c2|r2 c3|/|r3 c2|r3 c3|');
    expect(cells(editor)[3].attrs).toMatchObject({ rowspan: 2, colwidth: [201] });
    expect(cells(editor)[0].attrs!.shading).toBe('#00b0f0');
    // Black is never written on the words: the note, or a filled cell, gives them their colour.
    expect(JSON.stringify(editor.getJSON())).not.toContain('#000000');
    expect(editor.view.dom.querySelector<HTMLElement>('td, th')!.style.color).toMatch(/^(?:#000000|rgb\(0, 0, 0\))$/);
  });
  it('sets a caption beside its table', () => {
    const editor = make(p());
    paste(editor, webTable);
    expect(lines(editor)).toEqual(['Prices', '|Item|Price|/|Tea⏎green|3.50|/|4.00|/|Total link|']);
  });
  it('keeps text readable where its cell or row is filled, and lets white be the note', () => {
    const editor = make(p());
    paste(editor, page('<table style="color: rgb(30, 30, 30)"><tr style="background-color: rgb(0, 0, 90); color: rgb(255, 255, 255)"><td>head</td></tr><tr><td style="background-color: rgb(255, 255, 255)">white</td></tr></table>'));
    const [head, white] = cells(editor);
    expect(head.attrs!.shading).toBe('rgb(0, 0, 90)');
    expect(JSON.stringify(head)).not.toContain('"color"');
    expect(editor.view.dom.querySelector<HTMLElement>('td')!.style.color).toMatch(/^(?:#ffffff|rgb\(255, 255, 255\))$/);
    expect(white.attrs!.shading).toBeNull();
    expect(JSON.stringify(white)).not.toContain('rgb(');
  });
  it.each([['Excel', excelRange], ['Word', wordTable], ['a web page', webTable]])('looks like the note\u2019s own table when it comes from %s', (_, html) => {
    const editor = make(p());
    paste(editor, html);
    editor.state.doc.descendants(n => { if (n.type.name === 'table') expect(n.attrs.cellSpacing).toBe(2); });
    for (const cell of cells(editor)) {
      expect(cell.attrs).toMatchObject({ padding: null, borderWidths: null, borderColor: null });
      expect(JSON.stringify(cell)).not.toMatch(/"font(?:Family|Size)":"[^"]/);
    }
  });
  it('keeps a colour the fill does not explain', () => {
    const editor = make(p());
    paste(editor, page('<table><tr><td style="background-color: #00b0f0"><span style="color: #ffffff">white</span></td><td style="background-color: #ffeeaa"><span style="color: #1f2328">dark</span> <span style="color: #cc0000">red</span></td></tr></table>'));
    const [white, dark] = cells(editor);
    expect(JSON.stringify(white)).toMatch(/"color":"(?:#ffffff|rgb\(255, 255, 255\))"/);
    expect(JSON.stringify(dark)).toMatch(/"color":"(?:#cc0000|rgb\(204, 0, 0\))"/);
    expect(JSON.stringify(dark)).not.toMatch(/1f2328|31, 35, 40/);
  });
  it('keeps the font of text outside a table', () => {
    const editor = make(p());
    paste(editor, page('<p class=x>words</p>', '.x { font-family: Georgia; font-size: 12pt }'));
    expect(JSON.stringify(editor.getJSON())).toMatch(/Georgia/);
  });
  it.each([
    ['rows of uneven length', '<table><tr><td>a</td><td>b</td></tr><tr><td>c</td></tr></table>', '|a|b|/|c||'],
    ['spans past the end', '<table><tr><td rowspan="9">a</td><td colspan="0">b</td></tr><tr><td>c</td></tr></table>', '|a|b|/|c|'],
    ['colours only CSS knows', '<table><tr><td style="background:color-mix(in srgb, red, blue)">a</td><td style="border:1px solid var(--x)">b</td></tr></table>', '|a|b|'],
    ['widths that disagree', '<table><tr><td width="50">a</td><td>b</td></tr><tr><td width="90">c</td><td width="20">d</td></tr></table>', '|a|b|/|c|d|'],
    ['an empty table', '<p>x</p><table></table>', 'x'],
  ])('accepts %s', (_, html, expected) => {
    const editor = make(p());
    paste(editor, page(html));
    expect(lines(editor)[0]).toBe(expected);
    expect(() => validatedDocument(editor.schema, editor.getJSON())).not.toThrow();
  });
  it('takes only what was marked as copied', () => {
    const editor = make(p());
    paste(editor, '<html><body><p>not this</p><table><tr><th>nor this</th></tr><!--StartFragment--><tr><td>a</td><td>b</td></tr><!--EndFragment--></table><p>or this</p></body></html>');
    expect(lines(editor)).toEqual(['|a|b|']);
  });
});

describe('where a paste lands', () => {
  const table = (...rows: string[][]): JSONContent => ({ type: 'table', content: rows.map(row => ({ type: 'tableRow', content: row.map(text => ({ type: 'tableCell', attrs: { colwidth: [120] }, content: [p(...(text ? [t(text)] : []))] })) })) });
  const at = (editor: Editor, text: string) => { let pos = 0; editor.state.doc.descendants((n, i) => { if (n.isText && n.text!.includes(text)) pos = i + n.text!.indexOf(text) + text.length; }); editor.commands.setTextSelection(pos); };
  it('joins the line it is pasted into', () => {
    const editor = make(p(t('Before after')));
    at(editor, 'Before ');
    paste(editor, wordInline);
    expect(lines(editor)).toEqual([`Before The root is ${quadratic}\u00a0for all a.after`]);
  });
  it('joins the lines at both ends and undoes in one step', () => {
    const editor = make(p(t('Before after')));
    at(editor, 'Before ');
    paste(editor, page('<p>one</p><p>two</p><p>three</p>'));
    expect(lines(editor)).toEqual(['Before one', 'two', 'threeafter']);
    editor.commands.undo();
    expect(lines(editor)).toEqual(['Before after']);
  });
  it('keeps a heading and a pasted line’s alignment in an empty line', () => {
    const editor = make(p());
    paste(editor, page('<p style="text-align:center">mid</p>'));
    expect(editor.getJSON().content![0].attrs!.textAlign).toBe('center');
  });
  it('fills the cells of the table it is pasted into, which keeps its widths and grows as needed', () => {
    const editor = make(table(['a', 'b'], ['c', 'd']));
    at(editor, 'd');
    paste(editor, wordTableformula);
    expect(lines(editor)[0]).toBe('|a|b||/|c|Name|Formula|/||Circle|⟦A = \\pi r^2⟧|');
    expect(cells(editor)[4].attrs!.colwidth).toEqual([120]);
    expect(() => validatedDocument(editor.schema, editor.getJSON())).not.toThrow();
    editor.commands.undo();
    expect(lines(editor)[0]).toBe('|a|b|/|c|d|');
  });
  it('fills cells with cells copied in the app, and makes a table of them elsewhere', () => {
    const bold: JSONContent = { type: 'tableCell', content: [p(t('b', 'bold'))] }, cell = (text: string): JSONContent => ({ type: 'tableCell', content: [p(t(text))] });
    const editor = make({ type: 'table', content: [{ type: 'tableRow', content: [cell('a'), bold] }, { type: 'tableRow', content: [cell('c'), cell('d')] }] }, p(t('end')));
    const found: number[] = [];
    editor.state.doc.descendants((n, pos) => { if (n.type.name === 'tableCell') found.push(pos); });
    editor.commands.setCellSelection({ anchorCell: found[0], headCell: found[1] });
    const copied = selectionFragment(editor).slice;
    expect(selectionFragment(editor).html).toMatch(/^<table/);
    at(editor, 'c');
    insertPasted(editor, fragmentSlice(editor, copied), editor.state.selection);
    expect(lines(editor)[0]).toBe('|a|b|/|a|b|');
    expect(JSON.stringify(cells(editor)[3])).toContain('"bold"');
    at(editor, 'end');
    insertPasted(editor, fragmentSlice(editor, copied), editor.state.selection);
    expect(lines(editor)).toContain('|a|b|');
  });
  it('pastes words into a cell as words', () => {
    const editor = make(table(['a', 'b']));
    at(editor, 'a');
    paste(editor, excelCell);
    expect(lines(editor)[0]).toBe('|a1 2.35|b|');
  });
  it('is plain text in a code block', () => {
    const editor = make({ type: 'codeBlock', content: [t('let x;')] });
    at(editor, 'let x;');
    paste(editor, page('<p><b>one</b></p><p>two</p>'));
    expect(editor.state.doc.childCount).toBe(1);
    expect(editor.getText()).toBe('let x;one\ntwo');
  });
});
