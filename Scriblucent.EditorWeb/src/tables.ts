import { Table } from '@tiptap/extension-table';
import { Extension, type Editor } from '@tiptap/core';
import { Fragment, Slice, type Mark, type Node as PMNode } from '@tiptap/pm/model';
import { Plugin, TextSelection, type EditorState, type Transaction } from '@tiptap/pm/state';
import { CellSelection, TableMap, addColumn, addRow, goToNextCell, mergeCells, removeColumn, removeRow, splitCell } from '@tiptap/pm/tables';
import type { EditorView, NodeView, ViewMutationRecord } from '@tiptap/pm/view';
import { FormattingStep, sameStructure } from './paragraphs';
import { relayoutSpelling } from './spell';
import { withFreshListIds } from './lists';
import { noteOptions } from './options';
import type { TableAction } from './protocol';

export const DefaultColumnWidth = 160;
export const MinimumColumnWidth = 40;
export const TableSpacing = 2;

/** Black or white, whichever reads better on a cell's fill (as ScribDocFlowBuilder picks it); null where the note shows through it. */
export function textOn(fill: string): string | null {
  const hex = /^#([0-9a-f]{2})([0-9a-f]{2})([0-9a-f]{2})$/i.exec(fill.replace(/^#(.)(.)(.)$/, '#$1$1$2$2$3$3'));
  const [r, g, b, a = 1] = hex ? hex.slice(1).map(part => parseInt(part, 16)) : /^rgba?\(/i.test(fill) ? fill.match(/[\d.]+/g)!.map(Number) : [0, 0, 0, 0];
  if (a < .5) return null;
  const linear = (channel: number) => { const c = channel / 255; return c <= .04045 ? c / 12.92 : ((c + .055) / 1.055) ** 2.4; };
  return .2126 * linear(r) + .7152 * linear(g) + .0722 * linear(b) > .179 ? '#000000' : '#ffffff';
}

/** Use the editor palette rather than the Windows cursor theme on a different surface. */
export function tableResizeCursor(foreground: string, background: string): string {
  const path = 'M3 16h26M3 16l5-5M3 16l5 5M29 16l-5-5M29 16l-5 5M13 9v14M19 9v14';
  const svg = `<svg xmlns="http://www.w3.org/2000/svg" width="32" height="32" viewBox="0 0 32 32"><g fill="none" stroke-linecap="round" stroke-linejoin="round"><path d="${path}" stroke="${background}" stroke-width="4"/><path d="${path}" stroke="${foreground}" stroke-width="2"/></g></svg>`;
  return `url("data:image/svg+xml,${encodeURIComponent(svg)}") 16 16, col-resize`;
}

export function refreshTables(editor: Editor): void {
  editor.view.dom.querySelectorAll('.tableWrapper').forEach(element => views.get(element)?.layout());
}

interface TableRef { table: PMNode; pos: number; start: number; map: TableMap; row: number; column: number; cell: number }

/** The nearest table, including when a cell range rather than text is selected. */
export function activeTable(state: EditorState): TableRef | null {
  const selection = state.selection;
  const point = selection instanceof CellSelection ? selection.$anchorCell : selection.$from;
  for (let depth = point.depth; depth > 0; depth--) {
    const table = point.node(depth);
    if (table.type.spec.tableRole !== 'table') continue;
    const pos = point.before(depth), start = pos + 1, map = TableMap.get(table);
    let cell = selection instanceof CellSelection ? selection.$anchorCell.pos - start : -1;
    if (cell < 0) for (let d = point.depth; d > depth; d--) {
      if (['cell', 'header_cell'].includes(point.node(d).type.spec.tableRole)) { cell = point.before(d) - start; break; }
    }
    if (!map.map.includes(cell)) cell = map.map[0];
    const rect = map.findCell(cell);
    return { table, pos, start, map, cell, row: rect.top, column: rect.left };
  }
  return null;
}

export function rectangular(table: PMNode): boolean {
  const cached = rectangularCache.get(table);
  if (cached !== undefined) return cached;
  let result = true;
  table.forEach(row => row.forEach(cell => { if (cell.attrs.colspan !== 1 || cell.attrs.rowspan !== 1) result = false; }));
  result = result && !TableMap.get(table).problems?.length;
  rectangularCache.set(table, result);
  return result;
}

const rectangularCache = new WeakMap<PMNode, boolean>();
const widthsCache = new WeakMap<PMNode, number[]>();

function firstColumns(map: TableMap): Map<number, number> {
  const columns = new Map<number, number>();
  map.map.forEach((offset, i) => { if (!columns.has(offset)) columns.set(offset, i % map.width); });
  return columns;
}

/** One width source for editing, HTML and persistence, including cells spanning columns. */
export function columnWidths(table: PMNode): number[] {
  const cached = widthsCache.get(table);
  if (cached) return [...cached];
  const map = TableMap.get(table), result = Array<number>(map.width).fill(DefaultColumnWidth);
  const seen = new Set<number>();
  for (const [offset, column] of firstColumns(map)) {
    const cell = table.nodeAt(offset)!;
    for (let i = column; i < column + cell.attrs.colspan; i++) {
      const value = cell.attrs.colwidth?.[i - column];
      if (!seen.has(i) && Number.isFinite(value) && value > 0) { result[i] = value; seen.add(i); }
    }
  }
  widthsCache.set(table, result);
  return result;
}

/** Reject malformed stored grids before the table repair plugin can change their contents. */
export function validateTables(doc: PMNode): void {
  doc.descendants(node => {
    if (node.type.spec.tableRole !== 'table') return;
    const spacing = node.attrs.cellSpacing;
    if (!Number.isFinite(spacing) || spacing < 0 || spacing > 1000 || node.childCount > 10000) throw new Error('Invalid table spacing');
    let width = 0;
    node.firstChild!.forEach(cell => { width += cell.attrs.colspan; });
    if (width * node.childCount > 1000000) throw new Error('Invalid table dimensions');
    node.forEach(row => row.forEach(cell => {
      const { colspan, rowspan, colwidth } = cell.attrs;
      if (!Number.isSafeInteger(colspan) || colspan < 1 || colspan > 10000
        || !Number.isSafeInteger(rowspan) || rowspan < 1 || rowspan > node.childCount
        || (colwidth !== null && (!Array.isArray(colwidth) || colwidth.length !== colspan
          || colwidth.some((v: unknown) => typeof v !== 'number' || !Number.isFinite(v) || v <= 0))))
        throw new Error('Invalid table cell geometry');
      for (const name of ['padding', 'borderWidths']) {
        const value = cell.attrs[name];
        if (value !== null && (!Array.isArray(value) || value.length !== 4 || value.some((v: unknown) => typeof v !== 'number' || !Number.isFinite(v) || v < 0)))
          throw new Error('Invalid table insets');
      }
      for (const name of ['shading', 'borderColor']) if (cell.attrs[name] !== null && (typeof cell.attrs[name] !== 'string' || !CSS.supports('color', cell.attrs[name])))
        throw new Error('Invalid table colour');
    }));
    const map = TableMap.get(node);
    if (map.problems?.length) throw new Error('Invalid table grid');
    const widths = new Map<number, number>();
    for (const [offset, left] of firstColumns(map)) {
      const cell = node.nodeAt(offset)!;
      cell.attrs.colwidth?.forEach((width: number, i: number) => {
        const column = left + i;
        if (widths.has(column) && Math.abs(widths.get(column)! - width) > .01) throw new Error('Conflicting table widths');
        widths.set(column, width);
      });
    }
  });
}

export function tableState(state: EditorState) {
  const ref = activeTable(state);
  return ref ? { row: ref.row, column: ref.column, rows: ref.map.height, columns: ref.map.width,
    rectangular: rectangular(ref.table), canMerge: mergeCells(state), canSplit: splitCell(state), header: [...Array(ref.table.firstChild!.childCount)].every((_, i) => ref.table.firstChild!.child(i).type.name === 'tableHeader') } : null;
}

export function effectiveBold(state: EditorState, marks: readonly Mark[], pos = state.selection.from): boolean {
  if (marks.some(mark => mark.type.name === 'textStyle' && mark.attrs.fontWeight === 'normal')) return false;
  if (marks.some(mark => mark.type.name === 'bold')) return true;
  const point = state.doc.resolve(pos);
  for (let d = point.depth; d > 0; d--) {
    const role = point.node(d).type.spec.tableRole;
    if (role === 'cell' || role === 'header_cell') return role === 'header_cell';
  }
  return false;
}

/** A header's inherited weight is editable, including unbolding only part of a header cell. */
export function toggleTableBold(editor: Editor): boolean {
  const state = editor.state;
  // Outside a table, only intercept a normal-weight override copied from a header.
  let override = false;
  if (!activeTable(state)) {
    if (state.selection.empty) override = (state.storedMarks ?? state.selection.$from.marks()).some(m => m.type.name === 'textStyle' && m.attrs.fontWeight === 'normal');
    else state.doc.nodesBetween(state.selection.from, state.selection.to, node => { if (node.marks.some(m => m.type.name === 'textStyle' && m.attrs.fontWeight === 'normal')) override = true; });
    if (!override) return false;
  }
  const selection = state.selection;
  let bold = true;
  if (selection.empty) bold = effectiveBold(state, state.storedMarks ?? selection.$from.marks());
  else state.doc.nodesBetween(selection.from, selection.to, (node, pos) => { if (node.isText && !effectiveBold(state, node.marks, pos)) bold = false; });
  const chain = editor.chain().focus().setMark('textStyle', { fontWeight: bold ? 'normal' : null });
  if (bold) chain.unsetBold().run(); else chain.setBold().removeEmptyTextStyle().run();
  return true;
}

/** Right-click keeps a selected cell rectangle, otherwise targets the clicked cell. */
export function targetTableContext(editor: Editor, pos: number): void {
  const point = editor.state.doc.resolve(pos);
  let tablePos = -1, cellPos = -1;
  for (let d = point.depth; d > 0; d--) {
    const role = point.node(d).type.spec.tableRole;
    if (cellPos < 0 && (role === 'cell' || role === 'header_cell')) cellPos = point.before(d);
    if (role === 'table') { tablePos = point.before(d); break; }
  }
  if (tablePos < 0 || cellPos < 0) return;
  const ref = activeTable(editor.state), selection = editor.state.selection;
  if (ref?.pos === tablePos) {
    if (selection instanceof CellSelection && selectedOffsets(editor.state, ref).includes(cellPos - ref.start)) return;
    if (!(selection instanceof CellSelection) && pos >= selection.from && pos <= selection.to) return;
  }
  editor.view.dispatch(editor.state.tr.setSelection(TextSelection.near(editor.state.doc.resolve(pos))));
}

function selectedOffsets(state: EditorState, ref: TableRef): number[] {
  const selection = state.selection;
  if (selection instanceof CellSelection) return ref.map.cellsInRect(ref.map.rectBetween(
    selection.$anchorCell.pos - ref.start, selection.$headCell.pos - ref.start));
  // A text range can cover several cells without becoming a CellSelection.
  if (!selection.empty) return [...new Set(ref.map.map)].filter(offset => {
    const from = ref.start + offset, to = from + ref.table.nodeAt(offset)!.nodeSize;
    return selection.from < to && selection.to > from;
  });
  return [ref.cell];
}

function paragraph(editor: Editor, text?: string): PMNode {
  text = text?.replace(/\uFFFC/g, ' ');
  return editor.schema.nodes.paragraph.create({ lineHeight: noteOptions.lineSpacingMultiplier }, text ? editor.schema.text(text) : undefined);
}

function emptyCell(editor: Editor, width = DefaultColumnWidth, type = 'tableCell'): PMNode {
  return editor.schema.nodes[type].create({ colwidth: [width] }, paragraph(editor));
}

function focusCell(tr: Transaction, tablePos: number, row: number, column: number): void {
  const table = tr.doc.nodeAt(tablePos)!;
  const map = TableMap.get(table);
  const offset = map.map[Math.max(0, Math.min(row, map.height - 1)) * map.width + Math.max(0, Math.min(column, map.width - 1))];
  tr.setSelection(TextSelection.near(tr.doc.resolve(tablePos + 1 + offset + 1)));
}

function dispatch(editor: Editor, tr: Transaction, scroll = false): boolean {
  if (!tr.docChanged && !tr.selectionSet) return false;
  tr.setMeta(FormattingStep, true);
  editor.view.dispatch(scroll ? tr.scrollIntoView() : tr);
  return true;
}

function replaceTable(editor: Editor, ref: TableRef, table: PMNode, row = ref.row, column = ref.column): boolean {
  const tr = editor.state.tr.replaceWith(ref.pos, ref.pos + ref.table.nodeSize, table);
  focusCell(tr, ref.pos, row, column);
  return dispatch(editor, tr);
}

export function insertTable(editor: Editor, rows: number, columns: number, grid?: string[][]): boolean {
  rows = Math.max(1, Math.floor(rows)); columns = Math.max(1, Math.floor(columns));
  const content = Array.from({ length: rows }, (_, r) => editor.schema.nodes.tableRow.create(null,
    Array.from({ length: columns }, (_, c) => emptyCell(editor).copy(Fragment.from(paragraph(editor, grid?.[r]?.[c]))))));
  const table = editor.schema.nodes.table.create({ cellSpacing: TableSpacing }, content), ref = activeTable(editor.state);
  const selection = editor.state.selection;
  let at = ref ? ref.pos + ref.table.nodeSize : selection.$from.depth ? selection.$from.after(selection.$from.depth) : selection.to;
  // Insert at a valid block boundary, never split the paragraph at the caret.
  while (!editor.state.doc.resolve(at).parent.canReplaceWith(editor.state.doc.resolve(at).index(), editor.state.doc.resolve(at).index(), table.type)) {
    const point = editor.state.doc.resolve(at);
    if (!point.depth) return false;
    at = point.after(point.depth);
  }
  const tr = editor.state.tr.insert(at, [table, paragraph(editor)]);
  focusCell(tr, at, 0, 0);
  return dispatch(editor, tr, true);
}

export function deleteTable(editor: Editor): boolean {
  const ref = activeTable(editor.state);
  if (!ref) return false;
  const tr = editor.state.tr.replaceWith(ref.pos, ref.pos + ref.table.nodeSize, paragraph(editor));
  tr.setSelection(TextSelection.near(tr.doc.resolve(ref.pos + 1)));
  return dispatch(editor, tr);
}

function clearCells(editor: Editor, ref: TableRef, offsets: number[]): boolean {
  const tr = editor.state.tr;
  for (const offset of [...offsets].sort((a, b) => b - a)) {
    const cell = ref.table.nodeAt(offset)!;
    tr.replaceWith(ref.start + offset + 1, ref.start + offset + cell.nodeSize - 1, paragraph(editor));
  }
  return dispatch(editor, tr);
}

export function clearCellSelection(editor: Editor): boolean {
  const ref = activeTable(editor.state);
  return editor.state.selection instanceof CellSelection && ref ? clearCells(editor, ref, selectedOffsets(editor.state, ref)) : false;
}

function setWidths(editor: Editor, ref: TableRef, widths: number[]): boolean {
  const tr = editor.state.tr;
  for (const [offset, column] of firstColumns(ref.map)) {
    const cell = ref.table.nodeAt(offset)!;
    tr.setNodeMarkup(ref.start + offset, undefined, { ...cell.attrs, colwidth: widths.slice(column, column + cell.attrs.colspan) });
  }
  return dispatch(editor, tr);
}

/** Commands use the active row/column as the old menu did; only explicit cell actions use a range. */
export function tableCommand(editor: Editor, name: TableAction, args: Record<string, unknown> = {}): boolean {
  if (name === 'insert') {
    const rows = Number(args.rows ?? 3), columns = Number(args.columns ?? 3);
    if (!Number.isInteger(rows) || !Number.isInteger(columns) || rows < 1 || rows > 100 || columns < 1 || columns > 20) return false;
    return insertTable(editor, rows, columns);
  }
  if (name === 'pasteTable') {
    const grid = args.grid as string[][];
    return validGrid(grid) && insertTable(editor, grid.length, grid[0].length, grid);
  }
  const ref = activeTable(editor.state);
  if (!ref) return false;
  const { table, map, row, column } = ref;
  const widths = columnWidths(table);
  if (name === 'deleteTable') return deleteTable(editor);
  if (name === 'fit' || name === 'distribute') {
    const dom = editor.view.nodeDOM(ref.pos) as HTMLElement | null;
    const style = getComputedStyle(editor.view.dom);
    const viewport = (editor.view.dom.parentElement?.clientWidth ?? 0) / (noteOptions.zoom || 1) - parseFloat(style.paddingLeft || '0') - parseFloat(style.paddingRight || '0');
    const available = Math.max(1, (viewport || dom?.clientWidth || widths.reduce((a, b) => a + b, 0)) - table.attrs.cellSpacing * (widths.length + 1));
    const total = widths.reduce((a, b) => a + b, 0);
    return setWidths(editor, ref, name === 'fit' ? widths.map(w => w * available / total) : widths.map(() => total / widths.length));
  }
  if (name.startsWith('select')) {
    const from = name === 'selectColumn' ? column : row * map.width;
    const to = name === 'selectRow' ? row * map.width + map.width - 1 : (map.height - 1) * map.width + column;
    const first = name === 'selectTable' ? map.map[0] : map.map[from];
    const last = name === 'selectTable' ? map.map[map.map.length - 1] : map.map[to];
    return dispatch(editor, editor.state.tr.setSelection(CellSelection.create(editor.state.doc, ref.start + first, ref.start + last)));
  }
  if (name.startsWith('clear')) {
    const offsets = name === 'clearRow' ? map.map.slice(row * map.width, (row + 1) * map.width)
      : name === 'clearColumn' ? Array.from({ length: map.height }, (_, r) => map.map[r * map.width + column])
      : selectedOffsets(editor.state, ref);
    return clearCells(editor, ref, [...new Set(offsets)]);
  }
  if (name === 'shade' || name === 'align') {
    const tr = editor.state.tr;
    for (const offset of selectedOffsets(editor.state, ref)) {
      const cell = table.nodeAt(offset)!;
      if (name === 'shade') tr.setNodeMarkup(ref.start + offset, undefined, { ...cell.attrs, shading: args.value ?? null });
      else cell.descendants((node, pos) => {
        if (node.type.spec.tableRole === 'table') return false;
        if (node.type.name === 'paragraph' || node.type.name === 'heading')
          tr.setNodeMarkup(ref.start + offset + 1 + pos, undefined, { ...node.attrs, textAlign: args.value });
      });
    }
    return dispatch(editor, tr);
  }
  if (name === 'header') {
    const header = !tableState(editor.state)!.header, tr = editor.state.tr;
    let offset = ref.start + 1;
    table.firstChild!.forEach(cell => {
      tr.setNodeMarkup(offset, editor.schema.nodes[header ? 'tableHeader' : 'tableCell'], cell.attrs);
      offset += cell.nodeSize;
    });
    return dispatch(editor, tr);
  }
  if (name === 'mergeCells' || name === 'splitCell') {
    let tr: Transaction | undefined;
    (name === 'mergeCells' ? mergeCells : splitCell)(editor.state, change => { tr = change; });
    return !!tr && reshape(editor, ref, tr, widths);
  }
  if (!rectangular(table)) return changeJoined(editor, ref, name, widths);
  const rows: PMNode[][] = [];
  table.forEach(r => { const cells: PMNode[] = []; r.forEach(c => cells.push(c)); rows.push(cells); });
  let focusRow = row, focusColumn = column;
  switch (name) {
    case 'rowAbove': rows.splice(row, 0, widths.map(w => emptyCell(editor, w))); break;
    case 'rowBelow': rows.splice(row + 1, 0, widths.map(w => emptyCell(editor, w))); focusRow++; break;
    case 'columnLeft': rows.forEach(r => r.splice(column, 0, emptyCell(editor, DefaultColumnWidth, r.every(c => c.type.name === 'tableHeader') ? 'tableHeader' : 'tableCell'))); break;
    case 'columnRight': rows.forEach(r => r.splice(column + 1, 0, emptyCell(editor, DefaultColumnWidth, r.every(c => c.type.name === 'tableHeader') ? 'tableHeader' : 'tableCell'))); focusColumn++; break;
    case 'duplicateRow': {
      const cloned = withFreshListIds(new Slice(Fragment.from(table.child(row)), 0, 0)).content.firstChild!;
      const cells: PMNode[] = []; cloned.forEach(c => cells.push(c));
      rows.splice(row + 1, 0, cells); focusRow++; break;
    }
    case 'duplicateColumn': rows.forEach(r => r.splice(column + 1, 0, withFreshListIds(new Slice(Fragment.from(r[column]), 0, 0)).content.firstChild!)); focusColumn++; break;
    case 'moveRowUp': case 'moveRowDown': {
      const target = row + (name === 'moveRowUp' ? -1 : 1);
      if (target < 0 || target >= rows.length) return false;
      [rows[row], rows[target]] = [rows[target], rows[row]]; focusRow = target; break;
    }
    case 'moveColumnLeft': case 'moveColumnRight': {
      const target = column + (name === 'moveColumnLeft' ? -1 : 1);
      if (target < 0 || target >= map.width) return false;
      rows.forEach(r => { [r[column], r[target]] = [r[target], r[column]]; }); focusColumn = target; break;
    }
    case 'deleteRow': if (rows.length === 1) return deleteTable(editor); rows.splice(row, 1); break;
    case 'deleteColumn': if (map.width === 1) return deleteTable(editor); rows.forEach(r => r.splice(column, 1)); break;
    default: return false;
  }
  const replacement = table.type.create(table.attrs, rows.map(r => editor.schema.nodes.tableRow.create(null, r)));
  return replaceTable(editor, ref, replacement, focusRow, focusColumn);
}

/** A changed grid with its columns' widths written back (the library leaves zeros) and new cells in the note's line spacing. */
function reshape(editor: Editor, ref: TableRef, tr: Transaction, widths: number[], row = ref.row, column = ref.column): boolean {
  const known = new Set<PMNode>();
  ref.table.descendants(node => { known.add(node); });
  const table = tr.doc.nodeAt(ref.pos)!, fresh: number[] = [];
  table.descendants((node, pos) => { if (node.type.name === 'paragraph' && !node.content.size && !known.has(node)) fresh.push(ref.start + pos); });
  for (const [offset, left] of firstColumns(TableMap.get(table))) {
    const cell = table.nodeAt(offset)!;
    tr.setNodeMarkup(ref.start + offset, undefined, { ...cell.attrs, colwidth: widths.slice(left, left + cell.attrs.colspan) });
  }
  for (const pos of fresh) tr.setNodeAttribute(pos, 'lineHeight', noteOptions.lineSpacingMultiplier);
  focusCell(tr, ref.pos, row, column);
  return dispatch(editor, tr);
}

/** Adding and deleting rows and columns where cells are joined: a joined cell grows or shrinks with them. */
function changeJoined(editor: Editor, ref: TableRef, name: TableAction, widths: number[]): boolean {
  const { map, table, start: tableStart } = ref, rect = map.findCell(ref.cell), tr = editor.state.tr, grid = { map, table, tableStart, ...rect };
  const now = () => { const changed = tr.doc.nodeAt(ref.pos)!; return { ...grid, table: changed, map: TableMap.get(changed) }; };
  switch (name) {
    case 'rowAbove': case 'rowBelow': {
      const at = name === 'rowAbove' ? rect.top : rect.bottom;
      addRow(tr, grid, at);
      return reshape(editor, ref, tr, widths, at);
    }
    case 'columnLeft': case 'columnRight': {
      const at = name === 'columnLeft' ? rect.left : rect.right;
      addColumn(tr, grid, at);
      return reshape(editor, ref, tr, [...widths.slice(0, at), DefaultColumnWidth, ...widths.slice(at)], ref.row, at);
    }
    case 'deleteRow':
      if (rect.bottom - rect.top === map.height) return deleteTable(editor);
      for (let row = rect.bottom - 1; row >= rect.top; row--) removeRow(tr, now(), row);
      return reshape(editor, ref, tr, widths);
    case 'deleteColumn':
      if (rect.right - rect.left === map.width) return deleteTable(editor);
      for (let column = rect.right - 1; column >= rect.left; column--) removeColumn(tr, now(), column);
      return reshape(editor, ref, tr, [...widths.slice(0, rect.left), ...widths.slice(rect.right)]);
    default: return false;
  }
}

export function validGrid(grid: unknown): grid is string[][] {
  return Array.isArray(grid) && grid.length > 0 && Array.isArray(grid[0]) && grid[0].length > 0
    && grid.every(row => Array.isArray(row) && row.length === grid[0].length && row.every(cell => typeof cell === 'string'));
}

export function pasteGrid(editor: Editor, grid: string[][]): boolean {
  if (!validGrid(grid)) return false;
  const ref = activeTable(editor.state);
  if (!ref || !rectangular(ref.table)) return false;
  const widths = columnWidths(ref.table), columns = Math.max(ref.map.width, ref.column + grid[0].length);
  const rows = Math.max(ref.map.height, ref.row + grid.length), content: PMNode[] = [];
  for (let r = 0; r < rows; r++) {
    const cells: PMNode[] = [];
    for (let c = 0; c < columns; c++) {
      const header = r < ref.map.height && [...Array(ref.table.child(r).childCount)].every((_, i) => ref.table.child(r).child(i).type.name === 'tableHeader');
      let cell = r < ref.map.height && c < ref.map.width ? ref.table.child(r).child(c) : emptyCell(editor, widths[c] ?? DefaultColumnWidth, header ? 'tableHeader' : 'tableCell');
      if (r >= ref.row && r < ref.row + grid.length && c >= ref.column && c < ref.column + grid[0].length)
        cell = cell.copy(Fragment.fromArray(grid[r - ref.row][c - ref.column].replace(/\r\n?/g, '\n').split('\n').map(line => paragraph(editor, line))));
      cells.push(cell);
    }
    content.push(editor.schema.nodes.tableRow.create(null, cells));
  }
  return replaceTable(editor, ref, ref.table.copy(Fragment.fromArray(content)));
}

/** Existing Scriblucent.TableGrid is quoted TSV, not a second rich-document format. */
export function tableClipboard(state: EditorState): string | null {
  if (!(state.selection instanceof CellSelection)) return null;
  const ref = activeTable(state);
  if (!ref) return null;
  const rect = ref.map.rectBetween(state.selection.$anchorCell.pos - ref.start, state.selection.$headCell.pos - ref.start);
  const quote = (text: string) => /[\t\r\n"]/.test(text) ? `"${text.replace(/"/g, '""')}"` : text;
  const lines: string[] = [];
  const origins = new Map<number, number>();
  ref.map.map.forEach((offset, i) => { if (!origins.has(offset)) origins.set(offset, i); });
  for (let r = rect.top; r < rect.bottom; r++) {
    const cells: string[] = [];
    for (let c = rect.left; c < rect.right; c++) {
      const index = r * ref.map.width + c, offset = ref.map.map[index], cell = ref.table.nodeAt(offset)!;
      cells.push(quote(origins.get(offset) === index ? cell.textBetween(0, cell.content.size, '\r\n') : ''));
    }
    lines.push(cells.join('\t'));
  }
  return lines.join('\r\n');
}

/** Match the native adjacent-divider and proportional outer-edge resize rules. */
export function resizedWidths(original: number[], divider: number, delta: number, maximum: number, minimumWidth = MinimumColumnWidth): number[] {
  const widths = [...original], total = widths.reduce((a, b) => a + b, 0);
  if (divider === widths.length) {
    const minimum = Math.min(minimumWidth, ...widths), lower = minimum / Math.min(...widths) * total;
    const desired = Math.max(lower, Math.min(maximum, total + delta));
    return widths.map(w => w * desired / total);
  }
  const left = divider - 1, right = divider;
  const minimum = Math.min(minimumWidth, widths[left], widths[right]);
  const change = Math.max(minimum - widths[left], Math.min(widths[right] - minimum, delta));
  widths[left] += change; widths[right] -= change;
  return widths;
}

const views = new WeakMap<Element, ResponsiveTableView>();

/** Temporary DOM widths never enter the document, dirty state or history. */
class ResponsiveTableView implements NodeView {
  dom = document.createElement('div');
  table = document.createElement('table');
  colgroup = document.createElement('colgroup');
  contentDOM = document.createElement('tbody');
  guide = document.createElement('div');
  private observer?: ResizeObserver;
  private frame = 0;
  preview: number[] | null = null;
  divider = 0;
  constructor(public node: PMNode, public view: EditorView, public getPos: () => number | undefined) {
    this.dom.className = 'tableWrapper';
    this.dom.append(this.table, this.guide); this.table.append(this.colgroup, this.contentDOM);
    this.guide.className = 'table-resize-guide'; this.guide.hidden = true;
    views.set(this.dom, this);
    if (typeof ResizeObserver !== 'undefined') {
      let last = -1;
      this.observer = new ResizeObserver(() => {
        if (last === this.dom.clientWidth) return;
        last = this.dom.clientWidth; this.schedule();
      });
      this.observer.observe(this.dom);
    }
    this.schedule();
  }
  /** How wide the table may get: its container, or for a table of the note itself up to the page's right edge. */
  room() {
    const parent = this.dom.parentElement;
    if (parent !== this.view.dom) return this.dom.clientWidth;
    const style = getComputedStyle(parent), edge = parseFloat(getComputedStyle(document.documentElement).getPropertyValue('--padding-x')) || 0;
    return Math.max(this.dom.clientWidth, parent.clientWidth - parseFloat(style.paddingLeft || '0') - edge - 8 / (noteOptions.zoom || 1));
  }
  /** What a table takes beside its columns: the space between cells, or its outer border, which joined borders leave out of its width. */
  private beside(columns: number) { return this.node.attrs.cellSpacing * (columns + 1) || 1; }
  schedule() {
    const widths = this.preview ?? columnWidths(this.node);
    this.dom.style.setProperty('--table-width', `${widths.reduce((a, b) => a + b, 0) + this.beside(widths.length)}px`);
    cancelAnimationFrame(this.frame); this.frame = requestAnimationFrame(() => this.layout());
  }
  layout() {
    const widths = this.preview ?? columnWidths(this.node), total = widths.reduce((a, b) => a + b, 0);
    const spacing = this.node.attrs.cellSpacing, gaps = spacing * (widths.length + 1);
    const factor = this.dom.clientWidth > 0 ? Math.min(1, Math.max(1, this.dom.clientWidth - this.beside(widths.length)) / total) : 1;
    while (this.colgroup.children.length > widths.length) this.colgroup.lastChild!.remove();
    widths.forEach((width, i) => {
      const col = this.colgroup.children[i] as HTMLTableColElement | undefined ?? this.colgroup.appendChild(document.createElement('col'));
      col.style.width = `${width * factor}px`;
    });
    this.table.style.width = `${total * factor + gaps}px`;
    this.table.style.borderCollapse = spacing > 0 ? 'separate' : 'collapse';
    this.table.style.borderSpacing = `${spacing}px`;
    if (this.divider) this.guide.style.left = `${widths.slice(0, this.divider).reduce((a, b) => a + b, 0) * factor + spacing * (this.divider + .5)}px`;
  }
  update(node: PMNode) { if (node.type !== this.node.type) return false; this.node = node; this.schedule(); return true; }
  ignoreMutation(record: ViewMutationRecord) { return record.type !== 'selection' && !this.contentDOM.contains(record.target); }
  destroy() { cancelAnimationFrame(this.frame); this.observer?.disconnect(); }
}

function resizing(editor: Editor): Plugin {
  let drag: { table: ResponsiveTableView; divider: number; start: number; original: number[]; preview: number[]; ratio: number; pointer: number } | null = null;
  let view: EditorView;
  let hovered: ResponsiveTableView | null = null;
  const hideGuide = () => { if (hovered) { hovered.guide.hidden = true; hovered.divider = 0; } hovered = null; };
  const finish = (commit: boolean) => {
    if (!drag) return;
    const current = drag; drag = null;
    window.removeEventListener('pointermove', move); window.removeEventListener('pointerup', up); window.removeEventListener('pointercancel', cancel); window.removeEventListener('keydown', key, true); window.removeEventListener('blur', cancel);
    view.dom.removeEventListener('lostpointercapture', cancel);
    if (view.dom.hasPointerCapture?.(current.pointer)) view.dom.releasePointerCapture(current.pointer);
    current.table.preview = null; current.table.schedule(); current.table.layout();
    const pos = current.table.getPos();
    if (commit && pos !== undefined && current.preview.some((w, i) => Math.abs(w - current.original[i]) > .01)) {
      const table = view.state.doc.nodeAt(pos);
      if (table?.type.name === 'table') {
        const ref: TableRef = { table, pos, start: pos + 1, map: TableMap.get(table), row: 0, column: 0, cell: 1 };
        setWidths(editor, ref, current.preview);
        relayoutSpelling(editor);
      }
    }
    document.body.classList.remove('table-resizing');
    hideGuide();
    view.dom.classList.remove('resize-cursor');
  };
  const move = (event: MouseEvent) => {
    if (!drag) return;
    const maximum = Math.max(1, drag.table.room() - drag.table.node.attrs.cellSpacing * (drag.original.length + 1));
    drag.preview = resizedWidths(drag.original, drag.divider, (event.clientX - drag.start) / drag.ratio, maximum);
    drag.table.preview = drag.preview; drag.table.schedule(); event.preventDefault();
  };
  const up = () => finish(true), cancel = () => finish(false);
  const key = (event: KeyboardEvent) => { if (event.key === 'Escape') { event.preventDefault(); event.stopImmediatePropagation(); finish(false); } };
  const hit = (event: MouseEvent) => {
    const element = (event.target as Element | null)?.closest?.('.tableWrapper');
    const table = element ? views.get(element) : null;
    if (!table || !view.editable) return null;
    const rect = table.table.getBoundingClientRect(), widths = columnWidths(table.node), total = widths.reduce((a, b) => a + b, 0);
    if (!rect.width || event.clientY < rect.top || event.clientY > rect.bottom) return null;
    const spacing = table.node.attrs.cellSpacing, zoom = table.table.offsetWidth ? rect.width / table.table.offsetWidth : 1;
    const ratio = (rect.width - spacing * (widths.length + 1) * zoom) / total;
    let x = rect.left + spacing * zoom;
    for (let i = 0; i < widths.length; i++) {
      x += widths[i] * ratio;
      const edge = x + (i === widths.length - 1 ? spacing * zoom : spacing * zoom / 2);
      if (Math.abs(event.clientX - edge) <= 5) return { table, divider: i + 1, widths, ratio, edge: (edge - table.dom.getBoundingClientRect().left) / zoom };
      x += spacing * zoom;
    }
    return null;
  };
  return new Plugin({
    view: v => { view = v; return {
      update: (_next, previous) => { if (drag && previous.doc !== view.state.doc) cancel(); },
      destroy: () => { cancel(); hideGuide(); },
    }; },
    props: { handleDOMEvents: {
      mousemove: (_view, event) => {
        if (!drag) {
          const at = hit(event); view.dom.classList.toggle('resize-cursor', !!at);
          if (!at) hideGuide();
          else {
            if (hovered && hovered !== at.table) hideGuide();
            hovered = at.table; hovered.divider = at.divider;
            hovered.guide.hidden = false; hovered.guide.style.left = `${at.edge}px`;
          }
        }
        return !!drag;
      },
      mouseleave: () => { if (!drag) { view.dom.classList.remove('resize-cursor'); hideGuide(); } return false; },
      pointerdown: (_view, event) => {
        const at = event.button === 0 ? hit(event) : null;
        if (!at) return false;
        const zoom = at.table.table.offsetWidth ? at.table.table.getBoundingClientRect().width / at.table.table.offsetWidth : 1;
        const visible = at.widths.map(w => w * at.ratio / zoom);
        drag = { table: at.table, divider: at.divider, start: event.clientX, original: visible, preview: visible, ratio: zoom, pointer: event.pointerId };
        document.body.classList.add('table-resizing');
        view.dom.setPointerCapture?.(event.pointerId);
        view.dom.addEventListener('lostpointercapture', cancel);
        window.addEventListener('pointermove', move); window.addEventListener('pointerup', up); window.addEventListener('pointercancel', cancel); window.addEventListener('keydown', key, true); window.addEventListener('blur', cancel);
        event.preventDefault(); return true;
      },
    } },
  });
}

export const NoteTableCells = Extension.create({
  name: 'noteTableCells',
  addGlobalAttributes: () => [{ types: ['table'], attributes: {
    cellSpacing: { default: 0, parseHTML: element => Math.max(0, parseFloat(element.style.borderSpacing || element.getAttribute('cellspacing') || '0') || 0),
      renderHTML: attrs => ({ style: `border-collapse: ${attrs.cellSpacing ? 'separate' : 'collapse'}; border-spacing: ${attrs.cellSpacing}px` }) },
  } }, { types: ['tableCell', 'tableHeader'], attributes: {
    shading: { default: null, parseHTML: element => element.style.backgroundColor || null,
      renderHTML: attrs => { const text = attrs.shading && textOn(attrs.shading); return attrs.shading ? { style: `background-color: ${attrs.shading}${text ? `; color: ${text}` : ''}` } : {}; } },
    padding: { default: null, parseHTML: element => element.style.padding ? [element.style.paddingLeft, element.style.paddingTop, element.style.paddingRight, element.style.paddingBottom].map(v => parseFloat(v) || 0) : null,
      renderHTML: attrs => attrs.padding ? { style: `padding: ${[attrs.padding[1], attrs.padding[2], attrs.padding[3], attrs.padding[0]].map(v => `${v}px`).join(' ')}` } : {} },
    borderWidths: { default: null, parseHTML: element => element.style.borderWidth ? [element.style.borderLeftWidth, element.style.borderTopWidth, element.style.borderRightWidth, element.style.borderBottomWidth].map(v => parseFloat(v) || 0) : null,
      renderHTML: attrs => attrs.borderWidths ? { style: `border-width: ${[attrs.borderWidths[1], attrs.borderWidths[2], attrs.borderWidths[3], attrs.borderWidths[0]].map(v => `${v}px`).join(' ')}` } : {} },
    borderColor: { default: null, parseHTML: element => element.style.borderColor || null,
      renderHTML: attrs => attrs.borderColor ? { style: `border-color: ${attrs.borderColor}` } : {} },
  } }, { types: ['textStyle'], attributes: {
    fontWeight: { default: null, parseHTML: element => element.style.fontWeight === 'normal' || element.style.fontWeight === '400' ? 'normal' : null,
      renderHTML: attrs => attrs.fontWeight === 'normal' ? { style: 'font-weight: normal' } : {} },
  } }],
});

export const NoteTable = Table.extend({
  priority: 220,
  addNodeView() { return ({ node, view, getPos }) => new ResponsiveTableView(node, view, getPos); },
  addProseMirrorPlugins() {
    return [resizing(this.editor), ...(this.parent?.() ?? []).map(plugin => {
      const append = plugin.spec.appendTransaction;
      return !append ? plugin : new Plugin({ ...plugin.spec, appendTransaction: (transactions, oldState, newState) =>
        sameStructure(oldState.doc, newState.doc) ? null : append.call(plugin, transactions, oldState, newState) });
    })];
  },
  addKeyboardShortcuts() {
    const editor = this.editor;
    const tab = (direction: 1 | -1) => {
      const ref = activeTable(editor.state);
      if (!ref) return false;
      if (goToNextCell(direction)(editor.state, editor.view.dispatch)) return true;
      if (direction > 0) {
        // Add after the final row, then focus its first cell, independent of the last column.
        tableCommand(editor, 'rowBelow');
        const next = activeTable(editor.state)!;
        const tr = editor.state.tr; focusCell(tr, next.pos, next.row, 0); dispatch(editor, tr, true);
      }
      return true;
    };
    return {
      'Mod-b': () => toggleTableBold(editor), 'Mod-B': () => toggleTableBold(editor),
      Tab: () => tab(1), 'Shift-Tab': () => tab(-1),
      Backspace: () => clearCellSelection(editor), Delete: () => clearCellSelection(editor),
      'Mod-Enter': () => {
        const ref = activeTable(editor.state);
        if (!ref) return false;
        const at = ref.pos + ref.table.nodeSize, tr = editor.state.tr;
        if (tr.doc.nodeAt(at)?.type.name !== 'paragraph') tr.insert(at, paragraph(editor));
        tr.setSelection(TextSelection.near(tr.doc.resolve(at + 1)));
        return dispatch(editor, tr, true);
      },
    };
  },
}).configure({ resizable: false, cellMinWidth: MinimumColumnWidth });
