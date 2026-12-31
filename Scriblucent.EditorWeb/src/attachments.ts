import { Node, type Editor } from '@tiptap/core';
import { NodeSelection, type EditorState } from '@tiptap/pm/state';
import type { PageMessage } from './protocol';
import { noteOptions } from './options';
import { blockMenu, deleteBlockNode, menuSeparator } from './blockMenu';
import { createBlockDragHandle, createDragCard, startBlockDrag } from './dropLine';
import { createElement, Play, Pause, RotateCcw, Download, ExternalLink, Eye, File, FileText, FileAudio, FileVideo, Trash2, type IconNode } from 'lucide';
const icons: Record<string, IconNode> = { play: Play, pause: Pause, restart: RotateCcw, saveCopy: Download, openExternal: ExternalLink, preview: Eye, delete: Trash2 };
function showIcon(button: HTMLButtonElement, key: string) { const icon = createElement(icons[key]); icon.setAttribute('aria-hidden', 'true'); button.replaceChildren(icon); }

let send: (message: PageMessage) => void = () => {};
export const onNoteAction = (handler: typeof send) => { send = handler; };
export function noteAction(action: string, attrs: Record<string, unknown> = {}) { send({ type: 'noteAction', action, ...attrs }); }
const label = (key: string, fallback: string) => noteOptions.menuStrings?.[key] ?? fallback;
const audioCards = new Set<{ src: string; button: HTMLButtonElement }>();
const attachmentPositions = new WeakMap<HTMLElement, () => number | undefined>();
let activeAudioSrc = '';
let activeAudioPlaying = false;
function syncSliderFill(input: HTMLInputElement) {
  const min = Number(input.min) || 0, max = Number(input.max) || 100, val = Number(input.value);
  const frac = max <= min ? 0 : Math.max(0, Math.min(1, (val - min) / (max - min)));
  input.style.setProperty('--slider-frac', String(frac));
}
export function audioState(src: string, playing: boolean, volume?: number) {
  activeAudioSrc = src;
  activeAudioPlaying = playing;
  if (volume !== undefined && Number.isFinite(volume)) { noteOptions.audioVolume = volume; document.querySelectorAll<HTMLInputElement>('.attachment-volume').forEach(input => { input.value = String(volume); syncSliderFill(input); }); }
  for (const card of audioCards) {
    const active = card.src === src && playing, key = active ? 'pause' : 'play';
    showIcon(card.button, key); card.button.dataset.labelKey = key;
    card.button.title = label(key, active ? 'Pause' : 'Play'); card.button.setAttribute('aria-label', card.button.title);
    card.button.setAttribute('aria-pressed', String(active));
  }
}

/** Selects the attachment under a right-click so the native context menu acts on it. */
export function targetAttachmentContext(editor: Editor, target: EventTarget | null): boolean {
  const dom = target instanceof Element && !target.closest('.structural-menu') ? target.closest<HTMLElement>('.note-attachment') : null;
  if (!dom || !editor.view.dom.contains(dom)) return false;
  const pos = attachmentPositions.get(dom)?.();
  if (pos === undefined || editor.state.doc.nodeAt(pos)?.type.name !== 'attachment') return false;
  editor.view.dispatch(editor.state.tr.setSelection(NodeSelection.create(editor.state.doc, pos)));
  return true;
}

/** The selected attachment, for the native right-click menu. */
export function attachmentState(state: EditorState) {
  const { selection } = state;
  if (!(selection instanceof NodeSelection) || selection.node.type.name !== 'attachment') return null;
  const { src, name, mime } = selection.node.attrs;
  const mimeText = String(mime ?? '');
  const audio = /^audio\//.test(mimeText);
  const previewable = mimeText === 'application/pdf' || mimeText === 'video/mp4' || mimeText === 'video/webm';
  return { src: String(src ?? ''), name: String(name ?? ''), mime: mimeText, audio, previewable, playing: audio && activeAudioPlaying && activeAudioSrc === String(src ?? '') };
}

export const NoteAttachment = Node.create({
  name: 'attachment', group: 'block', atom: true, draggable: false,
  addAttributes: () => Object.fromEntries(['mediaId', 'src', 'name', 'size', 'mime'].map(key => [key, { default: key === 'size' ? 0 : '', parseHTML: (e: HTMLElement) => key === 'size' ? Number(e.dataset[key]) : e.dataset[key], renderHTML: (a: Record<string, unknown>) => ({ [`data-${key === 'mediaId' ? 'media-id' : key}`]: a[key] }) }])),
  parseHTML: () => [{ tag: 'div[data-note-attachment]' }],
  renderHTML: ({ node, HTMLAttributes }) => ['div', { ...HTMLAttributes, 'data-note-attachment': '' }, `[${node.attrs.name}]`],
  addNodeView: () => ({ node, view, getPos }) => {
    const dom = document.createElement('div'); dom.className = 'note-attachment'; dom.contentEditable = 'false';
    attachmentPositions.set(dom, getPos as () => number | undefined);
    const dragHandle = createBlockDragHandle();
    const audio = /^audio\//.test(node.attrs.mime), video = /^video\//.test(node.attrs.mime), pdf = node.attrs.mime === 'application/pdf';
    const badge = document.createElement('span'); badge.className = 'attachment-kind';
    const fileIcon = createElement(audio ? FileAudio : video ? FileVideo : pdf ? FileText : File); fileIcon.setAttribute('aria-hidden', 'true'); badge.append(fileIcon);
    const text = document.createElement('div'); text.className = 'attachment-description';
    const title = document.createElement('strong'); title.textContent = node.attrs.name; title.title = node.attrs.name;
    const subtitle = document.createElement('span'), size = Number(node.attrs.size), name = String(node.attrs.name);
    const extension = name.lastIndexOf('.') > 0 ? name.slice(name.lastIndexOf('.') + 1).toUpperCase() : '';
    const bytes = size < 1024 ? `${size} B` : size < 1048576 ? `${Math.ceil(size / 1024)} KB` : `${(size / 1048576).toFixed(1)} MB`;
    subtitle.textContent = [extension, bytes].filter(Boolean).join(' · ');
    text.append(title, subtitle); dom.append(dragHandle, badge, text);
    const actions = document.createElement('div'); actions.className = 'attachment-actions'; dom.append(actions);
    const menu = document.createElement('div'); menu.className = 'container-actions attachment-menu'; dom.append(menu);
    const controls: HTMLButtonElement[] = [];
    function button(parent: HTMLElement, key: string, fallback: string, onClick: () => void) {
      const b = document.createElement('button'); b.type = 'button'; b.dataset.labelKey = key; b.title = label(key, fallback); b.setAttribute('aria-label', b.title);
      showIcon(b, key);
      if (parent === menu) { const caption = document.createElement('span'); caption.textContent = b.title; b.append(caption); }
      b.addEventListener('mousedown', e => e.preventDefault()); b.addEventListener('click', onClick); parent.append(b); controls.push(b); return b;
    }
    const actionButton = (parent: HTMLElement, key: string, fallback: string, action: string) =>
      button(parent, key, fallback, () => noteAction(action, { src: node.attrs.src, name: node.attrs.name, mime: node.attrs.mime }));
    let card: { src: string; button: HTMLButtonElement } | null = null;
    let volume: HTMLInputElement | null = null;
    if (audio || pdf || ['video/mp4', 'video/webm'].includes(node.attrs.mime)) {
      const play = actionButton(actions, audio ? 'play' : 'preview', audio ? 'Play' : 'Preview', audio ? 'audioPlay' : 'previewFile');
      if (audio) {
        card = { src: node.attrs.src, button: play }; audioCards.add(card);
        actionButton(menu, 'restart', 'Restart', 'audioRestart');
        const volumeRow = document.createElement('label'); volumeRow.className = 'attachment-volume-row';
        const caption = document.createElement('span'); caption.textContent = label('volume', 'Volume');
        volume = document.createElement('input'); volume.type = 'range'; volume.min = '0'; volume.max = '100'; volume.value = String(noteOptions.audioVolume); volume.className = 'attachment-volume'; volume.setAttribute('aria-label', caption.textContent);
        const input = volume;
        syncSliderFill(input);
        input.oninput = () => { syncSliderFill(input); noteAction('audioVolume', { volume: Number(input.value), persist: false }); };
        input.onchange = () => { syncSliderFill(input); noteAction('audioVolume', { volume: Number(input.value), persist: true }); }; volumeRow.append(caption, input); menu.append(volumeRow);
      }
    }
    actionButton(menu, 'saveCopy', 'Save a copy', 'saveFile'); actionButton(menu, 'openExternal', 'Open in another app', 'openFile');
    menu.append(menuSeparator());
    const remove = button(menu, 'delete', 'Delete', () => deleteBlockNode(view, getPos(), node));
    remove.classList.add('menu-danger');
    remove.disabled = !view.editable;
    const options = blockMenu(dom, menu, view); options.trigger.classList.add('attachment-menu-trigger'); actions.append(options.trigger);
    const refreshLabels = () => {
      for (const b of controls) { b.title = label(b.dataset.labelKey!, b.title); b.setAttribute('aria-label', b.title); const caption = b.querySelector('span'); if (caption) caption.textContent = b.title; }
      remove.disabled = !view.editable;
      if (volume) { volume.value = String(noteOptions.audioVolume); syncSliderFill(volume); volume.setAttribute('aria-label', label('volume', 'Volume')); volume.previousElementSibling!.textContent = label('volume', 'Volume'); }
    };
    document.addEventListener('note-options', refreshLabels);
    let cancelDrag: (() => void) | null = null;
    const beginDrag = (event: PointerEvent) => {
      cancelDrag?.();
      cancelDrag = startBlockDrag(view, dom, 'attachment', getPos as () => number | undefined, event, () => createDragCard(fileIcon, String(node.attrs.name || 'File'), subtitle.textContent || undefined));
    };
    dragHandle.addEventListener('pointerdown', beginDrag);
    dom.addEventListener('pointerdown', e => { if (e.target instanceof Element && !e.target.closest('button,input')) beginDrag(e); });
    dom.addEventListener('click', e => { if (e.target instanceof HTMLElement && !e.target.closest('button,input')) { const pos = getPos(); if (pos !== undefined) view.dispatch(view.state.tr.setSelection(NodeSelection.create(view.state.doc, pos))); } });
    return { dom, selectNode: () => dom.classList.add('ProseMirror-selectednode'), deselectNode: () => dom.classList.remove('ProseMirror-selectednode'), stopEvent: e => e.target instanceof Element && !!e.target.closest('button,input'), ignoreMutation: () => true, destroy: () => { attachmentPositions.delete(dom); cancelDrag?.(); options.destroy(); document.removeEventListener('note-options', refreshLabels); if (card) audioCards.delete(card); } };
  },
});

export function insertAttachment(editor: Editor, attrs: Record<string, unknown>) {
  const node = editor.schema.nodes.attachment.create(attrs);
  const tr = editor.state.tr;
  editor.view.dispatch(tr.replaceSelectionWith(node).scrollIntoView());
}
