import type { JSONContent } from '@tiptap/core';
import type { Schema, Node } from '@tiptap/pm/model';

/** ProseMirror ignores unknown attributes by design. Stored notes must never lose them silently. */
export function validatedDocument(schema: Schema, doc: JSONContent): Node {
  const visit = (node: JSONContent) => {
    if (Object.keys(node).some(key => !['type', 'attrs', 'content', 'marks', 'text'].includes(key)))
      throw new Error('Unsupported node data');
    const type = schema.nodes[node.type ?? ''];
    if (!type) throw new Error(`Unsupported node: ${node.type}`);
    for (const name of Object.keys(node.attrs ?? {}))
      if (!(name in (type.spec.attrs ?? {}))) throw new Error(`Unsupported node attribute: ${name}`);
    for (const mark of node.marks ?? []) {
      if (Object.keys(mark).some(key => !['type', 'attrs'].includes(key))) throw new Error('Unsupported mark data');
      const spec = schema.marks[mark.type];
      if (!spec) throw new Error(`Unsupported mark: ${mark.type}`);
      for (const name of Object.keys(mark.attrs ?? {}))
        if (!(name in (spec.spec.attrs ?? {}))) throw new Error(`Unsupported mark attribute: ${name}`);
    }
    node.content?.forEach(visit);
  };
  visit(doc);
  const parsed = schema.nodeFromJSON(doc);
  if (parsed.type !== schema.topNodeType) throw new Error('Expected a note document');
  parsed.check();
  return parsed;
}
