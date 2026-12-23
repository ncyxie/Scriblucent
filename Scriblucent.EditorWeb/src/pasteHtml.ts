import { DefaultColumnWidth, MinimumColumnWidth, TableSpacing, textOn } from './tables';

/**
 * What was copied, out of the page around it. The clipboard holds a whole page with the copied
 * part marked: Word and Excel keep their formatting in the page's styles, and Excel marks only the
 * rows, leaving their table outside. So the page is read whole, its styles are written onto the
 * elements they belong to, and only then is everything outside the marks taken away.
 */
export function copiedPart(html: string): HTMLElement {
  const page = new DOMParser().parseFromString(html, 'text/html'), body = page.body;
  const office = /urn:schemas-microsoft-com:office|content="?(?:Excel|Word)\.|class="?(?:Mso|xl\d)/i.test(html);
  const styled = applyStyles(page);
  const walker = page.createTreeWalker(body, NodeFilter.SHOW_COMMENT);
  let start: Node | null = null, end: Node | null = null;
  for (let node = walker.nextNode(); node; node = walker.nextNode()) {
    if (node.nodeValue === 'StartFragment') start ??= node;
    else if (node.nodeValue === 'EndFragment') end = node;
  }
  if (start) cut(body, start, 'previousSibling');
  if (end) cut(body, end, 'nextSibling');
  body.querySelectorAll('script,style,iframe,object,embed,link,meta,title').forEach(n => n.remove());
  writeTextStyles(body, styled);
  tidyTables(body, office);
  // A Google document wraps all it copies in a bold element that says it is not bold.
  for (const wrapper of [...body.querySelectorAll('b[id^="docs-internal-guid"]')]) wrapper.replaceWith(...wrapper.childNodes);
  return body;
}

/** Everything on one side of a mark goes; what the mark lies in stays. */
function cut(body: Element, mark: Node, side: 'previousSibling' | 'nextSibling') {
  for (let node: Node = mark; node !== body && node.parentNode; node = node.parentNode)
    while (node[side]) node[side]!.parentNode!.removeChild(node[side]!);
}

const TextStyles = ['font-family', 'font-size', 'color'];
const PageStyles = [...TextStyles, 'font-weight', 'font-style', 'text-decoration-line', 'text-decoration', 'text-align', 'background-color', 'vertical-align'];

/** The rules of the page's own styles, written onto the elements they name (their own styles win). */
function applyStyles(page: Document): boolean {
  const rules: CSSStyleRule[] = [];
  for (const element of page.querySelectorAll('style')) {
    const sheet = new CSSStyleSheet();
    try { sheet.replaceSync((element.textContent ?? '').replace(/<!--|-->/g, '')); } catch { continue; }
    rules.push(...[...sheet.cssRules].filter((rule): rule is CSSStyleRule => 'selectorText' in rule));
  }
  // A class says more than the kind of element.
  const named = (rule: CSSStyleRule) => (/[.#]/.test(rule.selectorText) ? 1 : 0);
  const found = new Map<HTMLElement, Map<string, string>>();
  for (const rule of rules.sort((a, b) => named(a) - named(b))) {
    const values = PageStyles.map(name => [name, rule.style.getPropertyValue(name)]).filter(([, value]) => value);
    if (!values.length) continue;
    let elements: Iterable<HTMLElement>;
    try { elements = page.body.querySelectorAll<HTMLElement>(rule.selectorText); } catch { continue; }
    for (const element of elements) {
      if (!found.has(element)) found.set(element, new Map());
      for (const [name, value] of values) found.get(element)!.set(name, value);
    }
  }
  for (const [element, values] of found) for (const [name, value] of values)
    if (!element.style.getPropertyValue(name) && !(name === 'text-align' && element.hasAttribute('align'))) element.style.setProperty(name, value);
  return found.size > 0;
}

/** The colour a cell, or the row it is in, is filled with; white is the page showing through. */
function shadingOf(cell: HTMLElement): string | null {
  for (let element: HTMLElement | null = cell; element && element.tagName !== 'TABLE'; element = element.parentElement) {
    const color = plainColor(element.style.backgroundColor);
    if (color) return /^(?:white|#fff(?:fff)?|rgb\(255, ?255, ?255\))$/.test(color) ? null : color;
  }
  return null;
}

/** Black, white and the greys near them, where the cell's fill already gives its text that colour. */
function followsFill(color: string, text: string): boolean {
  const hex = /^#(..)(..)(..)$/.exec(color.replace(/^#(.)(.)(.)$/, '#$1$1$2$2$3$3'));
  const [r, g, b] = hex ? hex.slice(1).map(part => parseInt(part, 16)) : (color.match(/[\d.]+/g) ?? []).map(Number);
  return Math.max(r, g, b) - Math.min(r, g, b) <= 24 && (text === '#000000' ? Math.max(r, g, b) <= 96 : Math.min(r, g, b) >= 200);
}

/**
 * Font, size and colour belong to text in a note, not to its paragraph or cell. In a table only the
 * colour is kept: a pasted table is set in the note's own font and size, as the note's own tables.
 */
function writeTextStyles(body: HTMLElement, styled: boolean) {
  const known = new Map<Element, Map<string, string>>([[body, new Map()]]);
  const stylesOf = (element: Element): Map<string, string> => {
    let styles = known.get(element);
    if (styles) return styles;
    styles = new Map(stylesOf(element.parentElement!));
    for (const name of TextStyles) {
      const value = (element as HTMLElement).style?.getPropertyValue(name);
      if (value && value !== 'inherit') styles.set(name, value);
    }
    known.set(element, styles);
    return styles;
  };
  const walker = body.ownerDocument.createTreeWalker(body, NodeFilter.SHOW_TEXT), texts: Text[] = [], filled = new Set<HTMLElement>();
  for (let node = walker.nextNode(); node; node = walker.nextNode()) if (node.nodeValue?.trim()) texts.push(node as Text);
  for (const node of texts) {
    // In its own element the text no longer sees the line break it follows, whose spaces are not drawn.
    if (node.previousSibling?.nodeName === 'BR') node.nodeValue = node.nodeValue!.trimStart();
    const cell = node.parentElement!.closest<HTMLElement>('td, th'), fill = cell && shadingOf(cell), onFill = fill ? textOn(fill) : null;
    if (onFill) filled.add(cell!);
    if (!styled && !onFill) continue;
    const styles = stylesOf(node.parentElement!), span = body.ownerDocument.createElement('span');
    // Office writes out its automatic text colour; in a note that is the note's own, or the cell's.
    const color = plainColor(styles.get('color') ?? '');
    if (color && !(onFill && followsFill(color, onFill))) span.style.color = color;
    if (!cell) for (const [name, value] of styles) {
      if (name === 'font-size') { const size = pixels(value); if (size) span.style.fontSize = `${Math.round(size * 100) / 100}px`; }
      else if (name !== 'color') span.style.setProperty(name, value);
    }
    if (!span.style.length) continue;
    node.replaceWith(span);
    span.append(node);
  }
  const clear = (element: HTMLElement, names: string[]) => names.forEach(name => element.style.removeProperty(name));
  // The spans now hold it all; left on their parents as well it would be read twice.
  const parents = (within: Element, names: string[]) => { for (const element of within.querySelectorAll<HTMLElement>('span')) if (element.querySelector('span')) clear(element, names); };
  if (styled) parents(body, TextStyles);
  // A filled cell's own text colour is left to the cell, also where the page wrote it on the words.
  for (const cell of filled) for (const element of cell.querySelectorAll<HTMLElement>('span')) {
    const color = plainColor(element.style.color);
    if (element.querySelector('span') || !color || followsFill(color, textOn(shadingOf(cell)!)!)) clear(element, ['color']);
  }
  for (const element of body.querySelectorAll<HTMLElement>('table span')) clear(element, ['font-family', 'font-size']);
}

const Units: Record<string, number> = { px: 1, pt: 4 / 3, pc: 16, in: 96, cm: 96 / 2.54, mm: 96 / 25.4 };
/** A length in pixels; null for one that depends on something else (%, auto, em). */
function pixels(value: string | null | undefined): number | null {
  const match = /^\s*(\d*\.?\d+)\s*(px|pt|pc|in|cm|mm)?\s*$/i.exec(value ?? '');
  return match ? Number(match[1]) * Units[(match[2] ?? 'px').toLowerCase()] : null;
}

let brush: CanvasRenderingContext2D | null | undefined;
/** A colour as every reader of a note knows it (#rrggbb, rgb()); null for automatic, black text and none. */
function plainColor(value: string): string | null {
  const color = value.trim().toLowerCase();
  if (!color || /^(?:windowtext|auto|inherit|initial|unset|currentcolor|transparent|black|#0{3}|#0{6}|rgb\(0, ?0, ?0\)|rgba\(.*, ?0\))$/.test(color) || color.includes('var(')) return null;
  if (/^#[0-9a-f]{3}(?:[0-9a-f]{3})?$|^rgba?\([\d., ]+\)$/.test(color)) return color;
  // Named, hsl(), oklch() and others: as the page would paint them.
  if (!CSS.supports('color', color)) return null;
  brush ??= document.createElement('canvas').getContext?.('2d', { willReadFrequently: true }) ?? null;
  if (!brush) return /^[a-z]+$/.test(color) ? color : null;
  brush.canvas.width = brush.canvas.height = 1;
  brush.fillStyle = color; brush.fillRect(0, 0, 1, 1);
  const [r, g, b, a] = brush.getImageData(0, 0, 1, 1).data;
  return !a ? null : a === 255 ? `rgb(${r}, ${g}, ${b})` : `rgba(${r}, ${g}, ${b}, ${Math.round(a / 2.55) / 100})`;
}

/**
 * Tables as the note makes its own: its lines and spacing, with the widths, joined cells, fills and
 * alignment they came with. Lines are left behind, for a note has no way to change them.
 */
function tidyTables(body: HTMLElement, office: boolean) {
  for (const table of [...body.querySelectorAll('table')]) {
    const caption = table.caption;
    if (caption) {
      const line = body.ownerDocument.createElement('p');
      line.append(...caption.childNodes);
      caption.remove();
      if (line.textContent?.trim()) table.before(line);
    }
    const rows = [...table.rows], cells = rows.flatMap(row => [...row.cells]);
    if (!cells.length) { table.remove(); continue; }
    // One cell copied from Excel is its value, not a table.
    if (office && cells.length === 1 && /(?:^|\s)xl\d/.test(cells[0].className)) { table.replaceWith(...cells[0].childNodes); continue; }
    const widths: (number | null)[] = [];
    for (const col of table.querySelectorAll('col')) if (col.closest('table') === table)
      for (let i = Math.min(1000, Number(col.getAttribute('span')) || 1); i > 0; i--) widths.push(pixels(col.getAttribute('width')) ?? pixels(col.style.width));
    const taken = new Set<string>(), places: { cell: HTMLTableCellElement; column: number; span: number }[] = [];
    rows.forEach((row, r) => {
      let column = 0;
      for (const cell of row.cells) {
        while (taken.has(`${r},${column}`)) column++;
        const span = Math.max(1, Math.min(1000, Number(cell.getAttribute('colspan')) || 1)), down = Number(cell.getAttribute('rowspan') ?? 1);
        // Zero reaches to the end of the table.
        const height = Math.max(1, Math.min(rows.length - r, down === 0 ? rows.length : down || 1));
        cell.setAttribute('colspan', String(span)); cell.setAttribute('rowspan', String(height));
        for (let y = r; y < r + height; y++) for (let x = column; x < column + span; x++) taken.add(`${y},${x}`);
        if (span === 1) widths[column] ??= pixels(cell.getAttribute('width')) ?? pixels(cell.style.width);
        places.push({ cell, column, span });
        column += span;
      }
    });
    const known = widths.some(width => width);
    table.removeAttribute('cellspacing');
    table.style.borderSpacing = `${TableSpacing}px`;
    for (const { cell, column, span } of places) {
      if (known) cell.setAttribute('colwidth', Array.from({ length: span }, (_, i) => Math.round(Math.max(MinimumColumnWidth, Math.min(1000, widths[column + i] ?? DefaultColumnWidth)))).join(','));
      const shading = shadingOf(cell);
      for (const name of ['border', 'padding', 'background', 'background-color']) cell.style.removeProperty(name);
      if (shading) cell.style.backgroundColor = shading;
    }
  }
}
