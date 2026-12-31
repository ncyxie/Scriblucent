import type { Editor, JSONContent } from '@tiptap/core';
import { NodeSelection, TextSelection } from '@tiptap/pm/state';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { goToHeading } from '../src/anchors';
import { selectionFragment, fragmentSlice } from '../src/clipboard';
import { compact } from '../src/compact';
import { validatedDocument } from '../src/documentValidation';
import { embedState, insertEmbed, onEmbeds, showEmbeds, shownExtensions, targetEmbedContext } from '../src/embeds';
import { noteExtensions } from '../src/extensions';
import { onNoteAction } from '../src/attachments';
import { clipboardText, countDocument } from '../src/text';
import { getSchema } from '@tiptap/core';
import { doc, makeEditor, p, t } from './helpers';

const Other = '00000000-0000-4000-8000-0000000000aa';
const embed = (attrs: Record<string, unknown> = {}): JSONContent => ({ type: 'noteEmbed', attrs: { note: Other, title: 'Definitions', ...attrs } });
type Wanted = { key: string; note: string; have?: string; heading: string | null; nth: number | null };
let editor: Editor, asked: Wanted[][] = [], actions: Record<string, unknown>[] = [];
const settled = () => new Promise(done => setTimeout(done, 0));
const box = () => editor.view.dom.querySelector<HTMLElement>('.note-embed')!;
const inside = () => box().querySelector('.embed-page')!.shadowRoot!;
const show = (key: string, content: JSONContent[] | undefined, extra: Record<string, unknown> = {}) => showEmbeds([{ key, have: JSON.stringify([content, extra]), title: 'Definitions', content, headings: [], ...extra } as Parameters<typeof showEmbeds>[0][0]]);

beforeEach(() => { asked = []; actions = []; onEmbeds(message => { if (message.type === 'embeds') asked.push(message.wanted as Wanted[]); }); onNoteAction(message => actions.push(message)); });
afterEach(async () => { editor?.destroy(); await settled(); });

describe('a note shown inside another', () => {
  it('asks for it once, draws what comes and draws again when it changed', async () => {
    editor = makeEditor(doc(p(t('Before')), embed(), embed()));
    await settled();
    expect(asked.map(one => one.map(w => w.note))).toEqual([[Other]]);
    const { key } = asked[0][0];
    show(key, [p(t('Osmosis')), { type: 'taskList', content: [{ type: 'taskItem', attrs: { checked: true }, content: [p(t('Done'))] }] }]);
    expect(inside().querySelector('.note-surface')!.textContent).toContain('Osmosis');
    show(key, [p(t('Osmosis is water moving'))]);
    expect(inside().querySelector('.note-surface')!.textContent).toBe('Osmosis is water moving');
    expect(inside().querySelectorAll('.note-surface').length).toBe(1);
    // This note itself does not change, and nothing that looks through it finds the other one.
    expect(compact(editor.state.doc)).toEqual(doc(p(t('Before')), embed(), embed()));
    expect(editor.view.dom.querySelectorAll('.note-surface').length).toBe(0);
    expect(countDocument(editor.state.doc).words).toBe(1);
  });

  it('cannot be changed from inside', async () => {
    editor = makeEditor(doc(embed(), p()));
    await settled();
    show(asked[0][0].key, [{ type: 'taskList', content: [{ type: 'taskItem', attrs: { checked: false }, content: [p(t('Do'))] }] }]);
    const before = editor.state.doc;
    inside().querySelector<HTMLInputElement>('input[type=checkbox], .note-check')?.click();
    expect(editor.state.doc).toBe(before);
  });

  it('a note it shows in turn is only its name', async () => {
    editor = makeEditor(doc(embed(), p()));
    await settled();
    show(asked[0][0].key, [p(t('Text')), embed({ note: '00000000-0000-4000-8000-0000000000bb', title: 'Third' })]);
    await settled();
    expect(asked.length).toBe(1);
    const nested = inside().querySelector<HTMLElement>('.note-embed')!;
    expect(nested.classList.contains('name-only')).toBe(true);
    expect(nested.querySelector('.embed-title')!.textContent).toBe('Third');
    expect(nested.querySelector('.embed-page')!.shadowRoot).toBeNull();
    nested.querySelector<HTMLElement>('.embed-open')!.click();
    expect(actions).toEqual([expect.objectContaining({ action: 'openNote', note: '00000000-0000-4000-8000-0000000000bb' })]);
  });

  it('says why when there is nothing to show', async () => {
    editor = makeEditor(doc(embed(), p()));
    await settled();
    show(asked[0][0].key, undefined, { why: 'missing', title: undefined });
    expect(box().querySelector('.embed-why')!.textContent).toContain('any more');
    expect(box().querySelector('.embed-title')!.textContent).toBe('Definitions');
    expect(box().querySelector<HTMLElement>('.embed-open')!.hidden).toBe(true);
    show(asked[0][0].key, [p(t('Back'))]);
    expect(box().querySelector<HTMLElement>('.embed-why')!.hidden).toBe(true);
  });

  it('a part is chosen in its menu, as one step', async () => {
    editor = makeEditor(doc(embed(), p()));
    await settled();
    show(asked[0][0].key, [p(t('All'))], { headings: [{ level: 1, heading: 'Water', nth: 0, of: 2, block: null }, { level: 2, heading: 'Salt', nth: 1, of: 2, block: null }] });
    box().querySelector<HTMLElement>('.structural-menu-trigger')!.click();
    const rows = [...document.querySelectorAll<HTMLElement>('.embed-parts button')];
    expect(rows.map(row => row.textContent)).toEqual(['The whole note', 'Water', 'Salt', 'Open the note', 'Delete']);
    expect(rows[0].classList.contains('active')).toBe(true);
    rows[2].click();
    await settled();
    expect(editor.state.doc.firstChild!.attrs).toMatchObject({ note: Other, heading: 'Salt', nth: 1, of: 2, block: null });
    expect(asked.at(-1)![0]).toMatchObject({ heading: 'Salt', nth: 1 });
    editor.commands.undo();
    expect(editor.state.doc.firstChild!.attrs.heading).toBeNull();
  });

  it('keeps the options menu reachable for headingless and missing embeds, and deletes in one undo step', async () => {
    editor = makeEditor(doc(p(t('Before')), embed(), p(t('After'))));
    await settled();
    show(asked[0][0].key, undefined, { why: 'missing', title: undefined });
    const trigger = box().querySelector<HTMLElement>('.structural-menu-trigger')!;
    expect(trigger.hidden).toBe(false);
    expect(targetEmbedContext(editor, box())).toBe(true);
    expect(embedState(editor.state)).toMatchObject({ note: Other, missing: true });
    trigger.click();
    const menuButtons = [...document.querySelectorAll<HTMLElement>('.embed-parts button')];
    expect(menuButtons.map(b => b.textContent)).toEqual(['Delete']);
    menuButtons[0].click();
    expect(compact(editor.state.doc)).toEqual(doc(p(t('Before')), p(t('After'))));
    editor.commands.undo();
    expect(editor.state.doc.child(1).type.name).toBe('noteEmbed');
  });

  it('goes in on an empty line, with one to go on writing in', () => {
    editor = makeEditor(doc(p(t('a')), p()));
    editor.commands.setTextSelection(4);
    insertEmbed(editor, { note: Other, title: 'Definitions' });
    expect(compact(editor.state.doc)).toEqual(doc(p(t('a')), embed(), { type: 'paragraph' }));
    editor.commands.insertContent('on');
    expect(editor.state.doc.lastChild!.textContent).toBe('on');
    editor.commands.setTextSelection(2);
    insertEmbed(editor, { note: Other, title: 'Definitions' });
    editor.state.doc.check();
    expect(editor.state.doc.children.filter(node => node.type.name === 'noteEmbed').length).toBe(2);
  });

  it('a click chooses it, and it goes away with Delete', () => {
    editor = makeEditor(doc(p(t('a')), embed(), p(t('b'))));
    box().querySelector<HTMLElement>('.embed-title')!.click();
    expect(editor.state.selection).toBeInstanceOf(NodeSelection);
    expect(box().classList.contains('ProseMirror-selectednode')).toBe(true);
    editor.commands.deleteSelection();
    expect(compact(editor.state.doc)).toEqual(doc(p(t('a')), p(t('b'))));
  });

  it('copied, it is itself in a note, and its words elsewhere', async () => {
    editor = makeEditor(doc(p(t('a')), embed(), p(t('b'))));
    await settled();
    show(asked[0][0].key, [p(t('Osmosis'))]);
    editor.view.dispatch(editor.state.tr.setSelection(TextSelection.create(editor.state.doc, 1, editor.state.doc.content.size - 1)));
    const { slice, html } = selectionFragment(editor);
    expect(fragmentSlice(editor, JSON.parse(JSON.stringify(slice))).content.child(1).attrs.note).toBe(Other);
    expect(html).toMatch(/<p><strong>Definitions<\/strong><\/p><p[^>]*>Osmosis<\/p>/);
    expect(clipboardText(editor.state.doc, 0, editor.state.doc.content.size)).toBe('a\r\nDefinitions\r\nOsmosis\r\nb');
  });

  it('is refused with broken data, and drawn with the same blocks as a note', () => {
    editor = makeEditor(doc(p()));
    for (const bad of [{ note: 'x' }, { block: 'x' }, { nth: -1 }, { heading: 5 }, { other: 1 }]) expect(() => validatedDocument(editor.schema, doc(embed(bad)))).toThrow();
    const shown = getSchema(shownExtensions(noteExtensions()));
    expect(Object.fromEntries(Object.entries(shown.nodes).map(([name, type]) => [name, Object.keys(type.spec.attrs ?? {}).sort()])))
      .toEqual(Object.fromEntries(Object.entries(editor.schema.nodes).map(([name, type]) => [name, Object.keys(type.spec.attrs ?? {}).sort()])));
    expect(Object.keys(shown.marks)).toEqual(Object.keys(editor.schema.marks));
  });

  it('the app finds a heading by its number, a section with one too', () => {
    editor = makeEditor(doc({ type: 'heading', attrs: { level: 1 }, content: [t('One')] }, { type: 'toggle', attrs: { level: 2 }, content: [{ type: 'toggleTitle', content: [t('Two')] }, { type: 'toggleBody', content: [p(t('x'))] }] }, { type: 'heading', attrs: { level: 1 }, content: [t('Three')] }));
    for (const [nth, words] of ['One', 'Two', 'Three'].entries()) { expect(goToHeading(editor, nth)).toBe(true); expect(editor.state.selection.$from.parent.textContent).toBe(words); }
    expect(goToHeading(editor, 3)).toBe(false);
  });
});
