import type { JSONContent } from '@tiptap/core';
import type { Schema, Node } from '@tiptap/pm/model';
import { validateImage } from './pictures';
import { validateTables } from './tables';

/** ProseMirror ignores unknown attributes by design. Stored notes must never lose them silently. */
export function validatedDocument(schema: Schema, doc: JSONContent): Node {
  const images=new Set<string>();
  const blocks = new Set<string>();
  const files = new Map<string, string>();
  const footnotes = new Set<string>();
  const visit = (node: JSONContent) => {
    if (Object.keys(node).some(key => !['type', 'attrs', 'content', 'marks', 'text'].includes(key)))
      throw new Error('Unsupported node data');
    const type = schema.nodes[node.type ?? ''];
    if (node.type === 'attachment') {
      const a = node.attrs ?? {};
      if (!/^(?:[0-9a-f]{32}|[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})$/i.test(a.mediaId ?? '') || !/^[\w.-]+$/.test(a.src ?? '') || ['.', '..'].includes(a.src) || typeof a.name !== 'string' || !a.name || a.name.length > 512 || typeof a.mime !== 'string' || !/^[a-z0-9.+-]+\/[a-z0-9.+-]+$/i.test(a.mime) || a.mime.length > 128 || !Number.isSafeInteger(a.size ?? 0) || (a.size ?? 0) < 0) throw new Error('Invalid attachment');
      const key = a.mediaId.replaceAll('-', '').toLowerCase(); if (files.has(key) && files.get(key) !== a.src) throw new Error('Conflicting attachment identity'); files.set(key, a.src);
    }
    if (node.type === 'noteEmbed') {
      const { note, title, block, heading, nth, of } = node.attrs ?? {}, id = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
      const count = (value: unknown) => value == null || Number.isInteger(value) && (value as number) >= 0;
      if (typeof note !== 'string' || !id.test(note) || title != null && typeof title !== 'string' || block != null && !(typeof block === 'string' && id.test(block)) || heading != null && typeof heading !== 'string' || !count(nth) || !count(of)) throw new Error('Invalid shown note');
    }
    if (node.type === 'footnoteRef' || node.type === 'footnote') {
      const id = node.attrs?.id;
      if (typeof id !== 'string' || !/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(id) || node.type === 'footnote' && footnotes.has(id)) throw new Error('Invalid footnote identity');
      if (node.type === 'footnote') footnotes.add(id);
    }
    if (node.type === 'callout') {
      for (const key of ['tint', 'titleColor']) if (node.attrs?.[key] != null && !/^#[0-9a-f]{6}$/i.test(node.attrs[key])) throw new Error('Invalid callout color');
      if (node.attrs?.icon != null && (typeof node.attrs.icon !== 'string' || node.attrs.icon.length > 32)) throw new Error('Invalid callout icon');
      if (node.attrs?.iconSrc != null && (!/^[\w.-]+$/.test(node.attrs.iconSrc) || ['.', '..'].includes(node.attrs.iconSrc))) throw new Error('Invalid callout picture');
    }
    if (node.attrs?.blockId != null) {
      const id = node.attrs.blockId;
      if (typeof id !== 'string' || !/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(id) || blocks.has(id.toLowerCase())) throw new Error('Invalid block identity');
      blocks.add(id.toLowerCase());
    }
    if (node.type === 'toggle' && (!Number.isInteger(node.attrs?.level ?? 0) || (node.attrs?.level ?? 0) < 0 || (node.attrs?.level ?? 0) > 6)) throw new Error('Invalid section heading');
    if (node.type === 'columns') {
      const count = node.content?.length ?? 0, weights = node.attrs?.weights;
      if (count < 2 || count > 6 || weights != null && (!Array.isArray(weights) || weights.length !== count || weights.some(w => typeof w !== 'number' || !Number.isFinite(w) || w <= 0))) throw new Error('Invalid columns');
      const width = node.attrs?.width;
      if (width != null && (typeof width !== 'number' || !Number.isFinite(width) || width <= 0 || width > 100000)) throw new Error('Invalid column layout width');
    }
    if (node.type === 'mathBlock' && node.attrs?.fontSize != null) {
      const fs = node.attrs.fontSize;
      const parsed = typeof fs === 'string' ? parseFloat(fs) : NaN;
      if (typeof fs !== 'string' || !fs || fs.length > 32 || !Number.isFinite(parsed) || parsed <= 0 || parsed > 300) throw new Error('Invalid formula size');
    }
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
