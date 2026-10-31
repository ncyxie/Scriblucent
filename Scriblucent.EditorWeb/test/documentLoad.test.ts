import { afterEach, describe, expect, it } from 'vitest';
import type { Editor } from '@tiptap/core';
import { loadDocument } from '../src/documentLoad';
import { doc, makeEditor, p, t } from './helpers';
import { toolbarState } from '../src/state';
import { clearFormatting } from '../src/keymap';

let editor: Editor;
afterEach(() => { editor?.destroy(); document.body.replaceChildren(); });

describe('prepared document loading', () => {
  it('preserves empty legacy paragraph formatting without inserting a hidden character', () => {
    editor = makeEditor(doc(p(t('old'))));
    const emptyMarks = [{type:'textStyle',attrs:{fontFamily:'Arial',fontSize:'32px'}},{type:'bold'},{type:'italic'}];
    loadDocument(editor, doc({type:'paragraph',attrs:{emptyMarks}}, p(t('normal'))));
    expect(editor.state.selection.$from.parent.textContent).toBe('');
    expect(toolbarState(editor)).toMatchObject({fontFamily:'Arial',fontSize:'32px',bold:true,italic:true});
    expect(editor.view.dom.querySelector('p')?.style.fontSize).toBe('32px');
    editor.commands.insertContent('typed');
    expect(editor.state.doc.firstChild?.firstChild?.marks.map(mark=>mark.type.name)).toEqual(expect.arrayContaining(['textStyle','bold','italic']));
    editor.commands.undo();
    expect(editor.state.doc.firstChild?.textContent).toBe('');
    editor.commands.setTextSelection(editor.state.doc.content.size-1);
    editor.commands.setTextSelection(1);
    expect(toolbarState(editor).fontSize).toBe('32px');
    clearFormatting(editor);
    expect(editor.state.doc.firstChild?.attrs.emptyMarks).toBeNull();
    expect(toolbarState(editor).fontSize).toBeNull();
  });
  it('keeps the prepared view and schema while resetting history, selection and stored marks', () => {
    editor = makeEditor(doc(p(t('previous'))));
    const view = editor.view, schema = editor.schema;
    editor.chain().setTextSelection(2).setBold().insertContent('edited').run();
    editor.storage.formattingUndoSteps.closeNext = true;
    loadDocument(editor, doc(p(t('next note'))));
    expect(editor.view).toBe(view);
    expect(editor.schema).toBe(schema);
    expect(editor.getText()).toBe('next note');
    expect(editor.state.selection.from).toBe(1);
    expect(editor.state.selection.empty).toBe(true);
    expect(editor.state.storedMarks).toBeNull();
    expect(editor.storage.formattingUndoSteps.closeNext).toBe(false);
    expect(editor.commands.undo()).toBe(false);
    editor.commands.insertContent('hello ');
    expect(editor.commands.undo()).toBe(true);
    expect(editor.getText()).toBe('next note');
    expect(editor.commands.undo()).toBe(false);
  });

  it('rejects unsupported content without replacing the previous document or history', () => {
    editor = makeEditor(doc(p(t('safe content'))));
    editor.commands.insertContent('edit ');
    const before = editor.getJSON();
    expect(() => loadDocument(editor, { type:'doc', content:[{ type:'unsupported' }] })).toThrow();
    expect(editor.getJSON()).toEqual(before);
    expect(editor.commands.undo()).toBe(true);
  });

  it('reinitializes plugin states without losing loaded tables, lists or picture attributes', () => {
    editor = makeEditor(doc(p(t('old'))));
    const content = doc({ type:'taskList', content:[{ type:'taskItem', attrs:{checked:true}, content:[p(t('task'))] }] },
      { type:'table', content:[{ type:'tableRow', content:[{ type:'tableCell', content:[p(t('cell'))] }] }] },
      p({ type:'image', attrs:{ mediaId:'12345678-1234-1234-1234-123456789abc', src:'photo.png', wrap:'square', width:180, height:120 } }));
    loadDocument(editor, content);
    const loaded = editor.getJSON();
    loadDocument(editor, loaded);
    expect(editor.getJSON()).toEqual(loaded);
    expect(editor.commands.undo()).toBe(false);
    expect(editor.view.dom.querySelectorAll('table')).toHaveLength(1);
    expect(editor.view.dom.querySelectorAll('.note-picture')).toHaveLength(1);
  });
});
