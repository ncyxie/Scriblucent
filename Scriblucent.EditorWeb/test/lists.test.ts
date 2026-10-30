import { describe, expect, it } from 'vitest';
import type { Editor, JSONContent } from '@tiptap/core';
import type { Node as PMNode } from '@tiptap/pm/model';
import { applyList, changeListLevel, numberingOf, pasteListText, removeLists, runListEdit, setNumbering } from '../src/lists';
import { noteOptions } from '../src/options';
import { clipboardText } from '../src/text';
import { doc, makeEditor, p, press, t } from './helpers';

const paragraphs = (...texts: string[]) => makeEditor(doc(...texts.map(text => p(t(text)))));
const blocks = (editor: Editor) => editor.state.doc.content.content.map(node => node.type.name);
const posOf = (editor: Editor, text: string) => {
  let found = -1;
  editor.state.doc.descendants((node, pos) => {
    if (found < 0 && node.isTextblock && node.textContent === text) found = pos + 1;
    return found < 0;
  });
  return found;
};
const caret = (editor: Editor, text: string, offset = 0) => editor.commands.setTextSelection(posOf(editor, text) + offset);
const select = (editor: Editor, first: string, last: string) =>
  editor.commands.setTextSelection({ from: posOf(editor, first), to: posOf(editor, last) + last.length });
const list = (editor: Editor, kind: 'bullet' | 'number' | 'check', style: string | null = null, toggle = true) =>
  runListEdit(editor, tr => applyList(tr, kind, style, { toggle, explicit: !toggle }));
const typeText = (editor: Editor, text: string) => {
  for (const char of text) {
    const { from, to } = editor.state.selection;
    const insert = () => editor.state.tr.insertText(char, from, to);
    const handled = editor.view.someProp('handleTextInput', f => f(editor.view, from, to, char, insert));
    if (!handled) editor.view.dispatch(editor.state.tr.insertText(char, from, to));
  }
};
const lists = (editor: Editor) => editor.state.doc.content.content.filter(node => node.type.name.endsWith('List'));
const items = (node: PMNode) => node.content.content.map(item => item.firstChild!.textContent);

describe('toggling lists', () => {
  it('toggles bullets on and off for the selected paragraphs', () => {
    const editor = paragraphs('one', 'two', 'three');
    editor.commands.selectAll();
    list(editor, 'bullet', 'disc');
    expect(blocks(editor)).toEqual(['bulletList']);
    expect(items(lists(editor)[0])).toEqual(['one', 'two', 'three']);
    expect(lists(editor)[0].attrs.listStyle).toBe('disc');
    editor.commands.selectAll();
    list(editor, 'bullet', 'disc');
    expect(blocks(editor)).toEqual(['paragraph', 'paragraph', 'paragraph']);
  });

  it('converts only the selected items, and a whole note toggle is one undo step', () => {
    const editor = paragraphs('one', 'two', 'three');
    editor.commands.selectAll();
    list(editor, 'bullet', 'disc');
    caret(editor, 'two');
    list(editor, 'number', 'decimal');
    expect(blocks(editor)).toEqual(['bulletList', 'orderedList', 'bulletList']);
    editor.commands.undo();
    expect(blocks(editor)).toEqual(['bulletList']);
  });

  it('merges a new list into a neighbour of the same style', () => {
    const editor = paragraphs('one', 'two');
    caret(editor, 'one');
    list(editor, 'number', 'decimal');
    caret(editor, 'two');
    list(editor, 'number', 'decimal');
    expect(blocks(editor)).toEqual(['orderedList']);
    expect(items(lists(editor)[0])).toEqual(['one', 'two']);
  });

  it('typing a list start converts the paragraph, and the first undo leaves the typed text', () => {
    noteOptions.autoFormat = true;
    const editor = makeEditor(doc(p()));
    editor.commands.setTextSelection(1);
    typeText(editor, '1. ');
    expect(blocks(editor)).toEqual(['orderedList']);
    editor.commands.undo();
    expect(blocks(editor)).toEqual(['paragraph']);
    expect(editor.state.doc.textContent).toBe('1. ');
  });

  it('typed list starts follow the setting and only the old patterns', () => {
    const editor = makeEditor(doc(p()));
    editor.commands.setTextSelection(1);
    typeText(editor, '+ ');
    expect(blocks(editor)).toEqual(['paragraph']);
    noteOptions.autoFormat = false;
    const off = makeEditor(doc(p()));
    off.commands.setTextSelection(1);
    typeText(off, '* ');
    expect(blocks(off)).toEqual(['paragraph']);
    noteOptions.autoFormat = true;
  });

  it('Backspace right after a typed list start restores the text', () => {
    const editor = makeEditor(doc(p()));
    editor.commands.setTextSelection(1);
    typeText(editor, '[] ');
    expect(blocks(editor)).toEqual(['taskList']);
    press(editor, 'Backspace');
    expect(blocks(editor)).toEqual(['paragraph']);
    expect(editor.state.doc.textContent).toBe('[] ');
  });
});

describe('levels', () => {
  it('Tab at the text start nests; Backspace at the start moves up, then out of the list', () => {
    for (const kind of ['bullet', 'number', 'check'] as const) {
      const editor = paragraphs('parent', 'child', 'last');
      editor.commands.selectAll();
      list(editor, kind);
      caret(editor, 'child');
      press(editor, 'Tab');
      const outer = lists(editor)[0];
      expect(outer.childCount).toBe(2);
      expect(outer.child(0).lastChild!.type.name).toBe(outer.type.name);
      if (kind === 'bullet') expect(outer.child(0).lastChild!.attrs.listStyle).toBe('circle');
      if (kind === 'number') expect(outer.child(0).lastChild!.attrs.listStyle).toBe('lowerAlpha');
      caret(editor, 'child');
      press(editor, 'Backspace');
      expect(lists(editor)).toHaveLength(1);
      expect(items(lists(editor)[0])).toEqual(['parent', 'child', 'last']);
      caret(editor, 'child');
      press(editor, 'Backspace');
      expect(blocks(editor)).toEqual([outer.type.name, 'paragraph', outer.type.name]);
    }
  });

  it('Tab inside the text inserts tabs instead of changing the level', () => {
    const editor = paragraphs('word');
    editor.commands.selectAll();
    list(editor, 'bullet');
    caret(editor, 'word', 2);
    press(editor, 'Tab');
    expect(lists(editor)[0].childCount).toBe(1);
    expect(editor.state.doc.textContent).toContain('\t');
  });

  it('a first item takes a margin level and comes back into its list', () => {
    for (const kind of ['bullet', 'number', 'check'] as const) {
      const editor = paragraphs('first', 'second');
      editor.commands.selectAll();
      list(editor, kind);
      caret(editor, 'first');
      press(editor, 'Tab');
      expect(lists(editor)[0].attrs.indent).toBe(1);
      caret(editor, 'first');
      press(editor, 'Tab', { shiftKey: true });
      expect(lists(editor)).toHaveLength(1);
      expect(items(lists(editor)[0])).toEqual(['first', 'second']);
    }
  });

  it('stops at level 8', () => {
    const editor = paragraphs(...Array.from({ length: 11 }, (_, i) => `item ${i}`));
    editor.commands.selectAll();
    list(editor, 'bullet');
    for (let i = 1; i < 11; i++) {
      caret(editor, `item ${i}`);
      for (let k = 0; k < i; k++) runListEdit(editor, tr => changeListLevel(tr, 1));
    }
    let deepest = 0;
    editor.state.doc.descendants((node, pos) => {
      if (node.type.name === 'bulletList') {
        const $pos = editor.state.doc.resolve(pos);
        let level = node.attrs.indent ?? 0;
        for (let d = $pos.depth; d > 0; d--) if ($pos.node(d).type.name === 'bulletList') level += 1;
        deepest = Math.max(deepest, level);
      }
      return true;
    });
    expect(deepest).toBe(8);
  });

  it('Alt+Shift+Down moves an item with its children and checkbox state', () => {
    const editor = makeEditor(doc({ type: 'taskList', content: [
      { type: 'taskItem', attrs: { checked: true }, content: [p(t('parent')), { type: 'taskList', content: [{ type: 'taskItem', attrs: { checked: false }, content: [p(t('child'))] }] }] },
      { type: 'taskItem', attrs: { checked: false }, content: [p(t('next'))] },
    ] }));
    caret(editor, 'parent');
    press(editor, 'ArrowDown', { altKey: true, shiftKey: true });
    const moved = lists(editor)[0];
    expect(items(moved)).toEqual(['next', 'parent']);
    expect(moved.child(1).attrs.checked).toBe(true);
    expect(moved.child(1).lastChild!.firstChild!.textContent).toBe('child');
    expect(editor.state.selection.$from.parent.textContent).toBe('parent');
  });
});

describe('Enter', () => {
  it('continues a ticked item as unticked and leaves the list from an empty item', () => {
    const editor = makeEditor(doc({ type: 'taskList', content: [{ type: 'taskItem', attrs: { checked: true }, content: [p(t('done'))] }] }));
    caret(editor, 'done', 4);
    press(editor, 'Enter');
    const items0 = lists(editor)[0];
    expect(items0.childCount).toBe(2);
    expect(items0.child(1).attrs.checked).toBe(false);
    press(editor, 'Enter');
    expect(blocks(editor)).toEqual(['taskList', 'paragraph']);
  });

  it('an empty nested item moves up one level before leaving', () => {
    const editor = makeEditor(doc({ type: 'bulletList', content: [
      { type: 'listItem', content: [p(t('parent')), { type: 'bulletList', content: [{ type: 'listItem', content: [p()] }] }] },
    ] }));
    editor.commands.setTextSelection(posOf(editor, 'parent') + 'parent'.length + 5);
    press(editor, 'Enter');
    expect(lists(editor)[0].childCount).toBe(2);
    press(editor, 'Enter');
    expect(blocks(editor)).toEqual(['bulletList', 'paragraph']);
  });
});

describe('numbering', () => {
  const numbered = (editor: Editor) => lists(editor).filter(node => node.type.name === 'orderedList');

  it('continues an earlier list and follows its length, through undo', () => {
    const editor = paragraphs('one', 'two', 'break', 'three');
    select(editor, 'one', 'two');
    list(editor, 'number', 'decimal');
    caret(editor, 'three');
    list(editor, 'number', 'decimal');
    caret(editor, 'three');
    runListEdit(editor, tr => setNumbering(tr, null));
    expect(numbered(editor)[1].attrs.start).toBe(3);
    caret(editor, 'two', 3);
    press(editor, 'Enter');
    expect(numbered(editor)[1].attrs.start).toBe(4);
    editor.commands.undo();
    expect(numbered(editor)[1].attrs.start).toBe(3);
  });

  it('removing a middle number keeps the rest numbered', () => {
    const editor = paragraphs('one', 'two', 'three');
    editor.commands.selectAll();
    list(editor, 'number', 'decimal');
    caret(editor, 'two');
    runListEdit(editor, removeLists);
    expect(numbered(editor)[1].attrs.start).toBe(3);
  });

  it('restarting the first list keeps later lists linked', () => {
    const editor = paragraphs('one', 'two', 'break', 'three');
    select(editor, 'one', 'two');
    list(editor, 'number', 'decimal');
    caret(editor, 'one');
    runListEdit(editor, tr => setNumbering(tr, 7));
    caret(editor, 'three');
    list(editor, 'number', 'decimal');
    caret(editor, 'three');
    runListEdit(editor, tr => setNumbering(tr, null));
    expect(numbered(editor)[1].attrs.start).toBe(9);
    caret(editor, 'one');
    runListEdit(editor, tr => setNumbering(tr, 1));
    expect(numbered(editor)[1].attrs.start).toBe(3);
  });

  it('a follower keeps its number when its source goes', () => {
    const editor = paragraphs('one', 'two', 'break', 'three');
    select(editor, 'one', 'two');
    list(editor, 'number', 'decimal');
    caret(editor, 'three');
    list(editor, 'number', 'decimal');
    caret(editor, 'three');
    runListEdit(editor, tr => setNumbering(tr, null));
    select(editor, 'one', 'two');
    runListEdit(editor, removeLists);
    expect(numbered(editor)).toHaveLength(1);
    expect(numbered(editor)[0].attrs.start).toBe(3);
  });

  it('reports what the numbering menu can do', () => {
    const editor = paragraphs('one', 'two', 'break', 'three');
    select(editor, 'one', 'two');
    list(editor, 'number', 'decimal');
    caret(editor, 'three');
    list(editor, 'number', 'decimal');
    caret(editor, 'three');
    const numbering = numberingOf(editor.state)!;
    expect(numbering.current).toBe(1);
    expect(numbering.canRestart).toBe(false);
    expect(numbering.canContinue).toBe(true);
  });
});

describe('plain text paste into a list', () => {
  const checklist = (...texts: [string, boolean][]): JSONContent =>
    ({ type: 'taskList', content: texts.map(([text, checked]) => ({ type: 'taskItem', attrs: { checked }, content: [text ? p(t(text)) : p()] })) });

  it('makes one unticked item per line, as one undo step', () => {
    const editor = makeEditor(doc(checklist(['', false])));
    editor.commands.setTextSelection(3);
    pasteListText(editor, 'a\nb\nc');
    expect(items(lists(editor)[0])).toEqual(['a', 'b', 'c']);
    expect(lists(editor)[0].content.content.every(item => item.attrs.checked === false)).toBe(true);
    editor.commands.undo();
    expect(items(lists(editor)[0])).toEqual(['']);
  });

  it('takes the list markers off, keeps the nesting and the ticks', () => {
    const editor = makeEditor(doc(checklist(['', false])));
    editor.commands.setTextSelection(3);
    pasteListText(editor, '[x] done\n\t[ ] sub\n[ ] open');
    const pasted = lists(editor)[0];
    expect(items(pasted)).toEqual(['done', 'open']);
    expect(pasted.child(0).attrs.checked).toBe(true);
    expect(pasted.child(0).lastChild!.firstChild!.firstChild!.textContent).toBe('sub');
  });

  it('keeps prose and a single numbered line literal', () => {
    const editor = makeEditor(doc({ type: 'bulletList', content: [{ type: 'listItem', content: [p()] }] }));
    editor.commands.setTextSelection(3);
    expect(pasteListText(editor, '1. prose')).toBe(false);
    pasteListText(editor, 'first line\n- second');
    expect(items(lists(editor)[0])).toEqual(['first line', '- second']);
  });
});

describe('copy', () => {
  it('writes real numbers from the middle of a list and continuation lines at the item level', () => {
    const editor = makeEditor(doc({ type: 'orderedList', attrs: { start: 1 }, content: [
      { type: 'listItem', content: [p(t('one'))] },
      { type: 'listItem', content: [p(t('two')), p(t('more'))] },
    ] }));
    select(editor, 'two', 'more');
    const { from, to } = editor.state.selection;
    expect(clipboardText(editor.state.doc, from, to)).toBe('2. two\r\nmore');
  });
});
