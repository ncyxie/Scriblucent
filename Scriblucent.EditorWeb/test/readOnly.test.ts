import { NodeSelection, TextSelection } from '@tiptap/pm/state';
import { afterEach, describe, expect, it } from 'vitest';
import { noteOptions } from '../src/options';
import { doc, makeEditor, p, t } from './helpers';

const picture = { type: 'image', attrs: { mediaId: '127ad7cf-f9c9-4a46-9f3a-7e6bd9cd861a', src: 'picture.png', width: 200, height: 150 } };
const file = { type: 'attachment', attrs: { mediaId: 'a', src: 'a.mp3', name: 'a.mp3', size: 10, mime: 'audio/mpeg' } };

function shown(readOnly: boolean) {
  noteOptions.readOnly = readOnly;
  const editor = makeEditor(doc(p(t('Text')), p(picture), file));
  editor.setEditable(!readOnly, false);
  return editor;
}
const pressOn = (on: Element) => on.dispatchEvent(new MouseEvent('pointerdown', { bubbles: true, cancelable: true, button: 0 }));

describe('a note shown to be read', () => {
  afterEach(() => { noteOptions.readOnly = false; document.body.replaceChildren(); });

  it.each([[false, true], [true, false]])('read only %s: a picture pressed on is chosen %s', (readOnly, chosen) => {
    const editor = shown(readOnly);
    pressOn(editor.view.dom.querySelector('.picture-box')!);
    expect(editor.state.selection instanceof NodeSelection).toBe(chosen);
    expect(!!editor.view.dom.querySelector('.picture-selected')).toBe(chosen);
    editor.destroy();
  });

  it.each([[false, true], [true, false]])('read only %s: a file clicked on is chosen %s', (readOnly, chosen) => {
    const editor = shown(readOnly);
    editor.view.dom.querySelector<HTMLElement>('.note-attachment')!.click();
    expect(editor.state.selection instanceof NodeSelection).toBe(chosen);
    editor.destroy();
  });

  it('lets nothing be dragged, and its words be chosen', () => {
    const editor = shown(true);
    const drag = new MouseEvent('dragstart', { bubbles: true, cancelable: true });
    editor.view.dom.querySelector('.note-attachment')!.dispatchEvent(drag);
    expect(drag.defaultPrevented).toBe(true);
    editor.view.dispatch(editor.state.tr.setSelection(TextSelection.create(editor.state.doc, 1, 5)));
    expect(editor.state.selection.to).toBe(5);
    editor.destroy();
  });
});
