import { Extension } from '@tiptap/core';
import { closeHistory } from '@tiptap/pm/history';
import { Plugin, type Transaction } from '@tiptap/pm/state';
import { AddMarkStep, AddNodeMarkStep, AttrStep, RemoveMarkStep, RemoveNodeMarkStep, ReplaceAroundStep } from '@tiptap/pm/transform';
import { FormattingStep, sameStructure } from './paragraphs';

const markOrAttr = (step: unknown) =>
  step instanceof AddMarkStep || step instanceof RemoveMarkStep || step instanceof AttrStep
  || step instanceof AddNodeMarkStep || step instanceof RemoveNodeMarkStep;

/** Formatting, alignment, spacing and indent, as opposed to typing. */
function isFormatting(tr: Transaction): boolean {
  if (tr.getMeta(FormattingStep)) return true;
  if (!tr.docChanged || tr.getMeta('appendedTransaction')) return false;
  if (tr.steps.every(markOrAttr)) return true;
  // A markup change (alignment, a paragraph attribute) is a replace around unchanged content.
  return tr.steps.every(step => markOrAttr(step) || step instanceof ReplaceAroundStep) && sameStructure(tr.before, tr.doc);
}

/**
 * Formatting is its own undo step, as in the old editor: it never merges with the typing before
 * it or after it (the history otherwise joins adjacent changes made within its group delay, so
 * one Ctrl+Z took back both a spacing change and the line typed after it).
 */
export const FormattingUndoSteps = Extension.create({
  name: 'formattingUndoSteps',
  addProseMirrorPlugins() {
    return [
      new Plugin({
        // Seen before the history plugin applies the transaction: starts a new undo step.
        filterTransaction: tr => {
          if (isFormatting(tr)) closeHistory(tr);
          return true;
        },
        // And ends it, so the next keystroke starts another.
        appendTransaction: (transactions, _old, state) => (transactions.some(isFormatting) ? closeHistory(state.tr) : null),
      }),
    ];
  },
});
