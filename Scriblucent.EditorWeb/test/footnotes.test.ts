import type { Editor, JSONContent } from '@tiptap/core';
import { TextSelection } from '@tiptap/pm/state';
import { afterEach, describe, expect, it } from 'vitest';
import { fragmentFootnotes, fragmentSlice, insertPasted, selectionFragment } from '../src/clipboard';
import { compact } from '../src/compact';
import { validatedDocument } from '../src/documentValidation';
import { footnoteContext, freshFootnotes, insertFootnote, leaveFootnote, runFootnoteAction, targetFootnoteContext } from '../src/footnotes';
import { clipboardText, countDocument } from '../src/text';
import { doc, makeEditor, p, press, t } from './helpers';

const id = (n: number) => `00000000-0000-4000-8000-${String(n).padStart(12, '0')}`;
const ref = (n: number): JSONContent => ({ type: 'footnoteRef', attrs: { id: id(n) } });
const notes = (...words: [number, string][]): JSONContent => ({ type: 'footnotes', content: words.map(([n, text]) => ({ type: 'footnote', attrs: { id: id(n) }, content: [text ? p(t(text)) : p()] })) });
const two = () => doc(p(t('One'), ref(1), t(' and two'), ref(2), t('.')), p(t('Last line')), notes([1, 'First words'], [2, 'Second words']));

let editor: Editor;
const open = (content: JSONContent) => (editor = makeEditor(content));
afterEach(() => editor?.destroy());

/** The note in short: numbers in the text by their place in the list, then the list's words. */
function read() {
  editor.state.doc.check();
  const last = editor.state.doc.lastChild!, list = last.type.name === 'footnotes' ? last.children : [];
  const ids = list.map(note => note.attrs.id);
  let text = '';
  editor.state.doc.descendants(node => {
    if (node.type.name === 'footnotes') return false;
    if (node.isText) text += node.text; else if (node.type.name === 'footnoteRef') text += `[${ids.indexOf(node.attrs.id) + 1}]`; else if (node.isTextblock && text) text += '|';
    return true;
  });
  return [text, ...list.map(note => note.textBetween(0, note.content.size, '/'))];
}
const shown = () => [...editor.view.dom.querySelectorAll('.footnote-ref')].map(number => number.textContent);
const numbers = (list: string[]) => { const all: string[] = []; editor.state.doc.descendants(node => { if (node.type.name === 'footnoteRef') all.push(String(list.indexOf(node.attrs.id) + 1)); }); return all; };
const caret = (from: number, to = from) => editor.view.dispatch(editor.state.tr.setSelection(TextSelection.create(editor.state.doc, from, to)));
const add = (typed = false) => { const { tr } = editor.state; const done = insertFootnote(tr, typed); if (done) editor.view.dispatch(tr); return done; };

describe('footnotes number themselves', () => {
  it('one added before others becomes the first, with the caret in its words', () => {
    open(two());
    caret(3);
    expect(add()).toBe(true);
    editor.commands.insertContent('New');
    expect(read()).toEqual(['On[1]e[2] and two[3].|Last line', 'New', 'First words', 'Second words']);
    expect(shown()).toEqual(['1', '2', '3']);
  });

  it('one removed takes its words along, and undo brings both back', () => {
    open(two());
    editor.view.dispatch(editor.state.tr.delete(4, 5));
    expect(read()).toEqual(['One and two[1].|Last line', 'Second words']);
    expect(shown()).toEqual(['1']);
    editor.commands.undo();
    expect(read()).toEqual(['One[1] and two[2].|Last line', 'First words', 'Second words']);
    expect(shown()).toEqual(['1', '2']);
  });

  it('the list goes with the last one, and the first makes it', () => {
    open(two());
    editor.commands.selectAll();
    editor.commands.deleteSelection();
    expect(compact(editor.state.doc)).toEqual({ type: 'doc', content: [{ type: 'paragraph' }] });
    editor.commands.insertContent('Word');
    expect(add()).toBe(true);
    expect(read()).toEqual(['Word[1]', '']);
  });

  it('follows text that is moved', () => {
    open(doc(p(t('a'), ref(1)), p(t('b'), ref(2)), p(t('c'), ref(3)), notes([1, 'A'], [2, 'B'], [3, 'C'])));
    const { tr, doc: before } = editor.state, last = before.child(2);
    tr.delete(before.child(0).nodeSize + before.child(1).nodeSize, before.child(0).nodeSize + before.child(1).nodeSize + last.nodeSize).insert(0, last);
    editor.view.dispatch(tr);
    expect(read()).toEqual(['c[1]|a[2]|b[3]', 'C', 'A', 'B']);
    expect(shown()).toEqual(['1', '2', '3']);
  });

  it('typing in a footnote changes only its words', () => {
    open(two());
    const before = editor.state.doc.lastChild!.child(0);
    caret(editor.state.doc.content.size - 3);
    editor.view.dispatch(editor.state.tr.insertText('!'));
    expect(read()[2]).toBe('Second words!');
    expect(editor.state.doc.lastChild!.child(0)).toBe(before);
  });
});

describe('writing one', () => {
  it('typed after a space, the number stands by its word', () => {
    open(doc(p(t('Energy , and')))); // as if "/footnote" had just gone from before the comma
    caret(8);
    expect(add(true)).toBe(true);
    expect(read()[0]).toBe('Energy[1], and');
    editor.destroy();
    open(doc(p(t('one two'))));
    caret(5);
    add(true);
    expect(read()[0]).toBe('one [1]two');
  });

  it('is not offered in code or in a footnote', () => {
    open(doc({ type: 'codeBlock', content: [t('x')] }));
    caret(1);
    expect(add()).toBe(false);
    editor.destroy();
    open(two());
    caret(editor.state.doc.content.size - 4);
    expect(add()).toBe(false);
  });

  it('Enter on an empty line and Esc go back to the number', () => {
    open(two());
    caret(editor.state.doc.content.size - 3);
    press(editor, 'Enter');
    expect(read()[2]).toBe('Second words/');
    press(editor, 'Enter');
    expect(read()[2]).toBe('Second words');
    expect(editor.state.selection.from).toBe(14);
    expect(leaveFootnote(editor)).toBe(false);
  });

  it('Backspace takes away an empty one with its number, and keeps one with words', () => {
    open(doc(p(t('a'), ref(1), t('b'), ref(2)), notes([1, 'A'], [2, ''])));
    caret(editor.state.doc.content.size - 3);
    expect(press(editor, 'Backspace')).toBe(true);
    expect(read()).toEqual(['a[1]b', 'A']);
    expect(editor.state.selection.from).toBe(4);
    caret(editor.state.doc.content.size - 4);
    expect(press(editor, 'Backspace')).toBe(true);
    expect(read()).toEqual(['a[1]b', 'A']);
  });

  it('Delete at the end of the text does not pull the footnotes in', () => {
    open(doc(p(t('a'), ref(1)), notes([1, 'A'])));
    caret(3);
    expect(press(editor, 'Delete')).toBe(true);
    expect(read()).toEqual(['a[1]', 'A']);
  });

  it('targets footnote references and bodies for context actions (edit, back, delete)', () => {
    open(two());
    const refEl = editor.view.dom.querySelector<HTMLElement>('.footnote-ref')!;
    expect(targetFootnoteContext(editor, refEl)).toEqual({ id: id(1), location: 'ref' });
    expect(footnoteContext(editor.state)).toEqual({ id: id(1), location: 'ref' });
    expect(runFootnoteAction(editor, 'edit', id(1))).toBe(true);
    expect(footnoteContext(editor.state)).toEqual({ id: id(1), location: 'body' });
    expect(runFootnoteAction(editor, 'back', id(1))).toBe(true);
    expect(footnoteContext(editor.state)).toBeNull();
    expect(runFootnoteAction(editor, 'delete', id(1))).toBe(true);
    expect(read()).toEqual(['One and two[1].|Last line', 'Second words']);
    editor.commands.undo();
    expect(read()).toEqual(['One[1] and two[2].|Last line', 'First words', 'Second words']);
  });
});

describe('copying', () => {
  const paste = (from: Editor, at: number) => {
    const { slice } = JSON.parse(JSON.stringify(selectionFragment(from)));
    const fresh = freshFootnotes(fragmentSlice(editor, slice), editor.state.doc, fragmentFootnotes(editor, slice));
    insertPasted(editor, fresh, TextSelection.create(editor.state.doc, at));
  };

  it('a piece brings its own copy of the words', () => {
    open(two());
    caret(1, 5);
    paste(editor, 26);
    expect(read()).toEqual(['One[1] and two[2].|Last lineOne[3]', 'First words', 'Second words', 'First words']);
    editor.commands.undo();
    expect(read()).toEqual(['One[1] and two[2].|Last line', 'First words', 'Second words']);
  });

  it('works into another note, and the whole note comes without its list twice', () => {
    const source = makeEditor(two());
    source.commands.selectAll();
    open(doc(p()));
    paste(source, 1);
    expect(read()).toEqual(['One[1] and two[2].|Last line', 'First words', 'Second words']);
    source.destroy();
  });

  it('words chosen in the list are plain text', () => {
    const source = makeEditor(two());
    const end = source.state.doc.content.size - 3;
    source.view.dispatch(source.state.tr.setSelection(TextSelection.create(source.state.doc, end - 5, end)));
    open(doc(p(t('Some '))));
    paste(source, 6);
    expect(read()).toEqual(['Some words']);
    source.destroy();
  });

  it('elsewhere a number is in brackets, or raised, with the words at the end', () => {
    open(two());
    expect(clipboardText(editor.state.doc, 0, editor.state.doc.content.size)).toBe('One[1] and two[2].\r\nLast line\r\n[1] First words\r\n[2] Second words');
    caret(1, 5);
    const { html } = selectionFragment(editor);
    expect(html).toMatch(/One.*<sup>1<\/sup>.*<hr><p><sup>1<\/sup> First words<\/p>$/);
  });
});

describe('storing', () => {
  it('a note keeps its footnotes as they are, and refuses two with one id', () => {
    open(two());
    expect(compact(editor.state.doc)).toEqual(JSON.parse(JSON.stringify(two())));
    expect(countDocument(editor.state.doc).words).toBe(9);
    expect(() => validatedDocument(editor.schema, doc(p(ref(1)), notes([1, 'A'], [1, 'B'])))).toThrow('footnote identity');
    expect(() => validatedDocument(editor.schema, doc(notes([1, 'A']), p(ref(1))))).toThrow();
  });
});

describe('whatever is done to a note', () => {
  it.each([1, 2, 3, 4, 5, 6])('its numbers and words agree (%i)', seed => {
    let state = seed * 7919;
    const random = (below: number) => (state = (state * 48271) % 2147483647) % below;
    open(doc(p(t('Alpha beta'), ref(1), t(' gamma')), { type: 'blockquote', content: [p(t('Delta'), ref(2))] },
      { type: 'bulletList', content: [{ type: 'listItem', content: [p(t('Item'), ref(3))] }, { type: 'listItem', content: [p(t('Other'))] }] }, p(t('End'), ref(4)), notes([1, 'A'], [2, 'B'], [3, 'C'], [4, 'D'])));
    for (let step = 0; step < 400; step++) {
      const size = editor.state.doc.content.size, a = random(size + 1), b = random(size + 1);
      const selection = random(12) ? TextSelection.between(editor.state.doc.resolve(Math.min(a, b)), editor.state.doc.resolve(random(2) ? Math.max(a, b) : Math.min(a, b))) : null;
      if (selection) editor.view.dispatch(editor.state.tr.setSelection(selection)); else editor.commands.selectAll();
      switch (random(10)) {
        case 0: editor.commands.deleteSelection(); break;
        case 1: case 2: caret(editor.state.selection.to); add(); editor.commands.insertContent('note'); break;
        case 3: { if (editor.state.selection.empty) break; const { slice } = selectionFragment(editor), at = editor.state.selection;
          insertPasted(editor, freshFootnotes(fragmentSlice(editor, slice), editor.state.doc, fragmentFootnotes(editor, slice)), at.from === at.to ? at : TextSelection.near(editor.state.doc.resolve(random(size)))); break; }
        case 4: editor.commands.undo(); break;
        case 5: press(editor, 'Enter'); break;
        case 6: press(editor, 'Backspace'); break;
        case 7: press(editor, 'Delete'); break;
        case 8: editor.commands.redo(); break;
        default: editor.view.dispatch(editor.state.tr.insertText('typed words ')); break;
      }
      const ids: string[] = [], list = editor.state.doc.lastChild!.type.name === 'footnotes' ? editor.state.doc.lastChild!.children.map(note => note.attrs.id) : [];
      editor.state.doc.descendants(node => { if (node.type.name === 'footnotes') return false; if (node.type.name === 'footnoteRef' && !ids.includes(node.attrs.id)) ids.push(node.attrs.id); return true; });
      editor.state.doc.check();
      expect(list, `step ${step}`).toEqual(ids);
      expect(shown(), `step ${step}`).toEqual(numbers(list));
      expect(() => validatedDocument(editor.schema, compact(editor.state.doc))).not.toThrow();
    }
  });
});
