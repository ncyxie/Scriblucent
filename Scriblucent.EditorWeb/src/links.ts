import { getMarkRange, type Editor } from '@tiptap/core';
import type { Mark } from '@tiptap/pm/model';
import { TextSelection } from '@tiptap/pm/state';
import { FormattingStep } from './paragraphs';

/** Schemes a link may use: the app opens nothing else (OnWebEditorLink). */
const AllowedSchemes = ['http', 'https', 'mailto', 'scriblucent-note'];

export function isAllowedLink(url: string, defaultValidate: (url: string) => boolean): boolean {
  const scheme = /^([a-z][a-z0-9+.-]*):/i.exec(url.trim())?.[1]?.toLowerCase();
  return scheme ? AllowedSchemes.includes(scheme) : defaultValidate(url);
}

const leafText = () => ' ';

/**
 * Inserts or changes a link from the link dialog (InsertOrReplaceHyperlink): when the label is
 * the selected text of one paragraph the selected runs keep their formatting and become the
 * link; otherwise the label replaces the selection with the formatting of its first character
 * (but not its colour, which the link's own replaces). One undo step; the caret ends after it.
 */
export function setLink(editor: Editor, href: string, label: string): boolean {
  const { state } = editor;
  const { from, to, empty, $from, $to } = state.selection;
  const linkType = state.schema.marks.link;
  if (!linkType || !href) return false;
  const link = linkType.create({ href });
  const tr = state.tr;
  const selected = empty ? '' : state.doc.textBetween(from, to, '\n', leafText);
  if (!empty && label === selected && $from.sameParent($to)) {
    tr.removeMark(from, to, linkType).addMark(from, to, link);
    tr.setSelection(TextSelection.create(tr.doc, to));
  } else {
    const source = empty ? (state.storedMarks ?? $from.marks()) : state.doc.nodeAt(from)?.marks ?? $from.marks();
    const marks: Mark[] = source
      .filter(mark => mark.type !== linkType)
      .map(mark => (mark.type.name === 'textStyle' && mark.attrs.color ? mark.type.create({ ...mark.attrs, color: null }) : mark));
    const text = label || href;
    tr.replaceWith(from, to, state.schema.text(text, [...marks, link]));
    tr.setSelection(TextSelection.create(tr.doc, from + text.length));
  }
  tr.removeStoredMark(linkType);
  editor.view.dispatch(tr.setMeta(FormattingStep, true).scrollIntoView());
  editor.view.focus();
  return true;
}

/** The link at the caret or selection, selected whole (for editing it in the dialog). */
export function selectLink(editor: Editor): { href: string; text: string } | null {
  const { state } = editor;
  const linkType = state.schema.marks.link;
  const { $from } = state.selection;
  const range = getMarkRange($from, linkType) ?? (state.selection.empty ? null : getMarkRange(state.doc.resolve($from.pos + 1), linkType));
  if (!range) return null;
  const mark = state.doc.nodeAt(range.from)?.marks.find(candidate => candidate.type === linkType);
  if (!mark) return null;
  editor.view.dispatch(state.tr.setSelection(TextSelection.create(state.doc, range.from, range.to)));
  return { href: String(mark.attrs.href ?? ''), text: state.doc.textBetween(range.from, range.to, '\n', leafText) };
}

/** Removes the link at the caret (its whole text) or the links in the selection. */
export function removeLink(editor: Editor): boolean {
  const { state } = editor;
  const linkType = state.schema.marks.link;
  const { from, to, empty, $from } = state.selection;
  const range = empty ? getMarkRange($from, linkType) : { from, to };
  if (!range) return false;
  editor.view.dispatch(state.tr.removeMark(range.from, range.to, linkType).setMeta(FormattingStep, true));
  return true;
}
