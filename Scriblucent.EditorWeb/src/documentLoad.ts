import type { Editor, JSONContent } from '@tiptap/core';
import { EditorState, Selection } from '@tiptap/pm/state';
import { validatedDocument } from './documentValidation';
import { clearFind } from './find';
import { resetPictureInteractions } from './images';
import { resetSpelling } from './spell';

/** Keep the prepared editor/schema/view, but install a completely clean document state.
 * EditorState.create also recreates plugin views, clearing caret, wrap and slash-menu caches. */
export function loadDocument(editor: Editor, content: JSONContent) {
  // Validate before touching the previous document: unsupported content must never erase it.
  const doc = validatedDocument(editor.schema, content);
  resetPictureInteractions(editor);
  clearFind();
  resetSpelling(editor, false);
  editor.storage.formattingUndoSteps.closeNext = false;
  editor.view.updateState(EditorState.create({
    schema: editor.schema, doc, plugins: editor.state.plugins, selection: Selection.atStart(doc),
  }));
}
