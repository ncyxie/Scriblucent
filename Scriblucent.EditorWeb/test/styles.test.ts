import { describe, expect, it } from 'vitest';
import type { Editor } from '@tiptap/core';
import { noteOptions } from '../src/options';
import { isSlashMenuOpen } from '../src/slashMenu';
import { applyBlockType, blockTypeOf, runStyleEdit } from '../src/styles';
import { currentFontSize } from '../src/keymap';
import { selectionFragment } from '../src/clipboard';
import { showHeadings } from '../src/textBlocks';
import { toolbarState } from '../src/state';
import { clipboardText } from '../src/text';
import { doc, makeEditor, p, press, t } from './helpers';

const typeText = (editor: Editor, text: string) => {
  for (const char of text) {
    const { from, to } = editor.state.selection;
    const insert = () => editor.state.tr.insertText(char, from, to);
    const handled = editor.view.someProp('handleTextInput', f => f(editor.view, from, to, char, insert));
    if (!handled) editor.view.dispatch(insert());
  }
};
const shape = (editor: Editor) => editor.state.doc.content.content.map(node => (node.type.name === 'heading' ? `h${node.attrs.level}` : node.type.name));

describe('named styles', () => {
  it('updates inherited heading and section typography without pinning it in the document or clipboard', () => {
    const previous = { headingStyles: noteOptions.headingStyles, fontSize: noteOptions.fontSize };
    noteOptions.fontSize = 16;
    try {
      const editor = makeEditor(doc(
        { type: 'heading', attrs: { level: 2 }, content: [t('Cells')] },
        { type: 'toggle', attrs: { level: 2 }, content: [
          { type: 'toggleTitle', content: [t('Cell wall')] }, { type: 'toggleBody', content: [p(t('Inside'))] },
        ] },
      ));
      const before = editor.getJSON();
      noteOptions.headingStyles = { 2: { scale: 1.75, fontFamily: 'Georgia', bold: false, italic: true, underline: true, color: '#4782C5' } };
      showHeadings();
      for (const pos of [2, 10]) {
        editor.commands.setTextSelection(pos);
        expect(toolbarState(editor)).toMatchObject({ fontFamily: 'Georgia', fontSize: '28px', color: '#4782C5' });
        expect(currentFontSize(editor)).toBe(28);
      }
      editor.commands.selectAll();
      const { html, slice } = selectionFragment(editor);
      expect(html).toContain('Georgia');
      expect(html.match(/28px/g)).toHaveLength(2);
      expect(JSON.stringify(slice)).not.toContain('Georgia');
      noteOptions.headingStyles = {};
      showHeadings();
      editor.commands.setTextSelection(2);
      expect(toolbarState(editor).fontSize).toBe('22px');
      expect(editor.getJSON()).toEqual(before);
    } finally {
      Object.assign(noteOptions, previous);
      showHeadings();
    }
  });

  it('turns the selected paragraphs into a heading and back, one step for the whole note', () => {
    const editor = makeEditor(doc(...Array.from({ length: 200 }, (_, i) => p(t(`line ${i}`)))));
    editor.commands.selectAll();
    let steps = 0;
    editor.on('transaction', ({ transaction }) => { steps += transaction.steps.length; });
    runStyleEdit(editor, tr => applyBlockType(tr, 'heading2'));
    expect(steps).toBe(1);
    expect(new Set(shape(editor))).toEqual(new Set(['h2']));
    expect(blockTypeOf(editor.state)).toBe('heading2');
    runStyleEdit(editor, tr => applyBlockType(tr, 'paragraph'));
    expect(new Set(shape(editor))).toEqual(new Set(['paragraph']));
  });

  it('replaces the rendered heading element when switching between heading levels', () => {
    const editor = makeEditor(doc(p(t('Title'))));
    editor.commands.setTextSelection(2);
    runStyleEdit(editor, tr => applyBlockType(tr, 'heading1'));
    expect(editor.view.dom.firstElementChild?.tagName).toBe('H1');
    runStyleEdit(editor, tr => applyBlockType(tr, 'heading2'));
    expect(shape(editor)).toEqual(['h2']);
    expect(editor.view.dom.firstElementChild?.tagName).toBe('H2');
    runStyleEdit(editor, tr => applyBlockType(tr, 'heading4'));
    expect(shape(editor)).toEqual(['h4']);
    expect(editor.view.dom.firstElementChild?.tagName).toBe('H4');
    editor.commands.undo();
    expect(editor.view.dom.firstElementChild?.tagName).toBe('H2');
  });

  it('clears custom inline font size when applying a heading while keeping other text styling', () => {
    const editor = makeEditor(doc(
      p({ type: 'text', text: 'Sized', marks: [{ type: 'textStyle', attrs: { fontSize: '28px', color: '#cc0000', fontFamily: 'Georgia' } }, { type: 'italic' }] }),
      p(t('Plain body')),
    ));
    editor.commands.setTextSelection(2);
    runStyleEdit(editor, tr => applyBlockType(tr, 'heading2'));
    expect(editor.view.dom.firstElementChild?.tagName).toBe('H2');
    const run = editor.state.doc.firstChild!.firstChild!;
    const style = run.marks.find(m => m.type.name === 'textStyle');
    expect(style?.attrs.fontSize).toBeNull();
    expect(style?.attrs.color).toBe('#cc0000');
    expect(style?.attrs.fontFamily).toBe('Georgia');
    expect(run.marks.some(m => m.type.name === 'italic')).toBe(true);
    // Applying a heading to text whose only textStyle attribute is fontSize removes the empty textStyle mark.
    editor.commands.setTextSelection({ from: 1, to: 6 });
    editor.commands.unsetColor();
    editor.commands.unsetFontFamily();
    editor.commands.setFontSize('32px');
    runStyleEdit(editor, tr => applyBlockType(tr, 'heading3'));
    expect(editor.view.dom.firstElementChild?.tagName).toBe('H3');
    expect(editor.state.doc.firstChild!.firstChild!.marks.some(m => m.type.name === 'textStyle')).toBe(false);
    // Switching back to Normal also clears any custom inline font size.
    editor.commands.setTextSelection({ from: 1, to: 6 });
    editor.commands.setFontSize('36px');
    runStyleEdit(editor, tr => applyBlockType(tr, 'paragraph'));
    expect(editor.view.dom.firstElementChild?.tagName).toBe('P');
    expect(editor.state.doc.firstChild!.firstChild!.marks.some(m => m.type.name === 'textStyle')).toBe(false);
  });

  it('leaves inline formula font size marks untouched when converting a line to a heading', () => {
    const previous = noteOptions.fontSize;
    noteOptions.fontSize = 14;
    try {
      const editor = makeEditor(doc(
        p(
          { type: 'text', text: 'Area ', marks: [{ type: 'textStyle', attrs: { fontSize: '28px' } }] },
          { type: 'mathInline', attrs: { latex: 'x^2' }, marks: [{ type: 'textStyle', attrs: { fontSize: '24px' } }] },
        ),
        p(t('Plain')),
      ));
      editor.commands.setTextSelection({ from: 1, to: 7 });
      runStyleEdit(editor, tr => applyBlockType(tr, 'heading1'));
      const heading = editor.state.doc.firstChild!;
      expect(heading.type.name).toBe('heading');
      expect(heading.child(0).marks.some(m => m.type.name === 'textStyle')).toBe(false);
      expect(heading.child(1).marks.find(m => m.type.name === 'textStyle')?.attrs.fontSize).toBe('24px');
      // Selecting an unstyled inline formula inside a heading reports the note's base size, not the heading scale.
      const plainFormula = makeEditor(doc({
        type: 'heading', attrs: { level: 1 },
        content: [t('Area '), { type: 'mathInline', attrs: { latex: 'x^2' } }],
      }));
      plainFormula.commands.setNodeSelection(6);
      expect(toolbarState(plainFormula).fontSize).toBe('14px');
    } finally {
      noteOptions.fontSize = previous;
    }
  });

  it('reports the scaled heading font size in toolbar state and font-size stepping', () => {
    const previous = noteOptions.fontSize;
    noteOptions.fontSize = 14;
    try {
      const editor = makeEditor(doc(
        { type: 'heading', attrs: { level: 1 }, content: [t('Big')] },
        { type: 'heading', attrs: { level: 2 }, content: [t('Medium')] },
        p(t('Body')),
      ));
      editor.commands.setTextSelection(2);
      expect(toolbarState(editor).fontSize).toBe('22px');
      expect(currentFontSize(editor)).toBe(22);
      editor.commands.setTextSelection(7);
      expect(toolbarState(editor).fontSize).toBe('19px');
      expect(currentFontSize(editor)).toBe(19);
      editor.commands.setTextSelection({ from: 1, to: editor.state.doc.content.size - 1 });
      expect(toolbarState(editor).mixedFontSize).toBe(true);
    } finally {
      noteOptions.fontSize = previous;
    }
  });

  it('wraps in a quote and takes it out again', () => {
    const editor = makeEditor(doc(p(t('said')), p(t('after'))));
    editor.commands.setTextSelection(2);
    runStyleEdit(editor, tr => applyBlockType(tr, 'quote'));
    expect(shape(editor)).toEqual(['blockquote', 'paragraph']);
    expect(blockTypeOf(editor.state)).toBe('quote');
    runStyleEdit(editor, tr => applyBlockType(tr, 'paragraph'));
    expect(shape(editor)).toEqual(['paragraph', 'paragraph']);
  });

  it('a code block keeps the lines as plain text, and gives them back as lines', () => {
    const editor = makeEditor(doc(p(t('a', 'bold'), { type: 'hardBreak' }, t('b'))));
    editor.commands.setTextSelection(2);
    runStyleEdit(editor, tr => applyBlockType(tr, 'codeBlock'));
    expect(editor.state.doc.firstChild!.type.name).toBe('codeBlock');
    expect(editor.state.doc.firstChild!.textContent).toBe('a\nb');
    runStyleEdit(editor, tr => applyBlockType(tr, 'paragraph'));
    expect(editor.state.doc.firstChild!.childCount).toBe(3);
  });

  it('leaves a list item alone where a heading is not allowed', () => {
    const editor = makeEditor(doc({ type: 'bulletList', content: [{ type: 'listItem', content: [p(t('item'))] }] }));
    editor.commands.setTextSelection(3);
    expect(runStyleEdit(editor, tr => applyBlockType(tr, 'heading1'))).toBe(false);
    expect(editor.state.doc.firstChild!.type.name).toBe('bulletList');
  });

  it('copies a divider as a --- line', () => {
    const editor = makeEditor(doc(p(t('a')), { type: 'horizontalRule' }, p(t('b'))));
    expect(clipboardText(editor.state.doc, 0, editor.state.doc.content.size)).toBe('a\r\n---\r\nb');
  });
});

describe('typed Markdown', () => {
  it('"# " makes a heading; the first undo leaves the typed text', () => {
    noteOptions.markdownShortcuts = true;
    const editor = makeEditor(doc(p()));
    editor.commands.setTextSelection(1);
    typeText(editor, '## ');
    expect(shape(editor)).toEqual(['h2']);
    editor.commands.undo();
    expect(shape(editor)).toEqual(['paragraph']);
    expect(editor.state.doc.textContent).toBe('## ');
  });

  it('"> " makes a quote, and Backspace right after takes it back', () => {
    const editor = makeEditor(doc(p()));
    editor.commands.setTextSelection(1);
    typeText(editor, '> ');
    expect(shape(editor)).toEqual(['blockquote']);
    press(editor, 'Backspace');
    expect(shape(editor)).toEqual(['paragraph']);
    expect(editor.state.doc.textContent).toBe('> ');
  });

  it('marks are made as the closing marker is typed, and typing goes on plain', () => {
    const editor = makeEditor(doc(p()));
    editor.commands.setTextSelection(1);
    typeText(editor, 'a **bold** and *it* and ~~gone~~ and `x` z');
    const runs = editor.state.doc.firstChild!.content.content.map(node => [node.text, node.marks.map(mark => mark.type.name).join()]);
    expect(runs).toEqual([['a ', ''], ['bold', 'bold'], [' and ', ''], ['it', 'italic'], [' and ', ''], ['gone', 'strike'], [' and ', ''], ['x', 'code'], [' z', '']]);
  });

  it('leaves snake_case and lone asterisks alone, and follows the setting', () => {
    const editor = makeEditor(doc(p()));
    editor.commands.setTextSelection(1);
    typeText(editor, 'snake_case_name 2*3*4');
    expect(editor.state.doc.textContent).toBe('snake_case_name 2*3*4');
    noteOptions.markdownShortcuts = false;
    const off = makeEditor(doc(p()));
    off.commands.setTextSelection(1);
    typeText(off, '# **x**');
    expect(shape(off)).toEqual(['paragraph']);
    expect(off.state.doc.textContent).toBe('# **x**');
    noteOptions.markdownShortcuts = true;
  });

  it('``` and --- with Enter make a code block and a divider', () => {
    const editor = makeEditor(doc(p()));
    editor.commands.setTextSelection(1);
    typeText(editor, '---');
    press(editor, 'Enter');
    expect(shape(editor)).toEqual(['horizontalRule', 'paragraph']);
    typeText(editor, '```');
    press(editor, 'Enter');
    expect(shape(editor)).toEqual(['horizontalRule', 'codeBlock']);
  });
});

describe('the / menu', () => {
  it('opens on "/", filters as you type and applies the chosen item as one step', () => {
    const editor = makeEditor(doc(p(t('Title'))));
    editor.commands.setTextSelection(1);
    typeText(editor, '/');
    expect(isSlashMenuOpen()).toBe(true);
    typeText(editor, 'head');
    press(editor, 'ArrowDown');
    press(editor, 'Enter');
    expect(isSlashMenuOpen()).toBe(false);
    expect(shape(editor)).toEqual(['h2']);
    expect(editor.state.doc.textContent).toBe('Title');
  });

  it('does not open inside a word, and closes on Escape', () => {
    const editor = makeEditor(doc(p(t('a'))));
    editor.commands.setTextSelection(2);
    typeText(editor, '/');
    expect(isSlashMenuOpen()).toBe(false);
    typeText(editor, ' /');
    expect(isSlashMenuOpen()).toBe(true);
    press(editor, 'Escape');
    expect(isSlashMenuOpen()).toBe(false);
    expect(editor.state.doc.textContent).toBe('a/ /');
  });
});
