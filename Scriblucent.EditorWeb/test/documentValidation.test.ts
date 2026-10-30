import { describe, expect, it } from 'vitest';
import { validatedDocument } from '../src/documentValidation';
import { doc, makeEditor, p, t } from './helpers';

describe('stored document safety', () => {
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
