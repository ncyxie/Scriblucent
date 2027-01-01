import { Extension, type Editor } from '@tiptap/core';
import { NodeSelection, Plugin } from '@tiptap/pm/state';
import { NoteFontStep, followText, isBlank, noteFontOf, type NoteFont } from './noteFont';
import { WordFontSizes, indentTabCount, noteOptions, sizeOf } from './options';
import { changeBlocks, indentBlocks, wholeBlocksSelected } from './paragraphs';
import { itemAt, listTab } from './lists';
import { applyBlockType, runStyleEdit } from './styles';
import { HeadingScale } from './textBlocks';

/** Next size in Word's list above or below the current one, clamped to its ends. */
export function steppedFontSize(current: number, direction: 1 | -1): number {
  if (direction > 0) return WordFontSizes.find(size => size > current + 0.01) ?? WordFontSizes[WordFontSizes.length - 1];
  return [...WordFontSizes].reverse().find(size => size < current - 0.01) ?? WordFontSizes[0];
}

export function currentFontSize(editor: Editor): number {
  const { selection } = editor.state;
  if (selection instanceof NodeSelection && selection.node.type.name === 'mathBlock')
    return sizeOf(selection.node.attrs.fontSize);
  if (selection instanceof NodeSelection && selection.node.type.name === 'mathInline')
    return sizeOf(selection.node.marks.find(mark => mark.type.name === 'textStyle')?.attrs.fontSize);
  const explicit = editor.getAttributes('textStyle').fontSize;
  if (explicit) return sizeOf(explicit);
  const { $from } = selection;
  const block = $from.parent;
  const scale = block.type.name === 'heading' ? (HeadingScale[block.attrs.level - 1] ?? 1)
    : block.type.name === 'toggleTitle' && $from.depth > 1 && $from.node(-1).attrs.level > 0 ? (HeadingScale[$from.node(-1).attrs.level - 1] ?? 1) : 1;
  return scale === 1 ? noteOptions.fontSize : Math.round(noteOptions.fontSize * scale);
}

export function setFontSize(editor: Editor, size: number) {
  const clamped = Math.min(300, Math.max(1, Math.round(size * 100) / 100));
  return setNoteFont(editor, { fontSize: clamped });
}

/** A size or font for the selected text; for the whole note when there is no text yet. */
export function setNoteFont(editor: Editor, font: NoteFont) {
  const chain = editor.chain().focus();
  if (!isBlank(editor.state.doc))
    return chain.setMark('textStyle', font.fontSize ? { fontSize: `${font.fontSize}px` } : { ...font }).command(({ tr }) => {
      if (tr.docChanged) {
        followText(editor.state, tr);
        // Keep display formulas unset when they match the note's own size, so whole-note resizes stay compact.
        if (font.fontSize) {
          const step = tr.steps.filter(item => item instanceof NoteFontStep).pop();
          const noteSize = `${step?.after.fontSize ?? noteFontOf(editor.state).fontSize ?? noteOptions.fontSize}px`;
          const { from, to } = tr.selection;
          tr.doc.nodesBetween(from, to, (node, pos) => {
            if (node.type.name === 'mathBlock' && pos >= from && pos + node.nodeSize <= to && node.attrs.fontSize === noteSize)
              tr.setNodeAttribute(pos, 'fontSize', null);
          });
        }
      }
      return true;
    }).run();
  return chain.command(({ tr, state }) => {
    // The first words are typed in the note's own letters; a colour or bold chosen for them stays.
    const waiting = (tr.storedMarks ?? state.storedMarks)?.map(mark =>
      mark.type.name === 'textStyle' ? mark.type.create({ ...mark.attrs, ...Object.fromEntries(Object.keys(font).map(name => [name, null])) }) : mark);
    followText(editor.state, tr, font);
    tr.setStoredMarks(waiting ?? null);
    return true;
  }).run();
}

/** Clear formatting: marks and alignment go, and the paragraphs return to Normal. */
export function clearFormatting(editor: Editor) {
  changeBlocks(editor, block => (block.attrs.emptyMarks ? { emptyMarks: null } : null), editor.state.selection);
  editor.chain().focus().unsetAllMarks().unsetTextAlign().run();
  return runStyleEdit(editor, tr => applyBlockType(tr, 'paragraph')) || true;
}

/**
 * Tab, as the old editor handled it outside lists and tables: whole paragraphs selected are
 * indented a level; otherwise the caret or the partly selected text becomes the note's indent in
 * tab characters.
 */
function insertIndent(editor: Editor): boolean {
  if (wholeBlocksSelected(editor.state)) return indentBlocks(editor, 1) || true;
  return editor.commands.insertContent('\t'.repeat(indentTabCount()));
}

/** Shift+Tab: tabs (or one indent's worth of spaces) before the caret go first; otherwise the
 * paragraphs move out a level. In a list item only the characters go (the level stays). */
function removeIndentBeforeCaret(editor: Editor): boolean {
  const { $from, empty } = editor.state.selection;
  const inList = !!itemAt($from);
  if (!empty) {
    indentBlocks(editor, -1);
    return true;
  }
  const before = $from.parent.textBetween(0, $from.parentOffset, undefined, '￼');
  let count = 0;
  while (count < indentTabCount() && before[before.length - 1 - count] === '\t') count++;
  if (count === 0) {
    const spaces = Math.max(1, noteOptions.indentSpaceCount);
    while (count < spaces && before[before.length - 1 - count] === ' ') count++;
  }
  if (count > 0) editor.commands.deleteRange({ from: $from.pos - count, to: $from.pos });
  else if (!inList) indentBlocks(editor, -1);
  return true;
}

/** Overtype (the Insert key), per editor as WPF's was: a typed character replaces the next
 * one in its line, never a line break or a picture. */
let overtype = false;
export const isOvertype = () => overtype;

function overtypeInput(view: import('@tiptap/pm/view').EditorView, from: number, to: number, text: string): boolean {
  if (!overtype || from !== to || text.length !== 1) return false;
  const next = view.state.doc.resolve(from).nodeAfter;
  if (!next?.isText) return false;
  view.dispatch(view.state.tr.insertText(text, from, from + 1));
  return true;
}

/** The old editor's keys that TipTap does not provide (or provides on other keys). */
export const NoteKeymap = Extension.create({
  name: 'noteKeymap',
  priority: 50,
  addProseMirrorPlugins() {
    overtype = false;
    return [new Plugin({ props: { handleTextInput: (view, from, to, text) => overtypeInput(view, from, to, text) } })];
  },
  addKeyboardShortcuts() {
    const editor = this.editor;
    const align = (value: string) => () => editor.chain().focus().setTextAlign(value).run();
    const subscript = () => editor.chain().focus().toggleSubscript().run();
    const superscript = () => editor.chain().focus().toggleSuperscript().run();
    const grow = () => setFontSize(editor, steppedFontSize(currentFontSize(editor), 1));
    const shrink = () => setFontSize(editor, steppedFontSize(currentFontSize(editor), -1));
    return {
      'Mod-l': align('left'),
      'Mod-e': align('center'),
      'Mod-r': align('right'),
      'Mod-j': align('justify'),
      'Mod-=': subscript,
      'Mod-Shift-=': superscript,
      'Mod-+': superscript,
      'Mod-]': () => setFontSize(editor, currentFontSize(editor) + 1),
      'Mod-[': () => setFontSize(editor, currentFontSize(editor) - 1),
      'Mod-Shift->': grow,
      'Mod->': grow,
      'Mod-Shift-.': grow,
      'Mod-Shift-<': shrink,
      'Mod-<': shrink,
      'Mod-Shift-,': shrink,
      Insert: () => { overtype = !overtype; return true; },
      'Mod- ': () => clearFormatting(editor),
      'Mod-Space': () => clearFormatting(editor),
      // In a list, Tab at the text start or across items changes the level; otherwise, as
      // everywhere outside tables, it indents the text. Tab never leaves the editor.
      Tab: () => (editor.isActive('table') ? false : listTab(editor, 1) ?? insertIndent(editor)),
      'Shift-Tab': () => (editor.isActive('table') ? false : listTab(editor, -1) ?? removeIndentBeforeCaret(editor)),
    };
  },
});
