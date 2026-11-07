import type { Editor, JSONContent } from '@tiptap/core';
import { DOMParser, DOMSerializer, Fragment, Slice, type Node as PMNode } from '@tiptap/pm/model';
import { captionText } from './pictures';
import { pictureLayout } from './pictureView';
import { noteOptions } from './options';
import { validatedDocument } from './documentValidation';
import { HeadingScale } from './textBlocks';
import { markPastedFormulas } from './mathPaste';

/** Copy inherited note typography explicitly so a fragment keeps its appearance elsewhere. */
export function selectionFragment(editor: Editor) {
  const inherit = (node: PMNode, size=noteOptions.fontSize): PMNode => {
    if(node.type.name==='codeBlock')return node; // Its schema deliberately excludes text marks.
    if(node.type.name==='heading')size*=HeadingScale[Math.min(6,Math.max(1,node.attrs.level))-1];
    if (node.isText || node.type.name === 'image') {
      const style = node.marks.find(m => m.type.name === 'textStyle');
      const code=node.marks.some(m=>m.type.name==='code');
      const attrs = { ...style?.attrs, fontFamily: style?.attrs.fontFamily ?? (code?'Consolas':noteOptions.fontFamily),
        fontSize: style?.attrs.fontSize ?? `${size*(code ? .93 : 1)}px` };
      return node.mark(editor.schema.marks.textStyle.create(attrs).addToSet(node.marks));
    }
    return node.copy(Fragment.fromArray(Array.from({ length: node.childCount }, (_, i) => inherit(node.child(i),size))));
  };
  const selected = editor.state.selection.content();
  const slice = new Slice(Fragment.fromArray(Array.from({length:selected.content.childCount},(_,i)=>inherit(selected.content.child(i)))),selected.openStart,selected.openEnd);
  // Caption numbering belongs to the whole note, including pictures outside this selection.
  const counts = new Map<string,number>(), captions = new Map<string,string>();
  const order = new Map(pictureLayout(editor).map(p=>[p.id,p.y]));
  const pictures: PMNode[]=[];editor.state.doc.descendants(n=>{if(n.type.name==='image') pictures.push(n);});
  pictures.sort((a,b)=>(order.get(a.attrs.mediaId)??0)-(order.get(b.attrs.mediaId)??0));
  for(const image of pictures) if(image.attrs.caption) {
    const c=image.attrs.caption,number=(counts.get(c.label)??0)+1;counts.set(c.label,number);
    captions.set(image.attrs.mediaId,captionText(c,number));
  }
  const wrapper=document.createElement('div');
  wrapper.append(DOMSerializer.fromSchema(editor.schema).serializeFragment(slice.content));
  for(const picture of wrapper.querySelectorAll<HTMLElement>('span[data-note-picture]')) {
    const attrs=JSON.parse(picture.dataset.notePicture!);const img=picture.querySelector('img')!;
    const caption=captions.get(attrs.mediaId);
    picture.removeAttribute('data-note-picture');picture.removeAttribute('data-media-id');
    if(caption) {
      const label=document.createElement('span');label.textContent=caption;
      if(attrs.caption.position===1) picture.prepend(label,document.createElement('br'));
      else picture.append(document.createElement('br'),label);
    }
    img.style.verticalAlign='middle';
  }
  return {slice:slice.toJSON(),html:wrapper.innerHTML,pictureLayout:pictureLayout(editor),captions:Object.fromEntries(captions)};
}

export function fragmentSlice(editor: Editor, value: unknown): Slice {
  const data=value as {content?:JSONContent[];openStart?:number;openEnd?:number};
  if (!data || !Array.isArray(data.content) || !Number.isInteger(data.openStart??0) || !Number.isInteger(data.openEnd??0)
    || (data.openStart??0)<0 || (data.openEnd??0)<0 || (data.openStart??0)>64 || (data.openEnd??0)>64) throw Error('Invalid clipboard fragment');
  // Validate the full structure before Slice.fromJSON can discard unknown attributes.
  const doc=validatedDocument(editor.schema,{type:'doc',content:data.content});
  let start=doc.firstChild,end=doc.lastChild,left=0,right=0;
  while(start && !start.isLeaf) {left++;start=start.firstChild;}
  while(end && !end.isLeaf) {right++;end=end.lastChild;}
  if((data.openStart??0)>left || (data.openEnd??0)>right) throw Error('Invalid open fragment depth');
  return Slice.fromJSON(editor.schema,data);
}

/** Parse HTML without loading its image URLs. Native code imports only embedded/local bytes. */
export function parseClipboardHtml(editor:Editor,html:string) {
  const template=document.createElement('template');template.innerHTML=html;const body=template.content;
  markPastedFormulas(body, noteOptions.markdownShortcuts);
  const sources: {id:string;src:string;naturalSize:boolean}[]=[];
  body.querySelectorAll('script,style,iframe,object,embed,link,meta').forEach(n=>n.remove());
  for(const picture of body.querySelectorAll<HTMLElement>('[data-note-picture]')) picture.removeAttribute('data-note-picture');
  for(const img of body.querySelectorAll('img')) {
    const id=crypto.randomUUID(),width=Math.max(16,Math.min(2000,Number(img.getAttribute('width'))||200));
    const height=Math.max(16,Math.min(2000,Number(img.getAttribute('height'))||150));
    sources.push({id,src:img.getAttribute('src')??'',naturalSize:!img.hasAttribute('width')&&!img.hasAttribute('height')});
    const placeholder=document.createElement('span');placeholder.dataset.notePicture=JSON.stringify({mediaId:id,src:`${id}-missing.png`,width,height,wrap:'inline'});
    img.replaceWith(placeholder);
  }
  const doc=DOMParser.fromSchema(editor.schema).parse(body);
  return {doc:doc.toJSON(),sources};
}
