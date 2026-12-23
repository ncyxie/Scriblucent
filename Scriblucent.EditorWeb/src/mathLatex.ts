/**
 * The LaTeX of a formula that arrives without any: MathML (what a browser copies from a page; it
 * leaves out the LaTeX KaTeX and MathJax keep beside it) and Word's own formula markup.
 */

const Symbols: Record<string, string> = {};
const define = (pairs: string) => { for (const pair of pairs.trim().split(/\s+/)) Symbols[pair[0]] = pair.slice(1); };
define(`α\\alpha β\\beta γ\\gamma δ\\delta ϵ\\epsilon ε\\varepsilon ζ\\zeta η\\eta θ\\theta ϑ\\vartheta ι\\iota κ\\kappa λ\\lambda μ\\mu µ\\mu ν\\nu
  ξ\\xi π\\pi ϖ\\varpi ρ\\rho ϱ\\varrho σ\\sigma ς\\varsigma τ\\tau υ\\upsilon ϕ\\phi φ\\varphi χ\\chi ψ\\psi ω\\omega
  Γ\\Gamma Δ\\Delta Θ\\Theta Λ\\Lambda Ξ\\Xi Π\\Pi Σ\\Sigma Υ\\Upsilon Φ\\Phi Ψ\\Psi Ω\\Omega ∆\\Delta
  ∑\\sum ∏\\prod ∐\\coprod ∫\\int ∬\\iint ∭\\iiint ∮\\oint ⋃\\bigcup ⋂\\bigcap ⋁\\bigvee ⋀\\bigwedge ⨁\\bigoplus ⨂\\bigotimes
  ∞\\infty ∂\\partial ∇\\nabla ∅\\emptyset ∀\\forall ∃\\exists ∄\\nexists ¬\\neg ⊤\\top ⊥\\perp ∠\\angle △\\triangle ℏ\\hbar ℓ\\ell ℜ\\Re ℑ\\Im ℘\\wp ℵ\\aleph
  ±\\pm ∓\\mp ×\\times ÷\\div ⋅\\cdot ·\\cdot ∘\\circ ∙\\bullet •\\bullet ⊕\\oplus ⊖\\ominus ⊗\\otimes ⊙\\odot ∧\\wedge ∨\\vee ∩\\cap ∪\\cup ∖\\setminus ⋆\\star †\\dagger ‡\\ddagger
  …\\ldots ⋯\\cdots ⋮\\vdots ⋱\\ddots ′' ″'' ‴''' ∣\\mid ∥\\parallel ‖\\Vert ⟨\\langle ⟩\\rangle 〈\\langle 〉\\rangle ⌊\\lfloor ⌋\\rfloor ⌈\\lceil ⌉\\rceil °{}^\\circ
  −- ∗* ∕/ ℝ\\mathbb{R} ℕ\\mathbb{N} ℤ\\mathbb{Z} ℚ\\mathbb{Q} ℂ\\mathbb{C} ℙ\\mathbb{P} ℍ\\mathbb{H} ℒ\\mathcal{L} ℋ\\mathcal{H} ℱ\\mathcal{F} ℰ\\mathcal{E} ℬ\\mathcal{B} ℛ\\mathcal{R} ℳ\\mathcal{M}
  %\\% #\\# &\\& _\\_ $\\$ {\\{ }\\} \\\\backslash`);
const Relations = new Set<string>();
for (const pair of `== << >> ≤\\le ≥\\ge ⩽\\leqslant ⩾\\geqslant ≠\\ne ≈\\approx ≡\\equiv ≅\\cong ≃\\simeq ∼\\sim ∝\\propto ≪\\ll ≫\\gg ≺\\prec ≻\\succ ≔\\coloneqq
  ∈\\in ∉\\notin ∋\\ni ⊂\\subset ⊃\\supset ⊆\\subseteq ⊇\\supseteq ⊢\\vdash ⊨\\models →\\to ←\\leftarrow ↔\\leftrightarrow ⇒\\Rightarrow ⇐\\Leftarrow ⇔\\Leftrightarrow
  ⟶\\longrightarrow ⟵\\longleftarrow ⟹\\implies ⟸\\impliedby ⟺\\iff ↦\\mapsto ⟼\\longmapsto ↑\\uparrow ↓\\downarrow ⇀\\rightharpoonup ⇌\\rightleftharpoons`.split(/\s+/)) { Symbols[pair[0]] = pair.slice(1); Relations.add(pair[0]); }

const Functions = new Set(`sin cos tan cot sec csc sinh cosh tanh coth arcsin arccos arctan log ln lg exp lim limsup liminf max min sup inf det dim ker deg gcd arg hom Pr`.split(' '));
const Accents: Record<string, string> = {
  '^': 'hat', 'ˆ': 'hat', '\u0302': 'hat', '~': 'tilde', '˜': 'tilde', '\u0303': 'tilde', '→': 'vec', '⃗': 'vec', '˙': 'dot', '\u0307': 'dot', '¨': 'ddot', '\u0308': 'ddot',
  'ˉ': 'bar', '\u0304': 'bar', '¯': 'overline', '‾': 'overline', '\u0305': 'overline', '―': 'overline', 'ˇ': 'check', '\u030c': 'check', '˘': 'breve', '\u0306': 'breve',
  '´': 'acute', '\u0301': 'acute', '`': 'grave', '\u0300': 'grave', '˚': 'mathring', '\u030a': 'mathring', '⏞': 'overbrace', '⏟': 'underbrace', '_': 'underline',
};
const Matrices: Record<string, string> = { '()': 'pmatrix', '[]': 'bmatrix', '{}': 'Bmatrix', '||': 'vmatrix', '∣∣': 'vmatrix', '‖‖': 'Vmatrix', '∥∥': 'Vmatrix' };
const Open = '([{⟨⌊⌈|∣‖∥', Close = ')]}⟩⌋⌉|∣‖∥';

/** Letters styled by their character (𝑥, 𝐱, 𝔸): the letter itself, with the LaTeX for its style. */
function styledLetter(char: string): string | null {
  const code = char.codePointAt(0)!;
  if (code < 0x1d400 || code > 0x1d7ff) return null;
  const plain = char.normalize('NFKC');
  if (code >= 0x1d7ce) return code <= 0x1d7d7 ? `\\mathbf{${plain}}` : plain;
  if (code >= 0x1d6a8) return Symbols[plain] ?? plain;
  // Runs of 52 letters: bold, italic, bold italic, script, bold script, fraktur, double-struck, bold fraktur, sans...
  const style = ['mathbf', '', 'boldsymbol', 'mathcal', 'mathcal', 'mathfrak', 'mathbb', 'mathfrak', 'mathsf', 'mathsf', 'mathsf', 'mathsf', 'mathtt'][Math.floor((code - 0x1d400) / 52)];
  return style ? `\\${style}{${plain}}` : plain;
}

/** Pieces of LaTeX one after another: a command keeps apart from a letter that follows it. */
function join(...parts: string[]): string {
  let all = '';
  for (const part of parts) all += /\\[A-Za-z]+$/.test(all) && /^[A-Za-z]/.test(part) ? ' ' + part : part;
  return all;
}
const symbols = (text: string) => join(...[...text.replace(/[\u2061-\u2064\u200b\ufeff]/g, '')].map(char =>
  Relations.has(char) ? ` ${Symbols[char]} ` : styledLetter(char) ?? Symbols[char] ?? (/\s/.test(char) ? ' ' : char)));
const tidy = (latex: string) => latex.replace(/ {2,}/g, ' ').trim();
const single = (latex: string) => /^(?:[^\\{}^_ ]|\\[A-Za-z]+|\\[{}%#&_$])$/u.test(latex);
const group = (latex: string) => `{${tidy(latex)}}`;
const script = (mark: string, latex: string) => {
  const inner = tidy(latex);
  return !inner ? '' : mark === '^' && /^'+$/.test(inner) ? inner : mark + (single(inner) ? inner : `{${inner}}`);
};
/** What a script or limit hangs on: more than one symbol is held together. */
const base = (latex: string) => {
  const inner = tidy(latex);
  return !inner ? '{}' : single(inner) || /^\d+$/.test(inner) || /^\\(?:math\w+|operatorname\*?|text|boldsymbol|overbrace|underbrace)\{[^{}]*\}$/.test(inner) || /^\\left[^]*\\right.{1,8}$/.test(inner) && !inner.slice(5).includes('\\left') ? inner : `{${inner}}`;
};
const words = (text: string) => `\\text{${text.replace(/[\\{}%#&_$^~]/g, c => (c === '\\' ? '' : '\\' + c)).replace(/\s+/g, ' ')}}`;
const styled = (latex: string, variant: string | null) => {
  const command = variant && ({ bold: 'mathbf', 'bold-italic': 'boldsymbol', 'double-struck': 'mathbb', script: 'mathcal', 'bold-script': 'mathcal', fraktur: 'mathfrak', 'bold-fraktur': 'mathfrak', 'sans-serif': 'mathsf', monospace: 'mathtt' } as Record<string, string>)[variant];
  return command && !latex.startsWith(`\\${command}`) ? `\\${command}{${latex}}` : latex;
};
/** A name set upright: a function LaTeX knows, or the name as an operator or plain letters. */
const upright = (name: string) => Functions.has(name) ? `\\${name}` : /^[A-Za-z]{2,}$/.test(name) ? `\\operatorname{${name}}` : `\\mathrm{${symbols(name).trim()}}`;
const accented = (mark: string, latex: string, below: boolean) => {
  const known = below ? ({ '⏟': 'underbrace', '_': 'underline', '‾': 'underline', '¯': 'underline', '―': 'underline', '\u0332': 'underline', '\u0331': 'underline' } as Record<string, string>)[mark] : Accents[mark];
  if (!known) return null;
  const inner = tidy(latex), wide = !single(inner) ? { hat: 'widehat', tilde: 'widetilde', vec: 'overrightarrow', bar: 'overline' }[known] : null;
  return `\\${wide ?? known}{${inner}}`;
};
const takesLimits = (latex: string) => /^\\(?:sum|prod|coprod|int|iint|iiint|oint|big\w+|lim|limsup|liminf|max|min|sup|inf|det|gcd|Pr|operatorname\*|underbrace|overbrace)(?![A-Za-z])/.test(latex.trim());
const limits = (what: string, below: string, above: string) => {
  let latex = tidy(what);
  if (takesLimits(latex)) return latex + script('_', below) + script('^', above) + ' ';
  if (tidy(above)) latex = `\\overset{${tidy(above)}}{${latex}}`;
  if (tidy(below)) latex = `\\underset{${tidy(below)}}{${latex}}`;
  return latex;
};
const delimiter = (char: string) => (char ? tidy(symbols(char)).replace('\\mid', '|').replace('\\parallel', '\\|').replace('\\Vert', '\\|') : '.');
const tall = (latex: string) => /\\(?:[dt]?frac|binom|begin|sqrt|sum|prod|int|oint|big\w+|overset|underset|left)(?![A-Za-z])/.test(latex);
const fenced = (open: string, inner: string, close: string) => {
  const body = tidy(inner), environment = /^\\begin\{(matrix|aligned)\}([^]*)\\end\{\1\}$/.exec(body);
  if (environment && !environment[2].includes('\\begin')) {
    const named = environment[1] === 'matrix' && Matrices[open + close] || (open === '{' && !close ? 'cases' : null);
    if (named) return `\\begin{${named}}${environment[2]}\\end{${named}}`;
  }
  const stacked = /^\{([^{}]*)\\atop ([^{}]*)\}$/.exec(body);
  if (stacked && open === '(' && close === ')') return `\\binom{${stacked[1].trim()}}{${stacked[2].trim()}}`;
  if (open && close && !tall(body)) return join(delimiter(open), body, delimiter(close));
  return `${join(`\\left${delimiter(open)}`, body)}\\right${delimiter(close)}`;
};
const rowsOf = (rows: string[][], name = 'matrix') => `\\begin{${name}}${rows.map(row => row.map(tidy).join(' & ')).join(' \\\\ ')}\\end{${name}}`;

// MathML

const text = (element: Element) => (element.textContent ?? '').replace(/\s+/g, ' ').trim();

/** Elements in a row; a pair of brackets around the whole row grows with what it holds. */
function mathmlRow(elements: Element[]): string {
  // One element that only groups others is those others.
  const items = elements.filter(e => !['annotation', 'annotation-xml', 'mphantom', 'none'].includes(e.localName));
  const mark = (e: Element | undefined, among: string) => e?.localName === 'mo' && text(e).length === 1 && among.includes(text(e)) ? text(e) : null;
  const first = mark(items[0], Open), last = items.length > 1 ? mark(items[items.length - 1], Close) : null;
  const opens = (e: Element) => mark(e, '([{⟨⌊⌈'), closes = (e: Element) => mark(e, ')]}⟩⌋⌉');
  const stretches = (e: Element) => e.getAttribute('stretchy') !== 'false';
  // (a)(b) starts and ends with brackets that are not a pair.
  let depth = 0, pair = true;
  items.forEach((e, i) => { if (opens(e)) depth++; else if (closes(e)) depth--; if (first && opens(items[0]) && depth === 0 && i < items.length - 1) pair = false; });
  if (first && last && pair && items.length > 2 && stretches(items[0])) return fenced(first, mathmlRow(items.slice(1, -1)), last);
  const empty = items.length > 1 && items[items.length - 1].localName === 'mo' && !text(items[items.length - 1]);
  if (first && (empty || items[1]?.localName === 'mtable' && items.length === 2)) return fenced(first, mathmlRow(items.slice(1, empty ? -1 : undefined)), '');
  if (last && items[0].localName === 'mo' && !text(items[0])) return fenced('', mathmlRow(items.slice(1, -1)), last);
  // A matrix or a stacked pair between brackets in the middle of a longer row.
  const parts: string[] = [];
  const letter = (e: Element | undefined) => e?.localName === 'mi' && e.getAttribute('mathvariant') === 'normal' && /^[A-Za-z]$/.test(text(e)) ? text(e) : '';
  for (let i = 0; i < items.length; i++) {
    // A name written letter by letter (KaTeX's mod).
    let name = letter(items[i]);
    while (name && letter(items[i + 1])) name += letter(items[++i]);
    if (name.length > 1) { parts.push(upright(name)); continue; }
    const open = mark(items[i], Open), close = mark(items[i + 2], Close);
    if (open && close && items.length > 3 && /^(?:mtable|mfrac)$/.test(items[i + 1].localName) && stretches(items[i])) { parts.push(fenced(open, mathml(items[i + 1]), close)); i += 2; }
    else parts.push(mathml(items[i]));
  }
  return join(...parts);
}

function mathml(element: Element): string {
  const child = [...element.children], at = (i: number) => (child[i] ? mathml(child[i]) : '');
  switch (element.localName) {
    case 'mi': {
      const name = text(element), variant = element.getAttribute('mathvariant');
      if ([...name].length > 1) return Functions.has(name) || !variant || variant === 'normal' ? upright(name.replace(/\s/g, '')) : styled(name, variant);
      if (name === '∣') return '|'; // A bar as a letter; as an operator it stands between two things (\mid).
      return variant === 'normal' && /^[A-Za-z]$/.test(name) ? `\\mathrm{${name}}` : styled(symbols(name).trim(), variant);
    }
    case 'mn': return styled(symbols(text(element)).trim(), element.getAttribute('mathvariant'));
    case 'mo': { const sign = text(element); return /^[A-Za-z]{2,}$/.test(sign) ? upright(sign) : symbols(sign); }
    case 'mtext': case 'ms': return element.textContent?.trim() ? words(element.textContent) : ' ';
    case 'mspace': return parseFloat(element.getAttribute('width') ?? '') >= 1 ? '\\quad ' : ' ';
    case 'mfrac': return /^0(?:\D|$)/.test(element.getAttribute('linethickness') ?? '') ? `{${tidy(at(0))}\\atop ${tidy(at(1))}}` : `\\frac${group(at(0))}${group(at(1))}`;
    case 'msqrt': return `\\sqrt${group(mathmlRow(child))}`;
    case 'mroot': return `\\sqrt[${tidy(at(1))}]${group(at(0))}`;
    case 'msup': return base(at(0)) + script('^', at(1));
    case 'msub': return base(at(0)) + script('_', at(1));
    case 'msubsup': return base(at(0)) + script('_', at(1)) + script('^', at(2));
    case 'mover': return accented(child[1] ? text(child[1]) : '', at(0), false) ?? limits(at(0), '', at(1));
    case 'munder': return accented(child[1] ? text(child[1]) : '', at(0), true) ?? limits(at(0), at(1), '');
    case 'munderover': return limits(at(0), at(1), at(2));
    case 'mfenced': {
      const separators = (element.getAttribute('separators') ?? ',').trim();
      const inner = child.map((c, i) => (i && separators ? symbols(separators[Math.min(i - 1, separators.length - 1)]) : '') + mathml(c));
      return fenced(element.getAttribute('open') ?? '(', join(...inner), element.getAttribute('close') ?? ')');
    }
    case 'mtable': return rowsOf(child.map(row => [...row.children].slice(row.localName === 'mlabeledtr' ? 1 : 0).map(cell => mathmlRow([...cell.children]))),
      /right\s+left/.test(element.getAttribute('columnalign') ?? '') ? 'aligned' : 'matrix');
    case 'menclose': { const inner = tidy(mathmlRow(child)), kind = element.getAttribute('notation') ?? ''; return kind.includes('box') ? `\\boxed{${inner}}` : kind.includes('strike') ? `\\cancel{${inner}}` : inner; }
    case 'semantics': return at(0);
    case 'annotation': case 'annotation-xml': case 'mphantom': return '';
    default: return child.length ? mathmlRow(child) : symbols(text(element));
  }
}

/** A MathML formula as LaTeX; null when it holds nothing. */
export const mathmlToLatex = (math: Element): string | null => tidy(mathml(math)) || null;

// Word (OMML in HTML: formula elements named m:..., with ordinary text formatting between them)

const tag = (element: Element) => element.tagName.toLowerCase();
const wordChildren = (element: Element): Element[] => [...element.children].flatMap(c => (tag(c).startsWith('m:') ? [c] : wordChildren(c)));
const wordPart = (element: Element, name: string) => wordChildren(element).find(c => tag(c) === `m:${name}`);
/** A setting of a formula part (the bracket it opens with, the sign it sums with); undefined when not said. */
const setting = (element: Element, name: string) => {
  const holder = wordChildren(element).find(c => tag(c).endsWith('pr') && tag(c) !== 'm:ctrlpr');
  const found = holder && wordPart(holder, name.toLowerCase());
  return found ? found.getAttribute('m:val') ?? '' : undefined;
};
const on = (value: string | undefined) => value !== undefined && !['off', '0', 'false'].includes(value);

function wordRow(element: Element | undefined): string {
  return element ? join(...wordChildren(element).map(word)) : '';
}

function word(element: Element): string {
  const part = (name: string) => wordRow(wordPart(element, name));
  switch (tag(element)) {
    case 'm:r': {
      const own = [...element.childNodes].filter(n => !(n instanceof Element && tag(n) === 'm:rpr')).map(n => n.textContent).join('').replace(/\s+/g, ' ');
      if (on(setting(element, 'nor'))) return words(own);
      const style = setting(element, 'sty'), scr = setting(element, 'scr');
      if (scr && scr !== 'roman') return styled(own.trim(), scr);
      if (style === 'b' || style === 'bi') return `\\${style === 'b' ? 'mathbf' : 'boldsymbol'}{${symbols(own).trim()}}`;
      return Functions.has(own.trim()) || style === 'p' && /^\s*[A-Za-z]{2,}\s*$/.test(own) ? upright(own.trim()) : symbols(own);
    }
    case 'm:f': {
      const kind = setting(element, 'type');
      return kind === 'nobar' || kind === 'noBar' ? `{${tidy(part('num'))}\\atop ${tidy(part('den'))}}` : kind === 'lin' ? join(base(part('num')), '/', base(part('den'))) : `\\frac${group(part('num'))}${group(part('den'))}`;
    }
    case 'm:rad': { const degree = on(setting(element, 'degHide')) ? '' : tidy(part('deg')); return `\\sqrt${degree ? `[${degree}]` : ''}${group(part('e'))}`; }
    case 'm:ssup': return base(part('e')) + script('^', part('sup'));
    case 'm:ssub': return base(part('e')) + script('_', part('sub'));
    case 'm:ssubsup': return base(part('e')) + script('_', part('sub')) + script('^', part('sup'));
    case 'm:spre': return join('{}' + script('_', part('sub')) + script('^', part('sup')), part('e'));
    case 'm:nary': return join(tidy(symbols(setting(element, 'chr') ?? '∫')) + (on(setting(element, 'subHide')) ? '' : script('_', part('sub'))) + (on(setting(element, 'supHide')) ? '' : script('^', part('sup'))) + ' ', part('e'));
    case 'm:d': {
      const inner = wordChildren(element).filter(c => tag(c) === 'm:e').map(wordRow);
      return fenced(setting(element, 'begChr') ?? '(', inner.join(` ${symbols(setting(element, 'sepChr') ?? '|')} `), setting(element, 'endChr') ?? ')');
    }
    case 'm:m': return rowsOf(wordChildren(element).filter(c => tag(c) === 'm:mr').map(row => wordChildren(row).map(wordRow)));
    // Word marks where the lines align with & in their text.
    case 'm:eqarr': return rowsOf(wordChildren(element).filter(c => tag(c) === 'm:e').map(line => wordRow(line).split('\\&')), 'aligned');
    case 'm:func': return join(part('fname'), ' ', part('e'));
    case 'm:limlow': return limits(part('e'), part('lim'), '');
    case 'm:limupp': return limits(part('e'), '', part('lim'));
    case 'm:acc': return accented(setting(element, 'chr') ?? '\u0302', part('e'), false) ?? part('e');
    case 'm:bar': return `\\${setting(element, 'pos') === 'top' ? 'overline' : 'underline'}${group(part('e'))}`;
    case 'm:groupchr': return accented(setting(element, 'chr') ?? '⏟', part('e'), setting(element, 'pos') !== 'top') ?? part('e');
    case 'm:borderbox': return `\\boxed${group(part('e'))}`;
    default: return tag(element).endsWith('pr') ? '' : wordRow(element);
  }
}

/** The formula in Word's markup (the text of the comment its HTML keeps it in) as LaTeX; null without one. */
export function wordToLatex(markup: string): { latex: string; block: boolean } | null {
  const template = document.createElement('template');
  // Word closes empty elements as XML does, which HTML would read as left open.
  template.innerHTML = markup.replace(/<(m:\w+)([^<>]*)\/>/g, '<$1$2></$1>');
  const formulas = [...template.content.querySelectorAll('*')].filter(e => tag(e) === 'm:omath');
  const latex = formulas.map(f => tidy(wordRow(f))).filter(Boolean);
  if (!latex.length) return null;
  return { latex: latex.length > 1 ? rowsOf(latex.map(line => [line]), 'gathered') : latex[0], block: [...template.content.querySelectorAll('*')].some(e => tag(e) === 'm:omathpara') };
}
