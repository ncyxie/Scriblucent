import type { JSONContent } from '@tiptap/core';
import type { Schema, Node } from '@tiptap/pm/model';
import { validateImage } from './pictures';
import { validateTables } from './tables';

/** ProseMirror ignores unknown attributes by design. Stored notes must never lose them silently. */
export function validatedDocument(schema: Schema, doc: JSONContent): Node {
  const images=new Set<string>();
  const visit = (node: JSONContent) => {
    if (Object.keys(node).some(key => !['type', 'attrs', 'content', 'marks', 'text'].includes(key)))
      throw new Error('Unsupported node data');
    const type = schema.nodes[node.type ?? ''];
    if (node.type === 'image') {
      validateImage(node.attrs ?? {});
      const id=String(node.attrs!.mediaId).replaceAll('-','').toLowerCase();
      if (images.has(id)) throw new Error('Duplicate picture identity'); images.add(id);
    }
    if (!type) throw new Error(`Unsupported node: ${node.type}`);
    for (const name of Object.keys(node.attrs ?? {}))
      if (!(name in (type.spec.attrs ?? {}))) throw new Error(`Unsupported node attribute: ${name}`);
    if (node.attrs?.margin !== undefined && node.attrs.margin !== null) {
      const value = node.attrs.margin;
      if (!Array.isArray(value) || value.length !== 4 || value.some(v => typeof v !== 'number' || !Number.isFinite(v) || v < 0))
        throw new Error('Invalid list item margin');
    }
    for (const mark of node.marks ?? []) {
      if (Object.keys(mark).some(key => !['type', 'attrs'].includes(key))) throw new Error('Unsupported mark data');
      const spec = schema.marks[mark.type];
      if (!spec) throw new Error(`Unsupported mark: ${mark.type}`);
      for (const name of Object.keys(mark.attrs ?? {}))
        if (!(name in (spec.spec.attrs ?? {}))) throw new Error(`Unsupported mark attribute: ${name}`);
      if (mark.type === 'textStyle' && mark.attrs?.fontWeight != null && mark.attrs.fontWeight !== 'normal') throw new Error('Unsupported weight override');
    }
    node.content?.forEach(visit);
  };
  visit(doc);
  const parsed = schema.nodeFromJSON(doc);
  if (parsed.type !== schema.topNodeType) throw new Error('Expected a note document');
  parsed.check();
  validateTables(parsed);
  return parsed;
}
