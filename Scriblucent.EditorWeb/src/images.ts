import { Node, mergeAttributes, type Editor } from '@tiptap/core';
import { Fragment, Slice, type Node as PMNode } from '@tiptap/pm/model';
import { NodeSelection, Plugin, TextSelection, type EditorState } from '@tiptap/pm/state';
import { Decoration, DecorationSet, type NodeView } from '@tiptap/pm/view';
import { FormattingStep } from './paragraphs';
import { imageWrapPlugin, refreshImageWrap } from './imageWrap';
import { noteOptions } from './options';

const MediaOrigin = 'https://media.scriblucent/';
const gestureLayouts = new WeakMap<Editor, ReturnType<typeof readPictureLayout>>();
const gestureCancellations = new WeakMap<Editor, Set<() => void>>();
export function resetPictureInteractions(editor: Editor) {
  gestureCancellations.get(editor)?.forEach(cancel => cancel());
  gestureLayouts.delete(editor);
}
const renderers = new WeakMap<Editor,Set<()=>void>>(), pendingRefresh = new WeakSet<Editor>();
const actionPlacers = new WeakMap<HTMLElement,()=>void>();

type Bounds = { left:number; top:number; right:number; bottom:number };
/** Context controls use free space around the picture, never the picture itself. */
export function placePictureActions(picture:Bounds, viewport:Bounds, width:number, height:number) {
  const inset=8, gap=12;
  const area={left:viewport.left+inset,top:viewport.top+inset,right:viewport.right-inset,bottom:viewport.bottom-inset};
  if (picture.bottom<=viewport.top || picture.top>=viewport.bottom || picture.right<=viewport.left || picture.left>=viewport.right) return null;
  const clamp=(n:number,min:number,max:number)=>Math.max(min,Math.min(max,n));
  const x=clamp(picture.right-width,area.left,area.right-width), y=clamp(picture.top,area.top,area.bottom-height);
  for (const at of [{left:x,top:picture.top-gap-height},
    {left:picture.right+gap,top:y},{left:picture.left-gap-width,top:y},{left:x,top:picture.bottom+gap}]) {
    if (at.left>=area.left && at.top>=area.top && at.left+width<=area.right && at.top+height<=area.bottom
      && (at.left+width<=picture.left || at.left>=picture.right || at.top+height<=picture.top || at.top>=picture.bottom)) return at;
  }
  // A zoomed picture can fill the viewport. Its native context menu still offers every action.
  return null;
}
export function refreshPictures(editor: Editor) {
  if (pendingRefresh.has(editor)) return; pendingRefresh.add(editor);
  requestAnimationFrame(()=> { pendingRefresh.delete(editor); if (!editor.isDestroyed) renderers.get(editor)?.forEach(render=>render()); });
}
export const ImageGap = 24;
export type ImageWrap = 'inline' | 'square' | 'topBottom' | 'inFront';
export interface ImageCaption { label: string; text: string; numbering: number; separator: string; position: number; excludeLabel: boolean }
type Picture = { node: PMNode; pos: number };
let notify: (message: Record<string, unknown>) => void = () => {};
let nextHandle=0;
export const onImageAction = (handler: typeof notify) => { notify = handler; };
const safeFile = (name: unknown): name is string => typeof name === 'string' && /^[\w.-]+$/.test(name) && name !== '.' && name !== '..';

export function validateImage(attrs: Record<string, unknown>) {
  if (typeof attrs.mediaId !== 'string' || !/^(?:[\da-f]{32}|[\da-f]{8}-[\da-f]{4}-[\da-f]{4}-[\da-f]{4}-[\da-f]{12})$/i.test(attrs.mediaId) || /^0+$/.test(attrs.mediaId.replaceAll('-',''))
    || !safeFile(attrs.src) || !['inline', 'square', 'topBottom', 'inFront'].includes(String(attrs.wrap ?? 'inline')))
    throw new Error('Invalid picture reference');
  for (const name of ['width', 'height']) if (attrs[name] === null || attrs[name] !== undefined && (typeof attrs[name] !== 'number' || !Number.isFinite(attrs[name]) || Number(attrs[name]) <= 0 || Number(attrs[name]) > 100000))
    throw new Error('Invalid picture size');
  for (const name of ['offsetX', 'offsetY', 'zIndex']) if (attrs[name] != null && (typeof attrs[name] !== 'number' || !Number.isFinite(attrs[name])))
    throw new Error('Invalid picture position');
  if (attrs.lockAspect != null && typeof attrs.lockAspect !== 'boolean') throw new Error('Invalid aspect lock');
  if (attrs.side != null && !['left', 'right'].includes(String(attrs.side))) throw new Error('Invalid picture side');
  if (attrs.caption != null) {
    const c = attrs.caption as ImageCaption;
    if (typeof c !== 'object' || Array.isArray(c) || Object.keys(c).some(k => !['label','text','numbering','separator','position','excludeLabel'].includes(k))
      || typeof c.label !== 'string' || typeof c.text !== 'string' || typeof c.separator !== 'string' || typeof c.excludeLabel !== 'boolean'
      || !Number.isInteger(c.numbering) || c.numbering < 0 || c.numbering > 5 || ![0,1].includes(c.position)) throw new Error('Invalid caption');
  }
}

export function pictureAt(editor: Editor, id?: string): Picture | null {
  if (!id && editor.state.selection instanceof NodeSelection && editor.state.selection.node.type.name === 'image')
    return { node: editor.state.selection.node, pos: editor.state.selection.from };
  let result: Picture | null = null;
  if (id) editor.state.doc.descendants((node, pos) => { if (node.type.name === 'image' && node.attrs.mediaId === id) result = { node, pos }; return !result; });
  return result;
}

export function imageState(editor: Editor) { return pictureAt(editor)?.node.attrs ?? null; }

function pictureSelection(state:EditorState) {
  const {selection,doc}=state;
  if (selection.empty || selection instanceof NodeSelection && selection.node.type.name==='image') return DecorationSet.empty;
  const selected:Decoration[]=[];
  for (const {$from,$to} of selection.ranges) doc.nodesBetween($from.pos,$to.pos,(node,pos)=>{
    if (node.type.name==='image' && pos>=$from.pos && pos+node.nodeSize<=$to.pos)
      selected.push(Decoration.node(pos,pos+node.nodeSize,{class:'picture-in-selection'}));
  });
  return DecorationSet.create(doc,selected);
}
export function targetImageContext(editor: Editor, target: EventTarget | null) {
  const dom = target instanceof Element ? target.closest<HTMLElement>('[data-picture-id]') : null;
  const image = dom && pictureAt(editor, dom.dataset.pictureId);
  if (image) editor.view.dispatch(editor.state.tr.setSelection(NodeSelection.create(editor.state.doc, image.pos)));
  return image;
}

/** The same corner rule as NoteImageResizeMath: fixed opposite corner, smaller axis wins. */
export function resizeImage(width: number, height: number, dx: number, dy: number, handle: string, locked: boolean, minimum: number) {
  let w = width + (handle.includes('L') ? -dx : handle.includes('R') ? dx : 0);
  let h = height + (handle.includes('T') ? -dy : handle.includes('B') ? dy : 0);
  if (locked) {
    let scale = handle.length === 2 ? Math.min(w / width, h / height) : handle === 'L' || handle === 'R' ? w / width : h / height;
    if (scale <= 0) scale = handle.length === 2 ? 1 : minimum / Math.min(width,height);
    scale = Math.max(minimum / Math.min(width, height), Math.min(2000 / Math.max(width, height), scale));
    w = width * scale; h = height * scale;
  } else { w = Math.max(minimum, Math.min(2000, w)); h = Math.max(minimum, Math.min(2000, h)); }
  return { width: w, height: h, dx: handle.includes('L') ? width - w : locked && ['T','B'].includes(handle) ? (width-w)/2 : 0,
    dy: handle.includes('T') ? height - h : locked && ['L','R'].includes(handle) ? (height-h)/2 : 0 };
}

export function captionNumber(n: number, format: number): string {
  if (format === 5) return '';
  if (format === 0) return String(n);
  if (format === 3 || format === 4) {
    let s = ''; for (; n > 0; n = Math.floor((n - 1) / 26)) s = String.fromCharCode(65 + (n - 1) % 26) + s;
    return format === 4 ? s.toLowerCase() : s;
  }
  if (n > 3999) return String(n);
  let s = ''; const values = [1000,900,500,400,100,90,50,40,10,9,5,4,1], symbols = ['M','CM','D','CD','C','XC','L','XL','X','IX','V','IV','I'];
  values.forEach((value, i) => { while (n >= value) { s += symbols[i]; n -= value; } });
  return format === 2 ? s.toLowerCase() : s;
}

export function captionText(c: ImageCaption, n: number) {
  const number = captionNumber(n, c.numbering);
  return `${c.excludeLabel ? number : `${c.label} ${number}`.trim()}${c.text ? c.separator : ''}${c.text}`.trim();
}

function refreshPictureChrome(editor: Editor, renumber=true) {
  const captions = new Map<string, ImageCaption>();
  if (renumber) editor.state.doc.descendants(n => { if (n.type.name === 'image' && n.attrs.caption) captions.set(n.attrs.mediaId,n.attrs.caption); });
  const pictures = Array.from(editor.view.dom.querySelectorAll<HTMLElement>(renumber ? '.note-picture' : '.note-picture.picture-selected'));
  if (renumber) pictures.sort((a,b) => a.querySelector('.picture-box')!.getBoundingClientRect().top - b.querySelector('.picture-box')!.getBoundingClientRect().top);
  const counts = new Map<string,number>();
  for (const picture of pictures) {
    const c = captions.get(picture.dataset.pictureId!);
    if (c) {
      const number = (counts.get(c.label) ?? 0) + 1; counts.set(c.label,number);
      const text = captionText(c,number), label = picture.querySelector<HTMLElement>('.picture-caption')!;
      if (label.textContent !== text) label.textContent = text;
    }
    if (picture.classList.contains('picture-selected')) actionPlacers.get(picture)?.();
  }
}

/** Insert, move and native-dialog results all enter the same undoable transaction path. */
export function imageCommand(editor: Editor, action: string, args: Record<string, unknown>) {
  const image = pictureAt(editor, typeof args.id === 'string' ? args.id : undefined);
  const tr = editor.state.tr;
  if (action === 'insert') {
    const attrs = { ...args.attrs as Record<string, unknown> }; validateImage(attrs);
    if (pictureAt(editor,String(attrs.mediaId))) return false;
    if (attrs.wrap!=='inline') {
      let highest=-1;
      tr.doc.descendants(n=> { if (n.type.name==='image' && n.attrs.wrap!=='inline') highest=Math.max(highest,Number(n.attrs.zIndex ?? 0)); });
      attrs.zIndex=highest+1;
    }
    const at = Math.max(0, Math.min(tr.doc.content.size, Number(args.at) || tr.selection.from));
    const $at = tr.doc.resolve(at);
    if (!$at.parent.isTextblock || $at.parent.type.name === 'codeBlock') return false;
    const pos = attrs.wrap === 'inline' ? at : $at.start();
    tr.insert(pos, editor.schema.nodes.image.create(attrs));
    tr.setSelection(NodeSelection.create(tr.doc, pos));
  } else if (image && (action === 'forward' || action === 'backward')) {
    const pictures: Picture[] = [];
    tr.doc.descendants((node,pos) => { if (node.type.name === 'image' && node.attrs.wrap !== 'inline') pictures.push({node,pos}); });
    pictures.sort((a,b) => Number(a.node.attrs.zIndex ?? 0)-Number(b.node.attrs.zIndex ?? 0) || a.pos-b.pos);
    const index=pictures.findIndex(p=>p.pos===image.pos), destination=index+(action==='forward'?1:-1);
    if (index<0 || destination<0 || destination>=pictures.length) return false;
    [pictures[index],pictures[destination]]=[pictures[destination],pictures[index]];
    pictures.forEach((p,zIndex)=>tr.setNodeMarkup(p.pos,undefined,{...p.node.attrs,zIndex}));
    tr.setSelection(NodeSelection.create(tr.doc,image.pos));
  } else if (image) {
    if (action === 'delete') tr.delete(image.pos, image.pos + image.node.nodeSize);
    else {
      const attrs = { ...image.node.attrs, ...args.attrs as Record<string, unknown> };
      if (action === 'lock') attrs.lockAspect = !attrs.lockAspect;
      validateImage(attrs);
      let pos=image.pos;
      if (attrs.wrap !== image.node.attrs.wrap) {
        const dom=editor.view.dom.querySelector<HTMLElement>(`[data-picture-id="${image.node.attrs.mediaId}"] .picture-box`);
        const paragraph=dom?.closest('p,h1,h2,h3')?.getBoundingClientRect(), rect=dom?.getBoundingClientRect();
        let destination=editor.state.doc.resolve(image.pos).start();
        if (attrs.wrap==='inline' && dom && rect) {
          const visibility=dom.style.visibility; dom.style.visibility='hidden';
          destination=editor.view.posAtCoords({left:rect.left+1,top:rect.top+1})?.pos ?? image.pos; dom.style.visibility=visibility;
          attrs.offsetX=attrs.offsetY=0;
        } else if (paragraph && rect && image.node.attrs.wrap==='inline') {
          attrs.offsetX=(rect.left-paragraph.left)/noteOptions.zoom; attrs.offsetY=(rect.top-paragraph.top)/noteOptions.zoom;
        }
        tr.delete(image.pos,image.pos+1); pos=tr.mapping.map(destination); tr.insert(pos,editor.schema.nodes.image.create(attrs,null,image.node.marks));
      } else tr.setNodeMarkup(image.pos, undefined, attrs);
      tr.setSelection(NodeSelection.create(tr.doc, pos));
    }
  } else return false;
  editor.view.dispatch(tr.setMeta(FormattingStep, true));
  editor.commands.focus(undefined, { scrollIntoView: false });
  return true;
}

export function freshImageSlice(slice: Slice): Slice {
  const copy = (node: PMNode): PMNode => node.type.name === 'image'
    ? node.type.create({ ...node.attrs, mediaId: crypto.randomUUID() }, null, node.marks)
    : node.copy(Fragment.fromArray(Array.from({ length: node.childCount }, (_, i) => copy(node.child(i)))));
  return new Slice(Fragment.fromArray(Array.from({ length: slice.content.childCount }, (_, i) => copy(slice.content.child(i)))), slice.openStart, slice.openEnd);
}

export function pictureLayout(editor: Editor) { return gestureLayouts.get(editor) ?? readPictureLayout(editor); }
function readPictureLayout(editor: Editor) {
  const root = editor.view.dom.getBoundingClientRect(), style = getComputedStyle(editor.view.dom);
  return Array.from(editor.view.dom.querySelectorAll<HTMLElement>('.note-picture'), dom => {
    const rect = dom.querySelector<HTMLElement>('.picture-box')!.getBoundingClientRect();
    return { id: dom.dataset.pictureId, x: (rect.left - root.left) / noteOptions.zoom - parseFloat(style.paddingLeft),
      y: (rect.top - root.top) / noteOptions.zoom - parseFloat(style.paddingTop) };
  });
}

/** Legacy floats have page coordinates. Resolve paragraph anchors once against the real page;
 * choosing an anchor before the exclusion band keeps wrapping from moving that anchor itself. */
export function anchorLegacyPictures(editor: Editor, positions: { id:string; x:number; y:number }[]) {
  const root = editor.view.dom.getBoundingClientRect(), style = getComputedStyle(editor.view.dom), zoom = noteOptions.zoom;
  const left = root.left + parseFloat(style.paddingLeft) * zoom, top = root.top + parseFloat(style.paddingTop) * zoom;
  const paragraphs = Array.from(editor.view.dom.querySelectorAll<HTMLElement>('p,h1,h2,h3')).filter(p => !p.closest('td,th'))
    .map(dom => ({ rect:dom.getBoundingClientRect(), pos:editor.view.posAtDOM(dom,0) }));
  if (!paragraphs.length) return;
  const tr = editor.state.tr;
  for (const position of positions) {
    const image = pictureAt(editor,position.id); if (!image || image.node.attrs.wrap === 'inline') continue;
    const caption = editor.view.dom.querySelector<HTMLElement>(`[data-picture-id="${position.id}"] .picture-caption`);
    const above = image.node.attrs.caption?.position === 1 && caption ? caption.getBoundingClientRect().height / zoom + 8 : 0;
    const before = top + (position.y - ImageGap - above) * zoom;
    const paragraph = paragraphs.filter(p => p.rect.top <= before + .5).at(-1) ?? paragraphs[0];
    const attrs = { ...image.node.attrs, offsetX:position.x - (paragraph.rect.left - left) / zoom,
      offsetY:position.y - (paragraph.rect.top - top) / zoom };
    const at = tr.mapping.map(image.pos); tr.delete(at,at+1);
    tr.insert(tr.mapping.map(paragraph.pos),editor.schema.nodes.image.create(attrs,null,image.node.marks));
  }
  if (tr.docChanged) editor.view.dispatch(tr.setMeta('noteLoad',true).setMeta('addToHistory',false));
}

function pictureView(editor: Editor, initial: PMNode, getPos: () => number | undefined): NodeView {
  let node = initial, selected = false, destroyed = false;
  const dom = document.createElement('span'), box = document.createElement('span'), img = document.createElement('img'), caption = document.createElement('span');
  const chrome = document.createElement('span');
  dom.className = 'note-picture'; dom.contentEditable = 'false'; dom.setAttribute('role', 'figure');
  box.className = 'picture-box'; img.className = 'picture-content'; img.draggable = false; img.decoding = 'async'; img.loading = 'lazy';
  caption.className = 'picture-caption'; chrome.className = 'picture-chrome';
  box.append(img, caption, chrome); dom.append(box);
  const missing=document.createElement('span'); missing.className='picture-placeholder';
  missing.innerHTML='<svg viewBox="0 0 24 24" aria-hidden="true"><rect x="2" y="4" width="20" height="16" rx="3"/><circle cx="8" cy="9" r="2"/><path d="m3 18 6-6 4 4 3-3 5 5"/></svg><span></span>';
  box.append(missing);
  img.addEventListener('error', () => { box.classList.add('picture-missing'); img.alt = noteOptions.menuStrings.imageMissing ?? 'Picture unavailable'; missing.lastElementChild!.textContent=img.alt; });
  img.addEventListener('load',()=>box.classList.remove('picture-missing'));
  const buttons = document.createElement('span'); buttons.className = 'picture-actions'; buttons.contentEditable='false';
  buttons.setAttribute('role','toolbar'); buttons.hidden=true;
  let lightFrame=0, pointer:PointerEvent|null=null;
  buttons.addEventListener('pointermove',event=>{
    if (noteOptions.reducedMotion || !noteOptions.pointerLight) return;
    pointer=event;
    if (!lightFrame) lightFrame=requestAnimationFrame(()=>{
      lightFrame=0;
      const button=(pointer?.target as Element|null)?.closest<HTMLElement>('button');
      if (!pointer || !button?.isConnected) return;
      const rect=button.getBoundingClientRect();
      button.style.setProperty('--pointer-x',`${pointer.clientX-rect.left}px`);
      button.style.setProperty('--pointer-y',`${pointer.clientY-rect.top}px`);
    });
  });
  buttons.addEventListener('wheel',event=>{
    if (!editor.view.dom.parentElement!.dispatchEvent(new WheelEvent('wheel',event))) event.preventDefault();
    event.stopPropagation();
  },{passive:false});
  for (const [action, glyph, label] of [['lock','⌑','LockAspectRatio'], ['delete','×','DeleteImage']]) {
    const button = document.createElement('button'); button.type = 'button'; button.textContent = glyph; button.dataset.action = action;
    if (action === 'delete') button.innerHTML = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M4 7h16M9 7V4h6v3M6 7l1 13h10l1-13M10 10v7M14 10v7"/></svg>';
    button.addEventListener('pointerdown', e => { e.preventDefault(); e.stopPropagation(); });
    button.addEventListener('click', e => { e.stopPropagation(); imageCommand(editor, action, { id: node.attrs.mediaId }); });
    button.title = noteOptions.menuStrings[label] ?? label; button.setAttribute('aria-label', button.title); buttons.append(button);
  }
  for (const handle of ['TL','T','TR','R','BR','B','BL','L']) {
    const grip = document.createElement('span'); grip.className = `picture-handle handle-${handle}`; grip.dataset.handle = handle;
    const path=({TL:'M3 11H11V3',TR:'M19 11H11V3',BR:'M19 11H11V19',BL:'M3 11H11V19',T:'M5.5 11H16.5',B:'M5.5 11H16.5',L:'M11 5.5V16.5',R:'M11 5.5V16.5'} as Record<string,string>)[handle];
    const gradient='picture-handle-'+(++nextHandle);
    grip.innerHTML=`<svg viewBox="0 0 22 22" aria-hidden="true"><defs><linearGradient id="${gradient}" gradientUnits="userSpaceOnUse" x1="0" y1="0" x2="0" y2="22"><stop offset="0" stop-color="var(--rim-top,var(--link))"/><stop offset=".42" stop-color="var(--rim-body,var(--link))"/><stop offset="1" stop-color="var(--rim-bottom,var(--link))"/></linearGradient></defs><path class="handle-contrast" d="${path}"/><path class="handle-accent" d="${path}" stroke="url(#${gradient})"/></svg>`;
    grip.addEventListener('pointerdown', event => startGesture(event, handle)); chrome.append(grip);
  }
  function placeActions() {
    if (!selected || !dom.isConnected || destroyed || dom.dataset.gesture) { buttons.remove(); return; }
    if (!buttons.isConnected) document.body.append(buttons);
    buttons.hidden=false;
    const rect=box.getBoundingClientRect(), label=caption.hidden ? rect : caption.getBoundingClientRect();
    const bounds={left:Math.min(rect.left,label.left),right:Math.max(rect.right,label.right),top:Math.min(rect.top,label.top),bottom:Math.max(rect.bottom,label.bottom)};
    const viewport=editor.view.dom.parentElement!, vr=viewport.getBoundingClientRect();
    const position=placePictureActions(bounds,{left:vr.left,top:vr.top,right:vr.right-8,bottom:vr.bottom-8},buttons.offsetWidth,buttons.offsetHeight);
    buttons.hidden=!position;
    if (position) { buttons.style.left=`${position.left}px`;buttons.style.top=`${position.top}px`; }
  }
  actionPlacers.set(dom,placeActions);
  function render() {
    const a = node.attrs; dom.dataset.pictureId = a.mediaId; dom.dataset.wrap = a.wrap;
    const scope=dom.closest<HTMLElement>('td,th') ?? editor.view.dom;
    const style=getComputedStyle(scope), available=scope.clientWidth-parseFloat(style.paddingLeft)-parseFloat(style.paddingRight);
    const fitWidth=a.wrap==='inline' ? dom.closest<HTMLElement>('p,h1,h2,h3')?.clientWidth || available : available;
    const fit=noteOptions.wordWrap || scope!==editor.view.dom ? Math.min(1,Math.max(16,fitWidth)/a.width) : 1;
    dom.dataset.side = a.side ?? 'left'; box.style.width = `${a.width*fit}px`; box.style.height = `${a.height*fit}px`;
    box.style.zIndex = a.wrap === 'inline' ? 'auto' : String(100 + Math.max(0,Number(a.zIndex ?? 0)));
    const density=noteOptions.imageDpi>96 ? noteOptions.imageDpi/96 : noteOptions.zoom*(window.devicePixelRatio||1)*1.5;
    const pixels = Math.min(8192, Math.max(128, Math.ceil(a.width * fit * density / 128) * 128));
    const src = MediaOrigin + encodeURIComponent(a.src) + '?' + pixels;
    if (!cancelGesture && img.getAttribute('src') !== src) { box.classList.remove('picture-missing'); img.src = src; }
    img.alt = box.classList.contains('picture-missing') ? noteOptions.menuStrings.imageMissing ?? 'Picture unavailable' : a.caption?.text ?? '';
    missing.lastElementChild!.textContent=noteOptions.menuStrings.imageMissing ?? 'Picture unavailable';
    buttons.setAttribute('aria-label',noteOptions.menuStrings.pictureActions ?? 'Picture actions');
    for (const button of buttons.querySelectorAll<HTMLButtonElement>('button')) {
      const key=button.dataset.action==='delete' ? 'DeleteImage' : 'LockAspectRatio';
      button.title=noteOptions.menuStrings[key] ?? (key==='DeleteImage'?'Delete picture':'Lock aspect ratio'); button.setAttribute('aria-label',button.title);
    }
    const lock = buttons.firstElementChild as HTMLElement;
    if (lock.dataset.locked !== String(a.lockAspect)) {
      lock.dataset.locked = String(a.lockAspect); lock.setAttribute('aria-pressed',String(a.lockAspect));
      lock.innerHTML = `<svg viewBox="0 0 24 24" aria-hidden="true"><rect x="5" y="10" width="14" height="11" rx="2"/><path d="${a.lockAspect ? 'M8 10V6a4 4 0 0 1 8 0v4' : 'M8 10V6a4 4 0 0 1 8 0'}M12 14v3"/></svg>`;
    }
    caption.hidden = !a.caption;
    box.dataset.captionPosition = a.caption?.position === 1 ? 'above' : 'below';
    if (a.caption) {
      const signature = JSON.stringify(a.caption);
      if (caption.dataset.signature !== signature) { caption.textContent = captionText(a.caption,1); caption.dataset.signature = signature; }
    }
    let x = Number(a.offsetX ?? 0), y = Number(a.offsetY ?? 0);
    if (dom.isConnected && a.wrap!=='inline') {
      const parent=dom.closest('p,h1,h2,h3')!.getBoundingClientRect(), root=scope.getBoundingClientRect();
      const left=(parent.left-root.left)/noteOptions.zoom-parseFloat(style.paddingLeft);
      const top=(parent.top-root.top)/noteOptions.zoom-parseFloat(style.paddingTop);
      if (noteOptions.wordWrap || scope!==editor.view.dom) x=Math.max(-left,Math.min(x,available-a.width*fit-left));
      const captionAbove=a.caption?.position===1 ? caption.getBoundingClientRect().height/noteOptions.zoom+8 : 0;
      y=Math.max(-top+captionAbove,y);
    }
    dom.style.cssText = ''; box.style.left = ''; box.style.top = '';
    if (a.wrap === 'inline' && a.caption) {
      const h = Math.max(20, caption.getBoundingClientRect().height / noteOptions.zoom) + 8;
      dom.style.paddingBlock = a.caption.position === 1 ? `${h}px 0` : `0 ${h}px`;
    }
    if (a.wrap !== 'inline') { box.style.left = `${x}px`; box.style.top = `${y}px`; }
    dom.classList.toggle('picture-selected', selected);
    if (dom.isConnected) {
      placeActions();
      refreshImageWrap(editor.view);
    }
  }
  let cancelGesture: (() => void) | null = null;
  const cancelForLoad = () => cancelGesture?.();
  if (!gestureCancellations.has(editor)) gestureCancellations.set(editor, new Set());
  gestureCancellations.get(editor)!.add(cancelForLoad);
  if (!renderers.has(editor)) renderers.set(editor,new Set()); renderers.get(editor)!.add(render);
  function startGesture(event: PointerEvent, handle = '') {
    if (event.button !== 0 || event.target instanceof Element && event.target.closest('button')) return;
    event.preventDefault(); event.stopPropagation();
    const pos = getPos(); if (pos === undefined) return;
    editor.view.dispatch(editor.state.tr.setSelection(NodeSelection.create(editor.state.doc, pos)));
    const initialDoc = editor.state.doc, startX = event.clientX, startY = event.clientY;
    const startRect = box.getBoundingClientRect(), grabX = (startX - startRect.left) / noteOptions.zoom, grabY = (startY - startRect.top) / noteOptions.zoom;
    const a: typeof node.attrs = { ...node.attrs, width:startRect.width/noteOptions.zoom, height:startRect.height/noteOptions.zoom };
    let x = startX, y = startY, active = false, frame = 0, lastTime = 0;
    const target = event.currentTarget as HTMLElement;
    const viewport = editor.view.dom.parentElement!;
    gestureLayouts.set(editor,pictureLayout(editor));
    const scrollStart = viewport.scrollTop;
    const scrollStartX = viewport.scrollLeft;
    let size = { width: Number(a.width), height: Number(a.height), dx: 0, dy: 0 };
    let drop = pos;
    let ghost: HTMLElement | null=null;
    const inlineGhost = () => {
      if (!ghost) {
        ghost=document.createElement('span'); ghost.className='picture-drag-ghost';
        const copy=box.cloneNode(true) as HTMLElement; copy.querySelector('.picture-chrome')?.remove();
        copy.style.cssText=`position:relative;left:0;top:0;width:${a.width}px;height:${a.height}px;zoom:${noteOptions.zoom}`;
        ghost.append(copy); document.body.append(ghost); box.style.opacity='.25';
      }
      ghost.style.left=`${x-grabX*noteOptions.zoom}px`; ghost.style.top=`${y-grabY*noteOptions.zoom}px`;
    };
    const project = () => {
      if (a.wrap==='inline') return;
      const parent=dom.closest('p,h1,h2,h3')!.getBoundingClientRect();
      const left=handle ? startRect.left+size.dx*noteOptions.zoom-(viewport.scrollLeft-scrollStartX) : x-grabX*noteOptions.zoom;
      const top=handle ? startRect.top+size.dy*noteOptions.zoom-(viewport.scrollTop-scrollStart) : y-grabY*noteOptions.zoom;
      box.style.left=`${(left-parent.left)/noteOptions.zoom}px`; box.style.top=`${(top-parent.top)/noteOptions.zoom}px`;
    };
    const indicator = document.createElement('span'); indicator.className = 'picture-drop-marker'; document.body.append(indicator);
    try { target.setPointerCapture(event.pointerId); } catch { /* Synthetic probes do not have capture. */ }
    const tick = (time: number) => {
      if (destroyed || editor.isDestroyed || editor.state.doc !== initialDoc) { finish(false); return; }
      const dt = Math.min(32, lastTime ? time - lastTime : 16); lastTime = time;
      const r = viewport.getBoundingClientRect();
      const edge = Math.max(0, 64 - Math.min(Math.max(0, y - r.top), Math.max(0, r.bottom - y)));
      if (active && edge > 0) viewport.scrollTop += (y < (r.top + r.bottom) / 2 ? -1 : 1) * (4 + 44 * Math.min(1, edge / 64)) * dt / 16;
      const horizontalEdge=Math.max(0,64-Math.min(Math.max(0,x-r.left),Math.max(0,r.right-x)));
      if (active && !noteOptions.wordWrap && horizontalEdge>0) viewport.scrollLeft+=(x<(r.left+r.right)/2?-1:1)*(4+44*Math.min(1,horizontalEdge/64))*dt/16;
      const dx = (x - startX + viewport.scrollLeft-scrollStartX) / noteOptions.zoom, dy = (y - startY + viewport.scrollTop - scrollStart) / noteOptions.zoom;
      if (active) {
        if (handle) {
          size = resizeImage(a.width, a.height, dx, dy, handle, a.lockAspect !== false, a.wrap === 'inline' ? 16 : 80);
          node = node.type.create({ ...a, width: size.width, height: size.height, offsetX: (a.offsetX ?? 0) + size.dx, offsetY: (a.offsetY ?? 0) + size.dy }); render();
        } else {
          if (a.wrap==='inline') inlineGhost();
          else project();
          const visibility=box.style.visibility; box.style.visibility='hidden';
          const hit = editor.view.posAtCoords({ left: Math.max(r.left + 1, Math.min(r.right - 2, x)), top: Math.max(r.top + 1, Math.min(r.bottom - 2, y)) });
          box.style.visibility=visibility;
          if (hit) {
            const $hit = editor.state.doc.resolve(hit.pos); drop = a.wrap === 'inline' ? hit.pos : $hit.start();
            const rect = editor.view.coordsAtPos(drop);
            indicator.style.cssText = `left:${rect.left}px;top:${rect.top}px;height:${Math.max(16, rect.bottom - rect.top)}px`;
          }
        }
        project();
        refreshImageWrap(editor.view,true);
        project();
      }
      frame = requestAnimationFrame(tick);
    };
    const move = (e: PointerEvent) => {
      x = e.clientX; y = e.clientY;
      if (!active && Math.hypot(x-startX,y-startY)>=4) {
        active=true;dom.dataset.gesture=handle ? 'resize' : 'move';buttons.remove();
      }
    };
    const key = (e: KeyboardEvent) => { if (e.key === 'Escape') { e.preventDefault(); e.stopImmediatePropagation(); finish(false); } };
    const up = () => finish(true), abort = () => finish(false);
    const finish = (commit: boolean) => {
      cancelGesture = null; cancelAnimationFrame(frame); indicator.remove();
      ghost?.remove();box.style.opacity='';
      gestureLayouts.delete(editor);
      delete dom.dataset.gesture;
      window.removeEventListener('pointermove', move, true); window.removeEventListener('pointerup', up, true);
      window.removeEventListener('pointercancel', abort, true); window.removeEventListener('blur', abort); window.removeEventListener('keydown', key, true);
      target.removeEventListener('lostpointercapture', abort); try { target.releasePointerCapture(event.pointerId); } catch { }
      box.style.transform = '';
      const currentPos=destroyed || editor.isDestroyed ? undefined : getPos();
      if (currentPos!==undefined && editor.state.doc.nodeAt(currentPos)?.type.name==='image') node=editor.state.doc.nodeAt(currentPos)!;
      if (commit && active && !editor.isDestroyed && editor.state.doc === initialDoc) {
        if (handle) imageCommand(editor, 'update', { id: a.mediaId, attrs: { width: size.width, height: size.height, offsetX: (a.offsetX ?? 0) + size.dx, offsetY: (a.offsetY ?? 0) + size.dy } });
        else {
          const tr = editor.state.tr;
          if (a.wrap!=='inline') {
            const hit=editor.view.domAtPos(Math.max(1,Math.min(drop,tr.doc.content.size-1))).node;
            const scope=(hit instanceof Element ? hit : hit.parentElement)?.closest('td,th') ?? editor.view.dom;
            const paragraphs=Array.from(scope.querySelectorAll<HTMLElement>('p,h1,h2,h3')).filter(p=>(p.closest('td,th') ?? editor.view.dom)===scope);
            const above=a.caption?.position===1 ? caption.getBoundingClientRect().height+8*noteOptions.zoom : 0;
            const top=y-grabY*noteOptions.zoom-(a.wrap==='inFront'?0:24*noteOptions.zoom)-above;
            let lo=0,hi=paragraphs.length;
            while(lo<hi) { const mid=(lo+hi)>>>1;if(paragraphs[mid].getBoundingClientRect().top<=top)lo=mid+1;else hi=mid; }
            if (paragraphs.length) drop=editor.view.posAtDOM(paragraphs[Math.max(0,lo-1)],0);
          }
          const $drop = tr.doc.resolve(drop);
          if ($drop.parent.isTextblock && $drop.parent.type.name !== 'codeBlock') {
            const paragraph = editor.view.nodeDOM($drop.before()) as HTMLElement | null;
            const rect = paragraph?.getBoundingClientRect();
            const dx = (x - startX) / noteOptions.zoom, dy = (y - startY + viewport.scrollTop - scrollStart) / noteOptions.zoom;
            const left = rect ? (x - rect.left) / noteOptions.zoom - grabX : (a.offsetX ?? 0) + dx;
            const top = rect ? (y - rect.top) / noteOptions.zoom - grabY : (a.offsetY ?? 0) + dy;
            tr.delete(pos, pos + 1); const at = tr.mapping.map(drop);
            tr.insert(at, editor.schema.nodes.image.create({ ...a, offsetX: left, offsetY: top, side: left + a.width / 2 > (paragraph?.clientWidth ?? 600) / 2 ? 'right' : 'left' },null,node.marks));
            tr.setSelection(NodeSelection.create(tr.doc, at)); editor.view.dispatch(tr.setMeta(FormattingStep, true));
          }
        }
      }
      if (!destroyed) render();
    };
    cancelGesture = abort;
    window.addEventListener('pointermove', move, true); window.addEventListener('pointerup', up, true);
    window.addEventListener('pointercancel', abort, true); window.addEventListener('blur', abort); window.addEventListener('keydown', key, true);
    target.addEventListener('lostpointercapture', abort); frame = requestAnimationFrame(tick);
  }
  box.addEventListener('pointerdown', event => startGesture(event));
  let observedWidth = -1, captionHeight = -1;
    const observer = new ResizeObserver(() => {
    if (destroyed || editor.isDestroyed) return;
    const width = (node.attrs.wrap==='inline' ? dom.closest<HTMLElement>('p,h1,h2,h3') : dom.closest<HTMLElement>('td,th') ?? editor.view.dom)?.clientWidth ?? 0, height = caption.getBoundingClientRect().height;
    if (width === observedWidth && height === captionHeight) return;
    observedWidth = width; captionHeight = height; if (!cancelGesture) render();
  });
  queueMicrotask(() => { if (!destroyed) { observer.observe(editor.view.dom); observer.observe(dom.parentElement!); observer.observe(dom.closest<HTMLElement>('td,th') ?? editor.view.dom); observer.observe(caption); render(); } });
  return {
    dom, update(next) { if (next.type !== node.type) return false; if (next!==node) { node=next;render(); } return true; },
    selectNode() { selected = true; render(); }, deselectNode() { selected = false; render(); },
    stopEvent: event => event.type.startsWith('pointer') || event.type === 'mousedown' || event.type === 'click',
    ignoreMutation: () => true,
    destroy() { destroyed = true; cancelGesture?.(); gestureCancellations.get(editor)?.delete(cancelForLoad); cancelAnimationFrame(lightFrame); buttons.remove(); actionPlacers.delete(dom); observer.disconnect(); renderers.get(editor)?.delete(render); },
  };
}

export const NoteImage = Node.create({
  name: 'image', priority:1100, group: 'inline', inline: true, atom: true, selectable: true, draggable: false,
  addAttributes: () => ({ mediaId: { default: null }, src: { default: null }, width: { default: 200 }, height: { default: 150 },
    lockAspect: { default: true }, wrap: { default: 'inline' }, side: { default: null }, offsetX: { default: 0 }, offsetY: { default: 0 }, zIndex: { default: 0 }, caption: { default: null } }),
  parseHTML: () => [{ tag: 'span[data-note-picture]', getAttrs: element => {
    try { const attrs = JSON.parse(element.getAttribute('data-note-picture')!); validateImage(attrs); return attrs; } catch { return false; }
  } }],
  renderHTML: ({ node }) => ['span', { 'data-note-picture': JSON.stringify(node.attrs), 'data-media-id': node.attrs.mediaId },
    ['img', mergeAttributes({ src: MediaOrigin + encodeURIComponent(node.attrs.src), width: node.attrs.width, height: node.attrs.height, alt: node.attrs.caption?.text ?? '' })]],
  addNodeView() { return ({ editor, node, getPos }) => pictureView(editor, node, getPos); },
  addProseMirrorPlugins() {
    return [imageWrapPlugin(full => refreshPictureChrome(this.editor,full)), new Plugin<DecorationSet>({
      state: {
        init:(_config,state)=>pictureSelection(state),
        apply:(tr,previous,oldState,state)=>tr.docChanged || !tr.selection.eq(oldState.selection) ? pictureSelection(state) : previous,
      },
      props: {
      decorations(state) { return this.getState(state); },
      handleKeyDown: (view,event) => {
        if (!(view.state.selection instanceof NodeSelection) || view.state.selection.node.type.name!=='image') return false;
        if (event.key==='Delete' || event.key==='Backspace') return imageCommand(this.editor,'delete',{});
        if (event.key==='Escape') { view.dispatch(view.state.tr.setSelection(TextSelection.near(view.state.doc.resolve(view.state.selection.to)))); return true; }
        if (event.key==='Enter' || event.key==='Tab') view.dispatch(view.state.tr.setSelection(TextSelection.near(view.state.doc.resolve(view.state.selection.to))));
        return false;
      },
      handleTextInput: (view,_from,_to,text) => {
        if (!(view.state.selection instanceof NodeSelection) || view.state.selection.node.type.name!=='image') return false;
        view.dispatch(view.state.tr.setSelection(TextSelection.near(view.state.doc.resolve(view.state.selection.to))).insertText(text)); return true;
      },
      handleDOMEvents: { dblclick: (_view, e) => {
      const picture = targetImageContext(this.editor, e.target); if (!picture) return false;
      notify({ type: 'imageAction', action: 'caption', id: picture.node.attrs.mediaId }); return true;
    } } } })];
  },
});
