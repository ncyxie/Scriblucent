import { Editor, type JSONContent } from '@tiptap/core';
import { compact } from './compact';
import { noteExtensions } from './extensions';
import { clearFormatting, currentFontSize, setFontSize, steppedFontSize } from './keymap';
import { noteOptions, onFontLineRequest, setFontLines, type EditorOptions } from './options';
import { FormattingStep, indentBlocks, rescaleIndents, setLineSpacing, withNoteLineSpacing } from './paragraphs';
import { perf } from './perf';
import { toolbarState } from './state';
import { ImageSlot, clipboardText, countDocument } from './text';

// Messages to and from the host (Scriblucent/Controls/WebEditorSurface.cs).
type HostMessage =
  | { type: 'load'; id: number; doc: JSONContent; options: EditorOptions }
  | { type: 'flush'; id: number }
  | { type: 'copySelection'; id: number }
  | { type: 'selectionText'; id: number }
  | { type: 'options'; options: EditorOptions }
  | { type: 'command'; name: string; args: Record<string, unknown> }
  | { type: 'focus' };

interface WebView {
  postMessage(message: unknown): void;
  addEventListener(type: 'message', listener: (event: MessageEvent) => void): void;
}

const webview = (window as unknown as { chrome?: { webview?: WebView } }).chrome?.webview;
const post = (message: Record<string, unknown>) => webview?.postMessage(message);

const IdleSnapshotMs = 400;
const CounterDelayMs = 150;
// Keys that belong to the app: workspace, find, and paste (which runs the app's paste rules).
const ForwardedShortcuts = new Set(['ctrl+s', 'ctrl+w', 'ctrl+f', 'ctrl+h', 'ctrl+tab', 'ctrl+shift+tab', 'f3', 'shift+f3', 'ctrl+v', 'shift+insert']);

let editor: Editor;
let version = 0;
let reportedVersion = -1;
let changePosted = false;
let idleTimer = 0;
let counterTimer = 0;
let lastSelectionState = '';
let selectionQueued = false;

function createEditor(doc: JSONContent | undefined): Editor {
  return new Editor({
    element: document.getElementById('editor')!,
    content: doc,
    enableContentCheck: true,
    onContentError: ({ error, disableCollaboration }) => {
      disableCollaboration();
      post({ type: 'invalid', error: String(error) });
    },
    editorProps: {
      attributes: { spellcheck: 'false', autocorrect: 'off', autocapitalize: 'off', 'aria-label': 'Note text', class: 'note-surface' },
      clipboardTextSerializer: slice => clipboardText(slice.content),
      transformPastedText: text => text.split(ImageSlot).join(' '),
      transformPastedHTML: html => html.split(ImageSlot).join(' '),
      transformPasted: slice => withNoteLineSpacing(slice),
    },
    extensions: noteExtensions(),
    onTransaction: ({ transaction }) => {
      if (transaction.docChanged) documentChanged();
      queueSelectionState();
    },
    onBlur: () => {
      if (reportedVersion !== version) sendSnapshot();
    },
  });
}

function documentChanged() {
  version++;
  if (!changePosted) {
    changePosted = true;
    // One report per task (a paste or command is many transactions). Not per frame: a hidden
    // tab gets no frames, and the app must still hear about its last keystroke.
    queueMicrotask(() => {
      changePosted = false;
      post({ type: 'changed', version });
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

function snapshot(): Record<string, unknown> {
  reportedVersion = version;
  return { type: 'snapshot', version, doc: compact(editor.getJSON(), editor.schema) };
}

function sendSnapshot(replyTo?: number) {
  clearTimeout(idleTimer);
  post(replyTo === undefined ? snapshot() : { ...snapshot(), replyTo });
}

function queueSelectionState() {
  if (selectionQueued) return;
  selectionQueued = true;
  requestAnimationFrame(() => {
    selectionQueued = false;
    const state = toolbarState(editor);
    const serialized = JSON.stringify(state);
    if (serialized === lastSelectionState) return;
    lastSelectionState = serialized;
    post({ type: 'selection', state });
  });
}

function applyOptions(options: EditorOptions) {
  Object.assign(noteOptions, Object.fromEntries(Object.entries(options)
    .filter(([key, value]) => key !== 'theme' && key !== 'fontLines' && value !== undefined && value !== null)));
  if (options.fontLines) setFontLines(options.fontLines);
  const root = document.documentElement.style;
  for (const [name, value] of Object.entries(options.theme ?? {})) root.setProperty(`--${name}`, value);
  root.setProperty('--note-font', `"${noteOptions.fontFamily}", "Segoe UI Symbol", sans-serif`);
  root.setProperty('--note-size', `${noteOptions.fontSize}px`);
  root.setProperty('--note-line', String(noteOptions.lineSpacing));
  root.setProperty('--note-zoom', String(noteOptions.zoom));
  root.setProperty('--indent', `${Math.max(24, noteOptions.indentSize)}px`);
  root.setProperty('--lh', String(noteOptions.lineSpacingMultiplier));
  document.body.classList.toggle('no-wrap', noteOptions.wordWrap === false);
  document.body.classList.toggle('reduced-motion', noteOptions.reducedMotion === true);
  if (editor) scheduleCounts();
}

/** Formatting from the toolbar; it is its own undo step (undoSteps.ts). */
function formatting() {
  return editor.chain().focus();
}

/** Replaces the whole note as one undoable step (history restore, opening a file, clearing). */
function replaceDocument(doc: JSONContent | null) {
  const content = doc ? editor.schema.nodeFromJSON(doc).content : editor.schema.topNodeType.createAndFill()!.content;
  const tr = editor.state.tr.replaceWith(0, editor.state.doc.content.size, content);
  editor.view.dispatch(tr.setMeta(FormattingStep, true).scrollIntoView());
  editor.commands.focus('start');
}

function runCommand(name: string, args: Record<string, unknown>) {
  const value = args.value === undefined || args.value === null ? null : String(args.value);
  switch (name) {
    case 'bold': formatting().toggleBold().run(); break;
    case 'italic': formatting().toggleItalic().run(); break;
    case 'underline': formatting().toggleUnderline().run(); break;
    case 'strike': formatting().toggleStrike().run(); break;
    case 'subscript': formatting().toggleSubscript().run(); break;
    case 'superscript': formatting().toggleSuperscript().run(); break;
    case 'align': value ? formatting().setTextAlign(value).run() : formatting().unsetTextAlign().run(); break;
    case 'undo': editor.chain().focus().undo().run(); break;
    case 'redo': editor.chain().focus().redo().run(); break;
    case 'selectAll': editor.chain().focus().selectAll().run(); break;
    case 'fontFamily': value ? formatting().setFontFamily(value).run() : formatting().unsetFontFamily().run(); break;
    case 'fontSize': value ? setFontSize(editor, Number(value)) : formatting().unsetFontSize().run(); break;
    case 'growFont': setFontSize(editor, steppedFontSize(currentFontSize(editor), 1)); break;
    case 'shrinkFont': setFontSize(editor, steppedFontSize(currentFontSize(editor), -1)); break;
    case 'color': value ? formatting().setColor(value).run() : formatting().unsetColor().run(); break;
    case 'highlight': value ? formatting().setHighlight({ color: value }).run() : formatting().unsetHighlight().run(); break;
    case 'clearFormatting': clearFormatting(editor); break;
    case 'lineSpacing': setLineSpacing(editor, Number(args.value) || 1); editor.commands.focus(); break;
    case 'indent': indentBlocks(editor, Number(args.direction) < 0 ? -1 : 1); editor.commands.focus(); break;
    case 'rescaleIndent': rescaleIndents(editor, Number(args.from), Number(args.to)); break;
    case 'insertText': editor.chain().focus().insertContent(String(args.text ?? '')).run(); break;
    case 'replaceDocument': replaceDocument((args.doc as JSONContent | undefined) ?? null); break;
    case 'deleteSelection': editor.chain().focus().deleteSelection().run(); break;
    case 'paste':
      editor.commands.focus();
      if (typeof args.html === 'string') editor.view.pasteHTML(args.html);
      else if (typeof args.text === 'string') editor.view.pasteText(args.text);
      break;
    default: post({ type: 'unknownCommand', name });
  }
}

function contextMenuAt(x: number, y: number) {
  const state = toolbarState(editor);
  post({ type: 'contextmenu', x, y, empty: state.empty, linkHref: state.linkHref, inTable: state.inTable, list: state.list });
}

webview?.addEventListener('message', event => {
  const message = event.data as HostMessage;
  switch (message.type) {
    case 'load':
      // A fresh editor per document: a clean undo history and version baseline.
      editor?.destroy();
      applyOptions(message.options);
      editor = createEditor(message.doc);
      version = 0;
      lastSelectionState = '';
      sendSnapshot(message.id);
      scheduleCounts();
      queueSelectionState();
      break;
    case 'flush':
      sendSnapshot(message.id);
      break;
    case 'copySelection': {
      const { dom, text } = editor.view.serializeForClipboard(editor.state.selection.content());
      post({ replyTo: message.id, type: 'clipboard', text, html: dom.innerHTML });
      break;
    }
    case 'selectionText': {
      const { from, to } = editor.state.selection;
      post({ replyTo: message.id, type: 'selectionText', text: editor.state.doc.textBetween(from, to, '\n', ImageSlot) });
      break;
    }
    case 'options':
      applyOptions(message.options);
      break;
    case 'command':
      runCommand(message.name, message.args ?? {});
      break;
    case 'focus':
      editor?.commands.focus();
      break;
  }
});

function keyName(event: KeyboardEvent): string {
  return [event.ctrlKey ? 'ctrl' : '', event.shiftKey ? 'shift' : '', event.altKey ? 'alt' : '', event.key.toLowerCase()].filter(Boolean).join('+');
}

// Workspace, find and paste keys belong to the app, not the page.
window.addEventListener('keydown', event => {
  if (event.isComposing) return;
  if (event.key === 'Control') document.body.classList.add('ctrl-held');
  if (event.key === 'Alt') document.body.classList.remove('ctrl-held');
  const name = keyName(event);
  if (ForwardedShortcuts.has(name)) {
    event.preventDefault();
    post({ type: 'shortcut', key: name });
  } else if (event.key === 'Escape' && !event.ctrlKey) {
    post({ type: 'shortcut', key: 'escape' });
  } else if (event.key === 'ContextMenu' || name === 'shift+f10') {
    event.preventDefault();
    const at = editor.view.coordsAtPos(editor.state.selection.head);
    contextMenuAt(at.left, at.bottom);
  }
}, true);
window.addEventListener('keyup', event => {
  if (event.key === 'Control') document.body.classList.remove('ctrl-held');
});
window.addEventListener('blur', () => document.body.classList.remove('ctrl-held'));

window.addEventListener('wheel', event => {
  if (!event.ctrlKey) return;
  event.preventDefault();
  post({ type: 'zoom', delta: event.deltaY < 0 ? 1 : -1 });
}, { passive: false });

window.addEventListener('contextmenu', event => {
  event.preventDefault();
  contextMenuAt(event.clientX, event.clientY);
});

// Ctrl+click opens a link; a plain click only places the caret, as before.
document.addEventListener('click', event => {
  const link = (event.target as Element | null)?.closest('a[href]');
  if (!link || !event.ctrlKey || event.altKey) return;
  event.preventDefault();
  post({ type: 'link', href: link.getAttribute('href') });
}, true);

onFontLineRequest(families => post({ type: 'fontLines', families }));
editor = createEditor(undefined);
// For probes and diagnostics (DevTools in Debug builds).
Object.assign(window, { scriblucent: { editor: () => editor, perf } });
post({ type: 'ready' });
