import { afterEach, describe, expect, it } from 'vitest';
import { Editor } from '@tiptap/core';
import { noteExtensions } from '../src/extensions';
import { selectionFragment, fragmentSlice, parseClipboardHtml } from '../src/clipboard';
import { noteOptions } from '../src/options';

const editors:Editor[]=[];
const make=(content:unknown)=>{const editor=new Editor({element:document.body.appendChild(document.createElement('div')),extensions:noteExtensions(),content:content as never});editors.push(editor);return editor;};
afterEach(()=>{editors.splice(0).forEach(e=>e.destroy());document.body.innerHTML='';});
const p=(...content:unknown[])=>({type:'paragraph',content});
const t=(text:string)=>({type:'text',text});
const doc=(...content:unknown[])=>({type:'doc',content});

describe('portable clipboard',()=>{
  it('preserves partial selection depths and inherited typography without touching the source',()=>{
    const e=make(doc(p(t('Before selected after'))));noteOptions.fontFamily='Georgia';noteOptions.fontSize=18;
    e.commands.setTextSelection({from:8,to:16});const before=JSON.stringify(e.getJSON());
    const fragment=selectionFragment(e),slice=fragmentSlice(e,fragment.slice);
    expect(slice.openStart).toBe(1);expect(slice.openEnd).toBe(1);expect(slice.content.textBetween(0,slice.content.size)).toBe('selected');
    expect(JSON.stringify(fragment)).toContain('Georgia');expect(fragment.html).toContain('18px');
    expect(JSON.stringify(e.getJSON())).toBe(before);
  });
  it('copies pictures inline for other apps while retaining original wrapping in the private slice',()=>{
    const attrs={mediaId:crypto.randomUUID(),src:'picture.png',width:240,height:160,wrap:'square',offsetX:120,offsetY:80,
      caption:{label:'Figure',text:'A caption',numbering:0,separator:': ',position:0,excludeLabel:false}};
    const e=make(doc(p(t('Words'),{type:'image',attrs},t('after'))));e.commands.selectAll();const fragment=selectionFragment(e);
    expect(JSON.stringify(fragment.slice)).toContain('square');expect(fragment.html).toContain('Figure 1: A caption');
    expect(fragment.html).not.toContain('data-note-picture');expect(fragment.html).not.toContain('position:');
  });
  it('parses HTML pictures as inert import requests and retains surrounding rich text',()=>{
    const e=make(doc(p()));
    const result=parseClipboardHtml(e,'<p><strong>Before</strong><img src="https://remote.invalid/a.png"><em>After</em></p>');
    expect(result.sources).toHaveLength(1);expect(result.sources[0].src).toBe('https://remote.invalid/a.png');
    expect(JSON.stringify(result.doc)).toContain('bold');expect(JSON.stringify(result.doc)).toContain('italic');
    expect(JSON.stringify(result.doc)).toContain('-missing.png');
  });
  it('rejects malformed open depths and unsupported attributes',()=>{
    const e=make(doc(p()));
    expect(()=>fragmentSlice(e,{content:[p(t('x'))],openStart:8,openEnd:1})).toThrow();
    expect(()=>fragmentSlice(e,{content:[{...p(t('x')),attrs:{unknown:true}}],openStart:1,openEnd:1})).toThrow();
  });
  it('keeps heading size and leaves code blocks valid',()=>{
    noteOptions.fontSize=14;
    const e=make(doc({type:'heading',attrs:{level:1},content:[t('Heading')]},{type:'codeBlock',content:[t('const answer = 42;')]}));
    e.commands.selectAll();const fragment=selectionFragment(e);
    expect(()=>fragmentSlice(e,fragment.slice)).not.toThrow();
    expect(fragment.html).toContain('22.4');
  });
});
