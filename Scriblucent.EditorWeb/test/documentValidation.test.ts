// @ts-expect-error The page itself never runs in Node, so its types are not here.
import { readFileSync } from 'node:fs';
import { describe, expect, it } from 'vitest';
import { parseClipboardHtml, selectionFragment } from '../src/clipboard';
import { validatedDocument } from '../src/documentValidation';
import { doc, makeEditor, p, t } from './helpers';

describe('stored document safety', () => {
  it('writes no field the app does not know, which would refuse the whole text', () => {
    const app: string = readFileSync('../Scriblucent/Services/WebEditor/ScribDoc.cs', 'utf8'), known = new Map<string, string[]>();
    for (const [, types, names] of app.matchAll(/\("([a-zA-Z ]+)", "([a-zA-Z ]+)"\)/g))
      for (const type of types.split(' ')) known.set(type, names.split(' '));
    expect(known.get('link')).toContain('href');
    const editor = makeEditor(doc(p()));
    for (const type of [...Object.values(editor.schema.nodes), ...Object.values(editor.schema.marks)])
      expect(Object.keys(type.spec.attrs ?? {}).filter(name => name !== 'blockId' && !known.get(type.name)?.includes(name)), type.name).toEqual([]);
    const html = '<p><a href="https://example.org/" title="A tooltip">A link</a></p>';
    expect(JSON.stringify(parseClipboardHtml(editor, html).doc)).not.toContain('tooltip');
    editor.commands.setContent(html); editor.commands.selectAll();
    expect(JSON.stringify(selectionFragment(editor).slice)).not.toContain('title');
    editor.destroy();
  });

  it('accepts rich documents without changing content or attributes', () => {
    const editor = makeEditor(doc(p()));
    const rich = doc({ type: 'orderedList', attrs: { start: 4, listStyle: 'upperRoman', listId: 'a' }, content: [
      { type: 'listItem', content: [p(t('Ąžuolas', 'bold', { type: 'textStyle', attrs: { fontSize: '22px', color: '#E04040' } }))] },
    ] }, { type: 'taskList', content: [{ type: 'taskItem', attrs: { checked: true }, content: [p(t('Done'))] }] });
    const node = validatedDocument(editor.schema, rich);
    expect(node.firstChild?.attrs.start).toBe(4);
    expect(node.textContent).toBe('ĄžuolasDone');
    editor.destroy();
  });

  it('rejects unknown nodes, marks, attributes and broken structure instead of silently dropping them', () => {
    const editor = makeEditor(doc(p(t('Keep me'))));
    for (const bad of [doc({ type: 'futureWidget' }), doc(p(t('x', 'futureMark'))),
      doc({ type: 'paragraph', attrs: { futureStyle: true } }),
      doc(p(t('x', { type: 'textStyle', attrs: { futureEffect: 'keep' } }))),
      doc({ type: 'bulletList', content: [p(t('not an item'))] }), doc()]) {
      expect(() => validatedDocument(editor.schema, bad)).toThrow();
      expect(editor.state.doc.textContent).toBe('Keep me');
    }
    editor.destroy();
  });
});
