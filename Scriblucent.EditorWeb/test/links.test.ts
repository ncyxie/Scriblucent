import { describe, expect, it } from 'vitest';
import type { Editor } from '@tiptap/core';
import { removeLink, selectLink, setLink } from '../src/links';
import { doc, makeEditor, p, t } from './helpers';

const runs = (editor: Editor) => {
  const result: { text: string; marks: string[]; href?: string }[] = [];
  editor.state.doc.descendants(node => {
    if (node.isText) {
      const link = node.marks.find(mark => mark.type.name === 'link');
      result.push({ text: node.text!, marks: node.marks.map(mark => mark.type.name).sort(), href: link?.attrs.href });
    }
    return true;
  });
  return result;
};

describe('links', () => {
  it('a label equal to the selection keeps its runs and their formatting', () => {
    const editor = makeEditor(doc(p(t('click '), t('here', 'bold'))));
    editor.commands.setTextSelection({ from: 7, to: 11 });
    setLink(editor, 'https://example.com', 'here');
    expect(runs(editor)[1]).toEqual({ text: 'here', marks: ['bold', 'link'], href: 'https://example.com' });
    expect(editor.state.selection.from).toBe(11);
  });

  it('a new label replaces the selection with its first character formatting, not its colour', () => {
    const editor = makeEditor(doc(p(t('click '), t('here', 'italic', { type: 'textStyle', attrs: { color: '#FF0000', fontSize: '20px' } }))));
    editor.commands.setTextSelection({ from: 7, to: 11 });
    setLink(editor, 'https://example.com', 'there');
    const linked = editor.state.doc.firstChild!.child(1);
    expect(linked.text).toBe('there');
    const style = linked.marks.find(mark => mark.type.name === 'textStyle')!;
    expect(style.attrs.color).toBeNull();
    expect(style.attrs.fontSize).toBe('20px');
    expect(linked.marks.some(mark => mark.type.name === 'italic')).toBe(true);
  });

  it('links to notes are kept and rendered', () => {
    const editor = makeEditor(doc(p(t('see'))));
    editor.commands.setTextSelection({ from: 1, to: 4 });
    setLink(editor, 'scriblucent-note://6f1c2f62-0d3b-4c4a-9d1e-0a5b2b5c9a11', 'see');
    expect(runs(editor)[0].href).toBe('scriblucent-note://6f1c2f62-0d3b-4c4a-9d1e-0a5b2b5c9a11');
    expect(editor.getHTML()).toContain('href="scriblucent-note://6f1c2f62-0d3b-4c4a-9d1e-0a5b2b5c9a11"');
  });

  it('other schemes are not links', () => {
    const editor = makeEditor('<p><a href="javascript:alert(1)">bad</a> <a href="file:///c:/x">file</a></p>');
    expect(runs(editor).every(run => !run.href)).toBe(true);
  });

  it('typing at the end of a link does not extend it', () => {
    const editor = makeEditor(doc(p(t('site'))));
    editor.commands.setTextSelection({ from: 1, to: 5 });
    setLink(editor, 'https://example.com', 'site');
    editor.commands.insertContent('x');
    expect(runs(editor).map(run => [run.text, run.href ?? null])).toEqual([['site', 'https://example.com'], ['x', null]]);
  });

  it('selects the whole link at the caret for editing, and removes it', () => {
    const editor = makeEditor(doc(p(t('a '), t('link', { type: 'link', attrs: { href: 'https://example.com' } }), t(' b'))));
    editor.commands.setTextSelection(5);
    expect(selectLink(editor)).toEqual({ href: 'https://example.com', text: 'link' });
    expect([editor.state.selection.from, editor.state.selection.to]).toEqual([3, 7]);
    editor.commands.setTextSelection(5);
    removeLink(editor);
    expect(runs(editor).every(run => !run.href)).toBe(true);
  });
});
