import type { Editor } from '@tiptap/core';
import type { Mark } from '@tiptap/pm/model';
import { redoDepth, undoDepth } from '@tiptap/pm/history';
import { imageState } from './pictures';
import { noteOptions } from './options';
import { listState } from './lists';
import { blockTypeOf } from './styles';
import { effectiveBold, tableState } from './tables';

const ToggleMarks = ['bold', 'italic', 'underline', 'strike', 'subscript', 'superscript'] as const;
const SelectionTextLimit = 160;

export interface ToolbarState {
  [key: string]: unknown;
  bold: boolean; italic: boolean; underline: boolean; strike: boolean; subscript: boolean; superscript: boolean;
  fontFamily: string | null; fontSize: string | null; mixedFontFamily: boolean; mixedFontSize: boolean; lineSpacing: number;
  color: string | null; highlight: string | null; hasFormatting: boolean;
  align: string | null; list: string | null; inTable: boolean; linkHref: string | null;
  empty: boolean; docEmpty: boolean; selectionText: string | null; canUndo: boolean; canRedo: boolean;
  hasList: boolean; listStyle: string | null; mixedList: boolean; allChecklist: boolean; canIndent: boolean;
  numbered: boolean; canRestart: boolean; canContinue: boolean; currentNumber: number | null;
  blockType: string | null;
}

/**
 * Toolbar state in one pass over the selection, stopping as soon as nothing more can change
 * (a select-all on a long note must not walk the document once per toolbar field).
 */
export function toolbarState(editor: Editor): ToolbarState {
  const state = editor.state;
  const { selection, doc } = state;
  const { from, to, empty, $from } = selection;
  const all: Record<string, boolean> = Object.fromEntries(ToggleMarks.map(name => [name, true]));
  let family: string | null | undefined;
  let size: string | null | undefined;
  let mixedFamily = false;
  let mixedSize = false;
  let color: string | null = null;
  let highlight: string | null = null;
  let hasFormatting = false;
  let seen = false;

  const take = (marks: readonly Mark[], pos = from) => {
    const names = new Set(marks.map(mark => mark.type.name));
    if (effectiveBold(state, marks, pos)) names.add('bold'); else names.delete('bold');
    for (const name of ToggleMarks) if (!names.has(name)) all[name] = false;
    const style = marks.find(mark => mark.type.name === 'textStyle')?.attrs;
    const nextFamily = (style?.fontFamily as string | undefined) ?? null;
    const nextSize = (style?.fontSize as string | undefined) ?? null;
    if (family === undefined) family = nextFamily; else if (family !== nextFamily) mixedFamily = true;
    if (size === undefined) size = nextSize; else if (size !== nextSize) mixedSize = true;
    if (!seen) {
      color = (style?.color as string | undefined) ?? null;
      highlight = (marks.find(mark => mark.type.name === 'highlight')?.attrs.color as string | undefined) ?? null;
    }
    if (marks.some(mark => mark.type.name !== 'link')) hasFormatting = true;
    seen = true;
  };

  if (empty) {
    take(state.storedMarks ?? $from.marks());
  } else {
    doc.nodesBetween(from, to, (node, pos) => {
      if (mixedFamily && mixedSize && hasFormatting && ToggleMarks.every(name => !all[name])) return false;
      if (node.isText) take(node.marks, pos);
      return true;
    });
    if (!seen) take($from.marks());
  }

  const paragraph = $from.parent;
  let list: string | null = null;
  let inTable = false;
  for (let depth = $from.depth; depth > 0; depth--) {
    const name = $from.node(depth).type.name;
    if (!list && (name === 'bulletList' || name === 'orderedList' || name === 'taskList')) list = name;
    if (name === 'table') inTable = true;
  }
  const align = (paragraph.attrs.textAlign as string | null) ?? null;
  if (align && align !== 'left') hasFormatting = true;

  let selectionText: string | null = null;
  if (!empty && to - from <= SelectionTextLimit * 4) {
    const text = doc.textBetween(from, to, '\n', ' ').trim();
    if (text.length > 0 && text.length <= SelectionTextLimit && !/[\r\n]/.test(text)) selectionText = text;
  }

  return {
    bold: all.bold, italic: all.italic, underline: all.underline, strike: all.strike,
    subscript: all.subscript, superscript: all.superscript,
    fontFamily: mixedFamily ? null : family ?? null, fontSize: mixedSize ? null : size ?? null,
    mixedFontFamily: mixedFamily, mixedFontSize: mixedSize,
    lineSpacing: (paragraph.attrs.lineHeight as number | null | undefined) ?? noteOptions.lineSpacingMultiplier,
    color, highlight, hasFormatting, align, list, inTable, image: imageState(editor),
    linkHref: (editor.getAttributes('link').href as string | undefined) ?? null,
    empty, selectionText,
    docEmpty: doc.childCount === 1 && doc.firstChild!.isTextblock && doc.firstChild!.content.size === 0,
    canUndo: undoDepth(state) > 0, canRedo: redoDepth(state) > 0,
    ...listState(state),
    table: tableState(state),
    blockType: blockTypeOf(state),
  };
}
