import { expect, test } from 'vitest';
import { inHostOrder } from '../src/hostMessages';

const long = (name: string) => JSON.stringify({ name });

test('a long message keeps its place whether its text comes before or after the string that stands for it', () => {
  for (const textFirst of [true, false]) {
    const seen: string[] = [];
    const host = inHostOrder<{ name: string }>(message => seen.push(message.name));
    host.message({ name: 'before' });
    if (textFirst) host.text(long('long'));
    expect(seen).toEqual(['before']);
    host.message('shared');
    host.message({ name: 'after' });
    if (!textFirst) { expect(seen).toEqual(['before']); host.text(long('long')); }
    expect(seen).toEqual(['before', 'long', 'after']);
  }
});

test('two long messages on their way together keep their order', () => {
  const seen: string[] = [];
  const host = inHostOrder<{ name: string }>(message => seen.push(message.name));
  host.message('shared'); host.message({ name: 'between' }); host.message('shared');
  host.text(long('one'));
  expect(seen).toEqual(['one', 'between']);
  host.text(long('two'));
  expect(seen).toEqual(['one', 'between', 'two']);
});

test('a message that fails does not hold up the ones after it', () => {
  const seen: string[] = [];
  const host = inHostOrder<{ name: string }>(message => { if (message.name === 'bad') throw new Error(); seen.push(message.name); });
  expect(() => host.message({ name: 'bad' })).toThrow();
  host.message({ name: 'next' });
  expect(seen).toEqual(['next']);
});
