import type { NodeViewRenderer } from '@tiptap/core';
import { DOMSerializer, type DOMOutputSpec, type Node as PMNode } from '@tiptap/pm/model';
import type { ViewMutationRecord } from '@tiptap/pm/view';
import { lineFont } from './lineFont';
import { fontLineVariable } from './options';

type Attributes = Record<string, string>;
type RenderedSpec = { tag: string; attributes: Attributes };

function renderedSpec(node: PMNode): RenderedSpec | null {
  const spec = node.type.spec.toDOM?.(node) as DOMOutputSpec | undefined;
  if (!Array.isArray(spec) || typeof spec[0] !== 'string') return null;
  const second = spec[1];
  if (second === 0 || second === undefined) return { tag: spec[0], attributes: {} };
  if (typeof second !== 'object' || second === null || Array.isArray(second) || (second as { nodeType?: number }).nodeType !== undefined) return null;
  const attributes: Attributes = {};
  for (const [name, value] of Object.entries(second as Record<string, unknown>)) {
    if (value !== null && value !== undefined) attributes[name] = String(value);
  }
  return { tag: spec[0], attributes };
}

/** Extra presentation a view adds to its element (CSS variables the schema cannot express). */
export type Decorate = (node: PMNode, element: HTMLElement) => void;

/**
 * A block whose element is kept when only its attributes change (line spacing, indent,
 * alignment, list style): the attributes are patched in place. Without it ProseMirror replaces
 * every paragraph element of a whole-note change, which takes about a second on a 1M-character
 * note; patched, the change costs a style write per paragraph and the relayout.
 */
export function patchingView(decorate?: Decorate): NodeViewRenderer {
  return ({ node: initial }) => {
    let node = initial;
    const { dom, contentDOM } = DOMSerializer.renderSpec(document, node.type.spec.toDOM!(node));
    const element = dom as HTMLElement;
    // Read on the first change: most blocks of a note never have one while it is open.
    let applied: Attributes | null = null;
    decorate?.(node, element);
    return {
      dom,
      contentDOM,
      // The smooth caret hides the browser's caret on the paragraph with this attribute.
      ignoreMutation: (mutation: ViewMutationRecord) => mutation.type === 'attributes' && mutation.attributeName === 'data-caret-hidden',
      update(next: PMNode) {
        if (next.type !== node.type) return false;
        if (next.attrs !== node.attrs) {
          const rendered = renderedSpec(next);
          if (!rendered || rendered.tag.toLowerCase() !== element.tagName.toLowerCase()) return false;
          applied ??= renderedSpec(node)?.attributes ?? {};
          // Only the attributes this view set: decorations may have added others.
          for (const name of Object.keys(applied)) if (!(name in rendered.attributes)) element.removeAttribute(name);
          for (const [name, value] of Object.entries(rendered.attributes)) if (applied[name] !== value) element.setAttribute(name, value);
          applied = rendered.attributes;
        }
        node = next;
        decorate?.(node, element);
        return true;
      },
    };
  };
}

const shownFonts = new WeakMap<HTMLElement, string>();
export const patchingBlockView = patchingView((node, element) => {
  // Empty legacy paragraphs have typing formatting even though they contain no text run.
  const empty = node.content.size === 0 ? node.attrs.emptyMarks as { type: string; attrs?: Record<string, string> }[] | null : null;
  const style = empty ? empty.find(mark => mark.type === 'textStyle')?.attrs : lineFont(node);
  const shown = empty || style ? JSON.stringify([empty, style?.fontSize, style?.fontFamily]) : undefined;
  if (shownFonts.get(element) === shown) return;
  if (shown) shownFonts.set(element, shown); else shownFonts.delete(element);
  element.style.fontFamily = style?.fontFamily ?? '';
  element.style.fontSize = style?.fontSize ?? '';
  element.style.fontWeight = empty?.some(mark => mark.type === 'bold') ? 'bold' : '';
  element.style.fontStyle = empty?.some(mark => mark.type === 'italic') ? 'italic' : '';
  element.style.lineHeight = style?.fontFamily ? `calc(var(--lh) * var(${fontLineVariable(style.fontFamily)}, var(--note-line)))` : '';
});
