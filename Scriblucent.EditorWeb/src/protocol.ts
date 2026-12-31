/**
 * The names the app and this page use for their messages, in one place so that neither side can
 * send a name the other does not know. Scriblucent/Services/WebEditor/WebEditorProtocol.cs holds
 * the same lists for the app, and WebEditorProtocolTests fails when the two differ.
 */

/** Messages from the app. Their fields are typed in editor.ts. */
export const HostMessages = ['pageNavigation', 'loadStart', 'load', 'flush', 'copySelection', 'parseClipboardHtml', 'prepareOutput', 'drawSvg', 'selectionText',
  'pictureInsertion', 'selectLink', 'find', 'findStep', 'replaceMatch', 'replaceAll', 'options', 'command', 'focus',
  'spellReset', 'spellResults', 'painted', 'showPlace', 'embeds'] as const;

/** Messages to the app, other than replies (which carry the request's id in replyTo). */
export const PageMessages = ['ready', 'changed', 'snapshot', 'selection', 'contextmenu', 'counts', 'shortcut', 'link',
  'zoom', 'fontLines', 'slashLink', 'spellCheck', 'imageAction', 'dropFiles', 'invalid', 'unknownCommand', 'blockLink', 'blockMissing', 'noteAction', 'embeds'] as const;

/** Editing commands, sent in a 'command' message. */
export const Commands = ['cancelInsertion', 'image', 'table', 'pasteGrid', 'bold', 'italic', 'underline', 'strike',
  'undo', 'redo', 'selectAll', 'fieldSelectAll', 'fieldPaste', 'deleteSelection', 'fontFamily', 'fontSize', 'color', 'highlight', 'clearFormatting', 'setBlockType',
  'insertDivider', 'lineSpacing', 'rescaleIndent', 'toggleList', 'setListStyle', 'removeList', 'listIndent',
  'listOutdent', 'restartNumbering', 'continueNumbering', 'setListStart', 'toggleCheckbox', 'findClear', 'replaceRange',
  'setLink', 'removeLink', 'replaceDocument', 'cutSelection', 'pasteFragment', 'pasteDocument', 'paste', 'container', 'blockLink', 'goToBlock', 'goToPlace', 'attachment', 'embed', 'audioState', 'calloutStyle', 'insertBlock', 'switchFormula', 'editFormula', 'footnoteAction'] as const;

/** The 'table' command's actions. */
export const TableActions = ['insert', 'pasteTable', 'fit', 'distribute', 'header', 'shade', 'align', 'rowAbove',
  'rowBelow', 'columnLeft', 'columnRight', 'duplicateRow', 'duplicateColumn', 'moveRowUp', 'moveRowDown',
  'moveColumnLeft', 'moveColumnRight', 'clearCell', 'clearRow', 'clearColumn', 'selectRow', 'selectColumn',
  'selectTable', 'deleteRow', 'deleteColumn', 'deleteTable', 'mergeCells', 'splitCell'] as const;

/** The 'image' command's actions. */
export const PictureActions = ['insert', 'update', 'delete', 'lock', 'forward', 'backward'] as const;

export type HostMessageName = typeof HostMessages[number];
export type PageMessageName = typeof PageMessages[number];
export type Command = typeof Commands[number];
export type TableAction = typeof TableActions[number];
export type PictureAction = typeof PictureActions[number];

export const isCommand = (name: unknown): name is Command => (Commands as readonly unknown[]).includes(name);
export const isTableAction = (name: unknown): name is TableAction => (TableActions as readonly unknown[]).includes(name);
export const isPictureAction = (name: unknown): name is PictureAction => (PictureActions as readonly unknown[]).includes(name);

/** A message to the app: one of PageMessages, or a reply to a request. */
export type PageMessage = { type: PageMessageName; [field: string]: unknown } | { replyTo: number; type: string; [field: string]: unknown };
