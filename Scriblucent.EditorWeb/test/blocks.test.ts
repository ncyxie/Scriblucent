import { describe, expect, it } from 'vitest';
import type { Editor } from '@tiptap/core';
import { validatedDocument } from '../src/documentValidation';
import { calloutKind, wrapInCallout } from '../src/callout';
import { insertFormula } from '../src/math';
import { noteOptions } from '../src/options';
import { applyBlockType, blockTypeOf, runStyleEdit } from '../src/styles';
import { doc, makeEditor, p, press, t } from './helpers';

const typeText = (editor: Editor, text: string) => {
  for (const char of text) {
    const { from, to } = editor.state.selection;
    const insert = () => editor.state.tr.insertText(char, from, to);
    const handled = editor.view.someProp('handleTextInput', f => f(editor.view, from, to, char, insert));
    if (!handled) editor.view.dispatch(insert());
  }
};
const types = (editor: Editor) => editor.state.doc.content.content.map(node => node.type.name);

describe('headings 4 to 6', () => {
  it('are named styles, typed with #### to ######', () => {
    noteOptions.markdownShortcuts = true;
    const editor = makeEditor(doc(p()));
    editor.commands.setTextSelection(1);
    typeText(editor, '##### ');
    expect(editor.state.doc.firstChild!.type.name).toBe('heading');
    expect(editor.state.doc.firstChild!.attrs.level).toBe(5);
    expect(blockTypeOf(editor.state)).toBe('heading5');
    runStyleEdit(editor, tr => applyBlockType(tr, 'heading6'));
    expect(editor.state.doc.firstChild!.attrs.level).toBe(6);
  });

  it('load as themselves', () => {
    const editor = makeEditor(doc({ type: 'heading', attrs: { level: 4 }, content: [t('four')] }));
    expect(editor.state.doc.firstChild!.attrs.level).toBe(4);
    expect(editor.view.dom.querySelector('h4')?.textContent).toBe('four');
  });
});

describe('callouts', () => {
  const callout = (kind: string, title: string | null, ...content: object[]) => ({ type: 'callout', attrs: { kind, title }, content });

  it('load with their kind and title, and validate as stored notes', () => {
    const json = doc(callout('warning', 'Careful', p(t('body'))), p(t('after')));
    expect(() => validatedDocument(makeEditor(doc(p())).schema, json)).not.toThrow();
    const editor = makeEditor(json);
    const box = editor.view.dom.querySelector<HTMLElement>('.note-callout')!;
    expect(box.dataset.callout).toBe('warning');
    expect(box.querySelector<HTMLInputElement>('.note-callout-heading')!.value).toBe('Careful');
    expect(box.querySelector('.note-callout-icon svg')).not.toBeNull();
    expect(box.querySelector('.note-callout-body')!.textContent).toBe('body');
  });

  it('names Obsidian\'s other kinds after theirs', () => {
    expect(calloutKind('faq')).toBe('question');
    expect(calloutKind('ERROR')).toBe('danger');
    expect(calloutKind('custom')).toBe('note');
  });

  it('wrap the selection, and Backspace at the start takes it out again', () => {
    const editor = makeEditor(doc(p(t('inside')), p(t('after'))));
    editor.commands.setTextSelection(2);
    runStyleEdit(editor, tr => wrapInCallout(tr, 'tip'));
    expect(types(editor)).toEqual(['callout', 'paragraph']);
    expect(editor.state.doc.firstChild!.attrs.kind).toBe('tip');
    editor.commands.setTextSelection(2);
    expect(press(editor, 'Backspace')).toBe(true);
    expect(types(editor)).toEqual(['paragraph', 'paragraph']);
  });

  it('are left by Enter on an empty last line', () => {
    const editor = makeEditor(doc(callout('note', null, p(t('one')), p())));
    const end = editor.state.doc.firstChild!.nodeSize - 2;
    editor.commands.setTextSelection(end);
    expect(press(editor, 'Enter')).toBe(true);
    expect(types(editor)).toEqual(['callout', 'paragraph']);
    expect(editor.state.doc.firstChild!.childCount).toBe(1);
  });

  it('take their kind from the menu and their title as typed', () => {
    const editor = makeEditor(doc(callout('note', null, p(t('x')))));
    const box = editor.view.dom.querySelector<HTMLElement>('.note-callout')!;
    box.querySelector('.note-callout-icon')!.dispatchEvent(new MouseEvent('mousedown', { bubbles: true }));
    const rows = document.querySelectorAll<HTMLElement>('.note-callout-menu [data-callout]');
    expect(rows.length).toBe(13);
    [...rows].find(row => row.dataset.callout === 'danger')!.dispatchEvent(new MouseEvent('mousedown', { bubbles: true }));
    expect(editor.state.doc.firstChild!.attrs.kind).toBe('danger');
    const title = editor.view.dom.querySelector<HTMLInputElement>('.note-callout-heading')!;
    title.value = 'Hot';
    title.dispatchEvent(new Event('change'));
    expect(editor.state.doc.firstChild!.attrs.title).toBe('Hot');
  });
});

describe('formulas', () => {
  it('load inline and as blocks, and validate as stored notes', () => {
    const json = doc(p(t('area '), { type: 'mathInline', attrs: { latex: '\\pi r^2' } }), { type: 'mathBlock', attrs: { latex: 'E=mc^2' } });
    expect(() => validatedDocument(makeEditor(doc(p())).schema, json)).not.toThrow();
    const editor = makeEditor(json);
    expect(editor.view.dom.querySelector<HTMLElement>('.note-math-inline')!.dataset.latex).toBe('\\pi r^2');
    expect(editor.view.dom.querySelector<HTMLElement>('.note-math-block')!.dataset.latex).toBe('E=mc^2');
  });

  it('come from typed $...$, but a price does not', () => {
    noteOptions.markdownShortcuts = true;
    const editor = makeEditor(doc(p()));
    editor.commands.setTextSelection(1);
    typeText(editor, 'so $x^2$');
    const inline = editor.state.doc.firstChild!.lastChild!;
    expect(inline.type.name).toBe('mathInline');
    expect(inline.attrs.latex).toBe('x^2');
    const prices = makeEditor(doc(p()));
    prices.commands.setTextSelection(1);
    typeText(prices, 'from $5 to $');
    expect(prices.state.doc.textContent).toBe('from $5 to $');
  });

  it('insert as a block in place of an empty line', () => {
    const editor = makeEditor(doc(p(t('before')), p()));
    editor.commands.setTextSelection(editor.state.doc.content.size - 1);
    runStyleEdit(editor, tr => insertFormula(tr, true));
    expect(types(editor)).toEqual(['paragraph', 'mathBlock']);
  });
});
