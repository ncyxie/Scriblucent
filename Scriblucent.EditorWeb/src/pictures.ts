import type { Editor } from '@tiptap/core';
import { Fragment, Slice, type Node as PMNode } from '@tiptap/pm/model';
import { NodeSelection } from '@tiptap/pm/state';
import { FormattingStep } from './paragraphs';
import { noteOptions } from './options';
import type { PictureAction } from './protocol';
import { TextBlockSelector } from './textBlocks';

/** Pictures: the stored attributes, the commands that change them, and their captions. */

export const MediaOrigin = 'https://media.scriblucent/';
/** Space kept between a wrapped picture and the text around it. */
export const ImageGap = 24;
export type ImageWrap = 'inline' | 'square' | 'topBottom' | 'inFront';
export interface ImageCaption { label: string; text: string; numbering: number; separator: string; position: number; excludeLabel: boolean }
export type Picture = { node: PMNode; pos: number };
type CaptionRequest = { type: 'imageAction'; action: 'caption'; id: string };

let notify: (message: CaptionRequest) => void = () => {};
/** The app's handler for a double-clicked picture (it opens the caption dialog). */
export const onImageAction = (handler: typeof notify) => { notify = handler; };
export const requestCaption = (id: string) => notify({ type: 'imageAction', action: 'caption', id });

const safeFile = (name: unknown): name is string => typeof name === 'string' && /^[\w.-]+$/.test(name) && name !== '.' && name !== '..';
const CaptionKeys = ['label', 'text', 'numbering', 'separator', 'position', 'excludeLabel'];

export function validateImage(attrs: Record<string, unknown>) {
  const id = attrs.mediaId;
  if (typeof id !== 'string' || !/^(?:[\da-f]{32}|[\da-f]{8}-[\da-f]{4}-[\da-f]{4}-[\da-f]{4}-[\da-f]{12})$/i.test(id)
    || /^0+$/.test(id.replaceAll('-', '')) || !safeFile(attrs.src) || !['inline', 'square', 'topBottom', 'inFront'].includes(String(attrs.wrap ?? 'inline')))
    throw new Error('Invalid picture reference');
  for (const name of ['width', 'height']) {
    const value = attrs[name];
    if (value === null || value !== undefined && (typeof value !== 'number' || !Number.isFinite(value) || value <= 0 || value > 100000))
      throw new Error('Invalid picture size');
  }
  for (const name of ['offsetX', 'offsetY', 'zIndex']) {
    if (attrs[name] != null && (typeof attrs[name] !== 'number' || !Number.isFinite(attrs[name]))) throw new Error('Invalid picture position');
  }
  if (attrs.lockAspect != null && typeof attrs.lockAspect !== 'boolean') throw new Error('Invalid aspect lock');
  if (attrs.positioning != null && attrs.positioning !== 'canvas') throw new Error('Invalid picture positioning');
  if (attrs.side != null && !['left', 'right'].includes(String(attrs.side))) throw new Error('Invalid picture side');
  if (attrs.caption != null) {
    const c = attrs.caption as ImageCaption;
    if (typeof c !== 'object' || Array.isArray(c) || Object.keys(c).some(key => !CaptionKeys.includes(key))
      || typeof c.label !== 'string' || typeof c.text !== 'string' || typeof c.separator !== 'string' || typeof c.excludeLabel !== 'boolean'
      || !Number.isInteger(c.numbering) || c.numbering < 0 || c.numbering > 5 || ![0, 1].includes(c.position))
      throw new Error('Invalid caption');
  }
}

/** The selected picture, or the one with this media id. */
export function pictureAt(editor: Editor, id?: string): Picture | null {
  const selection = editor.state.selection;
  if (!id && selection instanceof NodeSelection && selection.node.type.name === 'image') return { node: selection.node, pos: selection.from };
  let result: Picture | null = null;
  if (id) editor.state.doc.descendants((node, pos) => {
    if (node.type.name === 'image' && node.attrs.mediaId === id) result = { node, pos };
    return !result;
  });
  return result;
}

export function imageState(editor: Editor) {
  return pictureAt(editor)?.node.attrs ?? null;
}

/** Selects the picture under a right-click, so the context menu acts on it. */
export function targetImageContext(editor: Editor, target: EventTarget | null) {
  const dom = target instanceof Element ? target.closest<HTMLElement>('[data-picture-id]') : null;
  const image = dom && pictureAt(editor, dom.dataset.pictureId);
  if (image) editor.view.dispatch(editor.state.tr.setSelection(NodeSelection.create(editor.state.doc, image.pos)));
  return image;
}

export function captionNumber(n: number, format: number): string {
  if (format === 5) return '';
  if (format === 0) return String(n);
  if (format === 3 || format === 4) {
    let letters = '';
    for (; n > 0; n = Math.floor((n - 1) / 26)) letters = String.fromCharCode(65 + (n - 1) % 26) + letters;
    return format === 4 ? letters.toLowerCase() : letters;
  }
  if (n > 3999) return String(n);
  let roman = '';
  const values = [1000, 900, 500, 400, 100, 90, 50, 40, 10, 9, 5, 4, 1];
  const symbols = ['M', 'CM', 'D', 'CD', 'C', 'XC', 'L', 'XL', 'X', 'IX', 'V', 'IV', 'I'];
  values.forEach((value, i) => { while (n >= value) { roman += symbols[i]; n -= value; } });
  return format === 2 ? roman.toLowerCase() : roman;
}

export function captionText(c: ImageCaption, n: number) {
  const number = captionNumber(n, c.numbering);
  return `${c.excludeLabel ? number : `${c.label} ${number}`.trim()}${c.text ? c.separator : ''}${c.text}`.trim();
}

function insertPicture(editor: Editor, args: Record<string, unknown>) {
  const tr = editor.state.tr;
  const attrs = { ...args.attrs as Record<string, unknown> };
  validateImage(attrs);
  if (pictureAt(editor, String(attrs.mediaId))) return null;
  if (attrs.wrap !== 'inline') {
    attrs.positioning = null;
    // A new floating picture goes in front of the others.
    let highest = -1;
    tr.doc.descendants(n => { if (n.type.name === 'image' && n.attrs.wrap !== 'inline') highest = Math.max(highest, Number(n.attrs.zIndex ?? 0)); });
    attrs.zIndex = highest + 1;
  }
  const at = Math.max(0, Math.min(tr.doc.content.size, Number(args.at) || tr.selection.from));
  const $at = tr.doc.resolve(at);
  if (!$at.parent.isTextblock || $at.parent.type.name === 'codeBlock') return null;
  const pos = attrs.wrap === 'inline' ? at : $at.start();
  tr.insert(pos, editor.schema.nodes.image.create(attrs));
  return tr.setSelection(NodeSelection.create(tr.doc, pos));
}

/** Bring forward or send backward among the floating pictures. */
function reorderPicture(editor: Editor, image: Picture, direction: 1 | -1) {
  const tr = editor.state.tr;
  const pictures: Picture[] = [];
  tr.doc.descendants((node, pos) => { if (node.type.name === 'image' && node.attrs.wrap !== 'inline') pictures.push({ node, pos }); });
  pictures.sort((a, b) => Number(a.node.attrs.zIndex ?? 0) - Number(b.node.attrs.zIndex ?? 0) || a.pos - b.pos);
  const index = pictures.findIndex(p => p.pos === image.pos), destination = index + direction;
  if (index < 0 || destination < 0 || destination >= pictures.length) return null;
  [pictures[index], pictures[destination]] = [pictures[destination], pictures[index]];
  pictures.forEach((p, zIndex) => tr.setNodeMarkup(p.pos, undefined, { ...p.node.attrs, zIndex }));
  return tr.setSelection(NodeSelection.create(tr.doc, image.pos));
}

/** New attributes; changing between inline and floating keeps the picture where it is on screen. */
function updatePicture(editor: Editor, image: Picture, changes: Record<string, unknown>, toggleLock: boolean) {
  const tr = editor.state.tr;
  const attrs = { ...image.node.attrs, ...changes };
  if (toggleLock) attrs.lockAspect = !attrs.lockAspect;
  validateImage(attrs);
  let pos = image.pos;
  if (attrs.wrap === image.node.attrs.wrap) tr.setNodeMarkup(image.pos, undefined, attrs);
  else {
    const box = editor.view.dom.querySelector<HTMLElement>(`[data-picture-id="${image.node.attrs.mediaId}"] .picture-box`);
    const paragraph = box?.closest(TextBlockSelector)?.getBoundingClientRect(), rect = box?.getBoundingClientRect();
    let destination = editor.state.doc.resolve(image.pos).start();
    if (attrs.wrap === 'inline' && box && rect) {
      // Inline at the text under the picture's top-left corner.
      const visibility = box.style.visibility;
      box.style.visibility = 'hidden';
      destination = editor.view.posAtCoords({ left: rect.left + 1, top: rect.top + 1 })?.pos ?? image.pos;
      box.style.visibility = visibility;
      attrs.offsetX = attrs.offsetY = 0;
    } else if (paragraph && rect && image.node.attrs.wrap === 'inline') {
      attrs.offsetX = (rect.left - paragraph.left) / noteOptions.zoom;
      attrs.offsetY = (rect.top - paragraph.top) / noteOptions.zoom;
    }
    tr.delete(image.pos, image.pos + 1);
    pos = tr.mapping.map(destination);
    tr.insert(pos, editor.schema.nodes.image.create(attrs, null, image.node.marks));
  }
  return tr.setSelection(NodeSelection.create(tr.doc, pos));
}

/** Insert, change, reorder and delete, each one undoable step. */
export function imageCommand(editor: Editor, action: PictureAction, args: Record<string, unknown>) {
  const image = pictureAt(editor, typeof args.id === 'string' ? args.id : undefined);
  const tr = action === 'insert' ? insertPicture(editor, args)
    : !image ? null
    : action === 'forward' || action === 'backward' ? reorderPicture(editor, image, action === 'forward' ? 1 : -1)
    : action === 'delete' ? editor.state.tr.delete(image.pos, image.pos + image.node.nodeSize)
    : updatePicture(editor, image, args.attrs as Record<string, unknown> ?? {}, action === 'lock');
  if (!tr) return false;
  editor.view.dispatch(tr.setMeta(FormattingStep, true));
  editor.commands.focus(undefined, { scrollIntoView: false });
  return true;
}

/** Pasted pictures get new media ids, so a copy never shares its original's identity. */
export function freshImageSlice(slice: Slice): Slice {
  let pictures = false;
  slice.content.descendants(node => { pictures ||= node.type.name === 'image'; return !pictures; });
  if (!pictures) return slice;
  const copy = (node: PMNode): PMNode => node.type.name === 'image'
    ? node.type.create({ ...node.attrs, mediaId: crypto.randomUUID() }, null, node.marks)
    : node.copy(Fragment.fromArray(Array.from({ length: node.childCount }, (_, i) => copy(node.child(i)))));
  const content = Array.from({ length: slice.content.childCount }, (_, i) => copy(slice.content.child(i)));
  return new Slice(Fragment.fromArray(content), slice.openStart, slice.openEnd);
}

/** Convert page/canvas coordinates to paragraph offsets without moving the visible picture. */
export function anchorFloatingPictures(editor: Editor, positions?: { id: string; x: number; y: number }[] | null) {
  const supplied = new Map((positions ?? []).map(p => [p.id, p])), tr = editor.state.tr;
  const root = editor.view.dom, zoom = noteOptions.zoom, rootRect = root.getBoundingClientRect(), rootStyle = getComputedStyle(root);
  const scopeSelector = 'td,th,[data-note-column],.note-callout-body,[data-toggle-body]';
  const scopes = new Map<HTMLElement, { originX: number; originY: number; width: number; paragraphs: { pos: number; rect: DOMRect }[] }>();
  editor.state.doc.descendants((node, pos) => {
    if (node.type.name !== 'image' || node.attrs.wrap === 'inline') return;
    const position = supplied.get(node.attrs.mediaId);
    if (!position && node.attrs.positioning !== 'canvas') return;
    const picture = editor.view.dom.querySelector<HTMLElement>(`[data-picture-id="${node.attrs.mediaId}"]`);
    const box = picture?.querySelector<HTMLElement>('.picture-box');
    if (!picture || !box || !box.getClientRects().length) return;
    const scope = picture.closest<HTMLElement>(scopeSelector) ?? root;
    let layout = scopes.get(scope);
    if (!layout) {
      const rect = scope.getBoundingClientRect(), style = getComputedStyle(scope);
      layout = { originX: rect.left / zoom + scope.clientLeft + parseFloat(style.paddingLeft),
        originY: rect.top / zoom + scope.clientTop + parseFloat(style.paddingTop),
        width: scope.clientWidth - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight),
        paragraphs: Array.from(scope.querySelectorAll<HTMLElement>(TextBlockSelector)).filter(p => (p.closest(scopeSelector) ?? root) === scope)
          .map(p => ({ pos: editor.view.posAtDOM(p, 0), rect: p.getBoundingClientRect() })) };
      scopes.set(scope, layout);
    }
    if (!layout.paragraphs.length) return;
    const caption = picture.querySelector<HTMLElement>('.picture-caption'), above = node.attrs.caption?.position === 1 && caption ? caption.getBoundingClientRect().height / zoom + 8 : 0;
    let x = position ? rootRect.left / zoom + parseFloat(rootStyle.paddingLeft) + position.x : layout.originX + Math.max(0, node.attrs.offsetX);
    const y = position ? rootRect.top / zoom + parseFloat(rootStyle.paddingTop) + position.y : layout.originY + Math.max(above, node.attrs.offsetY);
    if (noteOptions.wordWrap || scope !== root) x = Math.max(layout.originX, Math.min(x, layout.originX + layout.width - parseFloat(box.style.width)));
    const paragraph = layout.paragraphs.filter(p => p.rect.top / zoom <= y - ImageGap - above + .5).at(-1) ?? layout.paragraphs[0];
    const attrs = { ...node.attrs, positioning: null, offsetX: x - paragraph.rect.left / zoom, offsetY: y - paragraph.rect.top / zoom };
    const at = tr.mapping.map(pos); tr.delete(at, at + 1);
    tr.insert(tr.mapping.map(paragraph.pos), node.type.create(attrs, null, node.marks));
  });
  if (tr.docChanged) editor.view.dispatch(tr.setMeta('noteLoad', true).setMeta('addToHistory', false));
}
