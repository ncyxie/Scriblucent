import type { Editor } from '@tiptap/core';
import { Selection } from '@tiptap/pm/state';
import { refreshPictures } from './pictureView';
import { refreshImageWrap } from './imageWrap';
import { mathReady } from './math';
import { refreshTables } from './tables';
import { shownForOutput, styleCopies } from './embeds';

export interface OutputPage { width:number; height:number; title:string; showTitle:boolean }
const frame=()=>new Promise<void>(resolve=>requestAnimationFrame(()=>resolve()));

/** Only the disposable output view calls this; the editing view is never restyled. */
export async function prepareOutput(editor:Editor,page:OutputPage) {
  if (!(page.width>100 && page.height>100 && Number.isFinite(page.width) && Number.isFinite(page.height))) throw Error('Invalid output page');
  editor.setEditable(false);
  editor.view.dispatch(editor.state.tr.setSelection(Selection.atStart(editor.state.doc)).setMeta('addToHistory',false));
  document.body.classList.add('output-mode');
  document.documentElement.style.setProperty('--output-width',`${page.width}px`);
  refreshTables(editor);
  document.title=page.title;
  const heading=document.createElement('header');heading.className='output-title';heading.textContent=page.title;
  if (page.showTitle && page.title.trim()) document.body.insertBefore(heading,document.getElementById('editor'));
  const tr=editor.state.tr;
  tr.doc.descendants((node,pos)=>{
    if (node.type.name!=='image') return;
    const factor=Math.min(1,page.width/node.attrs.width,(page.height-80)/node.attrs.height);
    if (factor<1) tr.setNodeMarkup(pos,undefined,{...node.attrs,width:node.attrs.width*factor,height:node.attrs.height*factor});
  });
  if (tr.docChanged) editor.view.dispatch(tr.setMeta('addToHistory',false));
  await mathReady(editor.state.doc);
  const notes=await shownForOutput();
  const inNotes=<T extends Element>(selector:string)=>notes.roots.flatMap(root=>Array.from(root.querySelectorAll<T>(selector)));
  await document.fonts.ready;refreshPictures(editor);await frame();await frame();
  // Print the image and caption as one physical box. Absolute captions can otherwise
  // fragment independently from their image when Chromium moves it to the next page.
  for(const box of [...editor.view.dom.querySelectorAll<HTMLElement>('.picture-box'),...inNotes<HTMLElement>('.picture-box')])
    box.style.setProperty('--output-picture-height',box.style.height);
  document.body.classList.add('output-pictures');
  const images=[...document.querySelectorAll<HTMLImageElement>('img.picture-content'),...inNotes<HTMLImageElement>('img.picture-content')];images.forEach(image=>image.loading='eager');
  await Promise.all(images.map(image=>image.decode().catch(()=>{})));
  let previous='',stable=0;
  for(let i=0;i<24;i++) {
    refreshImageWrap(editor.view,true);notes.settle();await frame();
    const next=Array.from(editor.view.dom.querySelectorAll<HTMLElement>('.picture-wrap-band'),b=>b.style.cssText).join('|');
    stable=next===previous ? stable+1 : 0;previous=next;
    if (stable>=2) {
      freezePrintLayout(editor);await frame();
      const printed=Array.from(document.querySelectorAll<HTMLImageElement>('img.picture-content'));
      await Promise.all(printed.map(image=>image.decode().catch(()=>{})));
      return { missing:printed.filter(image=>!image.naturalWidth).length };
    }
  }
  throw Error('Picture wrapping did not settle for output');
}

/** Browser print fragmentation does not carry shape-outside exclusions along when a picture
 * moves to the next page. Freeze the rendered projection, then give each exclusion band a
 * real float containing its pictures. Chromium paginates the float and its text together. */
function freezePrintLayout(editor:Editor) {
  const source=editor.view.dom,clone=source.cloneNode(true) as HTMLElement;
  styleCopies(clone);
  // An In Front picture can extend beyond the last text line; its last page still belongs
  // to the document even though the picture is deliberately outside normal text flow.
  const origin=source.getBoundingClientRect().top;
  let extent=source.scrollHeight;
  for(const box of source.querySelectorAll<HTMLElement>('.picture-box'))extent=Math.max(extent,box.getBoundingClientRect().bottom-origin);
  clone.style.minHeight=extent+'px';
  const scopes=[source,...source.querySelectorAll<HTMLElement>('td,th')];
  const targets=[clone,...clone.querySelectorAll<HTMLElement>('td,th')];
  for(const [index,scope] of scopes.entries()) {
    const target=targets[index],rect=scope.getBoundingClientRect(),style=getComputedStyle(scope);
    const x=rect.left+parseFloat(style.paddingLeft),y=rect.top+parseFloat(style.paddingTop);
    const width=scope.clientWidth-parseFloat(style.paddingLeft)-parseFloat(style.paddingRight);
    const own=(element:Element)=> (element.closest('td,th')??source)===scope;
    const bands=Array.from(scope.querySelectorAll<HTMLElement>('.picture-wrap-band')).filter(own);
    const copies=Array.from(target.querySelectorAll<HTMLElement>('.picture-wrap-band')).filter(element=>(element.closest('td,th')??clone)===target);
    const groups:{dom:HTMLElement;top:number;height:number;left:number;width:number}[]=[];
    let end=0,top=0;
    for(const [i,band] of bands.entries()) {
      const copy=copies[i],gap=parseFloat(band.style.shapeOutside.match(/inset\(([-.\d]+)/)?.[1]??'0');
      const height=parseFloat(band.style.height)-gap;
      if(band.style.clear==='both') {
        top=end+gap;
        if(gap>0) {
          const spacer=document.createElement('span');spacer.className='output-float-gap';
          spacer.style.cssText='float:left;clear:both;width:0;height:'+gap+'px';copy.before(spacer);
        }
      }
      const size=parseFloat(band.style.width),left=band.style.float==='right'?width-size:0;
      copy.style.shapeOutside='none';copy.style.height=height+'px';copy.style.position='relative';
      groups.push({dom:copy,top,height,left,width:size});end=Math.max(end,top+height);
    }
    for(const picture of Array.from(scope.querySelectorAll<HTMLElement>('.note-picture[data-wrap="square"],.note-picture[data-wrap="topBottom"]')).filter(own)) {
      const box=picture.querySelector<HTMLElement>('.picture-box')!,bounds=box.getBoundingClientRect();
      const left=bounds.left-x,top=bounds.top-y;
      const band=groups.find(g=>top>=g.top-1 && top<g.top+g.height && left>=g.left-1 && left<g.left+g.width+1);
      if(!band)throw Error('Picture has no printable text exclusion');
      const copy=target.querySelector<HTMLElement>('[data-picture-id="'+picture.dataset.pictureId+'"]')!;
      const image=copy.querySelector<HTMLElement>('.picture-box')!;
      image.style.left=(left-band.left)+'px';image.style.top=(top-band.top)+'px';band.dom.append(copy);
    }
  }
  source.replaceWith(clone);
}
