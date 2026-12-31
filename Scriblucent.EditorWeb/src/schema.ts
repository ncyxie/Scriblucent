import { Extension } from '@tiptap/core';
import { FontFamily } from '@tiptap/extension-text-style';
import { fontLineVariable } from './options';
import { Plugin } from '@tiptap/pm/state';

const px = (value: unknown) => (typeof value === 'number' && value !== 0 ? `${value}px` : null);
const readPx = (value: string) => {
  const number = parseFloat(value);
  return Number.isFinite(number) && number !== 0 ? number : null;
};

/**
 * Attributes the note format adds to paragraphs and lists. Paragraph spacing is stored in DIPs
 * (CSS px), and line height as a multiple of the font's line, as the WPF editor stored them.
 */
export const NoteFormat = Extension.create({
  name: 'noteFormat',
  addProseMirrorPlugins() {
    return [new Plugin({ appendTransaction(transactions, _old, state) {
      const block = state.selection.$from.parent;
      if (!state.selection.empty || block.content.size || !block.attrs.emptyMarks || state.storedMarks !== null
        || !transactions.some(tr => tr.selectionSet) || transactions.some(tr => tr.storedMarksSet)) return null;
      return state.tr.setStoredMarks(block.attrs.emptyMarks.map((mark: unknown) => state.schema.markFromJSON(mark)));
    } })];
  },
  addGlobalAttributes() {
    return [
      {
        types: ['listItem', 'taskItem'],
        attributes: {
          // WPF's RTF reader can put authored list offsets on the item instead of its list.
          margin: { default: null,
            parseHTML: element => element.style.margin ? [element.style.marginLeft, element.style.marginTop, element.style.marginRight, element.style.marginBottom].map(v => Math.max(0, parseFloat(v) || 0)) : null,
            renderHTML: attrs => attrs.margin ? { style: `margin: ${[attrs.margin[1], attrs.margin[2], attrs.margin[3], attrs.margin[0]].map(v => `${v}px`).join(' ')}` } : {},
          },
        },
      },
      {
        types: ['paragraph', 'heading', 'toggleTitle'],
        attributes: {
          emptyMarks: { default: null, keepOnSplit: false, parseHTML: () => null, renderHTML: () => ({}) },
          // A multiple of the font's own line (1, 1.15, 1.5, 2), as the WPF editor's spacing.
          // CSS scales it per run, so the largest text sets the line, as MaxHeight did.
          lineHeight: {
            default: null,
            parseHTML: element => {
              const value = parseFloat(element.style.getPropertyValue('--lh'));
              return Number.isFinite(value) && value > 0 ? value : null;
            },
            renderHTML: attributes => (attributes.lineHeight ? { style: `--lh: ${attributes.lineHeight}` } : {}),
          },
          indent: {
            default: null,
            parseHTML: element => readPx(element.style.marginLeft),
            renderHTML: attributes => (px(attributes.indent) ? { style: `margin-left: ${px(attributes.indent)}` } : {}),
          },
          firstLineIndent: {
            default: null,
            parseHTML: element => readPx(element.style.textIndent),
            renderHTML: attributes => (px(attributes.firstLineIndent) ? { style: `text-indent: ${px(attributes.firstLineIndent)}` } : {}),
          },
          spaceBefore: {
            default: null,
            parseHTML: element => readPx(element.style.marginTop),
            renderHTML: attributes => (px(attributes.spaceBefore) ? { style: `margin-top: ${px(attributes.spaceBefore)}` } : {}),
          },
          spaceAfter: {
            default: null,
            parseHTML: element => readPx(element.style.marginBottom),
            renderHTML: attributes => (px(attributes.spaceAfter) ? { style: `margin-bottom: ${px(attributes.spaceAfter)}` } : {}),
          },
        },
      },
      {
        types: ['bulletList', 'orderedList', 'taskList'],
        attributes: {
          // disc/circle/square or decimal/lowerAlpha/upperAlpha/lowerRoman/upperRoman.
          listStyle: {
            default: null,
            parseHTML: element => element.getAttribute('data-list-style'),
            renderHTML: attributes => (attributes.listStyle ? { 'data-list-style': attributes.listStyle } : {}),
          },
          // Chosen from a style menu: kept at every level instead of cycling by level.
          explicitStyle: {
            default: false,
            parseHTML: element => element.hasAttribute('data-explicit'),
            renderHTML: attributes => (attributes.explicitStyle ? { 'data-explicit': '' } : {}),
          },
          // Margin levels, for a first item indented with no item to nest under.
          indent: {
            default: null,
            parseHTML: element => Number(element.getAttribute('data-levels')) || null,
            renderHTML: attributes => (attributes.indent ? { 'data-levels': String(attributes.indent) } : {}),
          },
        },
      },
      {
        // Numbering that continues an earlier list (restart/continue numbering).
        types: ['orderedList'],
        attributes: {
          listId: {
            default: null,
            parseHTML: element => element.getAttribute('data-list-id'),
            renderHTML: attributes => (attributes.listId ? { 'data-list-id': attributes.listId } : {}),
          },
          continuesFrom: {
            default: null,
            parseHTML: element => element.getAttribute('data-continues-from'),
            renderHTML: attributes => (attributes.continuesFrom ? { 'data-continues-from': attributes.continuesFrom } : {}),
          },
        },
      },
    ];
  },
});

export { NoteImage } from './images';
export type { ImageWrap } from './pictures';

/** The family name alone is stored; rendering adds the symbol fallback every editor font had,
 * so symbols missing from the chosen font still show (as CreateEditorFontFamily did). */
export const NoteFontFamily = FontFamily.extend({
  addGlobalAttributes() {
    return [{
      types: this.options.types,
      attributes: {
        fontFamily: {
          default: null,
          parseHTML: element => element.style.fontFamily.split(',')[0]?.trim().replace(/^["']|["']$/g, '') || null,
          renderHTML: attributes => {
            const name = String(attributes.fontFamily ?? '').replace(/["';{}]/g, '').trim();
            // The run's lines use its own font's line height (unknown fonts fall back to the note's).
            return name
              ? { style: `font-family: "${name}", "Note emoji", "Segoe UI Symbol"; line-height: calc(var(--lh) * var(${fontLineVariable(name)}, var(--note-line)))` }
              : {};
          },
        },
      },
    }];
  },
});
