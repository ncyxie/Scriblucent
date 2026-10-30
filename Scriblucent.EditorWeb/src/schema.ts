import { Extension, Node, mergeAttributes } from '@tiptap/core';
import { FontFamily } from '@tiptap/extension-text-style';
import { fontLineVariable } from './options';

export const MediaOrigin = 'https://media.scriblucent/';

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
        types: ['paragraph', 'heading'],
        attributes: {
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

export type ImageWrap = 'inline' | 'square' | 'tight' | 'topBottom' | 'behind' | 'inFront';

/**
 * A picture anchored at a position in the text, like a Word picture anchored to its paragraph.
 * The wrap mode is presentation: CSS floats it (square, tight), gives it its own line
 * (top and bottom), positions it over or under the text, or keeps it in the line.
 */
export const NoteImage = Node.create({
  name: 'image',
  group: 'inline',
  inline: true,
  atom: true,
  selectable: true,
  draggable: false,

  addAttributes() {
    return {
      mediaId: { default: null },
      src: { default: null },
      width: { default: null },
      height: { default: null },
      lockAspect: { default: true },
      wrap: { default: 'inline' },
      side: { default: null },
      offsetX: { default: null },
      offsetY: { default: null },
      zIndex: { default: null },
      caption: { default: null },
    };
  },

  parseHTML() {
    return [{ tag: 'img[data-media-id]' }];
  },

  renderHTML({ node, HTMLAttributes }) {
    const { src, width, height, wrap, side, mediaId } = node.attrs;
    return [
      'img',
      mergeAttributes(
        {
          src: src ? MediaOrigin + encodeURIComponent(src) : '',
          'data-media-id': mediaId ?? '',
          'data-wrap': wrap ?? 'inline',
          'data-side': side ?? '',
          class: 'note-image',
          draggable: 'false',
          style: [width ? `width: ${width}px` : '', height ? `height: ${height}px` : ''].filter(Boolean).join('; '),
        },
        { alt: '' },
        Object.fromEntries(Object.entries(HTMLAttributes).filter(([key]) => key.startsWith('aria-'))),
      ),
    ];
  },
});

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
              ? { style: `font-family: "${name}", "Segoe UI Symbol"; line-height: calc(var(--lh) * var(${fontLineVariable(name)}, var(--note-line)))` }
              : {};
          },
        },
      },
    }];
  },
});
