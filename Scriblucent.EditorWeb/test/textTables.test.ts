import { afterEach, describe, expect, it } from 'vitest';
import type { Editor, JSONContent } from '@tiptap/core';
import { insertPasted, pastedBlocks } from '../src/clipboard';
import { noteOptions } from '../src/options';
import { validateTables } from '../src/tables';
import { readClipboard, textTableBlocks } from '../src/textTables';
import { doc, makeEditor, p, t } from './helpers';

const editors: Editor[] = [];
const make = (...content: JSONContent[]) => { const editor = makeEditor(doc(...content)); editors.push(editor); return editor; };
afterEach(() => { editors.splice(0).forEach(e => e.destroy()); noteOptions.markdownShortcuts = true; });
/** Marks as <b:..>, formulas as ⟦..⟧, header cells as !.. */
const short = (n: JSONContent): string => n.type === 'text' ? (n.marks ?? []).reduce((text, m) => `<${m.type === 'link' ? m.attrs!.href : m.type}:${text}>`, n.text!) : n.type === 'mathInline' ? `⟦${n.attrs!.latex}⟧`
  : n.type === 'mathBlock' ? `⟦⟦${n.attrs!.latex}⟧⟧` : n.type === 'hardBreak' ? '⏎' : n.type === 'tableRow' ? `|${n.content!.map(short).join('|')}|` : (n.type === 'tableHeader' ? '!' : '') + (n.content ?? []).map(short).join(n.type === 'table' ? ' ' : '');
const read = (text: string, editor = make(p())) => textTableBlocks(editor, text)?.toJSON().map(short) ?? null;

describe('tables written as text', () => {
  it.each([
    ['with pipes at the ends', '| a | b |\n|---|---|\n| 1 | 2 |\n', ['|!a|!b| |1|2|']],
    ['without them, from Windows', 'a | b\r\n--|:-:\r\n1 | 2', ['|!a|!b| |1|2|']],
    ['one column', '| a |\n|---|\n| 1 |', ['|!a| |1|']],
    ['uneven rows', '| a | b |\n|---|---|\n| 1 |\n| 1 | 2 | 3 |', ['|!a|!b| |1|| |1|2|']],
    ['words around it, and two tables', 'Before\n\n| a |\n|---|\n| 1 |\n\nBetween $x$\n| b |\n|---|\nAfter', ['Before', '|!a| |1|', 'Between ⟦x⟧', '|!b|', 'After']],
    ['marks', '| **b** *i* ~~s~~ `a|b` | [x_y_z](https://a.b/c_d_e) |\n|---|---|\n| one<br>two | snake_case 2 * 3 * 4 |', ['|!<bold:b> <italic:i> <strike:s> <code:a|b>|!<https://a.b/c_d_e:x_y_z>| |one⏎two|snake_case 2 * 3 * 4|']],
    ['formulas, also with | in them', '| $|x|$ | $$a_1*b*c$$ |\n|---|---|\n| \\(y\\) | $5 or $6 |', ['|!⟦|x|⟧|!⟦a_1*b*c⟧| |⟦y⟧|$5 or $6|']],
    ['escaped signs and HTML', '| a \\| b | <b>x</b> & "y" |\n|---|---|\n| \\*no\\* | \\$5 |', ['|!a | b|!<b>x</b> & "y"| |*no*|$5|']],
  ])('%s', (_, text, expected) => expect(read(text)).toEqual(expected));
  it.each([
    ['a line with | in it', 'a | b\nc | d'],
    ['a divider under text', 'yes | no\n---\nmore'],
    ['another number of columns', '| a | b |\n|---|\n| 1 | 2 |'],
    ['code', '```\n| a |\n|---|\n| 1 |\n```'],
    ['a bitwise or', 'x = a | b\n- c'],
  ])('leaves %s as text', (_, text) => expect(read(text)).toBeNull());
  it('aligns its columns and is a table the note accepts', () => {
    const editor = make(p()), blocks = textTableBlocks(editor, '| a | b | c | d |\n|:--|:-:|--:|---|\n| 1 | 2 | 3 | 4 |')!;
    expect(blocks.firstChild!.child(1).children.map(c => c.firstChild!.attrs.textAlign)).toEqual(['left', 'center', 'right', null]);
    insertPasted(editor, pastedBlocks(blocks, editor.state.selection), editor.state.selection);
    expect(() => validateTables(editor.state.doc)).not.toThrow(); expect(editor.state.doc.firstChild!.attrs.cellSpacing).toBe(2);
    editor.commands.undo(); expect(editor.getText()).toBe('');
  });
  it('follows the Markdown setting', () => { noteOptions.markdownShortcuts = false; expect(read('| a |\n|---|\n| 1 |')).toBeNull(); });
  it('is read from formatted text when it is all that was copied', () => {
    const editor = make(p(t('x'))), text = '| a |\n|---|\n| 1 |', code = '<pre>| a |\n|---|\n| 1 |</pre>';
    expect(readClipboard(editor, code, text).doc.content.map(short)).toEqual(['|!a| |1|']);
    expect(readClipboard(editor, `<p>words</p>${code}`, `words\n${text}`).doc.content[0].type).toBe('paragraph');
    expect(readClipboard(editor, '<table><tr><td>real</td></tr></table>', text).doc.content.map(short)).toEqual(['|real|']);
  });
  it('looks through a very long text quickly', () => {
    const text = 'some words | with a pipe in them and more of them to follow\n'.repeat(17000), start = performance.now();
    expect(read(text)).toBeNull(); expect(performance.now() - start).toBeLessThan(400);
  });
});
