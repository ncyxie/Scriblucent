export interface HeadingStyle {
  scale: number;
  fontFamily?: string | null;
  bold: boolean;
  italic: boolean;
  underline: boolean;
  color?: string | null;
}

/** Note-level settings the app sends with every load and options change. */
export interface EditorOptions {
  headingStyles?: Record<number, HeadingStyle>;
  noteId?: string;
  /** Sections of an imported note that were closed where it comes from. */
  closedSections?: string[] | null;
  /** Shown to be read: nothing in it changes the note. */
  readOnly?: boolean;
  audioVolume?: number;
  fontFamily?: string;
  fontSize?: number;
  lineSpacing?: number;
  /** The text runs to the page's edges instead of keeping a readable column. */
  fullWidth?: boolean;
  zoom?: number;
  reducedMotion?: boolean;
  /** Optional pointer lighting follows the app's Full-mode decoration budget. */
  pointerLight?: boolean;
  /** Output views request print-resolution pictures without changing original media. */
  imageDpi?: number;
  indentSize?: number;
  /** Spaces that make one indent step in the note font (for the word counter). */
  indentSpaceCount?: number;
  autoFormat?: boolean;
  /** Typed Markdown and the / menu (headings, quote, code, divider, bold, italic...). */
  markdownShortcuts?: boolean;
  /** Paste and drop as plain text (the app's default paste mode). */
  pasteTextOnly?: boolean;
  /** The / menu's item names in the app's language. */
  menuStrings?: Record<string, string>;
  /** Spell-check is on and a language is chosen (the app checks the words). */
  spellCheck?: boolean;
  /** The style the toolbar's bullet and number buttons (and Ctrl+Shift+N) use. */
  lastBulletStyle?: string;
  lastNumberStyle?: string;
  /** The note's line spacing, for paragraphs without their own. */
  lineSpacingMultiplier?: number;
  /** Each font's own line height as a multiple of its size (WPF FontFamily.LineSpacing). */
  fontLines?: Record<string, number>;
  theme?: Record<string, string>;
}

export const noteOptions: Required<Omit<EditorOptions, 'theme' | 'fontLines'>> = {
  headingStyles: {},
  noteId: '',
  closedSections: null,
  readOnly: false,
  audioVolume: 100,
  fontFamily: 'Calibri',
  fontSize: 14,
  lineSpacing: 1.2207,
  fullWidth: false,
  zoom: 1,
  reducedMotion: false,
  pointerLight: true,
  imageDpi: 96,
  indentSize: 48,
  indentSpaceCount: 4,
  autoFormat: true,
  spellCheck: false,
  lineSpacingMultiplier: 1,
  markdownShortcuts: true,
  menuStrings: {},
  pasteTextOnly: false,
  lastBulletStyle: 'disc',
  lastNumberStyle: 'decimal',
};

/** Font line factors known so far, and a hook that asks the app for unknown ones. */
export const fontLines = new Map<string, number>();
const requested = new Set<string>();
let requestFontLines: (families: string[]) => void = () => {};
export const onFontLineRequest = (handler: (families: string[]) => void) => { requestFontLines = handler; };

/** CSS variable carrying a font's line factor; unknown fonts are asked for once. */
export function fontLineVariable(family: string): string {
  const key = family.toLowerCase().replace(/[^a-z0-9]+/g, '-');
  if (!fontLines.has(family) && !requested.has(family)) {
    requested.add(family);
    queueMicrotask(() => requestFontLines([family]));
  }
  return `--fl-${key}`;
}

export function setFontLines(map: Record<string, number>) {
  const root = document.documentElement.style;
  for (const [family, factor] of Object.entries(map)) {
    if (!(factor > 0)) continue;
    fontLines.set(family, factor);
    root.setProperty(`--fl-${family.toLowerCase().replace(/[^a-z0-9]+/g, '-')}`, String(factor));
  }
}

/** Word's size list: the toolbar's grow and shrink buttons step through it. */
export const WordFontSizes = [8, 9, 10, 11, 12, 14, 16, 18, 20, 22, 24, 26, 28, 36, 48, 72];

/** Tab characters per indent step, as the old editor inserted them (indent size / 24). */
export const indentTabCount = () => Math.min(8, Math.max(1, Math.round(noteOptions.indentSize / 24)));

/** A CSS font size ("14px") or the note's size when unset. */
export const sizeOf = (fontSize: unknown) => {
  const value = typeof fontSize === 'string' ? parseFloat(fontSize) : NaN;
  return Number.isFinite(value) && value > 0 ? value : noteOptions.fontSize;
};
