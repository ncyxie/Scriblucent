import type { NodeViewRenderer } from '@tiptap/core';
import { DOMSerializer, type DOMOutputSpec, type Node as PMNode } from '@tiptap/pm/model';

type Attributes = Record<string, string>;

function renderedAttributes(node: PMNode): Attributes | null {
  const spec = node.type.spec.toDOM?.(node) as DOMOutputSpec | undefined;
  if (!Array.isArray(spec)) return null;
  const second = spec[1];
  if (second === 0 || second === undefined) return {};
  if (typeof second !== 'object' || second === null || Array.isArray(second) || (second as { nodeType?: number }).nodeType !== undefined) return null;
  const attributes: Attributes = {};
  for (const [name, value] of Object.entries(second as Record<string, unknown>)) {
    if (value !== null && value !== undefined) attributes[name] = String(value);
  }
  return attributes;
}

/**
 * A text block whose element is kept when only its attributes change (line spacing, indent,
 * alignment): the attributes are patched in place. Without it ProseMirror replaces every
 * paragraph element of a whole-note change, which takes about a second on a 1M-character note;
 * patched, the change costs a style write per paragraph and the relayout.
 */
export const patchingBlockView: NodeViewRenderer = ({ node: initial }) => {
  let node = initial;
  const { dom, contentDOM } = DOMSerializer.renderSpec(document, node.type.spec.toDOM!(node));
  let applied = renderedAttributes(node) ?? {};
  return {
    dom,
    contentDOM,
    update(next: PMNode) {
      if (next.type !== node.type) return false;
      if (next.attrs !== node.attrs) {
        const attributes = renderedAttributes(next);
        if (!attributes) return false;
        const element = dom as HTMLElement;
        // Only the attributes this view set: decorations may have added others.
        for (const name of Object.keys(applied)) if (!(name in attributes)) element.removeAttribute(name);
        for (const [name, value] of Object.entries(attributes)) if (applied[name] !== value) element.setAttribute(name, value);
        applied = attributes;
      }
      node = next;
      return true;
    },
  };
};
