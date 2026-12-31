import type { Node as PMNode } from '@tiptap/pm/model';
import { indentTabCount, noteOptions } from './options';
import { shownNote, shownTitle } from './embeds';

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

export interface Counts { words: number; characters: number }

/** The old editor's counter: words split on spaces, tabs and line breaks; characters without
 * leading indentation (line breaks included). List markers are not counted. */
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
  return { words, characters };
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
  // A footnote's number stands in brackets, as on Wikipedia; its words follow only when they are chosen too.
  const footnotes = new Map(doc.lastChild?.type.name === 'footnotes' ? doc.lastChild.children.map((note, index) => [note.attrs.id, `[${index + 1}]`]) : []);
  const leaf = (node: PMNode) => (node.type.name === 'hardBreak' ? '\n'
    : node.type.name === 'footnoteRef' ? footnotes.get(node.attrs.id) ?? ''
    : node.type.name === 'mathInline' ? `$${node.attrs.latex}$` : ' ');
  const textOf = (node: PMNode, pos: number) => {
    const start = Math.min(node.content.size, Math.max(0, from - pos - 1));
    const end = Math.min(node.content.size, to - pos - 1);
    return node.textBetween(start, Math.max(start, end), undefined, leaf).split(ImageSlot).join(' ');
  };
  // Walks down with the list levels in hand: asking the note where each line lies searches it from
  // its start again, which for a very long note took longer than everything else of a copy.
  const visit = (parent: PMNode, start: number, lists: number, marker: string) => {
    const inList = ListNames.includes(parent.type.name);
    for (let i = 0, pos = start; i < parent.childCount && pos < to; pos += parent.child(i++).nodeSize) {
      const node = parent.child(i);
      if (pos + node.nodeSize <= from) continue;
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
      } else if (node.type.name === 'horizontalRule') lines.push('---');
      else if (node.type.name === 'mathBlock') lines.push(`$$${node.attrs.latex}$$`);
      else if (node.type.name === 'attachment') lines.push(`[${node.attrs.name}]`);
      else if (node.type.name === 'noteEmbed') { const shown = shownNote(node); lines.push(shownTitle(node), ...shown ? clipboardText(shown, 0, shown.content.size).split('\r\n') : []); }
      else if (node.isTextblock) {
        const indent = Math.round(((node.attrs.indent as number | null) ?? 0) / Math.max(24, noteOptions.indentSize)) * indentTabCount();
        // The marker belongs to the item's first paragraph only.
        const tabs = '\t'.repeat(lists ? lists - 1 : indent), first = tabs + (i === 0 ? marker : '');
        textOf(node, pos).split('\n').forEach((part, line) => lines.push((line === 0 ? first : tabs) + part));
      } else visit(node, pos + 1, lists + (ListNames.includes(node.type.name) ? 1 : 0), inList ? listMarker(parent, i, node) : node.type.name === 'footnote' ? `${footnotes.get(node.attrs.id)} ` : '');
    }
  };
  visit(doc, 0, 0, '');
  return lines.join('\r\n');
}
