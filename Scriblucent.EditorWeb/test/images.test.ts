import { describe, expect, it } from 'vitest';
import { Slice } from '@tiptap/pm/model';
import { compact } from '../src/compact';
import { validatedDocument } from '../src/documentValidation';
import { captionNumber, captionText, freshImageSlice, imageCommand, pictureAt, validateImage, anchorFloatingPictures } from '../src/pictures';
import { placePictureActions } from '../src/pictureView';
import { resizeImage } from '../src/pictureGesture';
import { doc, makeEditor, p, t, press } from './helpers';

const id = '127ad7cf-f9c9-4a46-9f3a-7e6bd9cd861a';
const attrs = () => ({ mediaId: id, src: 'picture.png', width: 200, height: 150, wrap: 'inline', lockAspect: true });

describe('picture action placement',()=>{
  const viewport={left:0,top:0,right:600,bottom:400};
  it.each([
    [{left:100,top:100,right:300,bottom:250}, {left:222,top:48}],
    [{left:100,top:8,right:300,bottom:200}, {left:312,top:8}],
    [{left:40,top:8,right:560,bottom:200}, {left:482,top:212}],
    [{left:0,top:0,right:350,bottom:400}, {left:362,top:8}],
    [{left:200,top:0,right:600,bottom:400}, {left:110,top:8}],
    [{left:590,top:100,right:610,bottom:220}, {left:514,top:48}],
  ])('uses a visible external edge for %j',(picture,expected)=>{
    expect(placePictureActions(picture,viewport,78,40)).toEqual(expected);
  });
  it('never puts the strip over a viewport-filling or offscreen picture',()=>{
    expect(placePictureActions(viewport,viewport,78,40)).toBeNull();
    expect(placePictureActions({left:100,top:-200,right:300,bottom:-1},viewport,78,40)).toBeNull();
    expect(placePictureActions({left:100,top:100,right:300,bottom:250},viewport,700,40)).toBeNull();
  });
  it('handles fractional bounds and a zoomed picture without scaling the controls',()=>{
    const area={left:0.5,top:0.5,right:600.5,bottom:400.5};
    expect(placePictureActions({left:10.5,top:8.5,right:590.5,bottom:245.5},area,78,40)).toEqual({left:512.5,top:257.5});
  });
});

describe('pictures', () => {
  it.each(['inline','square','topBottom','inFront'])('shows %s photos in Select All and partial text selections without editing controls',wrap=>{
    const editor=makeEditor(doc(p(t('A'),{type:'image',attrs:{...attrs(),wrap}},t('B'),
      {type:'image',attrs:{...attrs(),mediaId:crypto.randomUUID(),wrap}},t('C'))));
    const original=JSON.stringify(editor.getJSON());
    editor.commands.selectAll();
    expect(editor.view.dom.querySelectorAll('.picture-in-selection')).toHaveLength(2);
    expect(editor.view.dom.querySelectorAll('.picture-selected')).toHaveLength(0);
    expect(document.querySelector('.picture-actions')).toBeNull();
    editor.commands.setTextSelection({from:2,to:3});
    expect(editor.view.dom.querySelectorAll('.picture-in-selection')).toHaveLength(1);
    editor.commands.setTextSelection(3);
    expect(editor.view.dom.querySelectorAll('.picture-in-selection')).toHaveLength(0);
    editor.commands.setNodeSelection(2);
    expect(editor.view.dom.querySelectorAll('.picture-in-selection')).toHaveLength(0);
    expect(editor.view.dom.querySelectorAll('.picture-selected')).toHaveLength(1);
    expect(JSON.stringify(editor.getJSON())).toBe(original);
    editor.destroy();
  });

  it.each(['inline','square','topBottom','inFront'])('inserts %s without replacing text; each action is one undo step', wrap => {
    const editor = makeEditor(doc(p(t('Keep all these words')), p(t('And these'))));
    editor.commands.setTextSelection(6);
    expect(imageCommand(editor, 'insert', { attrs: { ...attrs(), wrap } })).toBe(true);
    expect(editor.state.doc.textContent).toBe('Keep all these wordsAnd these');
    expect(pictureAt(editor)?.node.attrs.wrap).toBe(wrap);
    validatedDocument(editor.schema, compact(editor.getJSON(), editor.schema));
    imageCommand(editor, 'update', { attrs: { width: 300, caption: { label: 'Figure', text: 'Details', numbering: 1, separator: ': ', position: 0, excludeLabel: false } } });
    expect(pictureAt(editor)?.node.attrs.width).toBe(300);
    editor.commands.undo(); expect(pictureAt(editor, id)?.node.attrs.width).toBe(200);
    editor.commands.undo(); expect(pictureAt(editor, id)).toBeNull();
    editor.commands.redo(); expect(pictureAt(editor, id)?.node.attrs.wrap).toBe(wrap);
    imageCommand(editor, 'delete', { id }); expect(pictureAt(editor, id)).toBeNull();
    editor.commands.undo(); expect(pictureAt(editor, id)).not.toBeNull(); editor.destroy();
  });

  it('keeps immutable source references and caption settings while giving pasted images new identities', () => {
    const editor = makeEditor(doc(p(t('Before'))));
    imageCommand(editor, 'insert', { attrs: { ...attrs(), caption: { label: 'Diagram', text: 'Caption', numbering: 3, position: 1, separator: ' ', excludeLabel: true } } });
    const source = editor.state.selection.content();
    const copy = freshImageSlice(source);
    expect(copy).toBeInstanceOf(Slice);
    expect(copy.content.firstChild?.attrs.mediaId).not.toBe(id);
    expect(copy.content.firstChild?.attrs.src).toBe('picture.png');
    expect(copy.content.firstChild?.attrs.caption).toEqual(source.content.firstChild?.attrs.caption);
    expect(source.content.firstChild?.attrs.mediaId).toBe(id); editor.destroy();
  });

  it.each([[1,0,'1'],[29,1,'XXIX'],[29,2,'xxix'],[27,3,'AA'],[27,4,'aa'],[29,5,''],[4000,1,'4000']])('formats caption %i/%i', (n, style, expected) => {
    expect(captionNumber(Number(n), Number(style))).toBe(expected);
  });

  it('preserves caption separator spaces and optional labels', () => {
    const c = { label: 'Figure', text: 'Caption', numbering: 0, separator: ' : ', position: 0, excludeLabel: false };
    expect(captionText(c, 2)).toBe('Figure 2 : Caption');
    expect(captionText({ ...c, excludeLabel: true }, 2)).toBe('2 : Caption');
    expect(captionText({ ...c, text: '' }, 2)).toBe('Figure 2');
  });

  it('uses the established fixed-anchor aspect rule and strict size limits', () => {
    expect(resizeImage(200,100,100,100,'BR',true,80)).toMatchObject({ width: 300, height: 150, dx: 0, dy: 0 });
    expect(resizeImage(200,100,-100,-50,'TL',true,80)).toEqual({ width: 300, height: 150, dx: -100, dy: -50 });
    expect(resizeImage(200,100,-900,-900,'BR',true,80)).toMatchObject({ width: 200, height: 100 });
    expect(resizeImage(200,100,-900,5000,'BR',false,16)).toMatchObject({ width: 16, height: 2000 });
    expect(resizeImage(200,100,10000,10000,'BR',true,80)).toMatchObject({ width: 2000, height: 1000 });
    expect(resizeImage(200,100,100,0,'R',true,80)).toEqual({width:300,height:150,dx:0,dy:-25});
    expect(resizeImage(200,100,0,50,'B',true,80)).toEqual({width:300,height:150,dx:-50,dy:0});
  });

  it('limits layering to picture order instead of crossing behind the note text',()=>{
    const editor=makeEditor(doc(p(t('Keep'))));
    imageCommand(editor,'insert',{attrs:{...attrs(),wrap:'inFront'}});
    imageCommand(editor,'insert',{attrs:{...attrs(),mediaId:crypto.randomUUID(),wrap:'inFront'}});
    expect(imageCommand(editor,'forward',{id})).toBe(true);
    expect(imageCommand(editor,'forward',{id})).toBe(false);
    expect(imageCommand(editor,'backward',{id})).toBe(true);
    expect(imageCommand(editor,'backward',{id})).toBe(false);
    expect(pictureAt(editor,id)!.node.attrs.zIndex).toBe(0); editor.destroy();
  });

  it('Escape leaves image selection and Delete is an independent undo step',()=>{
    const editor=makeEditor(doc(p(t('Keep')))); imageCommand(editor,'insert',{attrs:attrs()});
    expect(press(editor,'Escape')).toBe(true);expect(pictureAt(editor)).toBeNull();
    editor.commands.setNodeSelection(pictureAt(editor,id)!.pos);
    expect(press(editor,'Delete')).toBe(true);expect(pictureAt(editor,id)).toBeNull();
    editor.commands.undo();expect(pictureAt(editor,id)).not.toBeNull();editor.destroy();
  });

  it.each(['Enter','Tab'])('%s leaves the selected photo intact before handling the text key',key=>{
    const editor=makeEditor(doc(p(t('Keep'))));imageCommand(editor,'insert',{attrs:attrs()});
    press(editor,key);expect(pictureAt(editor,id)).not.toBeNull();expect(editor.state.doc.textContent).toContain('Keep');editor.destroy();
  });

  it.each([{ src: '../picture.png' },{ src: 'https://example.com/picture.png' },{ width: -1 },{ height: NaN },{ offsetX: Infinity },
    { wrap: 'mystery' },{ caption: 'lost metadata' },{ caption: { label: 'Figure' } },{ side: 'middle' },{ lockAspect: 'false' },
    { width: null },{positioning:'unknown'},{mediaId:'00000000-0000-0000-0000-000000000000'},{mediaId:'not-a-guid'}])('rejects unsafe or damaged picture data: %j', override => {
    expect(() => validateImage({ ...attrs(), ...override })).toThrow();
    const editor = makeEditor(doc(p(t('Safe'))));
    expect(() => validatedDocument(editor.schema, doc(p({ type: 'image', attrs: { ...attrs(), ...override } })))).toThrow(); editor.destroy();
  });

  it('keeps picture marks when moving between wrapping modes and rejects duplicate identities',()=>{
    const editor=makeEditor(doc(p({type:'image',attrs:attrs(),marks:[{type:'link',attrs:{href:'https://example.com'}}]},t('Keep'))));
    editor.commands.setNodeSelection(1);
    expect(imageCommand(editor,'insert',{attrs:attrs()})).toBe(false);
    imageCommand(editor,'update',{attrs:{wrap:'square'}});
    expect(pictureAt(editor,id)!.node.marks[0].attrs.href).toBe('https://example.com');
    expect(()=>validatedDocument(editor.schema,doc(p({type:'image',attrs:attrs()},{type:'image',attrs:attrs()})))).toThrow();
    editor.destroy();
  });
  it('keeps new floating pictures paragraph-relative and preserves their offsets on copy', () => {
    const e = makeEditor(doc(p(t('Before')), p(t('After')))); e.commands.setTextSelection(10);
    imageCommand(e, 'insert', { attrs: { ...attrs(), wrap: 'square', offsetX: 80, offsetY: 250 } });
    expect(pictureAt(e)!.node.attrs).toMatchObject({ positioning: null, offsetX: 80, offsetY: 250 });
    const copied = freshImageSlice(e.state.selection.content()).content.firstChild!;
    expect(copied.attrs).toMatchObject({ positioning: null, offsetX: 80, offsetY: 250 });
    e.commands.undo(); expect(pictureAt(e, id)).toBeNull();
    e.commands.redo(); expect(pictureAt(e, id)!.node.attrs.positioning).toBeNull(); e.destroy();
  });
  it('accepts the native load message with no legacy picture positions', () => {
    const e = makeEditor(doc(p(t('A normal note'))));
    expect(() => anchorFloatingPictures(e, null)).not.toThrow();
    expect(e.commands.undo()).toBe(false); e.destroy();
  });
});
