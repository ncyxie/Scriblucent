import type { Node as PMNode } from '@tiptap/pm/model';
import { indentTabCount, noteOptions } from './options';

export const ImageSlot = '￼';

/**
 * One text view of the document shared by the counter, find and spell-check: blocks are
 * separated by one '\n', a hard break is '\n' and a picture is U+FFFC, so every inline leaf is
 * exactly one character and offsets map straight back to positions.
 */
export function blockText(block: PMNode): string {
  let text = '';
  block.forEach(child => {
    if (child.isText) text += child.text;
    else if (child.type.name === 'hardBreak') text += '\n';
    else if (child.isInline) text += ImageSlot;
  });
  return text;
}

export function documentLines(doc: PMNode): string[] {
  const lines: string[] = [];
  doc.descendants(node => {
    if (!node.isTextblock) return true;
    lines.push(...blockText(node).split('\n'));
    return false;
  });
  return lines;
}

export interface Counts { words: number; characters: number; lines: number }

/** The old editor's counter: words split on spaces, tabs and line breaks; characters without
 * leading indentation (line breaks included); lines. List markers are not counted. */
export function countDocument(doc: PMNode): Counts {
  const lines = documentLines(doc).map(line => line.split(ImageSlot).join(''));
  if (lines.length > 1 && lines[lines.length - 1] === '') lines.pop();
  const spaces = ' '.repeat(Math.max(1, noteOptions.indentSpaceCount));
  let characters = 0;
  let words = 0;
  for (const line of lines) {
    let start = 0;
    while (line[start] === '\t') start++;
    while (line.startsWith(spaces, start)) start += spaces.length;
    characters += line.length - start;
    for (const word of line.split(/[ \t]+/)) if (word) words++;
  }
  characters += Math.max(0, lines.length - 1);
  return { words, characters, lines: Math.max(1, lines.length) };
}

const letters = (n: number) => {
  let result = '';
  for (let value = n; value > 0; value = Math.floor((value - 1) / 26)) result = String.fromCharCode(65 + ((value - 1) % 26)) + result;
  return result;
};

const roman = (n: number) => {
  if (n < 1 || n > 3999) return String(n);
  const table: [number, string][] = [[1000, 'M'], [900, 'CM'], [500, 'D'], [400, 'CD'], [100, 'C'], [90, 'XC'], [50, 'L'], [40, 'XL'], [10, 'X'], [9, 'IX'], [5, 'V'], [4, 'IV'], [1, 'I']];
  let result = '';
  let rest = n;
  for (const [value, symbol] of table) while (rest >= value) { result += symbol; rest -= value; }
  return result;
};

/** The marker stored with legacy list items. */
export function listMarker(list: PMNode, index: number, item: PMNode): string {
  const style = list.attrs.listStyle as string | null;
  switch (list.type.name) {
    case 'taskList':
      return item.attrs.checked ? '☑ ' : '☐ ';
    case 'orderedList': {
      const number = ((list.attrs.start as number) ?? 1) + index;
      switch (style) {
        case 'lowerAlpha': return `${letters(number).toLowerCase()}. `;
        case 'upperAlpha': return `${letters(number)}. `;
        case 'lowerRoman': return `${roman(number).toLowerCase()}. `;
        case 'upperRoman': return `${roman(number)}. `;
        default: return `${number}. `;
      }
    }
    default:
      return style === 'circle' ? '○ ' : style === 'square' ? '■ ' : '• ';
  }
}

const ListNames = ['bulletList', 'orderedList', 'taskList'];

/**
 * Plain text placed on the clipboard for a selection (GetClipboardPlainText): one line per
 * paragraph, list items with their real marker (numbers as shown, also from mid-list) and one
 * tab per level, further paragraphs and lines of an item at its marker's level, indented
 * paragraphs as the note's indent tabs, table rows as tab-separated cells, joined by CRLF.
 */
export function clipboardText(doc: PMNode, from: number, to: number): string {
  const lines: string[] = [];
  const leaf = (node: PMNode) => (node.type.name === 'hardBreak' ? '\n' : ' ');
  const textOf = (node: PMNode, pos: number) => {
    const start = Math.max(0, from - pos - 1);
    const end = Math.min(node.content.size, to - pos - 1);
    return node.textBetween(start, Math.max(start, end), undefined, leaf).split(ImageSlot).join(' ');
  };
  const prefixOf = (node: PMNode, pos: number): string => {
    const $pos = doc.resolve(pos + 1);
    let lists = 0;
    let marker = '';
    for (let depth = $pos.depth - 1; depth > 0; depth--) {
      const ancestor = $pos.node(depth);
      if (ancestor.type.spec.tableRole) break;
      if (ListNames.includes(ancestor.type.name)) {
        lists++;
        // The marker belongs to the item's first paragraph only.
        if (lists === 1 && $pos.index(depth + 1) === 0 && $pos.node(depth + 1).firstChild === node) {
          marker = listMarker(ancestor, $pos.index(depth), $pos.node(depth + 1));
        }
      }
    }
    if (lists) return '\t'.repeat(lists - 1) + marker;
    const indent = (node.attrs.indent as number | null) ?? 0;
    return '\t'.repeat(Math.round(indent / Math.max(24, noteOptions.indentSize)) * indentTabCount());
  };
  doc.nodesBetween(from, to, (node, pos) => {
    if (node.type.name === 'tableRow') {
      const cells: string[] = [];
      node.forEach((cell, offset) => {
        const parts: string[] = [];
        cell.descendants((child, childPos) => {
          if (!child.isTextblock) return true;
          parts.push(textOf(child, pos + 1 + offset + 1 + childPos).replace(/\n/g, ' '));
          return false;
        });
        cells.push(parts.join(' '));
      });
      lines.push(cells.join('\t'));
      return false;
    }
    if (node.type.name === 'horizontalRule') { lines.push('---'); return false; }
    if (node.type.name === 'attachment') { lines.push(`[${node.attrs.name}]`); return false; }
    if (!node.isTextblock) return true;
    const prefix = prefixOf(node, pos);
    const continuation = prefix.replace(/[^\t].*$/, '');
    textOf(node, pos).split('\n').forEach((part, i) => lines.push((i === 0 ? prefix : continuation) + part));
    return false;
  });
  return lines.join('\r\n');
}
