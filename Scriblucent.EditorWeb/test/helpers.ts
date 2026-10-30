import { Editor, type JSONContent } from '@tiptap/core';
import { NoteRuleSettings, noteExtensions } from '../src/extensions';

export function makeEditor(content: JSONContent | string): Editor {
  const element = document.createElement('div');
  document.body.appendChild(element);
  return new Editor({ element, content, extensions: noteExtensions(), enableInputRules: false, enablePasteRules: [...NoteRuleSettings.enablePasteRules] });
}

export const p = (...content: JSONContent[]): JSONContent => ({ type: 'paragraph', content: content.length ? content : undefined });
type Mark = { type: string; attrs?: Record<string, unknown> };
export const t = (text: string, ...marks: (string | Mark)[]): JSONContent =>
  ({ type: 'text', text, marks: marks.length ? marks.map(mark => (typeof mark === 'string' ? { type: mark } : mark)) : undefined });
export const doc = (...content: JSONContent[]): JSONContent => ({ type: 'doc', content });

/** Presses a key through the editor's keymaps, as ProseMirror's keydown handling does. */
export function press(editor: Editor, key: string, init: KeyboardEventInit = {}): boolean {
  const event = new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true, ...init });
  return editor.view.someProp('handleKeyDown', handler => handler(editor.view, event)) ?? false;
}
