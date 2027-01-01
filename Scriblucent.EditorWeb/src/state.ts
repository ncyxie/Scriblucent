import type { Editor } from '@tiptap/core';
import type { Mark, Node as PMNode } from '@tiptap/pm/model';
import { redoDepth, undoDepth } from '@tiptap/pm/history';
import { imageState } from './pictures';
import { noteOptions } from './options';
import { listState } from './lists';
import { blockTypeOf } from './styles';
import { effectiveBold, tableState } from './tables';
import { HeadingScale } from './textBlocks';

function headingScale(block: PMNode | null | undefined, parent?: PMNode | null): number {
  if (!block) return 1;
  if (block.type.name === 'heading') return HeadingScale[block.attrs.level - 1] ?? 1;
  if (block.type.name === 'toggleTitle' && parent?.type.name === 'toggle' && parent.attrs.level > 0)
    return HeadingScale[parent.attrs.level - 1] ?? 1;
  return 1;
}

const ToggleMarks = ['bold', 'italic', 'underline', 'strike', 'subscript', 'superscript'] as const;
const SelectionTextLimit = 160;

export interface ToolbarState {
  [key: string]: unknown;
  bold: boolean; italic: boolean; underline: boolean; strike: boolean; subscript: boolean; superscript: boolean;
  fontFamily: string | null; fontSize: string | null; mixedFontFamily: boolean; mixedFontSize: boolean; formulaOnly: boolean; blockFormulaOnly: boolean; lineSpacing: number;
  color: string | null; highlight: string | null; hasFormatting: boolean;
  align: string | null; list: string | null; inTable: boolean; linkHref: string | null;
  empty: boolean; selectionText: string | null; canUndo: boolean; canRedo: boolean;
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
  let hasText = false;
  let hasInlineFormula = false;
  let hasBlockFormula = false;

  const takeSize = (nextSize: string) => {
    if (size === undefined) size = nextSize; else if (size !== nextSize) mixedSize = true;
  };

  const effectiveSize = (style: Record<string, unknown> | undefined, scale: number) =>
    (style?.fontSize as string | undefined) ?? `${scale === 1 ? noteOptions.fontSize : Math.round(noteOptions.fontSize * scale)}px`;

  const take = (marks: readonly Mark[], pos = from, scale = 1) => {
    const names = new Set(marks.map(mark => mark.type.name));
    if (effectiveBold(state, marks, pos)) names.add('bold'); else names.delete('bold');
    for (const name of ToggleMarks) if (!names.has(name)) all[name] = false;
    const style = marks.find(mark => mark.type.name === 'textStyle')?.attrs;
    const nextFamily = (style?.fontFamily as string | undefined) ?? noteOptions.fontFamily;
    const nextSize = effectiveSize(style, scale);
    if (family === undefined) family = nextFamily; else if (family !== nextFamily) mixedFamily = true;
    takeSize(nextSize);
    if (!seen) {
      color = (style?.color as string | undefined) ?? null;
      highlight = (marks.find(mark => mark.type.name === 'highlight')?.attrs.color as string | undefined) ?? null;
    }
    if (marks.some(mark => mark.type.name !== 'link')) hasFormatting = true;
    seen = true;
  };

  if (empty) {
    take(state.storedMarks ?? $from.marks(), from, headingScale($from.parent, $from.depth > 1 ? $from.node(-1) : null));
  } else {
    doc.nodesBetween(from, to, (node, pos, parent) => {
      if (hasText && mixedFamily && mixedSize && hasFormatting && ToggleMarks.every(name => !all[name])) return false;
      if (node.isText) {
        hasText = true;
        const scale = headingScale(parent, parent?.type.name === 'toggleTitle' ? doc.resolve(pos).node(-1) : null);
        take(node.marks, pos, scale);
      }
      else if (node.type.name === 'mathInline' && pos >= from && pos + node.nodeSize <= to) {
        const style = node.marks.find(mark => mark.type.name === 'textStyle')?.attrs;
        takeSize((style?.fontSize as string | undefined) ?? `${noteOptions.fontSize}px`);
        if (!seen && !hasInlineFormula) {
          color = (style?.color as string | undefined) ?? null;
          highlight = (node.marks.find(mark => mark.type.name === 'highlight')?.attrs.color as string | undefined) ?? null;
        }
        hasInlineFormula = true;
        if (node.marks.some(mark => mark.type.name !== 'link')) hasFormatting = true;
      } else if (node.type.name === 'mathBlock' && pos >= from && pos + node.nodeSize <= to) {
        hasBlockFormula = true;
        const blockSize = node.attrs.fontSize as string | null | undefined;
        takeSize(blockSize ?? `${noteOptions.fontSize}px`);
        if (blockSize) hasFormatting = true;
      }
      return true;
    });
    if (!seen && !hasInlineFormula && !hasBlockFormula)
      take($from.marks(), from, headingScale($from.parent, $from.depth > 1 ? $from.node(-1) : null));
    else if (!seen) for (const name of ToggleMarks) all[name] = false;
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
    formulaOnly: !empty && (hasInlineFormula || hasBlockFormula) && !hasText,
    blockFormulaOnly: !empty && hasBlockFormula && !hasInlineFormula && !hasText,
    lineSpacing: (paragraph.attrs.lineHeight as number | null | undefined) ?? noteOptions.lineSpacingMultiplier,
    color, highlight, hasFormatting, align, list, inTable, image: imageState(editor),
    linkHref: (editor.getAttributes('link').href as string | undefined) ?? null,
    empty, selectionText,
    canUndo: undoDepth(state) > 0, canRedo: redoDepth(state) > 0,
    ...listState(state),
    table: tableState(state),
    blockType: blockTypeOf(state),
  };
}
