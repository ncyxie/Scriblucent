import type { Node as PMNode, Fragment } from '@tiptap/pm/model';
import { noteOptions } from './options';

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

/** The marker the old editor wrote for a list item (EditorLists.Marker). */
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

/** Plain text placed on the clipboard: one line per paragraph, list items with their marker
 * and one tab per nesting level, table rows with tab-separated cells, joined by CRLF. */
export function clipboardText(content: Fragment): string {
  const lines: string[] = [];
  const visit = (fragment: Fragment, depth: number) => {
    fragment.forEach(node => {
      if (node.isTextblock) {
        lines.push('\t'.repeat(depth) + blockText(node).split(ImageSlot).join(' ').replace(/\n/g, '\r\n'));
      } else if (['bulletList', 'orderedList', 'taskList'].includes(node.type.name)) {
        node.forEach((item, _offset, index) => {
          const start = lines.length;
          visit(item.content, depth + 1);
          if (lines.length > start) lines[start] = '\t'.repeat(depth) + listMarker(node, index, item) + lines[start].replace(/^\t+/, '');
        });
      } else if (node.type.name === 'tableRow') {
        const cells: string[] = [];
        node.forEach(cell => {
          const before = lines.length;
          visit(cell.content, 0);
          cells.push(lines.splice(before).join(' '));
        });
        lines.push(cells.join('\t'));
      } else {
        visit(node.content, depth);
      }
    });
  };
  visit(content, 0);
  return lines.join('\r\n');
}
