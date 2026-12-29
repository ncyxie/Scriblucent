import { afterEach, describe, expect, it } from 'vitest';
import type { Editor } from '@tiptap/core';
import { typedCounter } from '../src/typing';
import { doc, makeEditor, p, t } from './helpers';

let editor: Editor;
const typed = typedCounter(() => editor?.view);
const key = (name: string, init: KeyboardEventInit = {}, on: Element = editor.view.dom) =>
  on.dispatchEvent(new KeyboardEvent('keydown', { key: name, bubbles: true, cancelable: true, ...init }));
const type = (text: string) => { for (const character of text) key(character); };

describe('what is typed is counted', () => {
  afterEach(() => { typed(); editor.destroy(); document.body.replaceChildren(); });

  it('by letters and by words that ended, and only since it was last asked', () => {
    editor = makeEditor(doc(p(t('Text'))));
    type('ąžuolas  yra'); key('Enter'); key('Enter');
    expect(typed()).toEqual({ typedCharacters: 12, typedWords: 2 });
    expect(typed()).toEqual({ typedCharacters: 0, typedWords: 0 });
  });

  it('with AltGr and composed letters, not with shortcuts and other keys', () => {
    editor = makeEditor(doc(p(t('Text'))));
    key('ą', { ctrlKey: true, altKey: true }); key('b', { ctrlKey: true }); key('x', { altKey: true }); key('Backspace'); key('Dead');
    key('n', { isComposing: true }); editor.view.dom.dispatchEvent(Object.assign(new Event('compositionend', { bubbles: true }), { data: 'né ' }));
    expect(typed()).toEqual({ typedCharacters: 4, typedWords: 1 });
  });

  it('not beside the note, nor in one shown to be read', () => {
    editor = makeEditor(doc(p(t('Text'))));
    key('a', {}, document.body.appendChild(document.createElement('input')));
    editor.setEditable(false, false); type('abc ');
    expect(typed()).toEqual({ typedCharacters: 0, typedWords: 0 });
  });
});
