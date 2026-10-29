/** Note-level settings the app sends with every load and options change. */
export interface EditorOptions {
  fontFamily?: string;
  fontSize?: number;
  lineSpacing?: number;
  wordWrap?: boolean;
  zoom?: number;
  reducedMotion?: boolean;
  indentSize?: number;
  /** Spaces that make one indent step in the note font (for the word counter). */
  indentSpaceCount?: number;
  autoFormat?: boolean;
  theme?: Record<string, string>;
}

export const noteOptions: Required<Omit<EditorOptions, 'theme'>> = {
  fontFamily: 'Calibri',
  fontSize: 14,
  lineSpacing: 1.2207,
  wordWrap: true,
  zoom: 1,
  reducedMotion: false,
  indentSize: 48,
  indentSpaceCount: 4,
  autoFormat: true,
};

/** Word's size list: the toolbar's grow and shrink buttons step through it. */
export const WordFontSizes = [8, 9, 10, 11, 12, 14, 16, 18, 20, 22, 24, 26, 28, 36, 48, 72];

/** Tab characters per indent step, as the old editor inserted them (indent size / 24). */
export const indentTabCount = () => Math.min(8, Math.max(1, Math.round(noteOptions.indentSize / 24)));

/** A CSS font size ("14px") or the note's size when unset. */
export const sizeOf = (fontSize: unknown) => {
  const value = typeof fontSize === 'string' ? parseFloat(fontSize) : NaN;
  return Number.isFinite(value) && value > 0 ? value : noteOptions.fontSize;
};
