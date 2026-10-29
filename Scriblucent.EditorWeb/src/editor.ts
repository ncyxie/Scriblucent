import { Editor, type JSONContent } from '@tiptap/core';
import { StarterKit } from '@tiptap/starter-kit';
import { TaskItem, TaskList } from '@tiptap/extension-list';
import { TableKit } from '@tiptap/extension-table';
import { Color, FontFamily, FontSize, TextStyle } from '@tiptap/extension-text-style';
import { Highlight } from '@tiptap/extension-highlight';
import { Subscript } from '@tiptap/extension-subscript';
import { Superscript } from '@tiptap/extension-superscript';
import { TextAlign } from '@tiptap/extension-text-align';
import { compact } from './compact';
import { NoteFormat, NoteImage } from './schema';
import { perf } from './perf';

// Messages to and from the host (Scriblucent/Controls/WebEditorSurface.cs).
type HostMessage =
  | { type: 'load'; id: number; doc: JSONContent; options: EditorOptions }
  | { type: 'flush'; id: number }
  | { type: 'options'; options: EditorOptions }
  | { type: 'command'; name: string; args: Record<string, unknown> }
  | { type: 'focus' };

interface EditorOptions {
  fontFamily?: string;
  fontSize?: number;
  lineSpacing?: number;
  wordWrap?: boolean;
  zoom?: number;
  reducedMotion?: boolean;
  theme?: Record<string, string>;
}

interface WebView {
  postMessage(message: unknown): void;
  addEventListener(type: 'message', listener: (event: MessageEvent) => void): void;
}

const webview = (window as unknown as { chrome?: { webview?: WebView } }).chrome?.webview;
const post = (message: Record<string, unknown>) => webview?.postMessage(message);

const IdleSnapshotMs = 400;
const ForwardedShortcuts = new Set(['ctrl+s', 'ctrl+w', 'ctrl+f', 'ctrl+h', 'ctrl+p', 'ctrl+tab', 'ctrl+shift+tab', 'f3', 'shift+f3']);

let editor: Editor;
let version = 0;
let reportedVersion = -1;
let changePosted = false;
let idleTimer = 0;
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
    },
    extensions: [
      StarterKit.configure({
        blockquote: false,
        code: false,
        codeBlock: false,
        heading: false,
        horizontalRule: false,
        trailingNode: false,
        link: { openOnClick: false, autolink: true, linkOnPaste: true },
      }),
      TaskList,
      TaskItem.configure({ nested: true }),
      TableKit.configure({ table: { resizable: true } }),
      TextStyle,
      FontFamily,
      FontSize,
      Color,
      Highlight.configure({ multicolor: true }),
      Subscript,
      Superscript,
      TextAlign.configure({ types: ['paragraph'] }),
      NoteFormat,
      NoteImage,
    ],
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
    const style = editor.getAttributes('textStyle');
    const state = {
      bold: editor.isActive('bold'),
      italic: editor.isActive('italic'),
      underline: editor.isActive('underline'),
      strike: editor.isActive('strike'),
      subscript: editor.isActive('subscript'),
      superscript: editor.isActive('superscript'),
      fontFamily: style.fontFamily ?? null,
      fontSize: style.fontSize ?? null,
      color: style.color ?? null,
      highlight: editor.getAttributes('highlight').color ?? null,
      list: ['taskList', 'orderedList', 'bulletList'].find(name => editor.isActive(name)) ?? null,
      align: editor.getAttributes('paragraph').textAlign ?? null,
      inTable: editor.isActive('table'),
      empty: editor.state.selection.empty,
      canUndo: editor.can().undo(),
      canRedo: editor.can().redo(),
    };
    const serialized = JSON.stringify(state);
    if (serialized === lastSelectionState) return;
    lastSelectionState = serialized;
    post({ type: 'selection', state });
  });
}

function applyOptions(options: EditorOptions) {
  const root = document.documentElement.style;
  for (const [name, value] of Object.entries(options.theme ?? {})) root.setProperty(`--${name}`, value);
  if (options.fontFamily) root.setProperty('--note-font', `"${options.fontFamily}", "Segoe UI Symbol", sans-serif`);
  if (options.fontSize) root.setProperty('--note-size', `${options.fontSize}px`);
  if (options.lineSpacing) root.setProperty('--note-line', String(options.lineSpacing));
  if (options.zoom) root.setProperty('--note-zoom', String(options.zoom));
  document.body.classList.toggle('no-wrap', options.wordWrap === false);
  document.body.classList.toggle('reduced-motion', options.reducedMotion === true);
}

function runCommand(name: string, args: Record<string, unknown>) {
  const chain = editor.chain().focus();
  switch (name) {
    case 'bold': chain.toggleBold().run(); break;
    case 'italic': chain.toggleItalic().run(); break;
    case 'underline': chain.toggleUnderline().run(); break;
    case 'strike': chain.toggleStrike().run(); break;
    case 'undo': chain.undo().run(); break;
    case 'redo': chain.redo().run(); break;
    case 'selectAll': chain.selectAll().run(); break;
    case 'fontFamily': args.value ? chain.setFontFamily(String(args.value)).run() : chain.unsetFontFamily().run(); break;
    case 'fontSize': args.value ? chain.setFontSize(`${args.value}px`).run() : chain.unsetFontSize().run(); break;
    case 'color': args.value ? chain.setColor(String(args.value)).run() : chain.unsetColor().run(); break;
    case 'highlight': args.value ? chain.setHighlight({ color: String(args.value) }).run() : chain.unsetHighlight().run(); break;
    case 'clearFormatting': chain.unsetAllMarks().run(); break;
    case 'insertText': chain.insertContent(String(args.text ?? '')).run(); break;
    default: post({ type: 'unknownCommand', name });
  }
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
      break;
    case 'flush':
      sendSnapshot(message.id);
      break;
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
  const key = event.key.toLowerCase();
  return [event.ctrlKey ? 'ctrl' : '', event.shiftKey ? 'shift' : '', event.altKey ? 'alt' : '', key].filter(Boolean).join('+');
}

// Workspace and window shortcuts belong to the app, not the page.
window.addEventListener('keydown', event => {
  if (event.key === 'Control') document.body.classList.add('ctrl-held');
  const name = keyName(event);
  if (ForwardedShortcuts.has(name) || (event.key === 'Escape' && !event.ctrlKey)) {
    if (event.key !== 'Escape') event.preventDefault();
    post({ type: 'shortcut', key: name });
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
  post({ type: 'contextmenu', x: event.clientX, y: event.clientY, empty: editor?.state.selection.empty ?? true });
});

// Ctrl+click opens a link; a plain click only places the caret, as before.
document.addEventListener('click', event => {
  const link = (event.target as Element | null)?.closest('a[href]');
  if (!link || !event.ctrlKey) return;
  event.preventDefault();
  post({ type: 'link', href: link.getAttribute('href') });
}, true);

editor = createEditor(undefined);
// For probes and diagnostics (DevTools in Debug builds).
Object.assign(window, { scriblucent: { editor: () => editor, perf } });
post({ type: 'ready' });
