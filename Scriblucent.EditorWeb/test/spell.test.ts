import { afterEach, describe, expect, it, vi } from 'vitest';
import { applySpelling, misspelledWords, onSpellRequest, resetSpelling, spellingAt } from '../src/spell';
import { doc, makeEditor, p, t } from './helpers';

type Request = { generation: number; blocks: { key: number; text: string }[]; sample?: string; fresh?: boolean };

describe('spell-check', () => {
  afterEach(() => vi.useRealTimers());

  it('asks once per paragraph, and again only for a changed one', () => {
    vi.useFakeTimers();
    const requests: Request[] = [];
    onSpellRequest(message => requests.push(message as unknown as Request));
    const editor = makeEditor(doc(p(t('helo world')), p(t('second line')), p(t('123'))));
    resetSpelling(editor, true);
    vi.advanceTimersByTime(10);
    expect(requests).toHaveLength(1);
    expect(requests[0].blocks.map(block => block.text)).toEqual(['helo world', 'second line']);
    applySpelling(editor, { generation: requests[0].generation, results: requests[0].blocks.map((block, i) => ({ key: block.key, spans: i === 0 ? [0, 4] : [] })) });
    expect(misspelledWords(editor)).toEqual(['helo']);
    expect(spellingAt(editor, 3).misspelled).toEqual({ from: 1, to: 5, word: 'helo' });
    expect(spellingAt(editor, 8).word).toEqual({ from: 6, to: 11, word: 'world' });

    editor.commands.setTextSelection(19);
    editor.commands.insertContent('x');
    vi.advanceTimersByTime(200);
    expect(requests).toHaveLength(2);
    expect(requests[1].blocks.map(block => block.text)).toEqual(['secondx line']);
    // The first paragraph kept its result while the second was re-checked.
    expect(misspelledWords(editor)).toEqual(['helo']);
  });

  it('drops results from before a reset', () => {
    vi.useFakeTimers();
    const requests: Request[] = [];
    onSpellRequest(message => requests.push(message as unknown as Request));
    const editor = makeEditor(doc(p(t('helo'))));
    resetSpelling(editor, true);
    vi.advanceTimersByTime(10);
    const stale = requests[0];
    resetSpelling(editor, true);
    applySpelling(editor, { generation: stale.generation, results: [{ key: stale.blocks[0].key, spans: [0, 4] }] });
    expect(misspelledWords(editor)).toEqual([]);
    resetSpelling(editor, false);
  });

  it('sends the whole of a short note, and some of all parts of a long one, to tell its languages by', () => {
    vi.useFakeTimers();
    const requests: Request[] = [];
    onSpellRequest(message => requests.push(message as unknown as Request));
    const short = makeEditor(doc(p(t('one')), p(t('two'))));
    resetSpelling(short, true);
    vi.advanceTimersByTime(10);
    expect(requests[0]).toMatchObject({ sample: 'one\ntwo', fresh: true });
    applySpelling(short, { generation: requests[0].generation, results: requests[0].blocks.map(block => ({ key: block.key, spans: [] })) });
    short.commands.insertContentAt(4, 'x');
    vi.advanceTimersByTime(200);
    expect(requests[1]).toMatchObject({ sample: 'onex\ntwo', fresh: false });
    resetSpelling(short, false);

    requests.length = 0;
    const long = makeEditor(doc(...Array.from({ length: 1500 }, (_, i) => p(t(`paragraph ${i} ${'word '.repeat(20)}`)))));
    resetSpelling(long, true);
    vi.advanceTimersByTime(10);
    expect(requests.length).toBeGreaterThan(1);
    expect(requests.slice(1).every(request => request.sample === undefined)).toBe(true);
    const sample = requests[0].sample!;
    expect(sample.length).toBeGreaterThan(15000);
    expect(sample.length).toBeLessThan(25000);
    expect(sample).toContain('paragraph 0 ');
    expect(sample).toMatch(/paragraph 14\d\d /);
    resetSpelling(long, false);
  });
});
