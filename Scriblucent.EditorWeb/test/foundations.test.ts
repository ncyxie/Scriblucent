import { describe, expect, it } from 'vitest';
import { steppedFontSize } from '../src/keymap';
import { noteOptions } from '../src/options';
import { toolbarState } from '../src/state';
import { clipboardText, countDocument } from '../src/text';
import { doc, makeEditor, p, press, t } from './helpers';

describe('font size steps', () => {
  it('walks Word sizes and clamps at the ends', () => {
    expect(steppedFontSize(14, 1)).toBe(16);
    expect(steppedFontSize(13, 1)).toBe(14);
    expect(steppedFontSize(14, -1)).toBe(12);
    expect(steppedFontSize(72, 1)).toBe(72);
    expect(steppedFontSize(8, -1)).toBe(8);
  });
});

describe('counter', () => {
  it('counts like the old editor, without list markers', () => {
    noteOptions.indentSpaceCount = 4;
    const editor = makeEditor(doc(
      p(t('Hello  world')),
      p(t('\t\tindented words')),
      { type: 'bulletList', content: [{ type: 'listItem', content: [p(t('item one'))] }] },
      p(),
    ));
    // Lines: 4 (the empty last paragraph is a trailing break); characters include line breaks.
    expect(countDocument(editor.state.doc)).toEqual({ words: 6, characters: 12 + 14 + 8 + 2, lines: 3 });
  });

  it('treats an empty note as one line and no words', () => {
    expect(countDocument(makeEditor(doc(p())).state.doc)).toEqual({ words: 0, characters: 0, lines: 1 });
  });
});

describe('clipboard text', () => {
  it('writes list markers with tab depth and CRLF lines', () => {
    const editor = makeEditor(doc(
      p(t('Title')),
      { type: 'orderedList', attrs: { start: 3 }, content: [
        { type: 'listItem', content: [p(t('three')), { type: 'bulletList', attrs: { listStyle: 'square' }, content: [{ type: 'listItem', content: [p(t('nested'))] }] }] },
        { type: 'listItem', content: [p(t('four'))] },
      ] },
      { type: 'taskList', content: [{ type: 'taskItem', attrs: { checked: true }, content: [p(t('done'))] }] },
    ));
    expect(clipboardText(editor.state.doc, 0, editor.state.doc.content.size)).toBe('Title\r\n3. three\r\n\t■ nested\r\n4. four\r\n☑ done');
  });
});

describe('toolbar state', () => {
  it('reports marks, mixed fonts and formatting in one pass', () => {
    const editor = makeEditor(doc(p(
      t('bold ', 'bold', { type: 'textStyle', attrs: { fontFamily: 'Georgia' } }),
      t('both', 'bold', 'italic', { type: 'textStyle', attrs: { fontFamily: 'Calibri' } }),
    )));
    editor.commands.selectAll();
    const state = toolbarState(editor);
    expect(state.bold).toBe(true);
    expect(state.italic).toBe(false);
    expect(state.mixedFontFamily).toBe(true);
    expect(state.fontFamily).toBeNull();
    expect(state.hasFormatting).toBe(true);
    expect(state.selectionText).toBe('bold both');
  });

  it('reads the caret marks when nothing is selected', () => {
    const editor = makeEditor(doc(p(t('plain'))));
    editor.commands.setTextSelection(3);
    const state = toolbarState(editor);
    expect(state.bold).toBe(false);
    expect(state.hasFormatting).toBe(false);
    expect(state.canUndo).toBe(false);
  });
});

describe('keys', () => {
  it('Tab inserts the note indent as tabs and Shift+Tab removes it', () => {
    noteOptions.indentSize = 48;
    const editor = makeEditor(doc(p(t('text'))));
    editor.commands.setTextSelection(1);
    expect(press(editor, 'Tab')).toBe(true);
    expect(editor.state.doc.textContent).toBe('\t\ttext');
    expect(press(editor, 'Tab', { shiftKey: true })).toBe(true);
    expect(editor.state.doc.textContent).toBe('text');
  });

  it('Ctrl+E centers and Ctrl+= subscripts, as in the old editor', () => {
    const editor = makeEditor(doc(p(t('word'))));
    editor.commands.selectAll();
    press(editor, 'e', { ctrlKey: true });
    expect(editor.state.doc.firstChild!.attrs.textAlign).toBe('center');
    press(editor, '=', { ctrlKey: true });
    expect(editor.isActive('subscript')).toBe(true);
  });

  it('leaves AltGr letters (Ctrl+Alt) to typing', () => {
    const editor = makeEditor(doc(p(t('word'))));
    for (const key of ['0', '1', '2', 'c', 's', 'h']) expect(press(editor, key, { ctrlKey: true, altKey: true })).toBe(false);
    expect(editor.state.doc.firstChild!.type.name).toBe('paragraph');
  });
});
