import type { AnyExtension } from '@tiptap/core';
import { Document } from '@tiptap/extension-document';
import { Paragraph } from '@tiptap/extension-paragraph';
import { Text } from '@tiptap/extension-text';
import { Heading } from '@tiptap/extension-heading';
import { Blockquote } from '@tiptap/extension-blockquote';
import { Code } from '@tiptap/extension-code';
import { CodeBlock } from '@tiptap/extension-code-block';
import { HorizontalRule } from '@tiptap/extension-horizontal-rule';
import { Bold } from '@tiptap/extension-bold';
import { Italic } from '@tiptap/extension-italic';
import { Underline } from '@tiptap/extension-underline';
import { Strike } from '@tiptap/extension-strike';
import { HardBreak } from '@tiptap/extension-hard-break';
import { Link } from '@tiptap/extension-link';
import { BulletList, ListItem, OrderedList, TaskItem, TaskList } from '@tiptap/extension-list';
import { Table, TableKit } from '@tiptap/extension-table';
import { Plugin, type Transaction } from '@tiptap/pm/state';
import { Color, FontSize, TextStyle } from '@tiptap/extension-text-style';
import { Highlight } from '@tiptap/extension-highlight';
import { Subscript } from '@tiptap/extension-subscript';
import { Superscript } from '@tiptap/extension-superscript';
import { TextAlign } from '@tiptap/extension-text-align';
import { Dropcursor, Gapcursor, UndoRedo } from '@tiptap/extensions';
import { NoteFontFamily, NoteFormat, NoteImage } from './schema';
import { NoteKeymap } from './keymap';
import { patchingBlockView } from './blockView';
import { sameStructure } from './paragraphs';
import { FormattingUndoSteps } from './undoSteps';
import { isAllowedLink } from './links';
import { NoteListKeymap, listItemView, listView, taskItemView } from './lists';
import { NoteSpelling } from './spell';
import { NoteStyles } from './styles';
import { NoteSlashMenu } from './slashMenu';
import { NoteSmoothCaret } from './caret';

/**
 * Keeps only the listed shortcuts of an extension. The editor's keys follow the RichTextBox
 * editor, not TipTap's defaults: those include Ctrl+Alt combinations that a Lithuanian AltGr
 * layout produces while typing letters, and alignment and list keys the app uses differently.
 */
function onlyShortcuts<T extends AnyExtension>(extension: T, keep: string[]): T {
  return extension.extend({
    addKeyboardShortcuts() {
      const all = (this.parent?.() ?? {}) as Record<string, unknown>;
      return Object.fromEntries(Object.entries(all).filter(([key]) => keep.includes(key)));
    },
  }) as unknown as T;
}

/**
 * Tables that skip prosemirror-tables' repair pass after a change of block attributes only
 * (spacing, indent, alignment across the whole note, and its undo): such a change cannot break a
 * table, and on a long note the pass, which visits every changed block, costs more than the
 * change itself.
 */
const NoteTable = Table.extend({
  addProseMirrorPlugins() {
    return (this.parent?.() ?? []).map(plugin => {
      const append = plugin.spec.appendTransaction;
      if (!append) return plugin;
      return new Plugin({
        ...plugin.spec,
        appendTransaction: (transactions: readonly Transaction[], oldState, newState) =>
          sameStructure(oldState.doc, newState.doc) ? null : append.call(plugin, transactions, oldState, newState),
      });
    });
  },
});

/** Typing within this long stays one undo step, like a typing run in the old editor. */
const UndoGroupMs = 1500;

/**
 * Editor settings that go with the extensions: typed and pasted Markdown is ours (styles.ts,
 * lists.ts), so it follows the app's settings and the first undo leaves the typed text; pasted
 * web addresses still become links.
 */
export const NoteRuleSettings = { enableInputRules: false, enablePasteRules: ['link'] } as const;

export function noteExtensions(): AnyExtension[] {
  return [
    Document,
    onlyShortcuts(Paragraph, []).extend({ addNodeView: () => patchingBlockView }),
    Text,
    onlyShortcuts(Bold, ['Mod-b', 'Mod-B']),
    onlyShortcuts(Italic, ['Mod-i', 'Mod-I']),
    onlyShortcuts(Underline, ['Mod-u', 'Mod-U']),
    onlyShortcuts(Strike, []),
    onlyShortcuts(HardBreak, ['Shift-Enter']),
    // Named styles (Word's Normal, Heading 1-3, Quote; Notion's code and divider). Their typing
    // rules are ours (NoteStyles); TipTap's Ctrl+Alt+digit keys would fire on Lithuanian AltGr.
    onlyShortcuts(Heading, []).extend({
      addNodeView: () => patchingBlockView,
      parseHTML() {
        return [...(this.parent?.() ?? []), ...[4, 5, 6].map(level => ({ tag: `h${level}`, attrs: { level: 3 } }))];
      },
    }).configure({ levels: [1, 2, 3] }),
    onlyShortcuts(Blockquote, ['Backspace']),
    onlyShortcuts(CodeBlock, ['Backspace', 'Enter', 'ArrowUp', 'ArrowDown']),
    HorizontalRule,
    onlyShortcuts(Code, []),
    NoteStyles,
    NoteSlashMenu,
    NoteSmoothCaret,
    // Links between notes use scriblucent-note:; typing at a link's end does not extend it (as
    // in the old editor); a typed web address becomes a link when a space follows (as in Word).
    Link.extend({ inclusive: () => false }).configure({
      openOnClick: false, autolink: true, linkOnPaste: true,
      protocols: ['scriblucent-note'], defaultProtocol: 'https',
      isAllowedUri: (url, context) => isAllowedLink(url, context.defaultValidate),
    }),
    // List keys and typed list starts follow the old editor (NoteListKeymap), not TipTap's.
    onlyShortcuts(BulletList, []).extend({ addNodeView: () => listView, addInputRules: () => [] }),
    onlyShortcuts(OrderedList, []).extend({ addNodeView: () => listView, addInputRules: () => [] }),
    onlyShortcuts(ListItem, []).extend({ addNodeView: () => listItemView }),
    onlyShortcuts(TaskList, []).extend({ addNodeView: () => listView, addInputRules: () => [] }),
    onlyShortcuts(TaskItem, []).extend({ addNodeView: () => taskItemView, addInputRules: () => [] }).configure({ nested: true }),
    NoteListKeymap,
    NoteSpelling,
    NoteTable.configure({ resizable: true }),
    TableKit.configure({ table: false }),
    TextStyle,
    NoteFontFamily,
    FontSize,
    Color,
    onlyShortcuts(Highlight, []).configure({ multicolor: true }),
    onlyShortcuts(Subscript, []),
    onlyShortcuts(Superscript, []),
    onlyShortcuts(TextAlign, []).configure({ types: ['paragraph', 'heading'] }),
    Dropcursor,
    Gapcursor,
    UndoRedo.configure({ newGroupDelay: UndoGroupMs }),
    FormattingUndoSteps,
    NoteFormat,
    NoteImage,
    NoteKeymap,
  ];
}
