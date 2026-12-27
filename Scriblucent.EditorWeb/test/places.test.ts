import { afterEach, describe, expect, it } from 'vitest';
import { findPlace, goToPlace, placeAt, showPlace } from '../src/places';
import { noteOptions } from '../src/options';
import { doc, makeEditor, p, t } from './helpers';

const place = (start: string, before = '', end = start) => ({ before, start, end, section: false });
const cell = (text: string) => ({ type: 'tableCell', content: [p(t(text))] });

describe('the place in a note', () => {
  afterEach(() => { noteOptions.readOnly = false; });

  it('is found whatever its formatting and marks', () => {
    const editor = makeEditor(doc(p(t('Before.')), p(t('The '), t('valves', 'bold'), t(' stop, blood.'))));
    const found = findPlace(editor.state.doc, place('thevalvesstopblood'))!;
    expect(editor.state.doc.textBetween(found.from, found.to)).toBe('The valves stop, blood.');
  });

  it('runs across the cells of a table row', () => {
    const editor = makeEditor(doc({ type: 'table', content: [{ type: 'tableRow', content: [cell('Water'), cell('1,480 m/s')] }] }));
    const found = findPlace(editor.state.doc, place('water1480ms'))!;
    expect(editor.state.doc.textBetween(found.from, found.to, '|')).toBe('Water|1,480 m/s');
  });

  it.each(['blockquote', 'callout', 'codeBlock', 'heading'])('is found in a %s', type => {
    const text = t('The murmur is heard.');
    const editor = makeEditor(doc(p(t('Before.')), { type, content: type === 'blockquote' || type === 'callout' ? [p(text)] : [text] }));
    const found = findPlace(editor.state.doc, place('themurmurisheard', 'before'))!;
    expect(editor.state.doc.textBetween(found.from, found.to)).toBe('The murmur is heard.');
  });

  it('is found in a heading inside a quote', () => {
    const editor = makeEditor(doc(p(t('Before.')), { type: 'blockquote', content: [{ type: 'heading', attrs: { level: 2 }, content: [t('The murmur is heard.')] }] }));
    const found = findPlace(editor.state.doc, place('themurmurisheard', 'before'))!;
    expect(editor.state.doc.textBetween(found.from, found.to)).toBe('The murmur is heard.');
    expect(editor.state.doc.resolve(found.from).node(1).type.name).toBe('blockquote');
  });

  it.each([
    ['He left. “Where is he?” asked Ona.', 'whereishe', '“Where is he?”'],
    ['Jis (g. 1964 m.) dirba.', 'g1964m', '(g. 1964 m.)'],
    ['Laimėjo.[3] Tada baigė.', 'laimėjo3', 'Laimėjo.[3]'],
    ['„Taip.“ Ji išėjo.', 'taip', '„Taip.“'],
    ['水是液体。冰是固体。', '水是液体', '水是液体。'],
    ['Up to −5 °C. More.', '5c', '−5 °C.'],
    ['a well-known fact', 'known', 'known'],
  ])('%s: is marked with its marks', (line, words, marked) => {
    const editor = makeEditor(doc(p(t(line))));
    const found = findPlace(editor.state.doc, place(words))!;
    expect(editor.state.doc.textBetween(found.from, found.to)).toBe(marked);
    const exact = findPlace(editor.state.doc, { ...place(words), exact: true })!;
    expect(exact.to - exact.from).toBeLessThanOrEqual(found.to - found.from);
  });

  it('is the one its lead fits best when the same words come twice', () => {
    const editor = makeEditor(doc(p(t('One. Same words.')), p(t('Two. Same words.'))));
    const first = findPlace(editor.state.doc, place('samewords', 'notthereone'))!;
    const second = findPlace(editor.state.doc, place('samewords', 'nottheretwo'))!;
    expect(second.from).toBeGreaterThan(first.to);
  });

  it('holds formulas, by the letters they are written with', () => {
    const editor = makeEditor(doc(p(t('The force: '), { type: 'mathInline', attrs: { latex: 'F = m a' } }, t('.')), { type: 'mathBlock', attrs: { latex: 'E_k' } }));
    const inline = findPlace(editor.state.doc, place('theforcefma'))!;
    expect(inline).toEqual({ from: 1, to: 14 });
    const block = findPlace(editor.state.doc, place('ek'))!;
    expect(editor.state.doc.nodeAt(block.from)!.type.name).toBe('mathBlock');
  });

  it('runs to its end, and is none when nothing is there', () => {
    const editor = makeEditor(doc(p(t('Build')), p(t('Walls.')), p(t('Valves.')), p(t('Work'))));
    const found = findPlace(editor.state.doc, place('build', '', 'valves'))!;
    expect(editor.state.doc.textBetween(found.from, found.to, '|')).toBe('Build|Walls.|Valves.');
    expect(findPlace(editor.state.doc, place('elsewhere'))).toBeNull();
    expect(showPlace(editor, document.createElement('div'), place('elsewhere'))).toBe(false);
  });

  it('is where the pointer is, and the caret goes there in the note itself', () => {
    const editor = makeEditor(doc(p(t('One. Same words.')), p(t('Two. Same '), t('words', 'bold'), t('.'))));
    const pos = editor.state.doc.content.size - 1 - 'words.'.length;
    const here = placeAt(editor.state.doc, pos + 2, { from: 1, to: 4 })!;
    expect(here).toMatchObject({ start: 'words', before: 'onesamewordstwosame' });
    goToPlace(editor, here);
    expect(editor.state.selection.empty).toBe(true);
    expect(editor.state.selection.from).toBe(pos);
    expect(placeAt(editor.state.doc, editor.state.doc.content.size, { from: 1, to: 1 })).toBeNull();
  });

  it('is all the words chosen when the pointer is in them, however many', () => {
    const many = Array.from({ length: 60 }, (_, i) => `word${i}`).join(' ');
    const editor = makeEditor(doc(p(t('One. Same words here.')), p(t(many)), p(t('Two. Same words here.'))));
    const shown = (from: number, to: number) => {
      const found = findPlace(editor.state.doc, placeAt(editor.state.doc, from + 1, { from, to })!)!;
      return [found.from, found.to];
    };
    expect(shown(6, 16)).toEqual([6, 16]);
    const second = editor.state.doc.content.size - 1 - 'Same words here.'.length;
    expect(shown(second, second + 10)).toEqual([second, second + 10]);
    expect(shown(6, second + 4)).toEqual([6, second + 4]);
  });

  it('a note shown to be read never changes', () => {
    const editor = makeEditor(doc(p(t('Text'))));
    noteOptions.readOnly = true;
    editor.view.dispatch(editor.state.tr.insertText('more', 1));
    expect(editor.state.doc.textContent).toBe('Text');
  });
});
