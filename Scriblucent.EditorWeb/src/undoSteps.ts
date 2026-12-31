import { Extension } from '@tiptap/core';
import { closeHistory } from '@tiptap/pm/history';
import type { Transaction } from '@tiptap/pm/state';
import { AddMarkStep, AddNodeMarkStep, AttrStep, RemoveMarkStep, RemoveNodeMarkStep, ReplaceAroundStep } from '@tiptap/pm/transform';
import { FormatStep } from './bulkFormat';
import { NoteFontStep } from './noteFont';
import { FormattingStep, sameStructure } from './paragraphs';

declare module '@tiptap/core' {
  interface Storage { formattingUndoSteps: { closeNext: boolean } }
}

const markOrAttr = (step: unknown) =>
  step instanceof FormatStep || step instanceof AddMarkStep || step instanceof RemoveMarkStep || step instanceof AttrStep || step instanceof NoteFontStep
  || step instanceof AddNodeMarkStep || step instanceof RemoveNodeMarkStep;

/** Formatting, alignment, spacing, indent and list edits, as opposed to typing. */
function isFormatting(tr: Transaction): boolean {
  if (tr.getMeta(FormattingStep)) return true;
  if (!tr.docChanged) return false;
  if (tr.steps.every(markOrAttr)) return true;
  // A markup change (alignment, a paragraph attribute) is a replace around unchanged content.
  return tr.steps.every(step => markOrAttr(step) || step instanceof ReplaceAroundStep) && sameStructure(tr.before, tr.doc);
}

/**
 * Formatting is its own undo step, as in the old editor: it never merges with the typing before
 * it or after it (the history otherwise joins adjacent changes made within its group delay, so
 * one Ctrl+Z took back both a spacing change and the line typed after it).
 *
 * Only transactions the editor dispatches are looked at: the fix-ups plugins append to them
 * (renumbering, table repair) stay in the same undo step as the change that caused them.
 */
export const FormattingUndoSteps = Extension.create<object, { closeNext: boolean }>({
  name: 'formattingUndoSteps',
  addStorage: () => ({ closeNext: false }),
  dispatchTransaction({ transaction, next }) {
    const formatting = isFormatting(transaction);
    if (formatting || (this.storage.closeNext && transaction.docChanged)) closeHistory(transaction);
    if (transaction.docChanged) this.storage.closeNext = formatting;
    next(transaction);
  },
});
