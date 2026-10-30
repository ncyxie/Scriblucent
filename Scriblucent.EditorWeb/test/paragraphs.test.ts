import { describe, expect, it } from 'vitest';
import { Fragment, Slice } from '@tiptap/pm/model';
import { noteOptions } from '../src/options';
import { MaximumIndent, rescaleIndents, sameStructure, setLineSpacing, steppedIndent, withNoteLineSpacing } from '../src/paragraphs';
import { doc, makeEditor, p, press, t } from './helpers';

const attr = (editor: ReturnType<typeof makeEditor>, index: number, name: string) => editor.state.doc.child(index).attrs[name];

describe('line spacing', () => {
  it('applies to the selected paragraphs; the others keep the note spacing they show', () => {
    noteOptions.lineSpacingMultiplier = 1.15;
    const editor = makeEditor(doc(p(t('one')), p(t('two')), p(t('three'))));
    editor.commands.setTextSelection({ from: 2, to: 7 });
    setLineSpacing(editor, 1.5);
    expect([0, 1, 2].map(i => attr(editor, i, 'lineHeight'))).toEqual([1.5, 1.5, 1.15]);
    expect(noteOptions.lineSpacingMultiplier).toBe(1.15);
    expect(editor.state.selection.from).toBe(2);
  });

  it('applies to the whole note in one step when nothing is selected, and becomes its default', () => {
    noteOptions.lineSpacingMultiplier = 1;
    const blocks = Array.from({ length: 10000 }, (_, i) => p(t(`paragraph ${i}`)));
    const editor = makeEditor(doc(...blocks));
    editor.commands.setTextSelection(5);
    let steps = 0;
    editor.on('transaction', ({ transaction }) => { steps += transaction.steps.length; });
    // One step regardless of length (timed in the real browser by --web-editor-frames).
    setLineSpacing(editor, 2);
    expect(steps).toBe(1);
    expect(attr(editor, 9999, 'lineHeight')).toBe(2);
    expect(noteOptions.lineSpacingMultiplier).toBe(2);
    expect(editor.state.selection.from).toBe(5);
  });

  it('patches the paragraph element instead of replacing it', () => {
    const editor = makeEditor(doc(p(t('one')), p(t('two'))));
    const before = [...editor.view.dom.children];
    editor.commands.setTextSelection(2);
    setLineSpacing(editor, 1.5);
    const after = [...editor.view.dom.children];
    expect(after).toEqual(before);
    expect((after[1] as HTMLElement).style.getPropertyValue('--lh')).toBe('1.5');
    editor.commands.undo();
    expect((editor.view.dom.children[1] as HTMLElement).hasAttribute('style')).toBe(false);
  });
});

describe('indent', () => {
  it('steps through levels of the indent size and clamps', () => {
    noteOptions.indentSize = 48;
    expect(steppedIndent(0, 1)).toBe(48);
    expect(steppedIndent(30, 1)).toBe(48);
    expect(steppedIndent(48, -1)).toBe(0);
    expect(steppedIndent(70, -1)).toBe(48);
    expect(steppedIndent(0, -1)).toBe(0);
    expect(steppedIndent(630, 1)).toBe(MaximumIndent);
  });

  it('Tab over whole paragraphs indents them; Shift+Tab outdents', () => {
    noteOptions.indentSize = 48;
    const editor = makeEditor(doc(p(t('alpha')), p(t('beta'))));
    editor.commands.selectAll();
    press(editor, 'Tab');
    expect([attr(editor, 0, 'indent'), attr(editor, 1, 'indent')]).toEqual([48, 48]);
    expect(editor.state.doc.textContent).toBe('alphabeta');
    press(editor, 'Tab', { shiftKey: true });
    expect([attr(editor, 0, 'indent'), attr(editor, 1, 'indent')]).toEqual([null, null]);
  });

  it('Shift+Tab at the caret with no tabs before it outdents the paragraph', () => {
    noteOptions.indentSize = 48;
    const editor = makeEditor(doc({ type: 'paragraph', attrs: { indent: 96 }, content: [t('text')] }));
    editor.commands.setTextSelection(3);
    press(editor, 'Tab', { shiftKey: true });
    expect(attr(editor, 0, 'indent')).toBe(48);
  });

  it('a new indent size keeps each paragraph on its level', () => {
    const editor = makeEditor(doc({ type: 'paragraph', attrs: { indent: 96 }, content: [t('x')] }, p(t('y'))));
    rescaleIndents(editor, 48, 24);
    expect([attr(editor, 0, 'indent'), attr(editor, 1, 'indent')]).toEqual([48, null]);
  });
});

describe('paste', () => {
  it('pasted paragraphs take the note line spacing', () => {
    noteOptions.lineSpacingMultiplier = 1.15;
    const editor = makeEditor(doc(p()));
    const pasted = new Slice(Fragment.from(editor.schema.nodes.paragraph.create({ lineHeight: 2 }, editor.schema.text('x'))), 0, 0);
    const result = withNoteLineSpacing(pasted);
    expect(result.content.firstChild!.attrs.lineHeight).toBe(1.15);
  });
});

describe('table repair pass', () => {
  it('is skipped for attribute changes and their undo, and runs for edits', () => {
    const editor = makeEditor(doc(p(t('one')), p(t('two'))));
    const before = editor.state.doc;
    editor.commands.setTextSelection(2);
    setLineSpacing(editor, 2);
    expect(sameStructure(before, editor.state.doc)).toBe(true);
    const spaced = editor.state.doc;
    editor.commands.undo();
    expect(sameStructure(spaced, editor.state.doc)).toBe(true);
    editor.commands.insertContent('x');
    expect(sameStructure(before, editor.state.doc)).toBe(false);
  });
});

describe('undo steps', () => {
  it('formatting is its own undo step, apart from the typing around it', () => {
    noteOptions.lineSpacingMultiplier = 1;
    const editor = makeEditor(doc(p(t('one'))));
    editor.commands.setTextSelection(4);
    editor.commands.insertContent('a');
    setLineSpacing(editor, 2);
    editor.commands.insertContent('b');
    editor.commands.setTextSelection({ from: 1, to: 3 });
    editor.commands.toggleBold();
    editor.commands.setTextSelection(6);
    editor.commands.insertContent('c');

    editor.commands.undo();
    expect(editor.state.doc.textContent).toBe('oneab');
    editor.commands.undo();
    expect(editor.state.doc.firstChild!.firstChild!.marks).toHaveLength(0);
    editor.commands.undo();
    expect(editor.state.doc.textContent).toBe('onea');
    expect(attr(editor, 0, 'lineHeight')).toBe(2);
    editor.commands.undo();
    expect(attr(editor, 0, 'lineHeight')).toBeNull();
    expect(editor.state.doc.textContent).toBe('onea');
  });
});
