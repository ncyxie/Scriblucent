import type { JSONContent } from '@tiptap/core';
import type { Schema } from '@tiptap/pm/model';

type Attrs = Record<string, unknown>;

/** Drops attributes that equal their schema default, so stored notes stay small and stable. */
export function compact(node: JSONContent, schema: Schema): JSONContent {
  const out: JSONContent = { type: node.type };
  const type = node.type ? schema.nodes[node.type] : undefined;
  const attrs = withoutDefaults(node.attrs, type?.spec.attrs);
  if (attrs) out.attrs = attrs;
  if (node.text !== undefined) out.text = node.text;
  if (node.marks?.length)
    out.marks = node.marks.map(mark => {
      const markAttrs = withoutDefaults(mark.attrs, schema.marks[mark.type]?.spec.attrs);
      return markAttrs ? { type: mark.type, attrs: markAttrs } : { type: mark.type };
    });
  if (node.content?.length) out.content = node.content.map(child => compact(child, schema));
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
