import katex from 'katex';
import { describe, expect, it } from 'vitest';
import { mathmlToLatex, wordToLatex } from '../src/mathLatex';

/** The formula's MathML as a browser copies it from a page: drawn by KaTeX, its LaTeX left out. */
function copied(latex: string): Element {
  const template = document.createElement('template');
  template.innerHTML = katex.renderToString(latex, { displayMode: true, output: 'mathml', throwOnError: true }).replace(/<(\w+)([^<>]*)\/>/g, '<$1$2></$1>');
  template.content.querySelectorAll('annotation').forEach(a => a.remove());
  return template.content.querySelector('math')!;
}
/** What is drawn, without spacing and grouping. */
const shape = (latex: string) => copied(latex).innerHTML.replace(/<\/?(?:mpadded|mspace|mrow|mstyle)[^>]*>|<mtext>\s*<\/mtext>|\u2061| (?:lspace|rspace|stretchy|fence|separator|minsize|maxsize)="[^"]*"/g, '');

describe('LaTeX from the MathML a browser copies', () => {
  // Drawn again, the LaTeX found must be the same formula.
  it.each([
    'x = \\frac{-b\\pm\\sqrt{b^2-4ac}}{2a}', 'A = \\pi r^2', 'e^{i\\pi} + 1 = 0', 'a_{ij} + x_1^2', 'E = mc^2', 'f\'(x)', 'x^{10}y_{n+1}',
    '\\sum_{i=1}^{n} i^2 = \\frac{n(n+1)(2n+1)}{6}', '\\int_0^\\infty e^{-x^2}\\,dx', '\\lim_{x\\to 0}\\frac{\\sin x}{x} = 1', '\\prod_{k=1}^{n} k', '\\oint_C F\\cdot dr',
    '\\sqrt[3]{x+1}', '\\left(\\frac{a}{b}\\right)^2', '(a+b)(c+d)', '|x| \\le 1', '\\left|\\frac{x}{y}\\right|', '\\lfloor x\\rfloor + \\lceil y\\rceil', '\\langle u, v\\rangle',
    '\\begin{pmatrix}1&2\\\\3&4\\end{pmatrix}', '\\begin{bmatrix}a&b\\\\c&d\\end{bmatrix}x', '\\begin{vmatrix}a&b\\\\c&d\\end{vmatrix}', '\\begin{matrix}a&b\\\\c&d\\end{matrix}',
    'f(x) = \\begin{cases}1 & x>0\\\\0 & x\\le 0\\end{cases}', '\\binom{n}{k}', '\\hat{x} + \\bar{y} + \\vec{v} + \\tilde{z} + \\dot{q}', '\\overline{AB}', '\\overbrace{a+b}^{n}', '\\underbrace{a+b}_{n}',
    '\\mathbb{R}^n \\to \\mathbb{C}', '\\mathbf{A}\\mathbf{x} = \\mathbf{b}', '\\mathcal{L}(\\theta)', '\\mathrm{d}x', '\\operatorname{rank}(A)', '\\sin^2\\theta + \\cos^2\\theta = 1', '\\log_2 n', '\\max_{x\\in S} f(x)',
    '\\alpha\\beta\\gamma\\Omega\\varepsilon', 'a\\ne b,\\; a\\approx b', 'A\\subseteq B \\Rightarrow A\\cap B = A', '\\forall x\\in X\\,\\exists y', '\\frac{\\partial f}{\\partial x}', '\\nabla\\times B',
    '90^\\circ', '50\\%', 'x\\text{ if }y', '\\{x \\mid x>0\\}', '\\frac{1}{1+\\frac{1}{x}}', 'a^{b^c}', '{(a^b)}^c', '\\boxed{x=1}', 'p \\iff q', '1,2,\\ldots,n',
  ])('%s', latex => {
    const found = mathmlToLatex(copied(latex))!;
    expect(shape(found), found).toBe(shape(latex));
  });
  it('writes it as a person would', () => {
    expect(mathmlToLatex(copied('x=\\frac{-b\\pm\\sqrt{b^2-4ac}}{2a}'))).toBe('x = \\frac{-b\\pm\\sqrt{b^2-4ac}}{2a}');
    expect(mathmlToLatex(copied('a \\equiv b \\pmod n'))).toBe('a \\equiv b \\quad (\\operatorname{mod} n)');
    expect(mathmlToLatex(copied('\\sum_{i=1}^n \\alpha_i'))).toBe('\\sum_{i = 1}^n \\alpha_i');
  });
});

const r = (text: string, settings = '') => `<i><span style='font-family:"Cambria Math"'><m:r>${settings && `<m:rPr>${settings}</m:rPr>`}${text}</m:r></span></i>`;
const math = (inner: string) => `<m:oMath>${inner}</m:oMath>`;
describe('LaTeX from Word formulas', () => {
  it.each([
    ['fraction', `<m:f><m:fPr><m:ctrlPr/></m:fPr><m:num>${r('a+b')}</m:num><m:den>${r('2')}</m:den></m:f>`, '\\frac{a+b}{2}'],
    ['roots', `<m:rad><m:radPr><m:degHide m:val="on"/></m:radPr><m:deg></m:deg><m:e>${r('x')}</m:e></m:rad><m:rad><m:deg>${r('3')}</m:deg><m:e>${r('y')}</m:e></m:rad>`, '\\sqrt{x}\\sqrt[3]{y}'],
    ['scripts', `<m:sSubSup><m:e>${r('x')}</m:e><m:sub>${r('i')}</m:sub><m:sup>${r('2')}</m:sup></m:sSubSup>`, 'x_i^2'],
    ['a sum', `<m:nary><m:naryPr><m:chr m:val="∑"/><m:limLoc m:val="undOvr"/></m:naryPr><m:sub>${r('i=1')}</m:sub><m:sup>${r('n')}</m:sup><m:e>${r('i')}</m:e></m:nary>`, '\\sum_{i = 1}^n i'],
    ['an integral without limits', `<m:nary><m:naryPr><m:subHide m:val="on"/><m:supHide m:val="on"/></m:naryPr><m:sub></m:sub><m:sup></m:sup><m:e>${r('fdx')}</m:e></m:nary>`, '\\int fdx'],
    ['brackets around a fraction', `<m:d><m:e><m:f><m:num>${r('a')}</m:num><m:den>${r('b')}</m:den></m:f></m:e></m:d>`, '\\left(\\frac{a}{b}\\right)'],
    ['a matrix', `<m:d><m:dPr><m:begChr m:val="["/><m:endChr m:val="]"/></m:dPr><m:e><m:m><m:mr><m:e>${r('1')}</m:e><m:e>${r('2')}</m:e></m:mr><m:mr><m:e>${r('3')}</m:e><m:e>${r('4')}</m:e></m:mr></m:m></m:e></m:d>`, '\\begin{bmatrix}1 & 2 \\\\ 3 & 4\\end{bmatrix}'],
    ['cases', `<m:d><m:dPr><m:begChr m:val="{"/><m:endChr m:val=""/></m:dPr><m:e><m:eqArr><m:e>${r('1, x&gt;0')}</m:e><m:e>${r('0')}</m:e></m:eqArr></m:e></m:d>`, '\\begin{cases}1, x > 0 \\\\ 0\\end{cases}'],
    ['a function', `<m:func><m:fName>${r('sin', '<m:sty m:val="p"/>')}</m:fName><m:e>${r('θ')}</m:e></m:func>`, '\\sin \\theta'],
    ['a limit', `<m:func><m:fName><m:limLow><m:e>${r('lim', '<m:sty m:val="p"/>')}</m:e><m:lim>${r('x→0')}</m:lim></m:limLow></m:fName><m:e>${r('x')}</m:e></m:func>`, '\\lim_{x \\to 0} x'],
    ['accents', `<m:acc><m:accPr><m:chr m:val="⃗"/></m:accPr><m:e>${r('v')}</m:e></m:acc><m:acc><m:e>${r('x')}</m:e></m:acc><m:bar><m:barPr><m:pos m:val="top"/></m:barPr><m:e>${r('y')}</m:e></m:bar>`, '\\vec{v}\\hat{x}\\overline{y}'],
    ['letter styles', `${r('R', '<m:scr m:val="double-struck"/><m:sty m:val="p"/>')}${r('A', '<m:sty m:val="b"/>')}${r(' if ', '<m:nor/>')}`, '\\mathbb{R}\\mathbf{A}\\text{ if }'],
  ])('%s', (_, markup, latex) => {
    expect(wordToLatex(math(markup))).toEqual({ latex, block: false });
    expect(() => katex.renderToString(latex, { throwOnError: true })).not.toThrow();
  });
  it('knows a formula on a line of its own', () => expect(wordToLatex(`<m:oMathPara>${math(r('x'))}</m:oMathPara>`)).toEqual({ latex: 'x', block: true }));
  it('finds nothing in other hidden parts', () => expect(wordToLatex('<v:shape id="x"><v:imagedata src="a.png"/></v:shape>')).toBeNull());
});
