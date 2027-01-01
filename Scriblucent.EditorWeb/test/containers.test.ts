import { describe, expect, it } from 'vitest';
import { Slice } from '@tiptap/pm/model';
import { TextSelection } from '@tiptap/pm/state';
import { insertContainer } from '../src/containers';
import { blockLink, freshBlockSlice } from '../src/anchors';
import { validatedDocument } from '../src/documentValidation';
import { noteOptions } from '../src/options';
import { compact } from '../src/compact';
import { selectionFragment } from '../src/clipboard';
import { applyBlockType, blockTypeOf } from '../src/styles';
import { attachmentState, audioState, onNoteAction, targetAttachmentContext } from '../src/attachments';
import { doc, makeEditor, p, press, t } from './helpers';

const id = '753756a8-2196-4e4d-9b27-a1ccab333c14';
const toggle = (blockId = id) => ({ type: 'toggle', attrs: { blockId, level: 2 }, content: [{ type: 'toggleTitle', content: [t('Title')] }, { type: 'toggleBody', content: [p(t('Inside'))] }] });
const columns = () => ({ type: 'columns', attrs: { weights: [1, 2] }, content: [{ type: 'column', content: [p(t('Left'))] }, { type: 'column', content: [toggle()] }] });

describe('structural blocks', () => {
  it('round trips nested columns and sections through strict validation', () => {
    const e = makeEditor(doc(p())); const value = doc(columns());
    const parsed = validatedDocument(e.schema, value);
    expect(compact(parsed)).toEqual(value);
  });
  it('leaves preexisting notes without authored IDs unchanged', () => {
    const json = doc(p(t('old note'))); const e = makeEditor(json);
    expect(compact(e.state.doc)).toEqual(json);
  });
  it('creates a section from the current paragraph and enters its body with Enter', () => {
    const e = makeEditor(doc(p(t('Summary')), p(t('After')))); e.commands.setTextSelection(3);
    const tr = e.state.tr; expect(insertContainer(tr, 'toggle', 1)).toBe(true); e.view.dispatch(tr);
    expect(e.state.doc.firstChild!.firstChild!.textContent).toBe('Summary');
    press(e, 'Enter'); expect(e.state.selection.$from.parent.type.name).toBe('paragraph');
    expect(e.state.doc.firstChild!.attrs.level).toBe(1);
    e.commands.undo(); expect(e.state.doc.firstChild!.type.name).toBe('paragraph');
  });
  it('keeps collapsing out of document history and remembers it per note', () => {
    noteOptions.noteId = 'note-one'; localStorage.clear();
    const e = makeEditor(doc(toggle())); const before = e.state.doc;
    (e.view.dom.querySelector('.toggle-disclosure') as HTMLButtonElement).click();
    expect(e.view.dom.querySelector('.note-toggle')!.classList.contains('folded')).toBe(true);
    expect(e.state.doc).toBe(before); expect(e.commands.undo()).toBe(false);
    const second = makeEditor(doc(toggle())); expect(second.view.dom.querySelector('.folded')).not.toBeNull();
    noteOptions.noteId = 'note-two'; const other = makeEditor(doc(toggle())); expect(other.view.dom.querySelector('.folded')).toBeNull();
  });
  it('opens an imported section closed until someone opens it', () => {
    noteOptions.noteId = 'imported'; noteOptions.closedSections = [id]; localStorage.clear();
    try {
      const e = makeEditor(doc(toggle())); expect(e.view.dom.querySelector('.folded')).not.toBeNull();
      (e.view.dom.querySelector('.toggle-disclosure') as HTMLButtonElement).click();
      expect(makeEditor(doc(toggle())).view.dom.querySelector('.folded')).toBeNull();
    } finally { noteOptions.closedSections = null; }
  });
  it('copies level and full folded contents to HTML', () => {
    const e = makeEditor(doc(toggle())); e.commands.selectAll();
    const html = selectionFragment(e).html;
    expect(html).toContain('data-level="2"'); expect(html).toContain('Inside');
  });
  it('accepts a section with default attributes omitted', () => {
    const e = makeEditor(doc(p())); const value = toggle() as { attrs?: object; type: string; content: object[] }; delete value.attrs;
    expect(() => validatedDocument(e.schema, doc(value))).not.toThrow();
  });
  it('moves the caret out of a body before collapsing it', () => {
    const e = makeEditor(doc(toggle())); e.commands.setTextSelection(11);
    (e.view.dom.querySelector('.toggle-disclosure') as HTMLButtonElement).click();
    expect(e.state.selection.$from.parent.type.name).toBe('toggleTitle');
  });
  it('styles a section heading without losing its body', () => {
    const e = makeEditor(doc(toggle())); e.commands.setTextSelection(3);
    const tr = e.state.tr; applyBlockType(tr, 'heading3'); e.view.dispatch(tr);
    expect(e.state.doc.firstChild!.attrs.level).toBe(3); expect(blockTypeOf(e.state)).toBe('heading3');
    expect(e.state.doc.firstChild!.lastChild!.textContent).toBe('Inside');
    e.commands.selectAll(); const all = e.state.tr; applyBlockType(all, 'heading1'); e.view.dispatch(all);
    expect(e.state.doc.firstChild!.lastChild!.firstChild!.type.name).toBe('heading');
  });
  it('does not replace a section summary with an invalid nested container', () => {
    const e = makeEditor(doc(toggle())); e.commands.setTextSelection(3); const tr = e.state.tr;
    expect(insertContainer(tr, 'columns')).toBe(false); expect(tr.docChanged).toBe(false);
  });
  it('keeps column proportions attached to reordered columns', () => {
    const e = makeEditor(doc(columns()));
    (e.view.dom.querySelector('.column-tools button:nth-child(2)') as HTMLButtonElement).click();
    expect(e.state.doc.firstChild!.attrs.weights).toEqual([2, 1]);
  });
  it('preserves an authored layout width in stored notes and clipboard HTML', () => {
    const value = { ...columns(), attrs: { weights: [1, 2], width: 1800 } }, e = makeEditor(doc(value));
    expect(compact(validatedDocument(e.schema, doc(value)))).toEqual(doc(value));
    e.commands.selectAll(); expect(selectionFragment(e).html).toContain('data-width="1800"');
    (e.view.dom.querySelector('.container-actions > button:nth-child(3)') as HTMLButtonElement).click();
    expect(e.state.doc.firstChild!.attrs.width).toBeNull(); e.commands.undo();
    expect(e.state.doc.firstChild!.attrs.width).toBe(1800); expect(e.state.doc.firstChild!.attrs.weights).toEqual([1, 2]);
  });
  it.each([0, -1, Infinity, 100001, '1800'])('rejects malformed layout width %s', width => {
    const e = makeEditor(doc(p())), value = { ...columns(), attrs: { width } };
    expect(() => validatedDocument(e.schema, doc(value))).toThrow();
  });
  it('creates columns without losing selected paragraphs and can flatten them', () => {
    const e = makeEditor(doc(p(t('A')), p(t('B')))); e.commands.selectAll();
    const tr = e.state.tr; expect(insertContainer(tr, 'columns')).toBe(true); e.view.dispatch(tr);
    expect(e.state.doc.firstChild!.child(0).textContent).toBe('AB');
    (e.view.dom.querySelector('.container-actions > button:nth-child(2)') as HTMLButtonElement).click();
    expect(e.state.doc.textContent).toBe('AB'); expect(e.state.doc.firstChild!.type.name).toBe('paragraph');
  });
  it('merges a removed first column before its neighbor, preserving reading order', () => {
    const e = makeEditor(doc({ type: 'columns', content: [{ type: 'column', content: [p(t('A'))] }, { type: 'column', content: [p(t('B'))] }] }));
    (e.view.dom.querySelector('.column-tools button:last-child') as HTMLButtonElement).click();
    expect(e.state.doc.textContent).toBe('AB'); expect(e.state.doc.childCount).toBe(2);
  });
  it.each([[0, 1], [-1, 1], [1], [1, Infinity]])('rejects malformed column proportions %s', (...weights) => {
    const e = makeEditor(doc(p())); const value = columns(); value.attrs.weights = weights;
    expect(() => validatedDocument(e.schema, doc(value))).toThrow();
  });
  it('equalizes uneven column widths and deletes columns in one undo step', () => {
    const e = makeEditor(doc(columns(), p(t('After'))));
    const distribute = e.view.dom.querySelector<HTMLButtonElement>('[data-columns-action="equalize"]')!;
    expect(distribute.disabled).toBe(false);
    distribute.click();
    expect(e.state.doc.firstChild!.attrs.weights).toBeNull();
    expect(distribute.disabled).toBe(true);
    e.commands.undo();
    expect(e.state.doc.firstChild!.attrs.weights).toEqual([1, 2]);
    e.view.dom.querySelector<HTMLButtonElement>('[data-columns-action="delete"]')!.click();
    expect(e.state.doc.childCount).toBe(1);
    expect(e.state.doc.firstChild!.textContent).toBe('After');
    e.commands.undo();
    expect(e.state.doc.firstChild!.type.name).toBe('columns');
  });
  it('deletes a toggle section with its content in one undo step', () => {
    const e = makeEditor(doc(toggle(), p(t('Keep'))));
    e.view.dom.querySelector<HTMLButtonElement>('[data-section-action="delete"]')!.click();
    expect(e.state.doc.childCount).toBe(1);
    expect(e.state.doc.firstChild!.textContent).toBe('Keep');
    e.commands.undo();
    expect(e.state.doc.firstChild!.type.name).toBe('toggle');
  });
});

describe('precise links', () => {
  it('authors an undoable target only on first copy', () => {
    noteOptions.noteId = id; const e = makeEditor(doc(p(t('Target')))); e.commands.setTextSelection(2);
    const first = blockLink(e); expect(first).toMatch(new RegExp(`^scriblucent-note://${id}#`));
    const authored = e.state.doc; expect(blockLink(e)).toBe(first); expect(e.state.doc).toBe(authored);
    e.commands.undo(); expect(e.state.doc.firstChild!.attrs.blockId).toBeNull();
  });
  it('freshens targets and self links together on paste', () => {
    noteOptions.noteId = id; const e = makeEditor(doc(p(t('source'))));
    const source = validatedDocument(e.schema, doc({ type: 'paragraph', attrs: { blockId: id }, content: [t('jump', { type: 'link', attrs: { href: `scriblucent-note://${id}#${id}` } })] }));
    const slice = freshBlockSlice(new Slice(source.content, 0, 0)); const node = slice.content.firstChild!;
    expect(node.attrs.blockId).not.toBe(id); expect(node.firstChild!.marks[0].attrs.href).toBe(`scriblucent-note://${id}#${node.attrs.blockId}`);
  });
  it('retargets an internal copied link when pasting into a different note', () => {
    const sourceId = 'a9297c07-38c3-4688-933a-67a5e2e3a6ce'; noteOptions.noteId = id;
    const e = makeEditor(doc(p())); const source = validatedDocument(e.schema, doc({ type: 'paragraph', attrs: { blockId: id }, content: [t('jump', { type: 'link', attrs: { href: `scriblucent-note://${sourceId}#${id}` } })] }));
    const pasted = freshBlockSlice(new Slice(source.content, 0, 0)).content.firstChild!;
    expect(pasted.firstChild!.marks[0].attrs.href).toBe(`scriblucent-note://${id}#${pasted.attrs.blockId}`);
  });
  it('does not duplicate an anchor when splitting its paragraph', () => {
    const e = makeEditor(doc({ type: 'paragraph', attrs: { blockId: id }, content: [t('abcdef')] }));
    e.commands.setTextSelection(4); e.commands.splitBlock();
    expect(e.state.doc.child(0).attrs.blockId).toBe(id); expect(e.state.doc.child(1).attrs.blockId).not.toBe(id);
    expect(() => validatedDocument(e.schema, e.getJSON())).not.toThrow();
  });
});

describe('file and callout data', () => {
  const file = { type: 'attachment', attrs: { mediaId: id, src: 'original.pdf', name: 'Original.pdf', size: 200, mime: 'application/pdf' } };
  it('keeps files compact and does not create media decoders on load', () => {
    const e = makeEditor(doc(file));
    expect(e.view.dom.querySelector('video,audio,iframe,canvas')).toBeNull();
    expect(e.view.dom.textContent).toContain('Original.pdf'); expect(() => validatedDocument(e.schema, e.getJSON())).not.toThrow();
  });
  it('can reopen an empty file after compacting default values', () => {
    const e = makeEditor(doc({ ...file, attrs: { ...file.attrs, size: 0 } }));
    expect(() => validatedDocument(e.schema, compact(e.state.doc))).not.toThrow();
  });
  it('keeps attachment preview direct and original-file actions in the shared options menu', () => {
    const actions: string[] = []; onNoteAction(message => actions.push(String(message.action)));
    const e = makeEditor(doc(file)), tile = e.view.dom.querySelector<HTMLElement>('.note-attachment')!;
    (tile.querySelector('.attachment-actions > button') as HTMLButtonElement).click();
    expect(actions).toEqual(['previewFile']);
    (tile.querySelector('.attachment-menu-trigger') as HTMLButtonElement).click();
    const menu = e.view.dom.parentElement!.querySelector<HTMLElement>('.attachment-menu:not([hidden])')!;
    expect(menu).not.toBeNull();
    (menu.querySelector('[data-label-key="saveCopy"]') as HTMLButtonElement).click();
    expect(actions).toEqual(['previewFile', 'saveFile']); expect(menu.hidden).toBe(true);
    expect(tile.querySelector('.attachment-description')?.textContent).toContain('PDF · 200 B');
  });
  it('preserves audio controls and announces play state in the compact tile', () => {
    const actions: string[] = []; onNoteAction(message => actions.push(String(message.action)));
    const e = makeEditor(doc({ ...file, attrs: { ...file.attrs, src: 'track.mp3', name: 'Track.mp3', mime: 'audio/mpeg' } }));
    const tile = e.view.dom.querySelector<HTMLElement>('.note-attachment')!;
    const play = tile.querySelector<HTMLButtonElement>('.attachment-actions > button')!; play.click();
    expect(actions).toEqual(['audioPlay']); audioState('track.mp3', true);
    expect(play.getAttribute('aria-label')).toBe('Pause'); expect(play.getAttribute('aria-pressed')).toBe('true');
    (tile.querySelector('.attachment-menu-trigger') as HTMLButtonElement).click();
    const menu = e.view.dom.parentElement!.querySelector<HTMLElement>('.attachment-menu:not([hidden])')!;
    const volume = menu.querySelector<HTMLInputElement>('input')!; volume.value = '35'; volume.dispatchEvent(new Event('input')); volume.dispatchEvent(new Event('change'));
    expect(actions.slice(1)).toEqual(['audioVolume', 'audioVolume']);
    (menu.querySelector('[data-label-key="restart"]') as HTMLButtonElement).click();
    expect(actions.at(-1)).toBe('audioRestart'); audioState('track.mp3', false);
    expect(play.getAttribute('aria-label')).toBe('Play');
  });
  it('rejects unsafe media paths', () => {
    const e = makeEditor(doc(p())); expect(() => validatedDocument(e.schema, doc({ ...file, attrs: { ...file.attrs, src: '../private' } }))).toThrow();
  });
  it('shows a callout without words as its title until the caret is in it', () => {
    const e = makeEditor(doc(p(t('Before')), { type: 'callout', attrs: { kind: 'tip', title: 'Only a title' }, content: [p()] }, { type: 'callout', content: [p(t('Words'))] }));
    const [bare, full] = e.view.dom.querySelectorAll('.note-callout');
    expect([bare.className, full.className]).toEqual(['note-callout without-words', 'note-callout']);
    e.commands.setTextSelection(11); expect(bare.classList.contains('has-caret')).toBe(true);
    e.commands.insertContent('x'); expect([...bare.classList]).toEqual(['note-callout']);
    e.commands.undo(); e.commands.setTextSelection(1); expect([...bare.classList]).toEqual(['note-callout', 'without-words']);
  });
  it('keeps custom callout appearance through serialization', () => {
    const e = makeEditor(doc(
      { type: 'callout', attrs: { kind: 'note', title: 'Title', icon: '★', tint: '#8866ee', titleColor: '#7766dd' }, content: [p(t('Body'))] },
      { type: 'callout', attrs: { kind: 'tip', titleColor: '#e1343c' }, content: [p(t('Placeholder title'))] }
    ));
    expect(e.view.dom.querySelector('.note-callout-icon')?.textContent).toBe('★');
    const headers = e.view.dom.querySelectorAll<HTMLElement>('.note-callout-title');
    expect(headers[0].style.getPropertyValue('--callout-title')).toContain('#7766dd');
    expect(headers[1].style.getPropertyValue('--callout-title')).toContain('#e1343c');
    expect(() => validatedDocument(e.schema, e.getJSON())).not.toThrow(); expect(e.getJSON().content![0].attrs!.tint).toBe('#8866ee');
  });
  it('rejects CSS injection in custom tints', () => {
    const e = makeEditor(doc(p())); expect(() => validatedDocument(e.schema, doc({ type: 'callout', attrs: { tint: 'red);background:url(https://evil)' }, content: [p()] }))).toThrow();
  });
  it('deletes an attachment from its options menu and targets it for right-click', () => {
    const e = makeEditor(doc(file)), tile = e.view.dom.querySelector<HTMLElement>('.note-attachment')!;
    expect(targetAttachmentContext(e, tile)).toBe(true);
    expect(attachmentState(e.state)).toMatchObject({ src: 'original.pdf', previewable: true, audio: false });
    (tile.querySelector('.attachment-menu-trigger') as HTMLButtonElement).click();
    const menu = e.view.dom.parentElement!.querySelector<HTMLElement>('.attachment-menu:not([hidden])')!;
    (menu.querySelector('[data-label-key="delete"]') as HTMLButtonElement).click();
    expect(e.state.doc.firstChild!.type.name).toBe('paragraph');
    e.commands.undo();
    expect(e.state.doc.firstChild!.type.name).toBe('attachment');
  });
  it('unwraps and deletes a callout from its icon menu, each as one undo step', () => {
    const e = makeEditor(doc({ type: 'callout', attrs: { kind: 'tip', title: 'Heads up' }, content: [p(t('Body text'))] }, p(t('After'))));
    const open = () => {
      e.view.dom.querySelector<HTMLElement>('.note-callout-icon')!.dispatchEvent(new MouseEvent('mousedown', { bubbles: true, cancelable: true }));
      return e.view.dom.parentElement!.querySelector<HTMLElement>('.note-callout-menu')!;
    };
    open().querySelector<HTMLElement>('[data-callout-action="unwrap"]')!.click();
    expect(e.state.doc.firstChild!.type.name).toBe('paragraph');
    expect(e.state.doc.firstChild!.textContent).toBe('Body text');
    e.commands.undo();
    expect(e.state.doc.firstChild!.type.name).toBe('callout');
    open().querySelector<HTMLElement>('[data-callout-action="delete"]')!.click();
    expect(e.state.doc.childCount).toBe(1);
    expect(e.state.doc.firstChild!.textContent).toBe('After');
    e.commands.undo();
    expect(e.state.doc.firstChild!.type.name).toBe('callout');
  });
  it('uses styled section style rows that clear custom font size and close the menu', () => {
    const sized = { type: 'toggle', attrs: { blockId: id, level: 2 }, content: [
      { type: 'toggleTitle', content: [{ type: 'text', text: 'Title', marks: [{ type: 'textStyle', attrs: { fontSize: '28px', color: '#2266cc' } }] }] },
      { type: 'toggleBody', content: [p(t('Inside'))] },
    ] };
    const e = makeEditor(doc(sized));
    const trigger = e.view.dom.querySelector<HTMLButtonElement>('.note-toggle > .structural-menu-trigger')!;
    trigger.click();
    const menu = e.view.dom.parentElement!.querySelector<HTMLElement>('.toggle-menu:not([hidden])')!;
    expect(menu.querySelector('select')).toBeNull();
    expect(menu.querySelector<HTMLElement>('[data-section-level="2"]')?.classList.contains('active')).toBe(true);
    menu.querySelector<HTMLButtonElement>('[data-section-level="1"]')!.click();
    expect(e.state.doc.firstChild!.attrs.level).toBe(1);
    const style = e.state.doc.firstChild!.firstChild!.firstChild!.marks.find(m => m.type.name === 'textStyle');
    expect(style?.attrs.fontSize).toBeNull();
    expect(style?.attrs.color).toBe('#2266cc');
    expect(menu.hidden).toBe(true);
  });
  it('passes the current callout color to the picker and closes the callout menu on emoji Enter', () => {
    const calls: Record<string, unknown>[] = [];
    onNoteAction(message => { if (message.action === 'calloutStyle') calls.push(message); });
    try {
      const e = makeEditor(doc({ type: 'callout', attrs: { kind: 'tip', tint: '#33AA77' }, content: [p(t('Body'))] }));
      const open = () => {
        e.view.dom.querySelector<HTMLElement>('.note-callout-icon')!.dispatchEvent(new MouseEvent('mousedown', { bubbles: true, cancelable: true }));
        return e.view.dom.parentElement!.querySelector<HTMLElement>('.note-callout-menu')!;
      };
      const menu1 = open();
      const buttons1 = [...menu1.querySelectorAll<HTMLButtonElement>('button.slash-item')];
      buttons1.find(b => b.textContent === 'Background color')!.click();
      expect(calls.at(-1)).toMatchObject({ attribute: 'tint', color: '#33AA77' });
      const menu2 = open();
      const buttons2 = [...menu2.querySelectorAll<HTMLButtonElement>('button.slash-item')];
      buttons2.find(b => b.textContent === 'Title color')!.click();
      expect(calls.at(-1)).toMatchObject({ attribute: 'titleColor', color: '#00AFAC' });
      const menu3 = open();
      const emoji = menu3.querySelector<HTMLInputElement>('.callout-emoji')!;
      emoji.value = '🔥';
      emoji.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true }));
      expect(e.state.doc.firstChild!.attrs.icon).toBe('🔥');
      expect(e.view.dom.parentElement!.querySelector('.note-callout-menu')).toBeNull();
    } finally { onNoteAction(() => {}); }
  });
});
