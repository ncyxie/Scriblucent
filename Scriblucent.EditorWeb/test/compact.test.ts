import { describe, expect, it } from 'vitest';
import { compact } from '../src/compact';
import { doc, makeEditor, p, t } from './helpers';

describe('the stored form of a note', () => {
  it('keeps what it made of unchanged blocks, and is right after every edit and undo', () => {
    const editor = makeEditor(doc(p(t('first')), p(t('second')), p(t('third'))));
    const anew = () => compact(editor.schema.nodeFromJSON(editor.getJSON()));
    const before = compact(editor.state.doc);
    expect(before).toEqual(anew());

    editor.chain().setTextSelection(10).insertContent('x').run();
    const typed = compact(editor.state.doc);
    expect(typed).toEqual(anew());
    expect(typed).not.toEqual(before);
    expect(typed.content![0]).toBe(before.content![0]);
    expect(typed.content![2]).toBe(before.content![2]);

    editor.chain().selectAll().toggleBold().run();
    expect(compact(editor.state.doc)).toEqual(anew());
    editor.chain().setTextSelection(3).setNode('heading', { level: 2 }).run();
    expect(compact(editor.state.doc)).toEqual(anew());
    while (editor.can().undo()) editor.commands.undo();
    expect(compact(editor.state.doc)).toEqual(before);
  });
});
