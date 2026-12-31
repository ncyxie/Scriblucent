import type { JSONContent } from '@tiptap/core';
import type { Node as PMNode } from '@tiptap/pm/model';

type Attrs = Record<string, unknown>;

/** What was made of a node: nodes never change, so an edit makes new ones only for the blocks it
 * touched, and the rest of a long note is not gone through again at every pause in typing. */
const made = new WeakMap<PMNode, JSONContent>();

/** A node as it is stored. Attributes that equal their schema default are left out, so stored
 * notes stay small and stable. */
export function compact(node: PMNode): JSONContent {
  const known = made.get(node);
  if (known) return known;
  const out: JSONContent = { type: node.type.name };
  // The letters of an empty line mean nothing once there are words on it.
  const attrs = withoutDefaults(node.attrs.emptyMarks && node.content.size ? { ...node.attrs, emptyMarks: null } : node.attrs, node.type.spec.attrs);
  if (attrs) out.attrs = attrs;
  if (node.isText) out.text = node.text;
  if (node.marks.length)
    out.marks = node.marks.map(mark => {
      const markAttrs = withoutDefaults(mark.attrs, mark.type.spec.attrs);
      return markAttrs ? { type: mark.type.name, attrs: markAttrs } : { type: mark.type.name };
    });
  if (node.childCount) out.content = node.children.map(compact);
  // A text's own cost is too small to keep it apart from its paragraph.
  if (!node.isText) made.set(node, out);
  return out;
}

function withoutDefaults(attrs: Attrs | undefined, spec: Record<string, { default?: unknown }> | undefined): Attrs | undefined {
  if (!attrs) return undefined;
  const kept: Attrs = {};
  for (const [name, value] of Object.entries(attrs)) {
    const fallback = spec?.[name]?.default ?? null;
    if ((value ?? null) !== fallback) kept[name] = value;
  }
  return Object.keys(kept).length ? kept : undefined;
}
