import type { AnyExtension } from '@tiptap/core';
import { Document } from '@tiptap/extension-document';
import { Paragraph } from '@tiptap/extension-paragraph';
import { Text } from '@tiptap/extension-text';
import { Bold } from '@tiptap/extension-bold';
import { Italic } from '@tiptap/extension-italic';
import { Underline } from '@tiptap/extension-underline';
import { Strike } from '@tiptap/extension-strike';
import { HardBreak } from '@tiptap/extension-hard-break';
import { Link } from '@tiptap/extension-link';
import { BulletList, ListItem, OrderedList, TaskItem, TaskList } from '@tiptap/extension-list';
import { TableKit } from '@tiptap/extension-table';
import { Color, FontSize, TextStyle } from '@tiptap/extension-text-style';
import { Highlight } from '@tiptap/extension-highlight';
import { Subscript } from '@tiptap/extension-subscript';
import { Superscript } from '@tiptap/extension-superscript';
import { TextAlign } from '@tiptap/extension-text-align';
import { Dropcursor, Gapcursor, UndoRedo } from '@tiptap/extensions';
import { NoteFontFamily, NoteFormat, NoteImage } from './schema';
import { NoteKeymap } from './keymap';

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

/** Typing within this long stays one undo step, like a typing run in the old editor. */
const UndoGroupMs = 1500;

export function noteExtensions(): AnyExtension[] {
  return [
    Document,
    onlyShortcuts(Paragraph, []),
    Text,
    onlyShortcuts(Bold, ['Mod-b', 'Mod-B']),
    onlyShortcuts(Italic, ['Mod-i', 'Mod-I']),
    onlyShortcuts(Underline, ['Mod-u', 'Mod-U']),
    onlyShortcuts(Strike, []),
    onlyShortcuts(HardBreak, ['Shift-Enter']),
    Link.configure({ openOnClick: false, autolink: true, linkOnPaste: true }),
    onlyShortcuts(BulletList, []),
    onlyShortcuts(OrderedList, []),
    ListItem,
    onlyShortcuts(TaskList, []),
    TaskItem.configure({ nested: true }),
    TableKit.configure({ table: { resizable: true } }),
    TextStyle,
    NoteFontFamily,
    FontSize,
    Color,
    onlyShortcuts(Highlight, []).configure({ multicolor: true }),
    onlyShortcuts(Subscript, []),
    onlyShortcuts(Superscript, []),
    onlyShortcuts(TextAlign, []).configure({ types: ['paragraph'] }),
    Dropcursor,
    Gapcursor,
    UndoRedo.configure({ newGroupDelay: UndoGroupMs }),
    NoteFormat,
    NoteImage,
    NoteKeymap,
  ];
}
