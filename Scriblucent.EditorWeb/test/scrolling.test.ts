import { afterEach, describe, expect, it, vi } from 'vitest';
import { TextSelection } from '@tiptap/pm/state';
import { restingTextInput } from '../src/textInput';
import { smoothWheel } from '../src/wheel';
import { clipboardText } from '../src/text';
import { fragmentSlice } from '../src/clipboard';
import { freshImageSlice } from '../src/pictures';
import { doc, makeEditor, p, t } from './helpers';

afterEach(() => { vi.useRealTimers(); document.body.innerHTML = ''; });

function focused() {
  const editor = makeEditor(doc(p(t('one')), p(t('two'))));
  editor.view.focus();
  editor.commands.setTextSelection(3);
  return editor;
}

describe('the browser\'s caret while the note scrolls', () => {
  it('lies beside the note and is back, where it was, before a key', () => {
    const editor = focused(), input = restingTextInput(() => editor.view, editor.view.dom.parentElement!);
    expect(getSelection()!.rangeCount).toBe(1);
    input.rest();
    expect(editor.view.dom.contains(getSelection()!.anchorNode)).toBe(false);
    expect(getSelection()!.rangeCount).toBe(1);
    expect(editor.state.selection.from).toBe(3);
    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'x' }));
    expect(getSelection()!.anchorOffset).toBe(2);
    expect(editor.view.dom.contains(getSelection()!.anchorNode)).toBe(true);
  });

  it('stays for a note without the keyboard', () => {
    const editor = focused(), input = restingTextInput(() => editor.view, editor.view.dom.parentElement!);
    (document.activeElement as HTMLElement).blur();
    input.rest();
    expect(getSelection()!.anchorNode?.parentElement?.className).not.toBe('caret-rest');
  });
});

describe('chosen text while the note scrolls', () => {
  /** A note of 100 lines, 20 px each, in a view 100 px high; the lines know where they are. */
  function long() {
    const editor = makeEditor(doc(...Array.from({ length: 100 }, (_, i) => p(t(`line ${i}`)))));
    const scroller = editor.view.dom.parentElement!;
    Object.defineProperty(scroller, 'clientHeight', { value: 100 });
    scroller.getBoundingClientRect = () => ({ top: 0, bottom: 100 } as DOMRect);
    [...editor.view.dom.children].forEach((line, i) => { line.getBoundingClientRect = () => ({ top: i * 20 - scroller.scrollTop, bottom: i * 20 + 20 - scroller.scrollTop } as DOMRect); });
    editor.view.focus();
    const scroll = (top: number) => { scroller.scrollTop = top; scroller.dispatchEvent(new Event('scroll')); };
    return { editor, input: restingTextInput(() => editor.view, scroller), scroll };
  }
  const lines = () => getSelection()!.toString().match(/line \d+/g)?.map(line => +line.slice(5)) ?? [];
  const wake = () => document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Shift' }));

  it('is held around the view only, follows it, and is whole again before a key', () => {
    const { editor, input, scroll } = long();
    editor.commands.selectAll();
    const whole = editor.state.selection.toJSON();
    scroll(1000);
    input.rest();
    expect(lines()[0]).toBeGreaterThan(30); expect(lines()[0]).toBeLessThanOrEqual(35);
    expect(lines().at(-1)).toBeGreaterThanOrEqual(69); expect(lines().at(-1)).toBeLessThan(75);
    scroll(0);
    expect(lines()[0]).toBe(0); expect(lines().at(-1)).toBeLessThan(25);
    document.dispatchEvent(new Event('selectionchange'));
    expect(editor.state.selection.toJSON()).toEqual(whole);
    wake();
    expect(lines()).toHaveLength(100);
    document.dispatchEvent(new Event('selectionchange'));
    expect(editor.state.selection.toJSON()).toEqual(whole);
  });

  it('keeps its direction, and its own ends where they are near', () => {
    const { editor, input } = long();
    const { doc: note } = editor.state, end = note.child(0).nodeSize + 3;
    editor.view.dispatch(editor.state.tr.setSelection(TextSelection.create(note, end, 2)));
    input.rest();
    expect(getSelection()!.toString()).toContain('ine 0');
    expect(getSelection()!.focusNode!.textContent).toBe('line 0'); expect(getSelection()!.focusOffset).toBe(1);
    editor.view.dispatch(editor.state.tr.setSelection(TextSelection.create(editor.state.doc, note.content.size - 1, 2)));
    wake(); input.rest();
    expect(getSelection()!.focusOffset).toBe(1);
    expect(lines().at(-1)).toBeLessThan(25);
  });

  it('leaves the note while none of it is near, and returns with it', () => {
    const { editor, input, scroll } = long();
    editor.commands.setTextSelection({ from: 1, to: 5 });
    scroll(1500);
    input.rest();
    expect(editor.view.dom.contains(getSelection()!.anchorNode)).toBe(false);
    scroll(0);
    expect(getSelection()!.toString()).toBe('line');
  });

  it('is left alone while the mouse is choosing it', () => {
    const { editor, input } = long();
    editor.commands.selectAll();
    editor.view.dom.dispatchEvent(new Event('pointerdown', { bubbles: true }));
    input.rest();
    expect(lines()).toHaveLength(100);
    document.dispatchEvent(new Event('pointerup'));
    input.rest();
    expect(lines().length).toBeLessThan(30);
  });
});

describe('the cover over moving text', () => {
  const scroller = () => {
    const element = document.createElement('div');
    for (const [name, value] of Object.entries({ clientHeight: 400, clientWidth: 600, scrollHeight: 4000, scrollWidth: 600 })) Object.defineProperty(element, name, { value });
    document.body.append(element);
    return element;
  };
  const cover = () => document.querySelector<HTMLElement>('.wheel-cover');
  const turn = (element: Element, init: WheelEventInit = {}) => element.dispatchEvent(new WheelEvent('wheel', { deltaY: 100, bubbles: true, cancelable: true, ...init }));

  it('lies there only while the wheel moves the text, and lets a press through', () => {
    const element = scroller(), reset = smoothWheel(element);
    expect(cover()!.style.pointerEvents).toBe('none');
    turn(element);
    expect(cover()!.style.pointerEvents).toBe('auto');
    cover()!.dispatchEvent(new Event('pointerdown'));
    expect(cover()).toBeNull();
    reset();
    turn(element);
    expect(cover()!.style.pointerEvents).toBe('auto');
    reset();
    expect(cover()!.style.pointerEvents).toBe('none');
  });
});

describe('copying and pasting', () => {
  it('copies from a later cell of a table to below it', () => {
    const cell = (text: string) => ({ type: 'tableCell', content: [p(t(text))] });
    const editor = makeEditor(doc({ type: 'table', content: [{ type: 'tableRow', content: [cell('first'), cell('second')] }] }, p(t('below'))));
    let from = 0;
    editor.state.doc.descendants((node, pos) => { if (node.text === 'second') from = pos; });
    expect(clipboardText(editor.state.doc, from, editor.state.doc.content.size)).toBe('\tsecond\r\nbelow');
  });

  it('keeps a fragment\'s open ends, and leaves one without pictures as it is', () => {
    const editor = makeEditor(doc(p()));
    const slice = fragmentSlice(editor, { content: [p(t('one')), p(t('two'))], openStart: 1, openEnd: 1 });
    expect([slice.openStart, slice.openEnd, slice.content.childCount]).toEqual([1, 1, 2]);
    expect(freshImageSlice(slice)).toBe(slice);
  });
});
