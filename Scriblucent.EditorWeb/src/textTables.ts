import type { Editor } from '@tiptap/core';
import { Fragment, type Node as PMNode } from '@tiptap/pm/model';
import { parseClipboardHtml } from './clipboard';
import { InlineFormula, mathTextSlice } from './mathPaste';
import { noteOptions } from './options';

/**
 * Tables written as text, as AI chats and Markdown files give them:
 *   | Name | Price |
 *   |------|------:|
 *   | Tea  |  3.50 |
 * The line of dashes makes it a table; other text with | in it stays text.
 */
interface TextTable { from: number; to: number; aligns: (string | null)[]; rows: string[][] }

const Token = new RegExp(`\\\\\\||(\`+)[^\`]+\\1|${InlineFormula.source}|[^]`, 'gu');

/** A line's cells. A | inside code, inside a formula or after a backslash belongs to the cell. */
function cellsOf(line: string): string[] {
  const text = line.trim(), cells = [''];
  for (const [token] of text.matchAll(Token)) {
    if (token === '|') cells.push(''); else cells[cells.length - 1] += token.replaceAll('\\|', '|');
  }
  if (text.startsWith('|')) cells.shift();
  if (cells.length > 1 && !cells.at(-1)!.trim() && text.endsWith('|')) cells.pop();
  return cells.map(cell => cell.trim());
}

function findTables(lines: string[]): TextTable[] {
  const tables: TextTable[] = [];
  let code = false;
  for (let i = 0; i < lines.length; i++) {
    if (/^\s*(?:```|~~~)/.test(lines[i])) { code = !code; continue; }
    if (code || !lines[i].includes('|') || !/^[\s|:-]*-[\s|:-]*$/.test(lines[i + 1] ?? '') || !lines[i + 1].includes('|')) continue;
    const head = cellsOf(lines[i]), dashes = cellsOf(lines[i + 1]);
    if (head.length !== dashes.length || !dashes.every(cell => /^:?-+:?$/.test(cell))) continue;
    let to = i + 2;
    while (to < lines.length && lines[to].includes('|')) to++;
    // As Markdown reads it: a short line gets empty cells, what a line has too much is left out.
    const rows = lines.slice(i + 2, to).map(cellsOf).map(cells => head.map((_, c) => cells[c] ?? ''));
    tables.push({ from: i, to, aligns: dashes.map(cell => cell.endsWith(':') ? cell.startsWith(':') ? 'center' : 'right' : cell.startsWith(':') ? 'left' : null), rows: [head, ...rows] });
    i = to - 1;
  }
  return tables;
}

const escaped = (text: string) => text.replace(/[&<>"]/g, c => `&#${c.charCodeAt(0)};`);

/** A cell's own marks (bold, italic, struck out, code, links, line breaks) as HTML; its formulas stay between their $ signs. */
function cellHtml(text: string): string {
  const kept: string[] = [];
  const keep = (html: string) => `\uE000${kept.push(html) - 1}\uE001`;
  return escaped(text.replace(/[\uE000\uE001]/g, '')
    .replace(/(`+)(.+?)\1/g, (_, _ticks, code) => keep(`<code>${escaped(code.trim())}</code>`))
    .replace(/\$\$([^$]+)\$\$/g, (_, latex) => keep(escaped(`$${latex.trim()}$`)))
    .replace(InlineFormula, formula => keep(escaped(formula)))
    .replace(/<br\s*\/?>/gi, () => keep('<br>'))
    .replace(/\\([\\`*_~[\]()#+.!$-])/g, (_, sign) => keep(escaped(sign)))
    .replace(/(?<!!)\[([^\]]+)\]\(([^\s)]+)\)/g, (_, label, href) => `${keep(`<a href="${escaped(href)}">`)}${label}${keep('</a>')}`))
    .replace(/\*\*(?=\S)(.+?)(?<=\S)\*\*/g, '<strong>$1</strong>').replace(/(?<![\p{L}\p{N}_])__(?=\S)(.+?)(?<=\S)__(?![\p{L}\p{N}_])/gu, '<strong>$1</strong>')
    .replace(/~~(?=\S)(.+?)(?<=\S)~~/g, '<s>$1</s>')
    .replace(/\*(?=[^\s*])(.+?)(?<=[^\s*])\*/g, '<em>$1</em>').replace(/(?<![\p{L}\p{N}_])_(?=\S)(.+?)(?<=\S)_(?![\p{L}\p{N}_])/gu, '<em>$1</em>')
    .replace(/\uE000(\d+)\uE001/g, (_, i) => kept[Number(i)]);
}

const tableHtml = ({ rows, aligns }: TextTable) => `<table>${rows.map((row, r) => `<tr>${row.map((cell, c) => {
  const tag = r ? 'td' : 'th';
  return `<${tag}><p${aligns[c] ? ` style="text-align: ${aligns[c]}"` : ''}>${cellHtml(cell)}</p></${tag}>`;
}).join('')}</tr>`).join('')}</table>`;

/** Text with a table written in it, as a note's blocks; null without one. The words around it paste as they always did. */
export function textTableBlocks(editor: Editor, text: string): Fragment | null {
  if (!noteOptions.markdownShortcuts || !/\|[^\n]*\r?\n[\s|:]*-/.test(text)) return null;
  const { schema } = editor, lines = text.replace(/\uFFFC/g, ' ').split(/\r\n?|\n/), tables = findTables(lines);
  if (!tables.length) return null;
  const blocks: PMNode[] = [], { paragraph } = schema.nodes;
  const words = (part: string[]) => {
    const formulas = mathTextSlice(schema, part.join('\n'))?.content;
    if (formulas?.firstChild?.isInline) blocks.push(paragraph.create(null, formulas));
    else if (formulas) blocks.push(...formulas.content);
    else for (const line of part) if (line.trim()) blocks.push(paragraph.create(null, schema.text(line)));
  };
  let last = 0;
  for (const table of tables) {
    words(lines.slice(last, table.from));
    blocks.push(...schema.nodeFromJSON(parseClipboardHtml(editor, tableHtml(table)).doc).children);
    last = table.to;
  }
  words(lines.slice(last));
  return Fragment.fromArray(blocks);
}

/** What was copied with formatting. A table written as text is one here too, when it is all that was copied (from a code editor, a chat's code box). */
export function readClipboard(editor: Editor, html: string, text?: string): ReturnType<typeof parseClipboardHtml> {
  const blocks = text && !/<table[\s>]/i.test(html) ? textTableBlocks(editor, text) : null;
  return blocks?.childCount === 1 ? { doc: editor.schema.topNodeType.create(null, blocks).toJSON(), sources: [] } : parseClipboardHtml(editor, html);
}
