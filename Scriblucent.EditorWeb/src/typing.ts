import type { EditorView } from '@tiptap/pm/view';

/** What the keyboard put into the note since it was last asked, for the statistics: a word counts when a space or Enter ends it. */
export function typedCounter(view: () => EditorView | undefined) {
  let characters = 0, words = 0, inWord = false;
  const typed = (text: string) => {
    for (const character of text) {
      if (character.trim()) inWord = true;
      else if (inWord) { words++; inWord = false; }
    }
    characters += text.length;
  };
  const here = (event: Event) => {
    const current = view();
    return !event.defaultPrevented && !!current?.editable && current.dom.contains(event.target as Node);
  };
  // Not 'beforeinput': the note writes some keys itself, and those never get there.
  document.addEventListener('keydown', event => {
    if (event.isComposing || event.metaKey || !here(event)) return;
    if (event.key === 'Enter') { if (inWord) { words++; inWord = false; } }
    // Ctrl and Alt together are AltGr, which writes letters.
    else if (event.key.length === 1 && event.ctrlKey === event.altKey) typed(event.key);
  }, true);
  document.addEventListener('compositionend', event => { if (here(event)) typed(event.data); }, true);
  return () => {
    const since = { typedCharacters: characters, typedWords: words };
    characters = words = 0;
    return since;
  };
}
