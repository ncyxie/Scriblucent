import { describe, expect, it } from 'vitest';
import { findMatches, findStep, replaceAll, replaceMatch } from '../src/find';
import type { JSONContent } from '@tiptap/core';
import { doc, makeEditor, p, t } from './helpers';

const q = (query: string, matchCase = false, wholeWord = false) => ({ query, matchCase, wholeWord });

describe('find', () => {
  it('matches without case by default, never overlapping, never across paragraphs', () => {
    const editor = makeEditor(doc(p(t('Aaa cat CAT')), p(t('ca')), p(t('t'))));
    expect(findMatches(editor.state.doc, q('aa'))).toHaveLength(1);
    expect(findMatches(editor.state.doc, q('cat'))).toHaveLength(2);
    expect(findMatches(editor.state.doc, q('cat', true))).toHaveLength(1);
    expect(findMatches(editor.state.doc, q('cat'))[0]).toEqual({ from: 5, to: 8 });
  });

  it('whole words are bounded by anything but letters, digits and underscores', () => {
    const editor = makeEditor(doc(p(t('cat cats cat_ (cat) žcat'))));
    expect(findMatches(editor.state.doc, q('cat', false, true)).map(match => match.from)).toEqual([1, 16]);
  });

  it('ignoring case keeps every character in place', () => {
    const editor = makeEditor(doc(p(t('İx ẞy x'))));
    expect(findMatches(editor.state.doc, q('x')).map(match => match.from)).toEqual([2, 7]);
  });

  it('steps from the selection and wraps', () => {
    const editor = makeEditor(doc(p(t('one two one two one'))));
    editor.commands.setTextSelection(9);
    expect(findStep(editor, q('one'), 1, true, false)).toMatchObject({ found: true, index: 1, count: 3, wrapped: false });
    expect(findStep(editor, q('one'), 1, true, false)).toMatchObject({ index: 2 });
    expect(findStep(editor, q('one'), 1, true, false)).toMatchObject({ index: 0, wrapped: true });
    expect(findStep(editor, q('one'), -1, false, false)).toMatchObject({ found: false, index: -1 });
    expect(findStep(editor, q('one'), -1, true, false)).toMatchObject({ index: 2, wrapped: true });
  });

  it('replaces only a selected match and stays there', () => {
    const editor = makeEditor(doc(p(t('one two one'))));
    editor.commands.setTextSelection({ from: 1, to: 3 });
    expect(replaceMatch(editor, q('one'), '1')).toBe(false);
    editor.commands.setTextSelection({ from: 1, to: 4 });
    expect(replaceMatch(editor, q('one'), '1')).toBe(true);
    expect(editor.state.doc.textContent).toBe('1 two one');
    expect(editor.state.selection.from).toBe(2);
  });

  it('replaces all as one undo step, keeping the formatting where each match starts', () => {
    const editor = makeEditor(doc(p(t('one '), t('one', 'bold')), p(t('x one'))));
    expect(replaceAll(editor, q('one'), 'three')).toBe(3);
    expect(editor.state.doc.textContent).toBe('three threex three');
    expect(editor.state.doc.firstChild!.child(1).marks.map(mark => mark.type.name)).toEqual(['bold']);
    editor.commands.undo();
    expect(editor.state.doc.textContent).toBe('one onex one');
  });
});

it('replaces in paragraphs, lists, quotes and cells in one walk', () => {
  const bullet = (...inner: JSONContent[]): JSONContent => ({ type: 'bulletList', content: inner.map(content => ({ type: 'listItem', content: [p(t('an item a')), content] })) });
  const editor = makeEditor(doc(p(t('a b a')), bullet(p(t('a')), bullet(p(t('nested a')))), { type: 'horizontalRule' },
    { type: 'table', content: [{ type: 'tableRow', content: [{ type: 'tableCell', content: [p(t('cell a')), p(t('none'))] }] }] }, p(t('last a', 'bold'))));
  // A list's automatic bullet is filled in by the first change of any kind.
  const shape = (from: string, to: string) => JSON.parse(JSON.stringify(editor.getJSON()), (key, value) => (key === 'listStyle' ? null : key === 'text' ? value.replaceAll(from, to) : value));
  const expected = shape('a', 'xyz');
  const count = editor.getText().split('a').length - 1;
  expect(replaceAll(editor, { query: 'a', matchCase: true, wholeWord: false }, 'xyz')).toBe(count);
  expect(shape('a', 'a')).toEqual(expected);
});
