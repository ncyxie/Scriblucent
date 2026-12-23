import { Fragment, Slice, type Node as PMNode, type Schema } from '@tiptap/pm/model';
import { mathmlToLatex, wordToLatex } from './mathLatex';

/**
 * Formulas in what is pasted, wherever they come from: pages that draw math with KaTeX or MathJax
 * keep a MathML copy beside the drawing, with the LaTeX in an annotation or alttext when the
 * browser copied it too, else read from the MathML itself (mathLatex.ts); Word keeps its formula in
 * a comment beside a picture of it; Wikipedia's formula images carry the LaTeX as their alt text;
 * plain text writes it between dollar signs. Each becomes a formula, drawn once and without the
 * copy kept for screen readers.
 */

const TexEncodings = ['application/x-tex', 'tex', 'latex', 'application/x-latex'];

/** "{\displaystyle x^{2}}" as Wikipedia writes its formulas: the formula inside. */
function unwrapDisplayStyle(latex: string): string {
  const match = /^\{\\(?:display|text)style\s*([\s\S]*)\}$/.exec(latex.trim());
  return (match ? match[1] : latex).trim();
}

/** The LaTeX a MathML formula carries, else what its MathML says. */
function mathmlLatex(math: Element): string | null {
  for (const annotation of math.querySelectorAll('annotation'))
    if (TexEncodings.includes((annotation.getAttribute('encoding') ?? '').toLowerCase()) && annotation.textContent?.trim())
      return annotation.textContent.trim();
  const alt = math.getAttribute('alttext')?.trim();
  return alt ? unwrapDisplayStyle(alt) : math.getAttribute('data-latex')?.trim() || mathmlToLatex(math);
}

function formulaElement(latex: string, block: boolean): HTMLElement {
  const element = document.createElement(block ? 'div' : 'span');
  element.setAttribute(block ? 'data-math-block' : 'data-math-inline', '');
  element.setAttribute('data-latex', latex);
  element.textContent = latex;
  return element;
}

/**
 * Replaces the formulas in pasted HTML with the elements the editor reads as formulas (math.ts
 * parseHTML), before it is parsed. Returns how many it found.
 */
export function markPastedFormulas(root: ParentNode, written = false): number {
  let found = 0;
  // Still in the pasted content: not inside a formula already replaced.
  const inside = (element: Element) => (root as unknown as Node).contains(element);
  const replace = (element: Element, latex: string | null, block: boolean) => {
    if (!latex) return;
    const formula = formulaElement(latex, block), line = element.parentElement;
    element.replaceWith(formula);
    // A block alone in a paragraph stands in its place, not between two halves of it.
    if (block && line?.matches('p') && inside(line) && !line.textContent!.replace(latex, '').trim() && !line.querySelector('img')) line.replaceWith(formula);
    found++;
  };
  // Word: the formula in a comment, then what other apps show instead of it (a picture), up to its end mark.
  const comments = document.createTreeWalker(root as unknown as Node, NodeFilter.SHOW_COMMENT), wordFormulas: Comment[] = [];
  for (let node = comments.nextNode(); node; node = comments.nextNode()) if (/^\[if [^\]]*msEquation/.test(node.nodeValue ?? '') && node.nodeValue!.includes('<m:')) wordFormulas.push(node as Comment);
  for (const comment of wordFormulas) {
    const formula = wordToLatex(comment.nodeValue!.replace(/^\[if [^\]]*\]>|<!\[endif\]$/g, ''));
    if (!formula) continue;
    const mark = (node: Node | null, start: boolean) => node?.nodeType === Node.COMMENT_NODE && (start ? /^\[if [^\]]*\]$/ : /^\[endif\]$/).test(node.nodeValue ?? '');
    if (mark(comment.nextSibling, true)) {
      let depth = 0;
      do {
        if (mark(comment.nextSibling, true)) depth++; else if (mark(comment.nextSibling, false)) depth--;
        comment.nextSibling!.remove();
      } while (depth && comment.nextSibling);
    }
    const holder = document.createElement('span');
    comment.replaceWith(holder);
    // Word puts any formula alone in a cell on a line of its own; in a table it stays as small as its text.
    replace(holder, formula.latex, formula.block && !holder.closest('td, th'));
  }
  // Other comments only split the text they stand in.
  const rest = document.createTreeWalker(root as unknown as Node, NodeFilter.SHOW_COMMENT), idle: Node[] = [];
  for (let node = rest.nextNode(); node; node = rest.nextNode()) idle.push(node);
  idle.forEach(node => (node as Comment).remove());
  // Gemini and others name the LaTeX on the element that holds the drawing.
  for (const element of [...root.querySelectorAll('[data-math]')])
    if (inside(element) && element.querySelector('.katex, math')) replace(element, element.getAttribute('data-math')!.trim(), element.matches('.math-block, div'));
  // KaTeX: .katex holds the MathML (with the TeX annotation) and the drawing; .katex-display is a block.
  for (const katex of [...root.querySelectorAll('.katex')]) {
    if (!inside(katex)) continue;
    const display = katex.closest('.katex-display');
    const math = katex.querySelector('math');
    replace(display ?? katex, math ? mathmlLatex(math) : null, !!display);
  }
  // MathJax 3 (mjx-container) and MathJax 2 (.MathJax with a script of its source).
  for (const container of [...root.querySelectorAll('mjx-container, .MathJax, .MathJax_Display, .MathJax_Preview')]) {
    if (!inside(container)) continue;
    const math = container.querySelector('math');
    const script = container.nextElementSibling?.matches('script[type^="math/tex"]') ? container.nextElementSibling : null;
    const latex = math ? mathmlLatex(math) : script?.textContent?.trim() ?? null;
    const block = container.getAttribute('display') === 'true' || container.classList.contains('MathJax_Display')
      || !!script?.getAttribute('type')?.includes('mode=display');
    replace(container, latex, block);
  }
  // Wikipedia: a MathML copy (with alttext) beside an image whose alt text is the formula.
  for (const element of [...root.querySelectorAll('.mwe-math-element')]) {
    if (!inside(element)) continue;
    const math = element.querySelector('math');
    const image = element.querySelector('img');
    const latex = (math && mathmlLatex(math)) ?? (image?.getAttribute('alt') ? unwrapDisplayStyle(image.getAttribute('alt')!) : null);
    const block = !!element.querySelector('[class*="display"]') || math?.getAttribute('display') === 'block';
    replace(element, latex, block);
  }
  // Formula images on their own (Wikipedia's fallback, LaTeX images on blogs): alt text in LaTeX.
  for (const image of [...root.querySelectorAll<HTMLImageElement>('img.mwe-math-fallback-image-inline, img.mwe-math-fallback-image-display, img.latex, img.tex')]) {
    if (!inside(image)) continue;
    const alt = image.getAttribute('alt');
    replace(image, alt ? unwrapDisplayStyle(alt.replace(/^\$+|\$+$/g, '')) : null, image.className.includes('display'));
  }
  // Any other MathML that says what it was written as.
  for (const math of [...root.querySelectorAll('math')]) {
    if (!inside(math)) continue;
    replace(math, mathmlLatex(math), math.getAttribute('display') === 'block');
  }
  // Screen-reader copies left behind by the drawings are not text of the note.
  for (const hidden of [...root.querySelectorAll('.katex-mathml, mjx-assistive-mml, .MJX_Assistive_MathML, script[type^="math/tex"]')]) hidden.remove();
  if (written) {
    // Formulas written as text ($...$, \(...\)), or a paste that is one formula and nothing else.
    found += markTextFormulas(root);
    const all = (root as unknown as Node).textContent ?? '';
    if (!found && isBareFormula(all)) {
      (root as unknown as Element | DocumentFragment).replaceChildren(formulaElement(all.trim(), false));
      found = 1;
    }
  }
  return found;
}

/** Pasted HTML with its formulas marked as formulas (unchanged when it holds none). With
 * `written`, formulas written as text count too (the Markdown setting, as for typing). */
export function withPastedFormulas(html: string, written = false): string {
  if (!/katex|mjx-|MathJax|<math|mwe-math|msEquation|data-math|class="(?:latex|tex)"/i.test(html) && !(written && /[$\\]/.test(html))) return html;
  const template = document.createElement('template');
  template.innerHTML = html;
  return markPastedFormulas(template.content, written) ? template.innerHTML : html;
}

/** The LaTeX of one formula on the clipboard, for pasting into a formula's source. */
export function latexFromClipboard(data: DataTransfer | null): string | null {
  if (!data) return null;
  const html = data.getData('text/html');
  if (html) {
    const template = document.createElement('template');
    template.innerHTML = html;
    markPastedFormulas(template.content);
    const formulas = [...template.content.querySelectorAll('[data-latex]')];
    if (formulas.length === 1) return formulas[0].getAttribute('data-latex');
  }
  const text = data.getData('text/plain').trim();
  if (!text) return null;
  // A formula copied with its dollar signs keeps only what is between them.
  const wrapped = /^\$\$([\s\S]+)\$\$$/.exec(text) ?? /^\$([^$]+)\$$/.exec(text) ?? /^\\\(([\s\S]+)\\\)$/.exec(text) ?? /^\\\[([\s\S]+)\\\]$/.exec(text);
  return (wrapped ? wrapped[1] : text).trim();
}

// Formulas written in text: $$...$$ and \[...\] stand on their own (also over lines); $...$ (as
// typing reads it, styles.ts: not after a letter, digit, $ or backslash, not ending in a space,
// so prices stay text) and \(...\) sit in a line.
const BlockFormula = /\$\$([\s\S]+?)\$\$|\\\[([\s\S]+?)\\\]/g;
export const InlineFormula = /(?<![$\\\p{L}\p{N}])\$([^$\s](?:[^$\n]*[^$\s])?)\$(?![\p{N}$])|\\\(([^\n]+?)\\\)/gu;

export interface TextPiece { text?: string; latex?: string; block?: boolean }

/** Text split into its words and its formulas; null when it holds no formula. */
export function formulaPieces(text: string): TextPiece[] | null {
  if (!/[$\\]/.test(text)) return null;
  const pieces: TextPiece[] = [];
  let formulas = 0;
  const inline = (part: string) => {
    let last = 0;
    for (const match of part.matchAll(InlineFormula)) {
      if (match.index! > last) pieces.push({ text: part.slice(last, match.index) });
      pieces.push({ latex: (match[1] ?? match[2]).trim() });
      formulas++;
      last = match.index! + match[0].length;
    }
    if (last < part.length) pieces.push({ text: part.slice(last) });
  };
  let last = 0;
  for (const match of text.matchAll(BlockFormula)) {
    const latex = (match[1] ?? match[2]).trim();
    if (!latex) continue;
    inline(text.slice(last, match.index));
    pieces.push({ latex, block: true });
    formulas++;
    last = match.index! + match[0].length;
  }
  inline(text.slice(last));
  return formulas ? pieces : null;
}

/**
 * Whether a whole paste is one formula written without delimiters (\frac{a}{b}, x^2 + 1): LaTeX
 * commands, or a superscript or subscript, and no words of prose. A sentence, a file path or a
 * name_with_underscores stays text.
 */
export function isBareFormula(text: string): boolean {
  const t = text.trim();
  if (!t || t.length > 600 || t.split('\n').length > 3 || /:\/\/|[A-Za-z]:\\|;|`/.test(t)) return false;
  const commands = /\\[A-Za-z]+/.test(t);
  if (!commands && !/[\p{L}\p{N})\]}][\^_][{\p{L}\p{N}]/u.test(t)) return false;
  // Words of prose: three letters or more, not a command's name (\frac) nor in braces after one.
  const words = t.replace(/\\[A-Za-z]+/g, ' ').replace(/[{}]/g, ' ').match(/\p{L}{3,}/gu) ?? [];
  const functions = new Set(['sin', 'cos', 'tan', 'log', 'exp', 'lim', 'max', 'min', 'det', 'sup', 'inf', 'mod', 'arg', 'dim', 'ker', 'deg', 'gcd']);
  return words.every(word => functions.has(word.toLowerCase()));
}

/** Formulas written in the text of pasted HTML become formula elements (outside code). */
export function markTextFormulas(root: ParentNode): number {
  let found = 0;
  (root as unknown as Node).normalize();
  const walker = document.createTreeWalker(root as unknown as Node, NodeFilter.SHOW_TEXT);
  const texts: Text[] = [];
  for (let node = walker.nextNode(); node; node = walker.nextNode()) {
    const parent = node.parentElement;
    if (parent?.closest('code, pre, script, style, [data-latex], textarea')) continue;
    if (/[$\\]/.test(node.nodeValue ?? '')) texts.push(node as Text);
  }
  for (const node of texts) {
    const pieces = formulaPieces(node.nodeValue ?? '');
    if (!pieces) continue;
    node.replaceWith(...pieces.map(piece => piece.latex !== undefined ? formulaElement(piece.latex, !!piece.block) : document.createTextNode(piece.text!)));
    found += pieces.filter(piece => piece.latex !== undefined).length;
  }
  return found;
}

/** Plain text with formulas in it (or one formula alone), as a slice to paste; null without any. */
export function mathTextSlice(schema: Schema, text: string): Slice | null {
  const { paragraph, mathInline, mathBlock } = schema.nodes;
  if (!mathInline || !mathBlock) return null;
  const normalized = text.replace(/\r\n?/g, '\n');
  if (isBareFormula(normalized)) return new Slice(Fragment.from(mathInline.create({ latex: normalized.trim() })), 0, 0);
  const pieces = formulaPieces(normalized);
  if (!pieces) return null;
  const blocks: PMNode[] = [];
  let line: PMNode[] = [];
  let lineOpen = false;
  const endLine = () => { if (lineOpen) blocks.push(paragraph.create(null, line)); line = []; lineOpen = false; };
  for (const piece of pieces) {
    if (piece.block) { endLine(); blocks.push(mathBlock.create({ latex: piece.latex })); continue; }
    if (piece.latex !== undefined) { line.push(mathInline.create({ latex: piece.latex })); lineOpen = true; continue; }
    const parts = piece.text!.split('\n');
    parts.forEach((part, i) => {
      if (i > 0) endLine();
      if (part) { line.push(schema.text(part)); lineOpen = true; }
      else if (i > 0 && i < parts.length - 1) lineOpen = true;
    });
  }
  endLine();
  // One line pastes into the line at the caret; several are paragraphs of their own, the first
  // and last joining the lines they are pasted into (a formula block stands on its own).
  if (blocks.length === 1 && blocks[0].type === paragraph) return new Slice(blocks[0].content, 0, 0);
  if (!blocks.length) return null;
  return new Slice(Fragment.fromArray(blocks), blocks[0].isTextblock ? 1 : 0, blocks[blocks.length - 1].isTextblock ? 1 : 0);
}
