import { Extension, type Editor, type JSONContent } from '@tiptap/core';
import { Fragment, type Node as PMNode } from '@tiptap/pm/model';
import { EditorState, NodeSelection, Plugin, Selection } from '@tiptap/pm/state';
import { validatedDocument } from './documentValidation';
import { clearFind } from './find';
import { noteOptions } from './options';
import { givenFont, showNoteFont } from './noteFont';
import { resetPictureInteractions } from './pictureView';
import { resetSpelling } from './spell';

/** Keep the prepared editor/schema/view, but install a completely clean document state.
 * EditorState.create also recreates plugin views, clearing caret, wrap and slash-menu caches. */
export function loadDocument(editor: Editor, content: JSONContent, beforeInstall?: () => void) {
  // Validate before touching the previous document: unsupported content must never erase it.
  const doc = validatedDocument(editor.schema, content);
  resetPictureInteractions(editor);
  clearFind();
  resetSpelling(editor, false);
  editor.storage.formattingUndoSteps.closeNext = false;
  const selection = Selection.atStart(doc);
  const block = selection.$from.parent;
  const storedMarks = block.content.size === 0 && block.attrs.emptyMarks
    ? block.attrs.emptyMarks.map((mark: unknown) => editor.schema.markFromJSON(mark)) : null;
  beforeInstall?.();
  showNoteFont(givenFont(doc));
  editor.view.updateState(EditorState.create({ schema: editor.schema, doc, plugins: editor.state.plugins, selection, storedMarks }));
}

declare module '@tiptap/core' {
  interface Storage { partialNote: { shown: boolean } }
}

/** While only the start of a note is shown nothing changes it, whatever asks: the rest arrives as it
 * is stored, so a change made before would be lost. Nor does anything change a note shown to be read: its
 * words can be chosen, but no picture, file or formula, whose controls would come with that. */
export const PartialNote = Extension.create<object, { shown: boolean }>({
  name: 'partialNote',
  addStorage: () => ({ shown: false }),
  addProseMirrorPlugins() {
    return [new Plugin({
      filterTransaction: tr => !(tr.docChanged && (this.storage.shown || noteOptions.readOnly && !tr.getMeta('noteLoad')))
        && !(noteOptions.readOnly && tr.selection instanceof NodeSelection),
      props: { handleDOMEvents: { dragstart: (_view, event) => { if (noteOptions.readOnly) event.preventDefault(); return noteOptions.readOnly; } } },
    })];
  },
});

const StepMs = 40;
const FirstStep = 900;

/** Runs soon, after the page has drawn and answered input. A hidden page draws nothing and its
 * timers wait a second each, so there it is simply the next task. */
export function nextTurn(action: () => void) {
  let done = false, frame = 0;
  const run = () => { if (done) return; cancel(); action(); };
  const cancel = () => { done = true; cancelAnimationFrame(frame); document.removeEventListener('visibilitychange', hidden); };
  const task = () => { const { port1, port2 } = new MessageChannel(); port1.onmessage = () => { port1.close(); run(); }; port2.postMessage(0); };
  const hidden = () => { if (document.visibilityState === 'hidden') task(); };
  document.addEventListener('visibilitychange', hidden);
  // A frame's callback runs before the frame is drawn; the task it leaves, after.
  if (document.visibilityState === 'hidden') task(); else frame = requestAnimationFrame(task);
  return cancel;
}

/**
 * Puts the rest of a note behind its first blocks, which are on the screen already. All at once,
 * 17,000 lines hold the page for most of a second; in steps it scrolls and redraws meanwhile. The
 * blocks shown stay as they are: their elements are kept, and so are the scroll and the caret.
 */
export function growDocument(editor: Editor, doc: PMNode, finished: () => void, failed: (error: unknown) => void) {
  const blocks: PMNode[] = [];
  doc.forEach(block => blocks.push(block));
  let shown = editor.state.doc.childCount, size = FirstStep, cancel = () => {};
  const step = () => {
    try {
      if (editor.isDestroyed) return;
      const began = performance.now(), { view } = editor, { schema, plugins, selection, storedMarks } = view.state;
      shown = Math.min(blocks.length, shown + size);
      const part = shown === blocks.length ? doc : doc.copy(Fragment.fromArray(blocks.slice(0, shown)));
      const same = selection.to <= part.content.size ? Selection.fromJSON(part, selection.toJSON()) : Selection.atStart(part);
      view.updateState(EditorState.create({ schema, doc: part, plugins, selection: same, storedMarks }));
      // What follows goes over the whole note once more: it waits until these blocks are drawn.
      if (shown === blocks.length) { cancel = nextTurn(finished); return; }
      void view.dom.offsetHeight; // the new blocks' layout belongs to this step's time
      size = Math.round(Math.min(6000, Math.max(200, size * StepMs / Math.max(1, performance.now() - began))));
      cancel = nextTurn(step);
    } catch (error) { failed(error); }
  };
  cancel = nextTurn(step);
  return () => cancel();
}
