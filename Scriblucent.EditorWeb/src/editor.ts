import { Editor, type JSONContent } from '@tiptap/core';
import { Slice, type Node as PMNode } from '@tiptap/pm/model';
import { EditorState, NodeSelection, Selection, TextSelection, type SelectionBookmark } from '@tiptap/pm/state';
import { compact } from './compact';
import { validatedDocument } from './documentValidation';
import { NoteRuleSettings, noteExtensions } from './extensions';
import { clearFormatting, setFontSize, setNoteFont } from './keymap';
import { followText, givenFont, noteFontOf, NoteFontStep, showNoteFont, type NoteFont } from './noteFont';
import { noteOptions, onFontLineRequest, setFontLines, type EditorOptions } from './options';
import { showHeadings } from './textBlocks';
import { FormattingStep, rescaleIndents, setLineSpacing, withNoteLineSpacing } from './paragraphs';
import { applyList, changeListLevel, normalizeLists, pasteListText, refreshListLayout, removeLists, runListEdit, setNumbering, toggleCheckbox, withFreshListIds, type ListKind } from './lists';
import { removeLink, selectLink, setLink } from './links';
import { applyBlockType, runStyleEdit, type BlockType } from './styles';
import { isSlashMenuOpen, onSlashLink } from './slashMenu';
import { smoothWheel } from './wheel';
import { noteScrollbar } from './scrollbar';
import { restingTextInput } from './textInput';
import { typedCounter } from './typing';
import { clearFind, find, findStep, refreshFindHighlights, replaceAll, replaceMatch, type FindQuery } from './find';
import { applySpelling, misspelledWords, onSpellRequest, relayoutSpelling, resetSpelling, spellingAt } from './spell';
import { perf } from './perf';
import { goToPlace, placeAt, showPlace, type Place } from './places';
import { toolbarState } from './state';
import { anchorFloatingPictures, freshImageSlice, imageCommand, imageState, onImageAction, targetImageContext } from './pictures';
import { pictureLayout, refreshPictures } from './pictureView';
import { refreshImageWrap } from './imageWrap';
import { ImageSlot, clipboardText, countDocument } from './text';
import { refreshTables, tableResizeCursor, clearCellSelection, pasteGrid, tableClipboard, tableCommand, targetTableContext, toggleTableBold } from './tables';
import { prepareOutput, type OutputPage } from './output';
import { drawSvg } from './svg';
import { footnoteContext, freshFootnotes, insertFootnote, leaveFootnote, runFootnoteAction, targetFootnoteContext } from './footnotes';
import { selectionFragment, fragmentFootnotes, fragmentSlice, insertPasted, pastedBlocks } from './clipboard';
import { readClipboard, textTableBlocks } from './textTables';
import { growDocument, loadDocument } from './documentLoad';
import { mathReady } from './math';
import { createElement, FileText, PanelLeft, Plus, type IconNode } from 'lucide';
import { mathTextSlice } from './mathPaste';
import { isCommand, isPictureAction, isTableAction, type Command, type HostMessageName, type PageMessage } from './protocol';
import { blockLink, goToBlock, goToHeading, freshBlockSlice } from './anchors';
import { insertContainer } from './containers';
import { wrapInCallout } from './callout';
import { editSelected, formulaState, insertFormula, refreshFormulas, switchFormula, targetFormulaContext } from './math';
import { attachmentState, onNoteAction, audioState, insertAttachment, targetAttachmentContext } from './attachments';
import { deleteBlockNode } from './blockMenu';
import { inHostOrder } from './hostMessages';
import { embedState, insertEmbed, onEmbeds, showEmbeds, targetEmbedContext } from './embeds';

// Messages from the host (Scriblucent/Controls/WebEditorSurface.cs); protocol.ts lists their names.
type HostMessage =
  | { type:'pageNavigation'; noteId:string; documentGeneration:number; label:string; create:string; all:string;count:number;pages:{id:string;title:string}[] }
  | { type: 'loadStart'; documentGeneration: number; doc: JSONContent; options: EditorOptions }
  | { type: 'load'; id: number; documentGeneration?: number; doc: JSONContent; options: EditorOptions; picturePositions?: { id:string; x:number; y:number }[] | null }
  | { type: 'flush'; id: number; known: number | null }
  | { type: 'copySelection'; id: number }
  | { type: 'parseClipboardHtml'; id: number; html:string; text?:string }
  | ({ type:'prepareOutput';id:number } & OutputPage)
  | { type: 'drawSvg'; id: number; svg: string }
  | { type: 'selectionText'; id: number }
  | { type: 'pictureInsertion'; id: number; at?: number }
  | { type: 'selectLink'; id: number }
  | { type: 'find' | 'findStep' | 'replaceMatch' | 'replaceAll'; id: number; query: string; matchCase: boolean; wholeWord: boolean; direction?: number; wrap?: boolean; highlight?: boolean; text?: string }
  | { type: 'options'; options: EditorOptions }
  | { type: 'command'; name: string; args: Record<string, unknown> }
  | { type: 'focus' }
  | { type: 'spellReset'; enabled: boolean }
  | { type: 'spellResults'; generation: number; results: { key: number; spans: number[] }[] }
  | { type: 'painted'; id: number; width?: number }
  | { type: 'showPlace'; id: number; place: Place }
  | { type: 'embeds'; notes: Parameters<typeof showEmbeds>[0] };

// Every message protocol.ts names has a shape here, and no other.
true satisfies ([HostMessage['type']] extends [HostMessageName] ? [HostMessageName] extends [HostMessage['type']] ? true : false : false);

interface WebView {
  postMessage(message: unknown): void;
  postMessageWithAdditionalObjects(message: unknown, objects: ArrayLike<File>): void;
  addEventListener(type: 'message', listener: (event: MessageEvent) => void): void;
  addEventListener(type: 'sharedbufferreceived', listener: (event: { getBuffer(): ArrayBuffer }) => void): void;
  releaseBuffer(buffer: ArrayBuffer): void;
}

const webview = (window as unknown as { chrome?: { webview?: WebView } }).chrome?.webview;
let documentGeneration = 0;
const post = (message: PageMessage) => webview?.postMessage({ ...message, documentGeneration });
onImageAction(post);
onNoteAction(post);
onEmbeds(post);

const IdleSnapshotMs = 400;
const CounterDelayMs = 150;
// Keys that belong to the app: workspace, find, paste (which runs the app's paste rules), and the
// pages' (Notion's: Ctrl+\\ the panel, Ctrl+P its search, Ctrl+N a new page; Ctrl+K finds any document).
const ForwardedShortcuts = new Set(['ctrl+s', 'ctrl+w', 'ctrl+f', 'ctrl+h', 'ctrl+tab', 'ctrl+shift+tab', 'f3', 'shift+f3', 'ctrl+v', 'shift+insert', 'ctrl+c', 'ctrl+x', 'ctrl+insert', 'shift+delete',
  'ctrl+\\', 'ctrl+p', 'ctrl+k', 'ctrl+n']);
// In a field of the page's own (a formula's source, a callout's title) the clipboard keys and Esc
// are that field's: the app pasting into the note there would replace the formula being edited.
const FieldKeys = new Set(['ctrl+v', 'shift+insert', 'ctrl+c', 'ctrl+x', 'ctrl+insert', 'shift+delete']);
const isField = (target: unknown): target is HTMLInputElement | HTMLTextAreaElement => target instanceof HTMLInputElement || target instanceof HTMLTextAreaElement;
const inField = (event: Event) => isField(event.target);

let editor: Editor;
const insertionBookmarks = new Map<number, SelectionBookmark>();
let nextBookmark = 0;
let version = 0;
let reportedVersion = -1;
let changePosted = false;
let idleTimer = 0;
let counterTimer = 0;
let lastSelectionState = '';
let selectionFrame = 0;
let loading = false;
let editableAfterLoad = true;
let cancelLoadFrame = () => {};
// A long note's first blocks are shown and the rest is on its way: it can be read and scrolled, not
// edited, and what would read or change the whole note waits for it.
let growing = false;
// The rest did not come: the start stays locked, as a part must never be taken for the note.
let broken = false;
let held: HostMessage[] = [];
// The reader has scrolled such a note before it was whole: taking the keyboard must not scroll it back.
let readAhead = false;
const DuringGrowth = new Set<HostMessage['type']>(['loadStart', 'load', 'options', 'painted', 'pageNavigation', 'focus']);

// A half-loaded note takes no edit, and nothing inside it (a checkbox, a title, a button) answers a
// click that could not be kept. The caret, the selection and links work as always.
const Edits = ['beforeinput', 'paste', 'cut', 'drop', 'dragstart'];
function guardHalfLoaded(note: HTMLElement) {
  for (const type of [...Edits, 'pointerdown', 'mousedown', 'click', 'dblclick', 'change'])
    note.addEventListener(type, event => {
      if (!growing || !Edits.includes(type) && !(event.target as Element).closest?.('button, input, textarea, select, [contenteditable="false"]')) return;
      event.preventDefault();
      event.stopImmediatePropagation();
    }, true);
}

function setGrowing(value: boolean) {
  growing = editor.storage.partialNote.shown = value;
  broken = false;
}

function endGrowth() {
  setGrowing(false);
  const waiting = held;
  held = [];
  waiting.forEach(receive);
}

function refuse(message: HostMessage, error: string) {
  if ('id' in message) post({ type: 'invalid', replyTo: message.id, error });
}

/** The load of a note failed. Returns whether a part of it is on the page. */
function abandonGrowth(error: string): boolean {
  if (!growing) return false;
  broken = true;
  const waiting = held;
  held = [];
  waiting.forEach(message => refuse(message, error));
  return true;
}

/** A hidden tab must finish loading/saving without waiting for a paint it cannot receive. */
function afterLayout(action: () => void) {
  let frame = 0;
  const cancel = () => { cancelAnimationFrame(frame); document.removeEventListener('visibilitychange', hidden); };
  const run = () => { cancel(); action(); };
  const hidden = () => { if (document.visibilityState === 'hidden') run(); };
  if (document.visibilityState === 'hidden') action();
  else {
    document.addEventListener('visibilitychange', hidden);
    frame = requestAnimationFrame(run);
  }
  return cancel;
}

/** What every pasted piece goes through: it owns its pictures, lists and link targets. */
const pasted = (slice: Slice) => freshBlockSlice(freshImageSlice(withFreshListIds(withNoteLineSpacing(slice))));

function createEditor(doc: JSONContent | undefined): Editor {
  return new Editor({
    element: document.getElementById('editor')!,
    content: doc,
    enableContentCheck: true,
    enableInputRules: NoteRuleSettings.enableInputRules,
    enablePasteRules: [...NoteRuleSettings.enablePasteRules],
    onContentError: ({ error, disableCollaboration }) => {
      disableCollaboration();
      post({ type: 'invalid', error: String(error) });
    },
    editorProps: {
      attributes: { spellcheck: 'false', autocorrect: 'off', autocapitalize: 'off', 'aria-label': 'Note text', class: 'note-surface' },
      clipboardTextSerializer: (_slice, view) => clipboardText(view.state.doc, view.state.selection.from, view.state.selection.to),
      handleDOMEvents: {
        keydown: () => growing,
      },
      transformPastedText: text => text.split(ImageSlot).join(' '),
      transformPastedHTML: html => html.split(ImageSlot).join(' '),
      transformPasted: (slice, view) => pasted(freshFootnotes(slice, view.state.doc)),
      // Dropped text follows the app's paste mode; native file access stays in C#.
      handleDrop: (view, event, _slice, moved) => {
        const data = (event as DragEvent).dataTransfer;
        if (moved || !data) return false;
        if (data.files.length) {
          const at = view.posAtCoords({ left: event.clientX, top: event.clientY })?.pos ?? view.state.selection.from;
          webview?.postMessageWithAdditionalObjects({ type: 'dropFiles', at, documentGeneration }, data.files); return true;
        }
        if (!noteOptions.pasteTextOnly || !data.types.includes('text/html')) return false;
        const at = view.posAtCoords({ left: (event as DragEvent).clientX, top: (event as DragEvent).clientY });
        if (!at) return false;
        view.dispatch(view.state.tr.insertText(data.getData('text/plain').split(ImageSlot).join(' '), at.pos));
        return true;
      },
    },
    extensions: noteExtensions(),
    onTransaction: ({ transaction }) => {
      if (transaction.docChanged) for (const [id, bookmark] of insertionBookmarks) insertionBookmarks.set(id, bookmark.map(transaction.mapping));
      if (!loading && transaction.docChanged && !transaction.getMeta('noteLoad')) documentChanged();
      if (transaction.docChanged) refreshFindHighlights(editor);
      if (transaction.steps.some(step => step instanceof NoteFontStep)) relayout();
      queueSelectionState();
    },
    onBlur: () => {
      if (!loading && reportedVersion !== version) sendSnapshot();
    },
  });
}

function restoreEditable() {
  const editable = editableAfterLoad && !noteOptions.readOnly;
  if (editor.isEditable !== editable) editor.setEditable(editable, false);
}

/** Lists from older notes or other sources get their automatic styles and numbering links
 * resolved once, outside the undo history and without counting as an edit. */
function normalizeLoadedLists() {
  const tr = editor.state.tr;
  normalizeLists(editor.state.doc, tr);
  if (tr.docChanged) editor.view.dispatch(tr.setMeta('addToHistory', false).setMeta('noteLoad', true));
}

function documentChanged() {
  version++;
  if (!changePosted) {
    changePosted = true;
    const generation = documentGeneration;
    // One report per task (a paste or command is many transactions). Not per frame: a hidden
    // tab gets no frames, and the app must still hear about its last keystroke.
    queueMicrotask(() => {
      if (generation !== documentGeneration) return;
      changePosted = false;
      post({ type: 'changed', version, ...typedSince() });
    });
  }
  clearTimeout(idleTimer);
  idleTimer = window.setTimeout(sendSnapshot, IdleSnapshotMs);
  scheduleCounts();
}

function scheduleCounts() {
  clearTimeout(counterTimer);
  counterTimer = window.setTimeout(() => post({ type: 'counts', ...countDocument(editor.state.doc) }), CounterDelayMs);
}

function snapshot() {
  reportedVersion = version;
  return { type: 'snapshot' as const, version, doc: compact(editor.state.doc), fontSize: noteOptions.fontSize, fontFamily: noteOptions.fontFamily, pictureLayout: pictureLayout(editor) };
}

function sendSnapshot(replyTo?: number) {
  clearTimeout(idleTimer);
  post(replyTo === undefined ? snapshot() : { ...snapshot(), replyTo });
}

function queueSelectionState() {
  if (loading || selectionFrame) return;
  selectionFrame = requestAnimationFrame(() => {
    selectionFrame = 0;
    const state = toolbarState(editor);
    const serialized = JSON.stringify(state);
    if (serialized === lastSelectionState) return;
    lastSelectionState = serialized;
    post({ type: 'selection', state });
  });
}

function applyOptions(options: EditorOptions) {
  const spelling = noteOptions.spellCheck;
  const headingsChanged = options.headingStyles !== undefined &&
    JSON.stringify(options.headingStyles) !== JSON.stringify(noteOptions.headingStyles);
  const contextChanged = options.noteId !== undefined && options.noteId !== noteOptions.noteId
    || options.menuStrings !== undefined && JSON.stringify(options.menuStrings) !== JSON.stringify(noteOptions.menuStrings);
  Object.assign(noteOptions, Object.fromEntries(Object.entries(options)
    .filter(([key, value]) => key !== 'theme' && key !== 'fontLines' && value !== undefined && value !== null)));
  if (options.fontLines) setFontLines(options.fontLines);
  if (headingsChanged) showHeadings();
  const root = document.documentElement.style;
  for (const [name, value] of Object.entries(options.theme ?? {})) root.setProperty(`--${name}`, value);
  // The open note knows its own letters; the app hears of a change in them a moment later.
  showNoteFont(editor && !loading ? noteFontOf(editor.state) : {});
  root.setProperty('--note-zoom', String(noteOptions.zoom));
  root.setProperty('--indent', `${Math.max(24, noteOptions.indentSize)}px`);
  root.setProperty('--lh', String(noteOptions.lineSpacingMultiplier));
  root.setProperty('--side', noteOptions.fullWidth ? 'var(--padding-x)' : null);
  document.body.classList.toggle('reduced-motion', noteOptions.reducedMotion === true);
  document.body.classList.toggle('read-only', noteOptions.readOnly);
  document.body.classList.toggle('no-pointer-light', !noteOptions.pointerLight);
  root.setProperty('--table-resize-cursor', tableResizeCursor(root.getPropertyValue('--rim-body') || '#435cec', root.getPropertyValue('--background') || '#ffffff'));
  scrollbars.refresh();
  if (contextChanged) document.dispatchEvent(new Event('note-options'));
  if (editor && !loading) {
    if (headingsChanged) queueSelectionState();
    relayout();
    scheduleCounts();
    if (noteOptions.spellCheck !== spelling) resetSpelling(editor, noteOptions.spellCheck);
    else relayoutSpelling(editor);
  }
}

/** What was measured in the note's letters and width is measured again. */
function relayout() {
  refreshPictures(editor);
  refreshTables(editor);
  refreshListLayout();
  refreshFormulas(editor.view.dom);
}

/** Formatting from the toolbar; it is its own undo step (undoSteps.ts). */
function formatting() {
  return editor.chain().focus();
}

/** Replaces the whole note as one undoable step (history restore, opening a file, clearing). */
function replaceDocument(doc: JSONContent | null, font: NoteFont) {
  const content = doc ? validatedDocument(editor.schema, doc).content : editor.schema.topNodeType.createAndFill()!.content;
  insertionBookmarks.clear();
  const tr = editor.state.tr.replaceWith(0, editor.state.doc.content.size, content);
  followText(editor.state, tr, font);
  editor.view.dispatch(tr.setMeta(FormattingStep, true).scrollIntoView());
  editor.commands.focus('start');
}

function runCommand(name: Command, args: Record<string, unknown>) {
  const value = args.value === undefined || args.value === null ? null : String(args.value);
  switch (name) {
    case 'insertBlock': {
      const tr = editor.state.tr, kind = String(args.kind ?? '');
      const changed = kind === 'callout' ? wrapInCallout(tr)
        : kind === 'formula' || kind === 'inlineFormula' ? insertFormula(tr, kind === 'formula')
        : kind === 'footnote' ? insertFootnote(tr)
        : kind === 'toggle' || kind === 'columns' ? insertContainer(tr, kind, Number(args.level) || 0) : false;
      if (changed) { editor.view.dispatch(tr.setMeta(FormattingStep, true).scrollIntoView()); editor.view.focus(); }
      break;
    }
    case 'audioState': audioState(String(args.src ?? ''), args.playing === true, typeof args.volume === 'number' ? args.volume : undefined); break;
    case 'attachment': case 'embed': {
      const selection = insertionBookmarks.get(Number(args.bookmark))?.resolve(editor.state.doc);
      insertionBookmarks.delete(Number(args.bookmark));
      if (selection) editor.view.dispatch(editor.state.tr.setSelection(selection));
      const { bookmark: _bookmark, ...attrs } = args;
      if (name === 'embed') insertEmbed(editor, attrs); else insertAttachment(editor, attrs);
      break;
    }
    case 'calloutStyle': { const pos = Number(args.pos), node = editor.state.doc.nodeAt(pos); if (node?.type.name === 'callout') editor.view.dispatch(editor.state.tr.setNodeAttribute(pos, String(args.attribute), args.value).setMeta(FormattingStep, true)); break; }
    case 'container': { const tr = editor.state.tr; if (insertContainer(tr, args.kind === 'columns' ? 'columns' : 'toggle', Number(args.level) || 0)) editor.view.dispatch(tr.scrollIntoView()); break; }
    case 'blockLink': { const href = blockLink(editor); if (href) post({ type: 'blockLink', href }); break; }
    case 'goToPlace': goToPlace(editor, args.place as Place); break;
    case 'goToBlock': if (!(typeof args.nth === 'number' ? goToHeading(editor, args.nth) : goToBlock(editor, String(args.id)))) post({ type: 'blockMissing' }); break;
    case 'cancelInsertion': insertionBookmarks.delete(Number(args.bookmark)); break;
    case 'image': {
      if (args.action === 'insert' && args.bookmark !== undefined) {
        const selection = insertionBookmarks.get(Number(args.bookmark))?.resolve(editor.state.doc);
        insertionBookmarks.delete(Number(args.bookmark)); if (!selection) break; args.at = selection.from;
      }
      if (isPictureAction(args.action)) imageCommand(editor, args.action, args);
      else post({ type: 'unknownCommand', name: `image/${String(args.action)}` });
      break;
    }
    case 'table':
      if (isTableAction(args.action)) tableCommand(editor, args.action, args);
      else post({ type: 'unknownCommand', name: `table/${String(args.action)}` });
      editor.commands.focus(undefined, { scrollIntoView: false });
      break;
    case 'pasteGrid': pasteGrid(editor, args.grid as string[][]); editor.commands.focus(undefined, { scrollIntoView: false }); break;
    case 'bold': if (!toggleTableBold(editor)) formatting().toggleBold().run(); break;
    case 'italic': formatting().toggleItalic().run(); break;
    case 'underline': formatting().toggleUnderline().run(); break;
    case 'strike': formatting().toggleStrike().run(); break;
    case 'undo': editor.chain().focus().undo().run(); break;
    case 'redo': editor.chain().focus().redo().run(); break;
    case 'selectAll': editor.chain().focus().selectAll().run(); break;
    case 'fieldSelectAll': if (isField(document.activeElement)) document.activeElement.select(); break;
    case 'fieldPaste': if (isField(document.activeElement)) pasteIntoField(document.activeElement, String(args.text ?? '')); break;
    case 'deleteSelection':
      if (!clearCellSelection(editor)) {
        const sel = editor.state.selection;
        if (sel instanceof NodeSelection && ['attachment', 'noteEmbed', 'mathBlock', 'horizontalRule'].includes(sel.node.type.name))
          deleteBlockNode(editor.view, sel.from, sel.node);
        else editor.chain().focus().deleteSelection().run();
      }
      break;
    case 'fontFamily': value ? setNoteFont(editor, { fontFamily: value }) : formatting().unsetFontFamily().run(); break;
    case 'fontSize': value ? setFontSize(editor, Number(value)) : formatting().unsetFontSize().run(); break;
    case 'color': value ? formatting().setColor(value).run() : formatting().unsetColor().run(); break;
    case 'highlight': value ? formatting().setHighlight({ color: value }).run() : formatting().unsetHighlight().run(); break;
    case 'clearFormatting': clearFormatting(editor); break;
    case 'setBlockType': runStyleEdit(editor, tr => applyBlockType(tr, (value ?? 'paragraph') as BlockType)); editor.commands.focus(); break;
    case 'insertDivider': editor.chain().focus().setHorizontalRule().run(); break;
    case 'lineSpacing': setLineSpacing(editor, Number(args.value) || 1); editor.commands.focus(); break;
    case 'rescaleIndent': rescaleIndents(editor, Number(args.from), Number(args.to)); break;
    case 'toggleList':
    case 'setListStyle':
      runListEdit(editor, tr => applyList(tr, args.kind as ListKind, (args.style as string | null) ?? null,
        { toggle: name === 'toggleList', explicit: name === 'setListStyle' || args.kind === 'check' }));
      editor.commands.focus();
      break;
    case 'removeList': runListEdit(editor, removeLists); editor.commands.focus(); break;
    case 'listIndent': runListEdit(editor, tr => changeListLevel(tr, 1)); editor.commands.focus(); break;
    case 'listOutdent': runListEdit(editor, tr => changeListLevel(tr, -1)); editor.commands.focus(); break;
    case 'restartNumbering': runListEdit(editor, tr => setNumbering(tr, 1)); editor.commands.focus(); break;
    case 'continueNumbering': runListEdit(editor, tr => setNumbering(tr, null)); editor.commands.focus(); break;
    case 'setListStart': runListEdit(editor, tr => setNumbering(tr, Math.max(1, Math.floor(Number(args.value) || 1)))); editor.commands.focus(); break;
    case 'switchFormula': { const tr = editor.state.tr; if (switchFormula(tr)) editor.view.dispatch(tr.setMeta(FormattingStep, true).scrollIntoView()); editor.commands.focus(undefined, { scrollIntoView: false }); break; }
    case 'editFormula': editSelected(editor); break;
    case 'footnoteAction': runFootnoteAction(editor, String(args.action ?? ''), String(args.id ?? '')); break;
    case 'toggleCheckbox': runListEdit(editor, tr => toggleCheckbox(tr)); editor.commands.focus(); break;
    case 'findClear': clearFind(); break;
    case 'replaceRange': {
      // A spelling suggestion: the word's own formatting stays, as TextRange.Text kept it.
      const from = Number(args.from);
      const to = Number(args.to);
      if (from >= 0 && to >= from && to <= editor.state.doc.content.size) {
        editor.view.dispatch(editor.state.tr.insertText(String(args.text ?? ''), from, to));
        editor.commands.focus();
      }
      break;
    }
    case 'setLink': setLink(editor, String(args.href ?? ''), String(args.label ?? '')); break;
    case 'removeLink': removeLink(editor); editor.commands.focus(); break;
    case 'replaceDocument': replaceDocument((args.doc as JSONContent | undefined) ?? null, (args.font as NoteFont | undefined) ?? {}); break;
    case 'cutSelection':
      if (version === args.version && args.selection && editor.state.selection.eq(Selection.fromJSON(editor.state.doc, args.selection))) {
        if (!clearCellSelection(editor)) editor.chain().focus().deleteSelection().run();
      }
      break;
    case 'pasteFragment': {
      const slice = pasted(freshFootnotes(fragmentSlice(editor, args.slice), editor.state.doc, fragmentFootnotes(editor, args.slice)));
      const selection=insertionBookmarks.get(Number(args.bookmark))?.resolve(editor.state.doc);
      insertionBookmarks.delete(Number(args.bookmark));if(!selection)break;
      insertPasted(editor,slice,selection);
      editor.commands.focus();break;
    }
    case 'pasteDocument': {
      const doc = validatedDocument(editor.schema, args.doc as JSONContent);
      const selection = args.bookmark === undefined ? editor.state.selection : insertionBookmarks.get(Number(args.bookmark))?.resolve(editor.state.doc);
      insertionBookmarks.delete(Number(args.bookmark)); if (!selection) break;
      insertPasted(editor, pasted(pastedBlocks(freshFootnotes(new Slice(doc.content, 0, 0), editor.state.doc).content, selection)), selection);
      editor.commands.focus(); break;
    }
    case 'paste':
      editor.commands.focus();
      if (typeof args.html === 'string') editor.view.pasteHTML(args.html);
      else if (typeof args.text === 'string' && !(args.literal !== true && (pasteTextTable(args.text) || pasteFormulaText(args.text))) && !pasteListText(editor, args.text)) editor.view.pasteText(args.text);
      break;
    default: name satisfies never;
  }
}

/** Plain text with a table written in it pastes a real one (with the Markdown setting, outside code). */
function pasteTextTable(text: string): boolean {
  const { selection } = editor.state, blocks = selection.$from.parent.type.spec.code ? null : textTableBlocks(editor, text);
  if (blocks) insertPasted(editor, withNoteLineSpacing(pastedBlocks(blocks, selection)), selection);
  return !!blocks;
}

/** Plain text with $...$ formulas pastes them as formulas (with the Markdown setting, outside code). */
function pasteFormulaText(text: string): boolean {
  if (!noteOptions.markdownShortcuts || editor.state.selection.$from.parent.type.spec.code) return false;
  const slice = mathTextSlice(editor.schema, text);
  if (!slice) return false;
  editor.view.dispatch(editor.state.tr.replaceSelection(slice).setMeta(FormattingStep, true).scrollIntoView());
  return true;
}

/** The menu's Paste and Cut in a field: as its keys do, a formula's own reading of LaTeX first. */
function pasteIntoField(field: HTMLInputElement | HTMLTextAreaElement, text: string) {
  const clipboardData = new DataTransfer();
  clipboardData.setData('text/plain', text);
  if (!field.dispatchEvent(new ClipboardEvent('paste', { clipboardData, cancelable: true }))) return;
  field.setRangeText(text, field.selectionStart!, field.selectionEnd!, 'end');
  field.dispatchEvent(new Event('input'));
  field.dispatchEvent(new Event('change'));
}

function fieldMenuAt(x: number, y: number, { value, selectionStart, selectionEnd }: HTMLInputElement | HTMLTextAreaElement) {
  post({ type: 'contextmenu', x, y, field: { chosen: value.slice(selectionStart!, selectionEnd!), empty: !value } });
}

function targetDividerContext(editor: Editor, target: EventTarget | null): boolean {
  if (!(target instanceof Element) || !target.matches('hr') || !editor.view.dom.contains(target)) return false;
  let pos = editor.view.posAtDOM(target, 0);
  if (editor.state.doc.nodeAt(pos)?.type.name !== 'horizontalRule' && pos > 0 && editor.state.doc.nodeAt(pos - 1)?.type.name === 'horizontalRule') pos -= 1;
  if (editor.state.doc.nodeAt(pos)?.type.name !== 'horizontalRule') return false;
  editor.view.dispatch(editor.state.tr.setSelection(NodeSelection.create(editor.state.doc, pos)));
  return true;
}

function contextMenuAt(x: number, y: number, pos?: number, footnoteOverride?: { id: string; location: 'ref' | 'body'; onNumber?: boolean } | null) {
  const at = pos ?? editor.view.posAtCoords({ left: x, top: y })?.pos;
  const image = imageState(editor);
  const attachment = attachmentState(editor.state);
  const embed = embedState(editor.state);
  const formula = formulaState(editor.state);
  const footnote = footnoteOverride ?? footnoteContext(editor.state);
  const divider = editor.state.selection instanceof NodeSelection && editor.state.selection.node.type.name === 'horizontalRule';
  const atomBlock = !!(image || attachment || embed || formula || divider || footnote?.location === 'ref' || footnote?.onNumber);
  if (at !== undefined && !atomBlock) targetTableContext(editor, at);
  const state = toolbarState(editor);
  const spelling = at === undefined || atomBlock ? {} : spellingAt(editor, at);
  post({ type: 'contextmenu', x, y, image: state.image, attachment, embed, empty: state.empty, linkHref: state.linkHref, inTable: state.inTable, table: state.table, list: state.list, formula, footnote,
    place: noteOptions.readOnly && at !== undefined ? placeAt(editor.state.doc, at, editor.state.selection) : undefined, ...spelling });
}

const fromHost = inHostOrder<HostMessage>(receive);
webview?.addEventListener('message', event => fromHost.message(event.data));
webview?.addEventListener('sharedbufferreceived', event => {
  const shared = event.getBuffer();
  const text = new TextDecoder().decode(shared);
  webview.releaseBuffer(shared);
  fromHost.text(text);
});

function beginLoad(generation: number) {
  documentGeneration = generation;
  if (!loading) editableAfterLoad = editor.isEditable;
  loading = true;
  cancelLoadFrame();
  clearTimeout(idleTimer); clearTimeout(counterTimer); cancelAnimationFrame(selectionFrame);
  selectionFrame = 0; changePosted = false;
  insertionBookmarks.clear();
}

function receive(message: HostMessage) {
  if (growing && !DuringGrowth.has(message.type)) {
    if (broken) refuse(message, 'The note is not whole.'); else held.push(message);
    return;
  }
  try {
  switch (message.type) {
    case 'embeds': showEmbeds(message.notes); break;
    case 'pageNavigation': {
      if (message.documentGeneration !== documentGeneration) break;
      let nav = document.getElementById('page-navigation');
      if (!nav) { nav = document.createElement('nav'); nav.id = 'page-navigation'; nav.className = 'page-navigation'; document.getElementById('editor')!.append(nav); }
      nav.replaceChildren(); nav.hidden = message.count === 0;
      // The note's subpages as rows of the editor's menus: a page icon, its title; then the rest and a new one.
      const heading = document.createElement('h3'); heading.textContent = message.label; nav.append(heading);
      const button = (label:string, action:string, icon:IconNode, pageId?:string) => {
        const b = document.createElement('button'); b.type = 'button'; b.className = action === 'openSubpage' ? 'page-link' : 'page-link quiet';
        const mark = createElement(icon); mark.setAttribute('aria-hidden', 'true');
        const text = document.createElement('span'); text.textContent = label;
        b.append(mark, text); b.onclick = () => post({type:'noteAction',action,pageId}); nav!.append(b);
      };
      for (const page of message.pages) button(page.title,'openSubpage',FileText,page.id);
      if (message.count > 5) button(message.all,'allSubpages',PanelLeft);
      button(message.create,'newSubpage',Plus);
      break;
    }
    case 'loadStart':
      perf.mark('start received');
      held = [];
      readAhead = false;
      setGrowing(false);
      beginLoad(message.documentGeneration);
      loadDocument(editor, message.doc, () => applyOptions(message.options));
      resetScroll();
      normalizeLoadedLists();
      document.dispatchEvent(new Event('note-options'));
      setGrowing(true);
      // The toolbar shows the caret's formatting along with the text, not when the rest is there.
      post({ type: 'selection', state: toolbarState(editor) });
      perf.mark('start shown');
      break;
    case 'load': {
      perf.mark('load received');
      const started = growing && !broken && message.documentGeneration === documentGeneration;
      if (!started) { held = []; setGrowing(false); }
      const generation = message.documentGeneration ?? documentGeneration + 1;
      beginLoad(generation);
      let whole: PMNode | null = null;
      if (started) {
        // What only the whole note tells, such as its line spacing.
        applyOptions(message.options);
        const tr = EditorState.create({ schema: editor.schema, doc: validatedDocument(editor.schema, message.doc) }).tr;
        normalizeLists(tr.doc, tr);
        whole = tr.doc;
        if (showNoteFont(givenFont(whole))) refreshListLayout();
      } else {
        loadDocument(editor, message.doc, () => applyOptions(message.options));
        resetScroll();
        normalizeLoadedLists();
      }
      perf.mark('document state installed');
      version = 0;
      reportedVersion = -1;
      lastSelectionState = '';
      const finish = () => {
        if (generation !== documentGeneration || editor.isDestroyed) return;
        try {
          editor.storage.partialNote.shown = false;
          anchorFloatingPictures(editor, message.picturePositions);
          refreshImageWrap(editor.view, true);
          perf.mark('wrap positioned');
          editor.view.dom.style.visibility = '';
          restoreEditable();
          document.dispatchEvent(new Event('note-options'));
          loading = false;
          sendSnapshot(message.id);
          perf.mark('snapshot sent');
          if (growing) { readAhead = scroller.scrollTop > 0; endGrowth(); }
          queueSelectionState();
          scheduleCounts();
          cancelLoadFrame = afterLayout(() => {
            if (generation !== documentGeneration || editor.isDestroyed) return;
            perf.mark(document.visibilityState === 'hidden' ? 'hidden document ready' : 'first presented frame');
            resetSpelling(editor, noteOptions.spellCheck);
          });
        } catch (error) { fail(error); }
      };
      const fail = (error: unknown) => {
        restoreEditable(); loading = abandonGrowth(String(error));
        post({ type:'invalid', replyTo:message.id, error:String(error) });
      };
      if (whole) {
        cancelLoadFrame = growDocument(editor, whole, finish, fail);
        break;
      }
      let canvasPictures = false;
      editor.state.doc.descendants(n => { if (n.type.name === 'image' && n.attrs.wrap !== 'inline' && n.attrs.positioning === 'canvas') canvasPictures = true; });
      if (message.picturePositions?.length || canvasPictures) {
        // Only a load that waits for a frame can be typed into before it is done. The lock is not
        // free: the browser restyles every line, half a second in a note of 17,000.
        editor.setEditable(false, false);
        editor.view.dom.style.visibility = 'hidden';
        cancelLoadFrame = afterLayout(finish);
      } else finish();
      break;
    }
    case 'flush':
      if (editor.view.dom.querySelector('.note-picture')) {
        const current=editor;
        afterLayout(()=> { if (editor===current && !current.isDestroyed) { refreshImageWrap(current.view,true); sendSnapshot(message.id); } });
      }
      // The host has this very document: it is not sent again, which takes a while for a long note.
      else if (message.known === version) post({ replyTo: message.id, type: 'current' });
      else sendSnapshot(message.id);
      break;
    case 'parseClipboardHtml':
      post({replyTo:message.id,type:'parsedClipboardHtml',...readClipboard(editor,message.html,message.text)});break;
    case 'copySelection': {
      const text = clipboardText(editor.state.doc, editor.state.selection.from, editor.state.selection.to);
      const grid = tableClipboard(editor.state);
      post({ replyTo: message.id, type: 'clipboard', image:imageState(editor), text: grid ?? text, ...selectionFragment(editor), grid, version, selection: editor.state.selection.toJSON() });
      break;
    }
    case 'prepareOutput':
      void prepareOutput(editor,message).then(result=>post({replyTo:message.id,type:'outputReady',...result}))
        .catch(error=>post({replyTo:message.id,type:'invalid',error:String(error)}));
      break;
    case 'drawSvg':
      void drawSvg(message.svg).then(result => post({ replyTo: message.id, type: 'drawnSvg', ...result }))
        .catch(error => post({ replyTo: message.id, type: 'invalid', error: String(error) }));
      break;
    case 'pictureInsertion': {
      const at = Math.max(1, Math.min(editor.state.doc.content.size - 1, message.at ?? editor.state.selection.from));
      const $at = editor.state.doc.resolve(at);
      const parent = editor.view.nodeDOM($at.before()) as HTMLElement | null;
      const rect = parent?.getBoundingClientRect(), caret = editor.view.coordsAtPos(at);
      const bookmark = ++nextBookmark;
      insertionBookmarks.set(bookmark, (message.at === undefined ? editor.state.selection : TextSelection.near($at)).getBookmark());
      while (insertionBookmarks.size > 16) insertionBookmarks.delete(insertionBookmarks.keys().next().value!);
      post({ replyTo: message.id, type: 'pictureInsertion', at, bookmark, x: rect ? Math.max(0, (caret.left - rect.left) / noteOptions.zoom) : 0,
        y: rect ? Math.max(0, (caret.top - rect.top) / noteOptions.zoom) : 0 }); break;
    }
    case 'selectionText': {
      const { from, to } = editor.state.selection;
      post({ replyTo: message.id, type: 'selectionText', text: editor.state.doc.textBetween(from, to, '\n', ImageSlot) });
      break;
    }
    case 'find':
    case 'findStep':
    case 'replaceMatch':
    case 'replaceAll': {
      const query: FindQuery = { query: message.query ?? '', matchCase: !!message.matchCase, wholeWord: !!message.wholeWord };
      let reply: Record<string, unknown>;
      if (message.type === 'find') reply = { count: find(editor, query) };
      else if (message.type === 'findStep') reply = findStep(editor, query, (message.direction ?? 1) < 0 ? -1 : 1, !!message.wrap, message.highlight !== false);
      else if (message.type === 'replaceMatch') reply = { replaced: replaceMatch(editor, query, message.text ?? '') ? 1 : 0 };
      else reply = { replaced: replaceAll(editor, query, message.text ?? '') };
      post({ replyTo: message.id, type: message.type, ...reply });
      break;
    }
    case 'selectLink':
      post({ replyTo: message.id, type: 'selectLink', ...(selectLink(editor) ?? {}) });
      break;
    case 'options':
      applyOptions(message.options);
      break;
    case 'command':
      if (isCommand(message.name)) runCommand(message.name, message.args ?? {});
      else post({ type: 'unknownCommand', name: message.name });
      break;
    case 'painted': {
      // Answered once the page has drawn a frame with the pictures in view, so a picture of the view
      // shows the note whole. A slow picture holds the answer back for a quarter second at most.
      const shown = [...editor.view.dom.querySelectorAll<HTMLImageElement>('img.picture-content')].filter(img => {
        const box = img.getBoundingClientRect();
        return box.bottom > 0 && box.top < innerHeight && box.width > 0;
      });
      const decoded = Promise.allSettled([...shown.map(img => img.decode()), mathReady(editor.state.doc)]);
      const answer = () => requestAnimationFrame(() => requestAnimationFrame(() => post({ replyTo: message.id, type: 'painted' })));
      // Asked for by a width it was just given, it may hear the question before the new width.
      const wide = message.width;
      const fits = wide === undefined ? Promise.resolve() : new Promise<void>(done => {
        const check = () => { if (Math.abs(innerWidth - wide) <= 1) { removeEventListener('resize', check); done(); } };
        addEventListener('resize', check);
        check();
      });
      void Promise.race([Promise.all([decoded, fits]), new Promise(done => setTimeout(done, 250))]).then(answer);
      break;
    }
    case 'showPlace':
      post({ replyTo: message.id, type: 'showPlace', found: showPlace(editor, scroller, message.place) });
      break;
    case 'focus':
      // Native menus return focus after their action. A formula or callout field opened by
      // that action already owns it; focusing the surface again would immediately close it.
      if (!(document.activeElement instanceof HTMLInputElement || document.activeElement instanceof HTMLTextAreaElement)
        || !editor.view.dom.contains(document.activeElement)) editor?.commands.focus(undefined, { scrollIntoView: !growing && !readAhead });
      readAhead = false;
      break;
    case 'spellReset':
      noteOptions.spellCheck = message.enabled;
      resetSpelling(editor, message.enabled);
      break;
    case 'spellResults':
      applySpelling(editor, message);
      break;
  }
  } catch (error) {
    // The start of a note that cannot be shown is only late: the whole note follows.
    if (message.type === 'loadStart') return;
    if (message.type === 'load') { restoreEditable(); loading = abandonGrowth(String(error)); }
    post({ type: 'invalid', error: String(error), ...('id' in message ? { replyTo: message.id } : {}) });
  }
}

function keyName(event: KeyboardEvent): string {
  return [event.ctrlKey ? 'ctrl' : '', event.shiftKey ? 'shift' : '', event.altKey ? 'alt' : '', event.key.toLowerCase()].filter(Boolean).join('+');
}

// Workspace, find and paste keys belong to the app, not the page.
window.addEventListener('keydown', event => {
  if (event.isComposing) return;
  if (event.key === 'Escape' && document.querySelector('.structural-menu:not([hidden]),.note-callout-menu')) return;
  if (event.key === 'Control') document.body.classList.add('ctrl-held');
  if (event.key === 'Alt') document.body.classList.remove('ctrl-held');
  const name = keyName(event);
  const field = inField(event);
  if (ForwardedShortcuts.has(name) && !(field && FieldKeys.has(name))) {
    event.preventDefault();
    // Ctrl+K over chosen text links it, as in Notion; with nothing chosen it finds a document.
    post({ type: 'shortcut', key: name === 'ctrl+k' && !field && !editor.state.selection.empty ? 'ctrl+k:link' : name });
  } else if (event.key === 'Escape' && !event.ctrlKey && !isSlashMenuOpen() && !field) {
    // Out of a footnote first, back to its number.
    if (leaveFootnote(editor)) { event.preventDefault(); return; }
    post({ type: 'shortcut', key: 'escape' });
  } else if (event.key === 'ContextMenu' || name === 'shift+f10') {
    event.preventDefault();
    if (isField(event.target) && event.target.selectionStart !== null) { const box = event.target.getBoundingClientRect(); fieldMenuAt(box.left, box.bottom, event.target); return; }
    const at = editor.view.coordsAtPos(editor.state.selection.head);
    contextMenuAt(at.left, at.bottom, editor.state.selection.head);
  }
}, true);
window.addEventListener('keyup', event => {
  if (event.key === 'Control') document.body.classList.remove('ctrl-held');
  // Letting go of Alt (AltGr) while Ctrl is still held shows the link hints again.
  if (event.key === 'Alt' && event.ctrlKey) document.body.classList.add('ctrl-held');
});
window.addEventListener('blur', () => document.body.classList.remove('ctrl-held'));

window.addEventListener('wheel', event => {
  if (!event.ctrlKey) return;
  event.preventDefault();
  post({ type: 'zoom', delta: event.deltaY < 0 ? 1 : -1 });
}, { passive: false });

// A press in such a field chooses anew, also on words chosen already: Chrome would carry those off, and
// drop them into the note. (Past clientWidth is the field's scroll bar.)
window.addEventListener('mousedown', event => {
  const field = event.target;
  if (!isField(field) || event.button || event.shiftKey || event.detail > 1 || field.selectionEnd === null || event.offsetX > field.clientWidth) return;
  field.setSelectionRange(field.selectionEnd, field.selectionEnd);
}, true);

window.addEventListener('contextmenu', event => {
  event.preventDefault();
  if (isField(event.target) && event.target.selectionStart !== null) { fieldMenuAt(event.clientX, event.clientY, event.target); return; }
  const onImage = !!targetImageContext(editor, event.target);
  const onAttachment = !onImage && targetAttachmentContext(editor, event.target);
  const onEmbed = !onImage && !onAttachment && targetEmbedContext(editor, event.target);
  const onFormula = !onImage && !onAttachment && !onEmbed && targetFormulaContext(editor, event.target);
  const onDivider = !onImage && !onAttachment && !onEmbed && !onFormula && targetDividerContext(editor, event.target);
  const onFootnote = !onImage && !onAttachment && !onEmbed && !onFormula && !onDivider ? targetFootnoteContext(editor, event.target) : null;
  if (!onImage && !onAttachment && !onEmbed && !onFormula && !onDivider && onFootnote?.location !== 'ref' && editor.state.selection instanceof NodeSelection) {
    const at = editor.view.posAtCoords({ left: event.clientX, top: event.clientY })?.pos;
    if (at !== undefined) editor.view.dispatch(editor.state.tr.setSelection(TextSelection.near(editor.state.doc.resolve(at))));
  }
  contextMenuAt(event.clientX, event.clientY, undefined, onFootnote);
});

// Ctrl+click opens a link; a plain click only places the caret, as before. A note shown to be read has none.
document.addEventListener('click', event => {
  const link = (event.target as Element | null)?.closest('a[href]');
  if (!link || !(event.ctrlKey || noteOptions.readOnly || link.closest('.footnote-card')) || event.altKey) return;
  event.preventDefault();
  post({ type: 'link', href: link.getAttribute('href') });
}, true);

onFontLineRequest(families => post({ type: 'fontLines', families }));
onSpellRequest(post);
const scroller = document.getElementById('editor')!;
const textInput = restingTextInput(() => editor?.view, scroller);
const typedSince = typedCounter(() => editor?.view);
const resetScroll = smoothWheel(scroller, textInput);
// The page keeps its active element when the app takes the focus, so both must say so.
const scrollbars = noteScrollbar(scroller, () => document.hasFocus() && !!editor?.view.hasFocus(), textInput);
onSlashLink(() => post({ type: 'slashLink' }));
editor = createEditor(undefined);
guardHalfLoaded(editor.view.dom);
document.addEventListener('note-layout', () => {
  if (loading || editor.isDestroyed) return;
  refreshPictures(editor); refreshTables(editor); refreshImageWrap(editor.view, true); refreshFormulas(editor.view.dom);
  relayoutSpelling(editor); refreshFindHighlights(editor);
});
// For probes and diagnostics (DevTools in Debug builds).
Object.assign(window, { scriblucent: { editor: () => editor, perf, misspelled: () => misspelledWords(editor) } });
post({ type: 'ready' });
