import type { Editor, JSONContent } from '@tiptap/core';
import { DOMParser, DOMSerializer, Fragment, Slice, type Node as PMNode } from '@tiptap/pm/model';
import { EditorState, type Selection, type Transaction } from '@tiptap/pm/state';
import { CellSelection, fixTables, handlePaste as fillCells, isInTable } from '@tiptap/pm/tables';
import type { EditorView } from '@tiptap/pm/view';
import { captionText } from './pictures';
import { pictureLayout } from './pictureView';
import { noteOptions } from './options';
import { validatedDocument } from './documentValidation';
import { headingLevel, headingScale } from './textBlocks';
import { markPastedFormulas } from './mathPaste';
import { FormattingStep } from './paragraphs';
import { copiedPart } from './pasteHtml';
import { writeEmbeds } from './embeds';
import { footnotesOf, withoutFootnoteList } from './footnotes';

/** Copy inherited note typography explicitly so a fragment keeps its appearance elsewhere. */
export function selectionFragment(editor: Editor) {
  const inherit = (node: PMNode, size=noteOptions.fontSize): PMNode => {
    if(node.type.name==='codeBlock')return node; // Its schema deliberately excludes text marks.
    // Keep headings semantic in the private fragment. Only external HTML needs the
    // inherited style written out, otherwise pasting would pin the current preferences.
    if (node.type.name === 'heading' || node.type.name === 'toggleTitle') return node;
    if (node.type.name === 'mathBlock')
      return node.attrs.fontSize ? node : node.type.create({ ...node.attrs, fontSize: `${size}px` });
    if (node.isText || node.type.name === 'image' || node.type.name === 'mathInline') {
      const style = node.marks.find(m => m.type.name === 'textStyle');
      const code=node.marks.some(m=>m.type.name==='code');
      const base = node.type.name === 'mathInline' ? noteOptions.fontSize : size;
      const attrs = { ...style?.attrs, fontFamily: style?.attrs.fontFamily ?? (code?'Consolas':noteOptions.fontFamily),
        fontSize: style?.attrs.fontSize ?? `${base*(code ? .93 : 1)}px` };
      return node.mark(editor.schema.marks.textStyle.create(attrs).addToSet(node.marks));
    }
    return node.copy(Fragment.fromArray(Array.from({ length: node.childCount }, (_, i) => inherit(node.child(i),size))));
  };
  let selected = withoutFootnoteList(editor.state.selection.content());
  // Chosen cells come as bare rows; what is copied is a table of them, here and in other apps.
  if (editor.state.selection instanceof CellSelection) {
    const rows = selected.content.firstChild!.type.spec.tableRole === 'table' ? selected.content.firstChild!.content : selected.content;
    selected = new Slice(Fragment.from(editor.state.selection.$anchorCell.node(-1).copy(rows)), 0, 0);
  }
  // A selected inline atom (e.g. a clicked inline formula or footnote reference) comes as bare inline content;
  // wrap it in an open paragraph so the fragment validates as a note document and pastes inline at the caret.
  const parent = editor.state.selection.$from.parent;
  let baseSize = noteOptions.fontSize;
  if (selected.content.childCount > 0 && selected.content.firstChild!.isInline) {
    const { $from } = editor.state.selection;
    baseSize *= headingScale(headingLevel(parent, $from.depth > 1 ? $from.node(-1) : null));
    selected = new Slice(Fragment.from(editor.schema.nodes.paragraph.create(null, selected.content)), 1, 1);
  }
  const slice = new Slice(Fragment.fromArray(Array.from({length:selected.content.childCount},(_,i)=>inherit(selected.content.child(i),baseSize))),selected.openStart,selected.openEnd);
  // Caption numbering belongs to the whole note, including pictures outside this selection.
  const counts = new Map<string,number>(), captions = new Map<string,string>();
  const layout = pictureLayout(editor), order = new Map(layout.map(p=>[p.id,p.y]));
  const pictures: PMNode[]=[];editor.state.doc.descendants(n=>{if(n.type.name==='image') pictures.push(n);});
  pictures.sort((a,b)=>(order.get(a.attrs.mediaId)??0)-(order.get(b.attrs.mediaId)??0));
  for(const image of pictures) if(image.attrs.caption) {
    const c=image.attrs.caption,number=(counts.get(c.label)??0)+1;counts.set(c.label,number);
    captions.set(image.attrs.mediaId,captionText(c,number));
  }
  const footnotes=footnotesOf(slice.content,editor.state.doc);
  const wrapper=document.createElement('div'),write=DOMSerializer.fromSchema(editor.schema);
  wrapper.append(write.serializeFragment(slice.content));
  writeEmbeds(wrapper,editor.schema);
  for (const title of wrapper.querySelectorAll<HTMLElement>('h1,h2,h3,h4,h5,h6,[data-toggle-title]')) {
    const level = Number(title.hasAttribute('data-toggle-title')
      ? title.closest<HTMLElement>('[data-note-toggle]')?.dataset.level : title.tagName.slice(1));
    if (!level) continue;
    const heading = noteOptions.headingStyles[level];
    title.style.fontSize = `${noteOptions.fontSize * headingScale(level)}px`;
    title.style.fontFamily = heading?.fontFamily ?? noteOptions.fontFamily;
    title.style.fontWeight = heading?.bold === false ? 'normal' : 'bold';
    if (heading?.italic) title.style.fontStyle = 'italic';
    if (heading?.underline) title.style.textDecoration = 'underline';
    if (heading?.color) title.style.color = heading.color;
  }
  // Elsewhere footnotes are a number and, at the end, their words.
  const number=(id:string)=>String(footnotes.findIndex(note=>note.attrs.id===id)+1||'');
  for(const ref of wrapper.querySelectorAll<HTMLElement>('sup[data-footnote-ref]')) {ref.textContent=number(ref.dataset.footnoteRef!);ref.removeAttribute('data-footnote-ref');}
  if(footnotes.length) wrapper.append(document.createElement('hr'));
  for(const note of footnotes) {
    const words=document.createElement('div'),mark=document.createElement('sup');words.append(write.serializeFragment(note.content));
    mark.textContent=number(note.attrs.id);(words.querySelector('p')??words).prepend(mark,' ');wrapper.append(...words.childNodes);
  }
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
  return {slice:{...slice.toJSON(),...footnotes.length&&{footnotes:footnotes.map(note=>note.toJSON())}},html:wrapper.innerHTML,pictureLayout:layout,captions:Object.fromEntries(captions)};
}

export function fragmentSlice(editor: Editor, value: unknown): Slice {
  const data=value as {content?:JSONContent[];openStart?:number;openEnd?:number};
  if (!data || !Array.isArray(data.content) || !Number.isInteger(data.openStart??0) || !Number.isInteger(data.openEnd??0)
    || (data.openStart??0)<0 || (data.openEnd??0)<0 || (data.openStart??0)>64 || (data.openEnd??0)>64) throw Error('Invalid clipboard fragment');
  // Reading alone would discard unknown attributes silently.
  const doc=validatedDocument(editor.schema,{type:'doc',content:data.content});
  let start=doc.firstChild,end=doc.lastChild,left=0,right=0;
  while(start && !start.isLeaf) {left++;start=start.firstChild;}
  while(end && !end.isLeaf) {right++;end=end.lastChild;}
  if((data.openStart??0)>left || (data.openEnd??0)>right) throw Error('Invalid open fragment depth');
  return new Slice(doc.content,data.openStart??0,data.openEnd??0);
}

/** The words of the footnotes whose numbers the fragment holds. */
export function fragmentFootnotes(editor: Editor, value: unknown): readonly PMNode[] {
  const {footnotes}=value as {footnotes?:JSONContent[]};
  return footnotes?.length?validatedDocument(editor.schema,{type:'doc',content:[{type:'paragraph'},{type:'footnotes',content:footnotes}]}).lastChild!.children:[];
}

/** Parse HTML without loading its image URLs. Native code imports only embedded/local bytes. */
export function parseClipboardHtml(editor:Editor,html:string) {
  const body=copiedPart(html);
  markPastedFormulas(body, noteOptions.markdownShortcuts);
  const sources: {id:string;src:string;naturalSize:boolean}[]=[];
  for(const picture of body.querySelectorAll<HTMLElement>('[data-note-picture]')) picture.removeAttribute('data-note-picture');
  for(const img of body.querySelectorAll('img')) {
    const id=crypto.randomUUID(),width=Math.max(16,Math.min(2000,Number(img.getAttribute('width'))||200));
    const height=Math.max(16,Math.min(2000,Number(img.getAttribute('height'))||150));
    sources.push({id,src:img.getAttribute('src')??'',naturalSize:!img.hasAttribute('width')&&!img.hasAttribute('height')});
    const placeholder=document.createElement('span');placeholder.dataset.notePicture=JSON.stringify({mediaId:id,src:`${id}-missing.png`,width,height,wrap:'inline'});
    img.replaceWith(placeholder);
  }
  // Rows of uneven length get the cells they lack; a note keeps only whole tables.
  const doc=DOMParser.fromSchema(editor.schema).parse(body);
  return {doc:(fixTables(EditorState.create({doc}))?.doc??doc).toJSON(),sources};
}

/** Puts pasted content in place of a selection as typing would: into its line, or a table's cells into the table there. */
export function insertPasted(editor: Editor, slice: Slice, selection: Selection) {
  const { view } = editor, tr = view.state.tr.setSelection(selection);
  const send = (change: Transaction) => view.dispatch(change.setMeta(FormattingStep, true).scrollIntoView());
  const { $from } = selection;
  if ($from.parent.type.spec.code) { send(tr.insertText(slice.content.textBetween(0, slice.content.size, '\n', '\n'))); return; }
  const only = slice.content.childCount === 1 ? slice.content.firstChild! : null;
  if (only?.type.spec.tableRole === 'table' && isInTable({ selection } as EditorState)) {
    if (!view.state.selection.eq(selection)) view.dispatch(tr);
    // The columns keep the widths they have here.
    const cells = only.copy(Fragment.fromArray(only.children.map(row => row.copy(Fragment.fromArray(row.children.map(cell => cell.type.create({ ...cell.attrs, colwidth: null }, cell.content)))))));
    fillCells({ state: view.state, dispatch: send } as unknown as EditorView, null as unknown as ClipboardEvent, new Slice(Fragment.from(cells), 0, 0));
    return;
  }
  send(tr.replaceSelection(slice));
}

/** Whole blocks as a paste: words join the line they are pasted into, anything else stands on its own. */
export function pastedBlocks(blocks: Fragment, selection: Selection): Slice {
  const line = selection.$from.parent, first = blocks.firstChild, last = blocks.lastChild;
  // An empty line gives way to what is pasted, with its alignment and spacing.
  if (!first || line.isTextblock && !line.content.size) return new Slice(blocks, 0, 0);
  const plain = (block: PMNode) => block.type.name === 'paragraph';
  if (blocks.childCount === 1 && plain(first)) return new Slice(first.content, 0, 0);
  return new Slice(blocks, plain(first) ? 1 : 0, plain(last!) ? 1 : 0);
}
