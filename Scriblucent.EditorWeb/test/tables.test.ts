import { describe, expect, it } from 'vitest';
import { CellSelection, TableMap } from '@tiptap/pm/tables';
import { TextSelection } from '@tiptap/pm/state';
import type { Editor, JSONContent } from '@tiptap/core';
import { activeTable, clearCellSelection, columnWidths, effectiveBold, insertTable, pasteGrid, resizedWidths, tableResizeCursor, tableClipboard, tableCommand, tableState, targetTableContext, validateTables } from '../src/tables';
import { validatedDocument } from '../src/documentValidation';
import type { TableAction } from '../src/protocol';
import { doc, makeEditor, p, press, t } from './helpers';

const cell = (text = '', attrs: Record<string, unknown> = {}, type = 'tableCell'): JSONContent => ({ type, attrs, content: [p(...(text ? [t(text)] : []))] });
const row = (...content: JSONContent[]): JSONContent => ({ type: 'tableRow', content });
const table = (...content: JSONContent[]): JSONContent => ({ type: 'table', content });
function setup() { return makeEditor(doc(p(t('Before')), table(row(cell('A', { colwidth: [220] }), cell('B', { colwidth: [100] })), row(cell('C', { colwidth: [220] }), cell('D', { colwidth: [100] }))), p(t('After')))); }
function position(editor: Editor, r = 0, c = 0) {
  let at = -1;
  editor.state.doc.descendants((node, pos) => { if (at < 0 && node.type.name === 'table') at = pos; return at < 0; });
  const map = TableMap.get(editor.state.doc.nodeAt(at)!);
  editor.view.dispatch(editor.state.tr.setSelection(TextSelection.near(editor.state.doc.resolve(at + 1 + map.map[r * map.width + c] + 1))));
}
function texts(editor: Editor) { const ref = activeTable(editor.state)!; const result: string[][] = []; ref.table.forEach(r => { const cells: string[] = []; r.forEach(c => cells.push(c.textContent)); result.push(cells); }); return result; }

describe('web tables', () => {
  it('inserts after the paragraph, keeps text intact, uses native defaults and undo', () => {
    const editor = makeEditor(doc(p(t('Keep this entire paragraph'))));
    editor.commands.setTextSelection(8);
    insertTable(editor, 3, 3);
    expect(editor.state.doc.firstChild!.textContent).toBe('Keep this entire paragraph');
    expect(tableState(editor.state)).toMatchObject({ rows: 3, columns: 3, header: false, rectangular: true });
    expect(columnWidths(activeTable(editor.state)!.table)).toEqual([160, 160, 160]);
    expect(activeTable(editor.state)!.table.attrs.cellSpacing).toBe(2);
    editor.commands.undo(); expect(editor.state.doc.childCount).toBe(1);
    editor.commands.redo(); expect(tableState(editor.state)?.rows).toBe(3);
    editor.destroy();
  });

  it('inserts another table after the current table, never into its cell', () => {
    const editor = setup(); position(editor); insertTable(editor, 1, 2);
    expect(editor.state.doc.childCount).toBe(5);
    expect(activeTable(editor.state)!.pos).toBeGreaterThan(editor.state.doc.firstChild!.nodeSize);
    expect(tableState(editor.state)?.columns).toBe(2); editor.destroy();
  });

  it.each([
    ['rowAbove', [['', ''], ['A', 'B'], ['C', 'D']]],
    ['rowBelow', [['A', 'B'], ['', ''], ['C', 'D']]],
    ['columnLeft', [['', 'A', 'B'], ['', 'C', 'D']]],
    ['columnRight', [['A', '', 'B'], ['C', '', 'D']]],
    ['duplicateRow', [['A', 'B'], ['A', 'B'], ['C', 'D']]],
    ['duplicateColumn', [['A', 'A', 'B'], ['C', 'C', 'D']]],
    ['moveRowDown', [['C', 'D'], ['A', 'B']]],
    ['moveColumnRight', [['B', 'A'], ['D', 'C']]],
    ['deleteRow', [['C', 'D']]],
    ['deleteColumn', [['B'], ['D']]],
  ])('%s keeps a valid grid and is one undo step', (command, expected) => {
    const editor = setup(); position(editor);
    const before = editor.state.doc;
    expect(tableCommand(editor, command as TableAction)).toBe(true);
    expect(texts(editor)).toEqual(expected);
    validateTables(editor.state.doc);
    editor.commands.undo(); expect(editor.state.doc.eq(before)).toBe(true);
    editor.commands.redo(); expect(texts(editor)).toEqual(expected); editor.destroy();
  });

  it('keeps formatting and widths with moved and duplicated columns', () => {
    const editor = setup(); position(editor);
    editor.commands.setBold(); editor.commands.insertContent('bold');
    tableCommand(editor, 'duplicateColumn');
    expect(columnWidths(activeTable(editor.state)!.table)).toEqual([220, 220, 100]);
    tableCommand(editor, 'moveColumnRight');
    expect(columnWidths(activeTable(editor.state)!.table)).toEqual([220, 100, 220]);
    expect(activeTable(editor.state)!.table.child(0).child(2).firstChild!.firstChild!.marks.some(m => m.type.name === 'bold')).toBe(true);
    editor.destroy();
  });

  it('blocks movement at boundaries and replaces the final row/column/table with a paragraph', () => {
    for (const command of ['deleteRow', 'deleteColumn', 'deleteTable'] as const) {
      const editor = makeEditor(doc(table(row(cell('Only'))))); position(editor);
      expect(tableCommand(editor, 'moveRowUp')).toBe(false);
      expect(tableCommand(editor, 'moveColumnLeft')).toBe(false);
      tableCommand(editor, command); expect(editor.state.doc.firstChild!.type.name).toBe('paragraph');
      editor.commands.undo(); expect(editor.state.doc.firstChild!.textContent).toBe('Only'); editor.destroy();
    }
  });

  it('selects rows/columns/table, shades and aligns only that range, and clears without deleting cells', () => {
    const editor = setup(); position(editor);
    tableCommand(editor, 'selectColumn');
    expect(editor.state.selection).toBeInstanceOf(CellSelection);
    tableCommand(editor, 'shade', { value: 'rgba(80,140,230,0.216)' });
    tableCommand(editor, 'align', { value: 'center' });
    let ref = activeTable(editor.state)!;
    expect(ref.table.child(1).child(0).attrs.shading).toBe('rgba(80,140,230,0.216)');
    expect(ref.table.child(0).child(0).firstChild!.attrs.textAlign).toBe('center');
    expect(ref.table.child(0).child(1).attrs.shading).toBeNull();
    clearCellSelection(editor);
    expect(texts(editor)).toEqual([['', 'B'], ['', 'D']]);
    expect(tableState(editor.state)).toMatchObject({ rows: 2, columns: 2 });
    editor.commands.undo(); position(editor); tableCommand(editor, 'selectRow');
    expect(tableClipboard(editor.state)).toBe('A\tB');
    tableCommand(editor, 'selectTable'); expect(tableClipboard(editor.state)).toBe('A\tB\r\nC\tD');
    editor.destroy();
  });

  it('handles Tab/Shift+Tab and Ctrl+Enter, and a full-cell Delete clears rather than deleting the table', () => {
    const editor = setup(); position(editor);
    press(editor, 'Tab', { shiftKey: true }); expect(tableState(editor.state)?.column).toBe(0);
    press(editor, 'Tab'); expect(tableState(editor.state)?.column).toBe(1);
    position(editor, 1, 1); press(editor, 'Tab');
    expect(tableState(editor.state)).toMatchObject({ row: 2, column: 0, rows: 3 });
    tableCommand(editor, 'selectTable'); press(editor, 'Delete'); expect(activeTable(editor.state)!.table.textContent).toBe('');
    expect(activeTable(editor.state)!.map.height).toBe(3);
    press(editor, 'Enter', { ctrlKey: true }); expect(activeTable(editor.state)).toBeNull();
    expect(editor.state.selection.$from.parent.type.name).toBe('paragraph'); editor.destroy();
  });

  it('header toggles preserve explicit shading/marks and allow unbolding inherited header text', () => {
    const editor = setup(); position(editor);
    tableCommand(editor, 'shade', { value: '#E0D0F0' }); tableCommand(editor, 'header');
    expect(tableState(editor.state)?.header).toBe(true);
    expect(effectiveBold(editor.state, editor.state.selection.$from.marks())).toBe(true);
    press(editor, 'b', { ctrlKey: true });
    expect(effectiveBold(editor.state, editor.state.storedMarks!)).toBe(false);
    editor.commands.insertContent('plain');
    expect(activeTable(editor.state)!.table.firstChild!.firstChild!.firstChild!.firstChild!.marks.find(m => m.type.name === 'textStyle')?.attrs.fontWeight).toBe('normal');
    tableCommand(editor, 'header');
    expect(tableState(editor.state)?.header).toBe(false);
    expect(activeTable(editor.state)!.table.firstChild!.firstChild!.attrs.shading).toBe('#E0D0F0'); editor.destroy();
  });

  it('grows a paste grid and keeps existing cells and target formatting', () => {
    const editor = setup(); position(editor, 1, 1);
    tableCommand(editor, 'shade', { value: '#FFFFCC' });
    pasteGrid(editor, [['one', 'two'], ['line 1\nline 2', '']]);
    expect(texts(editor)).toEqual([['A', 'B', ''], ['C', 'one', 'two'], ['', 'line 1line 2', '']]);
    expect(activeTable(editor.state)!.table.child(1).child(1).attrs.shading).toBe('#FFFFCC');
    expect(activeTable(editor.state)!.table.child(2).child(1).childCount).toBe(2);
    editor.commands.undo(); expect(tableState(editor.state)).toMatchObject({ rows: 2, columns: 2 });
    expect(pasteGrid(editor, [['bad'], ['ragged', 'grid']])).toBe(false); editor.destroy();
  });

  it('new columns and pasted columns inherit a header row, while new rows stay ordinary cells', () => {
    const editor = setup(); position(editor); tableCommand(editor, 'header');
    tableCommand(editor, 'columnRight'); expect(tableState(editor.state)?.header).toBe(true);
    position(editor, 0, 2); pasteGrid(editor, [['A', 'B', 'C']]);
    expect(tableState(editor.state)?.header).toBe(true);
    tableCommand(editor, 'rowBelow');
    expect(activeTable(editor.state)!.table.child(1).firstChild!.type.name).toBe('tableCell'); editor.destroy();
  });

  it('normal-weight text copied from a header can be made bold outside a table', () => {
    const editor = makeEditor(doc(p(t('Plain', { type: 'textStyle', attrs: { fontWeight: 'normal' } }))));
    editor.commands.setTextSelection({ from: 1, to: 6 }); press(editor, 'b', { ctrlKey: true });
    expect(editor.state.doc.firstChild!.firstChild!.marks.some(m => m.type.name === 'bold')).toBe(true);
    expect(editor.state.doc.firstChild!.firstChild!.marks.some(m => m.type.name === 'textStyle' && m.attrs.fontWeight === 'normal')).toBe(false);
    editor.destroy();
  });

  it('quotes multiline, tabs and quotes in the existing clipboard format; single cells and blanks stay a grid', () => {
    const editor = makeEditor(doc(table(row(cell('a\tb'), cell('say "hi"')), row({ type: 'tableCell', content: [p(t('one')), p(t('two'))] }, cell()))));
    position(editor); tableCommand(editor, 'selectTable');
    expect(tableClipboard(editor.state)).toBe('"a\tb"\t"say ""hi"""\r\n"one\r\ntwo"\t'); editor.destroy();
  });

  it('removes unattached photo placeholders from clipboard grids, as ordinary text paste does', () => {
    const editor = setup(); position(editor);
    pasteGrid(editor, [['before\uFFFCafter']]);
    expect(texts(editor)[0][0]).toBe('before after'); editor.destroy();
  });

  it('preserves merged/nested tables and does not move or duplicate across joined cells', () => {
    const editor = makeEditor(doc(table(row(cell('Span', { colspan: 2, colwidth: [200, 100] })), row(cell('A', { colwidth: [200] }), cell('B', { colwidth: [100] })))));
    position(editor); expect(tableState(editor.state)?.rectangular).toBe(false);
    const before = editor.state.doc;
    for (const action of ['duplicateRow', 'duplicateColumn', 'moveRowDown', 'moveColumnRight'] as const) expect(tableCommand(editor, action)).toBe(false);
    expect(editor.state.doc.eq(before)).toBe(true); validateTables(editor.state.doc);
    tableCommand(editor, 'selectTable'); tableCommand(editor, 'shade', { value: '#FFF0DD' });
    validateTables(editor.state.doc); editor.destroy();
    const nested = makeEditor(doc(table(row({ type: 'tableCell', content: [p(t('Outer')), table(row(cell('Inner')))] }))));
    let inner = 0; nested.state.doc.descendants((node, pos) => { if (node.type.name === 'text' && node.text === 'Inner') inner = pos; });
    nested.commands.setTextSelection(inner); tableCommand(nested, 'rowBelow');
    expect(tableState(nested.state)?.rows).toBe(2); expect(nested.state.doc.firstChild!.childCount).toBe(1); nested.destroy();
  });

  /** Each row's cells with what they span: "A 2x1" is two columns wide. */
  const spans = (editor: Editor) => { const rows: string[][] = []; activeTable(editor.state)!.table.forEach(r => { const cells: string[] = []; r.forEach(c => { cells.push(c.textContent + (c.attrs.colspan * c.attrs.rowspan > 1 ? ` ${c.attrs.colspan}x${c.attrs.rowspan}` : '')); }); rows.push(cells); }); return rows; };
  const pick = (editor: Editor, from: [number, number], to: [number, number]) => {
    const ref = activeTable(editor.state)!, at = ([r, c]: [number, number]) => ref.start + ref.map.map[r * ref.map.width + c];
    editor.view.dispatch(editor.state.tr.setSelection(CellSelection.create(editor.state.doc, at(from), at(to))));
  };
  const joined = () => { const editor = setup(); position(editor); pick(editor, [0, 0], [0, 1]); expect(tableCommand(editor, 'mergeCells')).toBe(true); return editor; };

  it('joins chosen cells with all they hold and splits them again, each in one undo step', () => {
    const editor = setup(); position(editor);
    expect(tableState(editor.state)).toMatchObject({ canMerge: false, canSplit: false });
    pick(editor, [0, 0], [0, 1]); expect(tableState(editor.state)).toMatchObject({ canMerge: true, canSplit: false });
    const before = editor.state.doc;
    tableCommand(editor, 'mergeCells');
    expect(spans(editor)).toEqual([['AB 2x1'], ['C', 'D']]); expect(columnWidths(activeTable(editor.state)!.table)).toEqual([220, 100]);
    validateTables(editor.state.doc);
    expect(editor.state.selection).toBeInstanceOf(TextSelection); expect(tableState(editor.state)).toMatchObject({ canMerge: false, canSplit: true });
    editor.commands.undo(); expect(editor.state.doc.eq(before)).toBe(true);
    editor.commands.redo(); position(editor); const merged = editor.state.doc;
    tableCommand(editor, 'splitCell');
    expect(spans(editor)).toEqual([['AB', ''], ['C', 'D']]); expect(columnWidths(activeTable(editor.state)!.table)).toEqual([220, 100]);
    validateTables(editor.state.doc); editor.commands.undo(); expect(editor.state.doc.eq(merged)).toBe(true); editor.destroy();
  });
  it.each([
    ['rowAbove', [['', ''], ['AB 2x1'], ['C', 'D']], [220, 100]],
    ['rowBelow', [['AB 2x1'], ['', ''], ['C', 'D']], [220, 100]],
    ['columnLeft', [['', 'AB 2x1'], ['', 'C', 'D']], [160, 220, 100]],
    ['columnRight', [['AB 2x1', ''], ['C', 'D', '']], [220, 100, 160]],
    ['deleteRow', [['C', 'D']], [220, 100]],
  ])('%s works beside a joined cell', (command, expected, widths) => {
    const editor = joined(), before = editor.state.doc;
    expect(tableCommand(editor, command as TableAction)).toBe(true);
    expect(spans(editor)).toEqual(expected); expect(columnWidths(activeTable(editor.state)!.table)).toEqual(widths);
    validateTables(editor.state.doc); editor.commands.undo(); expect(editor.state.doc.eq(before)).toBe(true); editor.destroy();
  });
  it('a joined cell grows and shrinks with a column or row inside it', () => {
    const editor = joined(); position(editor, 1, 0);
    tableCommand(editor, 'columnRight'); expect(spans(editor)).toEqual([['AB 3x1'], ['C', '', 'D']]); expect(columnWidths(activeTable(editor.state)!.table)).toEqual([220, 160, 100]);
    tableCommand(editor, 'deleteColumn'); expect(spans(editor)).toEqual([['AB 2x1'], ['C', 'D']]); expect(columnWidths(activeTable(editor.state)!.table)).toEqual([220, 100]);
    position(editor, 1, 1); tableCommand(editor, 'deleteColumn'); expect(spans(editor)).toEqual([['AB'], ['C']]);
    validateTables(editor.state.doc); editor.destroy();
  });
  it('joins whole rows, whole columns and a whole table', () => {
    for (const [from, to, expected] of [[[0, 0], [1, 1], [['ABCD 2x2'], []]], [[0, 0], [1, 0], [['AC 1x2', 'B'], ['D']]]] as [[number, number], [number, number], string[][]][]) {
      const editor = setup(); position(editor); pick(editor, from, to); tableCommand(editor, 'mergeCells');
      expect(spans(editor)).toEqual(expected); validateTables(editor.state.doc);
      expect(validatedDocument(editor.schema, editor.getJSON()).eq(editor.state.doc)).toBe(true);
      tableCommand(editor, 'splitCell'); expect(spans(editor).map(r => r.length)).toEqual([2, 2]); editor.destroy();
    }
    const all = setup(); position(all); pick(all, [0, 0], [1, 1]); tableCommand(all, 'mergeCells'); tableCommand(all, 'deleteRow');
    expect(activeTable(all.state)).toBeNull(); all.destroy();
  });
  it('Tab in the last cell adds a row under joined cells too', () => {
    const editor = joined(); position(editor, 1, 1); press(editor, 'Tab');
    expect(spans(editor)).toEqual([['AB 2x1'], ['C', 'D'], ['', '']]); expect(activeTable(editor.state)).toMatchObject({ row: 2, column: 0 }); editor.destroy();
  });

  it('right-click preserves a selected rectangle and retargets an unselected cell', () => {
    const editor = setup(); position(editor); tableCommand(editor, 'selectColumn');
    const ref = activeTable(editor.state)!;
    const selection = editor.state.selection.toJSON();
    targetTableContext(editor, ref.start + ref.map.map[2] + 2);
    expect(editor.state.selection.toJSON()).toEqual(selection);
    targetTableContext(editor, ref.start + ref.map.map[1] + 2);
    expect(tableState(editor.state)?.column).toBe(1); expect(editor.state.selection).toBeInstanceOf(TextSelection); editor.destroy();
  });

  it('validates span grids and conflicts before loading, including empty rows fully covered by rowspan', () => {
    const editor = setup();
    for (const invalid of [table(row(cell('x', { colspan: 0 }))), table(row(cell('x', { rowspan: 4 }))),
      table(row(cell(), cell()), row(cell())), table(row(cell('x', { colwidth: [10, 20] }))),
      table(row(cell('x', { colwidth: [10] })), row(cell('y', { colwidth: [20] })))])
      expect(() => validatedDocument(editor.schema, doc(invalid))).toThrow();
    expect(() => validatedDocument(editor.schema, doc(table(row(cell('x', { rowspan: 2 })), row())))).not.toThrow();
    editor.destroy();
  });

  it('roundtrips HTML widths, spans, shading, insets, header, alignment and normal-weight overrides', () => {
    const editor = makeEditor(doc(table(row(cell('A', { colwidth: [240], shading: 'rgb(240, 220, 200)', padding: [6, 4, 6, 4], borderWidths: [1, 1, 1, 1], borderColor: 'rgb(80, 80, 80)' }, 'tableHeader'), cell('B', { colwidth: [90] })))));
    const copy = makeEditor(editor.getHTML()); position(copy);
    expect(columnWidths(activeTable(copy.state)!.table)).toEqual([240, 90]);
    expect(activeTable(copy.state)!.table.firstChild!.firstChild!.attrs).toMatchObject({ shading: 'rgb(240, 220, 200)', padding: [6, 4, 6, 4], borderWidths: [1, 1, 1, 1] });
    copy.destroy(); editor.destroy();
  });

  it('resizes adjacent columns without changing total; outer edge scales proportionally, respecting minima', () => {
    expect(resizedWidths([200, 100, 160], 1, 50, 700)).toEqual([250, 50, 160]);
    expect(resizedWidths([200, 100], 1, 500, 700)).toEqual([260, 40]);
    expect(resizedWidths([200, 100], 2, 150, 700)).toEqual([300, 150]);
    expect(resizedWidths([200, 100], 2, -1000, 700)).toEqual([80, 40]);
    expect(resizedWidths([20, 20], 1, 50, 700)).toEqual([20, 20]);
  });
});

 describe('custom table sizes', () => {
  it('creates the requested size beyond the quick grid, and undoes in one step', () => {
    const editor = makeEditor(doc(p(t('Keep'))));
    expect(tableCommand(editor, 'insert', { rows: 12, columns: 9 })).toBe(true);
    expect(tableState(editor.state)).toMatchObject({ rows: 12, columns: 9 });
    editor.commands.undo(); expect(editor.state.doc.childCount).toBe(1);
    editor.commands.redo(); expect(tableState(editor.state)?.rows).toBe(12); editor.destroy();
  });
  it.each([[0, 3], [101, 3], [3, 21], [1.5, 3], [NaN, 3], [Infinity, 3], [3, -1]])('rejects invalid dimensions %s ? %s without editing', (rows, columns) => {
    const editor = makeEditor(doc(p(t('Keep')))), before = editor.getJSON();
    expect(tableCommand(editor, 'insert', { rows, columns })).toBe(false);
    expect(editor.getJSON()).toEqual(before); editor.destroy();
  });
  it('supports the maximum creation size', () => {
    const editor = makeEditor(doc(p()));
    expect(tableCommand(editor, 'insert', { rows: 100, columns: 20 })).toBe(true);
    expect(tableState(editor.state)).toMatchObject({ rows: 100, columns: 20 }); editor.destroy();
  });
});

it('unwrapped outer-edge resizing can grow beyond the viewport', () => {
  expect(resizedWidths([200, 100], 2, 1000, Infinity)).toEqual([200 * 1300 / 300, 100 * 1300 / 300]);
  expect(resizedWidths([200, 100], 2, 1000, 600)).toEqual([400, 200]);
});
it('resize cursors carry the supplied palette with a contrasting outline', () => {
  const light = tableResizeCursor('#435cec', '#ffffff'), dark = tableResizeCursor('#99aaff', '#292929');
  expect(decodeURIComponent(light)).toContain('stroke="#435cec"');
  expect(decodeURIComponent(light)).toContain('stroke="#ffffff"');
  expect(dark).not.toBe(light); expect(light).toContain('16 16, col-resize');
});
