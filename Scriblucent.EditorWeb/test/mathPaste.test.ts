import { describe, expect, it } from 'vitest';
import type { Editor } from '@tiptap/core';
import type { Node as PMNode } from '@tiptap/pm/model';
import { latexFromClipboard, mathTextSlice } from '../src/mathPaste';
import { noteOptions } from '../src/options';
import { doc, makeEditor, p } from './helpers';

// What pages put on the clipboard for a formula, abridged to the parts that matter.
const katex = (latex: string, shown: string) =>
  `<span class="katex"><span class="katex-mathml"><math xmlns="http://www.w3.org/1998/Math/MathML"><semantics><mrow><mi>${shown}</mi></mrow>` +
  `<annotation encoding="application/x-tex">${latex}</annotation></semantics></math></span><span class="katex-html" aria-hidden="true">${shown}</span></span>`;
const wikipedia = (latex: string) =>
  `<span class="mwe-math-element"><span class="mwe-math-mathml-inline mwe-math-mathml-a11y" style="display: none;">` +
  `<math xmlns="http://www.w3.org/1998/Math/MathML" alttext="{\\displaystyle ${latex}}"><mi>x</mi></math></span>` +
  `<img src="https://wikimedia.org/api/rest_v1/media/math/render/svg/x" class="mwe-math-fallback-image-inline" alt="{\\displaystyle ${latex}}"></span>`;
const mathjax = (latex: string) =>
  `<mjx-container class="MathJax" jax="CHTML" display="true"><mjx-math><mjx-mi>a</mjx-mi></mjx-math>` +
  `<mjx-assistive-mml><math display="block"><semantics><mi>a</mi><annotation encoding="application/x-tex">${latex}</annotation></semantics></math></mjx-assistive-mml></mjx-container>`;

const formulas = (editor: Editor) => {
  const found: { type: string; latex: string }[] = [];
  editor.state.doc.descendants((node: PMNode) => { if (node.type.name.startsWith('math')) found.push({ type: node.type.name, latex: node.attrs.latex }); });
  return found;
};

describe('pasting formulas from pages', () => {
  it('reads a KaTeX formula once, without the copy kept for screen readers', () => {
    const editor = makeEditor(doc(p()));
    editor.view.pasteHTML(`<p>Area ${katex('\\pi r^2', 'πr2')} here</p>`);
    expect(formulas(editor)).toEqual([{ type: 'mathInline', latex: '\\pi r^2' }]);
    expect(editor.state.doc.textContent).toBe('Area  here');
  });

  it('reads a displayed KaTeX formula as a block', () => {
    const editor = makeEditor(doc(p()));
    editor.view.pasteHTML(`<p>before</p><span class="katex-display">${katex('\\frac{a}{b}', 'ab')}</span><p>after</p>`);
    expect(formulas(editor)).toEqual([{ type: 'mathBlock', latex: '\\frac{a}{b}' }]);
  });

  it('reads Wikipedia\'s formulas from their MathML, not their image', () => {
    const editor = makeEditor(doc(p()));
    editor.view.pasteHTML(`<p>Then ${wikipedia('x^{2}')} holds.</p>`);
    expect(formulas(editor)).toEqual([{ type: 'mathInline', latex: 'x^{2}' }]);
    expect(editor.view.dom.querySelector('img')).toBeNull();
  });

  it('reads MathJax formulas from their annotation', () => {
    const editor = makeEditor(doc(p()));
    editor.view.pasteHTML(`<p>so</p>${mathjax('a + b')}`);
    expect(formulas(editor)).toEqual([{ type: 'mathBlock', latex: 'a + b' }]);
  });
});

describe('pasting formulas as text', () => {
  it('turns $...$ and $$...$$ into formulas, but not prices', () => {
    const editor = makeEditor(doc(p()));
    const slice = mathTextSlice(editor.schema, 'Area $\\pi r^2$ costs $5 and $6\n$$\nE=mc^2\n$$\nend')!;
    const pasted = slice.content;
    expect(pasted.childCount).toBe(3);
    expect(pasted.child(0).childCount).toBe(3);
    expect(pasted.child(0).child(1).attrs.latex).toBe('\\pi r^2');
    expect(pasted.child(0).textContent).toContain('costs $5 and $6');
    expect(pasted.child(1).type.name).toBe('mathBlock');
    expect(pasted.child(1).attrs.latex).toBe('E=mc^2');
    expect(pasted.child(2).textContent).toBe('end');
  });

  it('leaves text without formulas to the ordinary paste', () => {
    const editor = makeEditor(doc(p()));
    expect(mathTextSlice(editor.schema, 'Prices from $5 to $6')).toBeNull();
    expect(mathTextSlice(editor.schema, 'no dollars at all')).toBeNull();
  });
});

describe('pasting into a formula', () => {
  const clipboard = (data: Record<string, string>) => ({ getData: (type: string) => data[type] ?? '' }) as unknown as DataTransfer;

  it('takes the LaTeX of a copied formula', () => {
    expect(latexFromClipboard(clipboard({ 'text/html': katex('\\sqrt{2}', '√2'), 'text/plain': '√2\\sqrt{2}' }))).toBe('\\sqrt{2}');
    expect(latexFromClipboard(clipboard({ 'text/html': wikipedia('e^{i\\pi}'), 'text/plain': 'e iπ' }))).toBe('e^{i\\pi}');
  });

  it('takes text, without the dollar signs around a formula', () => {
    expect(latexFromClipboard(clipboard({ 'text/plain': '$x^2$' }))).toBe('x^2');
    expect(latexFromClipboard(clipboard({ 'text/plain': '$$\\int f$$' }))).toBe('\\int f');
    expect(latexFromClipboard(clipboard({ 'text/plain': 'a+b' }))).toBe('a+b');
  });
});

describe('formulas written in what is pasted', () => {
  it('reads \\(...\\) and \\[...\\] as AI chats and LaTeX write them', () => {
    const editor = makeEditor(doc(p()));
    const pasted = mathTextSlice(editor.schema, 'Since \\(a^2 + b^2 = c^2\\), we get\n\\[c = \\sqrt{a^2+b^2}\\]')!.content;
    expect(pasted.child(0).child(1).type.name).toBe('mathInline');
    expect(pasted.child(0).child(1).attrs.latex).toBe('a^2 + b^2 = c^2');
    expect(pasted.child(1).type.name).toBe('mathBlock');
    expect(pasted.child(1).attrs.latex).toBe('c = \\sqrt{a^2+b^2}');
  });

  it('takes a paste that is one formula alone as a formula', () => {
    const editor = makeEditor(doc(p()));
    for (const latex of ['\\frac{a}{b}', 'x^2 + 1', '\\int_0^1 x\\,dx', '\\sin^2 x + \\cos^2 x = 1']) {
      const slice = mathTextSlice(editor.schema, latex)!;
      expect(slice.content.firstChild!.type.name).toBe('mathInline');
      expect(slice.content.firstChild!.attrs.latex).toBe(latex);
    }
  });

  it('leaves sentences, names, paths and prices as text', () => {
    const editor = makeEditor(doc(p()));
    for (const text of ['Use snake_case_names here', 'C:\\Users\\me\\notes', 'Price is $5 or $6', 'Version 2^10 is out', 'printf("\\n");'])
      expect(mathTextSlice(editor.schema, text)).toBeNull();
  });

  it('finds formulas written in the text of a pasted page, but not in its code', () => {
    const editor = makeEditor(doc(p()));
    noteOptions.markdownShortcuts = true;
    editor.view.pasteHTML('<p>Energy \\(E = mc^2\\) and <code>$HOME$x</code></p><p>$$\\sum_{i=1}^n i$$</p>');
    expect(formulas(editor)).toEqual([{ type: 'mathInline', latex: 'E = mc^2' }, { type: 'mathBlock', latex: '\\sum_{i=1}^n i' }]);
    expect(editor.state.doc.textContent).toContain('$HOME$x');
  });

  it('takes a pasted page that is one formula alone as a formula', () => {
    const editor = makeEditor(doc(p()));
    noteOptions.markdownShortcuts = true;
    editor.view.pasteHTML('<span style="font-family: monospace">\\frac{1}{2}</span>');
    expect(formulas(editor)).toEqual([{ type: 'mathInline', latex: '\\frac{1}{2}' }]);
  });
});
